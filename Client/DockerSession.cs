using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>
/// A conexão com o Docker que todos os widgets dividem: lê containers, uso (stats), disco e imagens em ciclos e publica
/// um <see cref="DockerSnapshot"/> por vez. Só roda enquanto algum widget (ou a página do plugin) segura um
/// <see cref="Acquire"/>. O host vem do contexto escolhido no widget Hosts ou na página do plugin; sem escolha, o
/// mesmo contexto do <c>docker</c> do PC.
/// </summary>
public sealed class DockerSession : IDisposable
{
    public static DockerSession Shared { get; } = new();

    private static readonly TimeSpan InfoEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ImagesEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DiskEvery = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan InspectEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HostsEvery = TimeSpan.FromSeconds(30);
    private const int HistoryLength = 40;

    private readonly object _gate = new();
    private readonly Func<DockerContext, IDockerApi> _apiFactory;
    private readonly string _statePath;
    private readonly bool _runLoop;
    private ILogger _logger = NullLogger.Instance;
    private int _leases;
    private int _hostLeases;
    private CancellationTokenSource? _loop;
    private readonly SemaphoreSlim _tickLock = new(1, 1);

    private IDockerApi? _api;
    private string? _apiContext;
    private EngineInfo? _info;
    private DateTimeOffset _infoAt, _imagesAt, _diskAt, _inspectAt, _hostsAt;
    private IReadOnlyList<ImageInfo> _images = [];
    private int _latestLayers;
    private string? _latestLayersId;
    private DiskUsage? _disk;
    private readonly Dictionary<string, StatsSample> _samples = [];
    private readonly Dictionary<string, InspectInfo> _inspected = [];
    private readonly List<double> _history = [];
    private (DateTimeOffset At, long Rx, long Tx, Dictionary<string, (long Rx, long Tx)> Per)? _lastNet;
    private IReadOnlyList<HostStatus> _hosts = [];
    private readonly ConcurrentDictionary<string, LogTail> _tails = new();
    private int _failures;

    /// <param name="apiFactory">Cria o cliente de um contexto (os testes passam um falso).</param>
    /// <param name="contexts">Onde ler os contextos.</param>
    /// <param name="runner">Quem roda o docker (Compose, Docker Desktop).</param>
    /// <param name="statePath">Onde guardar o contexto escolhido.</param>
    /// <param name="time">Relógio (os testes controlam).</param>
    /// <param name="runLoop">Com <c>false</c> nada roda sozinho: os testes chamam <see cref="TickAsync"/>.</param>
    public DockerSession(Func<DockerContext, IDockerApi>? apiFactory = null, DockerContexts? contexts = null, ICommandRunner? runner = null,
        string? statePath = null, TimeProvider? time = null, bool runLoop = true)
    {
        _apiFactory = apiFactory ?? (c => new DockerApi(DockerTransport.Create(c)));
        Contexts = contexts ?? new DockerContexts();
        Cli = new DockerCli(runner ?? new ProcessRunner());
        Time = time ?? TimeProvider.System;
        _runLoop = runLoop;
        _statePath = statePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenWigiDash", "WidgetData", "Docker", "state.json");
        SelectedContext = LoadSelected();
    }

    public DockerContexts Contexts { get; }

    public DockerCli Cli { get; }

    public TimeProvider Time { get; }

    public DockerSnapshot Snapshot { get; private set; } = new();

    /// <summary>Algo mudou no snapshot (ou numa cauda de log).</summary>
    public event Action? Changed;

    /// <summary>O contexto escolhido no plugin; <c>null</c> segue o contexto atual do docker do PC.</summary>
    public string? SelectedContext { get; private set; }

    public void UseLogger(ILoggerFactory factory) => _logger = factory.CreateLogger("Docker");

    /// <summary>Segura a sessão viva. A primeira liga o ciclo; a última desliga.</summary>
    public IDisposable Acquire()
    {
        lock (_gate)
        {
            if (++_leases == 1 && _runLoop)
            {
                _loop = new CancellationTokenSource();
                Snapshot = Snapshot with { State = DockerState.Connecting };
                _ = RunAsync(_loop.Token);
            }
        }
        return new Lease(() =>
        {
            lock (_gate)
            {
                if (--_leases > 0)
                    return;
                _loop?.Cancel();
                _loop?.Dispose();
                _loop = null;
                Snapshot = Snapshot with { State = DockerState.Stopped };
            }
        });
    }

    /// <summary>Pede o estado dos outros hosts (widget Hosts, página do plugin).</summary>
    public IDisposable AcquireHosts()
    {
        Interlocked.Increment(ref _hostLeases);
        _hostsAt = default;
        return new Lease(() => Interlocked.Decrement(ref _hostLeases));
    }

    /// <summary>Cauda de log de um container, dividida entre quem pedir o mesmo.</summary>
    public LogTail.Handle Logs(string containerId)
    {
        var tail = _tails.GetOrAdd(containerId, id => new LogTail(this, id));
        return tail.Open();
    }

    internal void ForgetTail(string id) => _tails.TryRemove(id, out _);

    internal IDockerApi? Api => _api;

    internal void RaiseChanged() => Changed?.Invoke();

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Docker: ciclo falhou");
            }
            var delay = Snapshot.State switch
            {
                DockerState.Ready => Snapshot.Context?.Kind == EndpointKind.Ssh ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(2.5),
                // Engine fora: tenta de novo mais devagar, até 30 s.
                _ => TimeSpan.FromSeconds(Math.Min(30, 3 * Math.Max(1, _failures))),
            };
            try
            {
                await Task.Delay(delay, Time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Lê agora em vez de esperar o próximo ciclo.</summary>
    public Task RefreshNowAsync(CancellationToken cancellationToken = default) => TickAsync(cancellationToken);

    /// <summary>Uma leitura completa (os testes chamam direto).</summary>
    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        await _tickLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await TickCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _tickLock.Release();
        }
        Changed?.Invoke();
    }

    private DockerContext? ResolveContext()
    {
        var name = SelectedContext ?? Contexts.CurrentName;
        return Contexts.Find(name) ?? (SelectedContext is null ? Contexts.Default : null);
    }

    private async Task TickCoreAsync(CancellationToken cancellationToken)
    {
        var context = ResolveContext();
        if (context is null)
        {
            Publish(new DockerSnapshot { State = DockerState.NoContext, Message = $"O contexto \"{SelectedContext}\" não existe mais", Hosts = _hosts });
            return;
        }
        if (_api is null || _apiContext != context.Name + "|" + context.Host)
        {
            _api?.Dispose();
            _api = _apiFactory(context);
            _apiContext = context.Name + "|" + context.Host;
            ResetReadings();
        }
        var api = _api;
        var now = Time.GetUtcNow();

        IReadOnlyList<Container> containers;
        try
        {
            using var timeout = Timeout(cancellationToken, 10);
            containers = await api.ContainersAsync(timeout.Token).ConfigureAwait(false);
            if (_info is null || now - _infoAt > InfoEvery)
            {
                _info = await api.InfoAsync(timeout.Token).ConfigureAwait(false);
                _infoAt = now;
            }
            _failures = 0;
        }
        catch (Exception ex) when (IsConnectionError(ex, cancellationToken))
        {
            _failures++;
            _logger.LogDebug(ex, "Docker: Engine de {Context} não respondeu", context.Name);
            ResetReadings();
            Publish(new DockerSnapshot
            {
                State = DockerState.EngineDown, Context = context, Message = Explain(ex, context), Hosts = _hosts, UpdatedAt = now,
            });
            await ProbeHostsAsync(context, null, cancellationToken).ConfigureAwait(false);
            return;
        }

        containers = await ReadStatsAsync(api, containers, cancellationToken).ConfigureAwait(false);
        containers = await ReadInspectAsync(api, containers, now, cancellationToken).ConfigureAwait(false);
        await ReadImagesAndDiskAsync(api, now, cancellationToken).ConfigureAwait(false);

        var cpus = Math.Max(1, _info?.Cpus ?? Environment.ProcessorCount);
        var cpu = Math.Clamp(containers.Sum(c => c.Cpu ?? 0) / cpus, 0, 100);
        _history.Add(cpu);
        if (_history.Count > HistoryLength)
            _history.RemoveRange(0, _history.Count - HistoryLength);
        var (rxRate, txRate, top) = NetRates(containers, now);

        var images = _images;
        if (images.Where(i => i.Tag is not null).MaxBy(i => i.Created) is { } latest && _latestLayersId == latest.Id)
            images = images.Select(i => i.Id == latest.Id ? i with { Layers = _latestLayers } : i).ToList();

        var snapshot = new DockerSnapshot
        {
            State = DockerState.Ready,
            Context = context,
            Version = _info?.Version,
            Os = _info?.Os,
            Cpus = cpus,
            MemTotal = _info?.MemTotal ?? 0,
            Containers = containers,
            Cpu = cpu,
            CpuHistory = _history.ToList(),
            MemUsed = containers.Sum(c => c.Memory ?? 0),
            NetRxRate = rxRate,
            NetTxRate = txRate,
            NetTop = top,
            Disk = _disk,
            Images = images,
            Hosts = _hosts,
            UpdatedAt = now,
        };
        Publish(snapshot);
        await ProbeHostsAsync(context, snapshot, cancellationToken).ConfigureAwait(false);
    }

    private void ResetReadings()
    {
        _info = null;
        _images = [];
        _disk = null;
        _samples.Clear();
        _inspected.Clear();
        _history.Clear();
        _lastNet = null;
        _infoAt = _imagesAt = _diskAt = _inspectAt = default;
        _latestLayersId = null;
    }

    private void Publish(DockerSnapshot snapshot)
    {
        lock (_gate)
        {
            // Desligada enquanto lia: não volta a "pronta" sem ninguém usando.
            if (_runLoop && _leases == 0)
                snapshot = snapshot with { State = DockerState.Stopped };
            Snapshot = snapshot;
        }
    }

    private async Task<IReadOnlyList<Container>> ReadStatsAsync(IDockerApi api, IReadOnlyList<Container> containers, CancellationToken cancellationToken)
    {
        var running = containers.Where(c => c.State == RunState.Running).ToList();
        var samples = new ConcurrentDictionary<string, StatsSample>();
        using var limit = new SemaphoreSlim(6);
        await Task.WhenAll(running.Select(async c =>
        {
            await limit.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var timeout = Timeout(cancellationToken, 6);
                if (await api.StatsAsync(c.Id, timeout.Token).ConfigureAwait(false) is { } s)
                    samples[c.Id] = s;
            }
            catch (Exception ex) when (IsConnectionError(ex, cancellationToken) || ex is DockerApiException)
            {
            }
            finally
            {
                limit.Release();
            }
        })).ConfigureAwait(false);

        var result = new List<Container>(containers.Count);
        foreach (var c in containers)
        {
            if (!samples.TryGetValue(c.Id, out var sample))
            {
                // Sem leitura nova: mantém a anterior se ainda roda; parado zera.
                result.Add(c.State == RunState.Running && _samples.TryGetValue(c.Id, out var old)
                    ? c with { Memory = old.Memory, MemoryLimit = old.MemoryLimit, NetRx = old.NetRx, NetTx = old.NetTx }
                    : c);
                continue;
            }
            _samples.TryGetValue(c.Id, out var before);
            var cpu = DockerApi.CpuPercent(before, sample);
            _samples[c.Id] = sample;
            result.Add(c with
            {
                Cpu = cpu ?? 0,
                Memory = sample.Memory,
                MemoryLimit = sample.MemoryLimit,
                NetRx = sample.NetRx,
                NetTx = sample.NetTx,
            });
        }
        foreach (var gone in _samples.Keys.Where(id => !samples.ContainsKey(id) && running.All(c => c.Id != id)).ToList())
            _samples.Remove(gone);
        return result;
    }

    private async Task<IReadOnlyList<Container>> ReadInspectAsync(IDockerApi api, IReadOnlyList<Container> containers, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Só os suspeitos: unhealthy, reiniciando, saiu com erro. O inspect diz quantas vezes reiniciou e se foi OOM.
        var suspects = containers.Where(c => c.HasProblem || c.State == RunState.Restarting || c.Health == Health.Unhealthy).ToList();
        if (now - _inspectAt > InspectEvery)
        {
            _inspectAt = now;
            foreach (var c in suspects.Take(8))
            {
                try
                {
                    using var timeout = Timeout(cancellationToken, 5);
                    if (await api.InspectAsync(c.Id, timeout.Token).ConfigureAwait(false) is { } info)
                        _inspected[c.Id] = info;
                }
                catch (Exception ex) when (IsConnectionError(ex, cancellationToken) || ex is DockerApiException)
                {
                }
            }
            foreach (var id in _inspected.Keys.Where(id => suspects.All(c => c.Id != id)).ToList())
                _inspected.Remove(id);
        }
        return containers.Select(c => _inspected.TryGetValue(c.Id, out var i)
            ? c with { RestartCount = i.RestartCount, OomKilled = i.OomKilled && c.State != RunState.Running, HealthOutput = i.HealthOutput }
            : c).ToList();
    }

    private async Task ReadImagesAndDiskAsync(IDockerApi api, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            if (now - _imagesAt > ImagesEvery)
            {
                using var timeout = Timeout(cancellationToken, 10);
                _images = await api.ImagesAsync(timeout.Token).ConfigureAwait(false);
                _imagesAt = now;
                if (_images.Where(i => i.Tag is not null).MaxBy(i => i.Created) is { } latest && latest.Id != _latestLayersId)
                {
                    _latestLayers = await api.ImageLayersAsync(latest.Id, timeout.Token).ConfigureAwait(false);
                    _latestLayersId = latest.Id;
                }
            }
            if (now - _diskAt > DiskEvery)
            {
                // O df pode demorar (soma o tamanho dos volumes): tempo maior e não segura o resto se falhar.
                using var timeout = Timeout(cancellationToken, 30);
                _disk = await api.DiskUsageAsync(timeout.Token).ConfigureAwait(false);
                _diskAt = now;
            }
        }
        catch (Exception ex) when (IsConnectionError(ex, cancellationToken) || ex is DockerApiException)
        {
            _logger.LogDebug(ex, "Docker: imagens ou disco não vieram");
            _diskAt = now - DiskEvery + TimeSpan.FromSeconds(15);
        }
    }

    private (double Rx, double Tx, string? Top) NetRates(IReadOnlyList<Container> containers, DateTimeOffset now)
    {
        var per = containers.Where(c => c.IsRunning).ToDictionary(c => c.Id, c => (c.NetRx, c.NetTx));
        long rx = per.Values.Sum(v => v.NetRx), tx = per.Values.Sum(v => v.NetTx);
        double rxRate = 0, txRate = 0;
        string? top = null;
        if (_lastNet is { } last)
        {
            var seconds = (now - last.At).TotalSeconds;
            if (seconds > 0.2)
            {
                // Só os containers que existem nas duas leituras (um que reiniciou zera o contador).
                long drx = 0, dtx = 0, best = 0;
                foreach (var (id, (r, t)) in per)
                {
                    if (!last.Per.TryGetValue(id, out var before))
                        continue;
                    var dr = Math.Max(0, r - before.Rx);
                    var dt = Math.Max(0, t - before.Tx);
                    drx += dr;
                    dtx += dt;
                    if (dr + dt > best)
                    {
                        best = dr + dt;
                        top = containers.First(c => c.Id == id).Name;
                    }
                }
                rxRate = drx / seconds;
                txRate = dtx / seconds;
            }
        }
        _lastNet = (now, rx, tx, per);
        return (rxRate, txRate, top);
    }

    private async Task ProbeHostsAsync(DockerContext current, DockerSnapshot? snapshot, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _hostLeases) == 0)
            return;
        var now = Time.GetUtcNow();
        var contexts = Contexts.List();
        var currentStatus = new HostStatus
        {
            Context = current,
            Online = snapshot is not null,
            Running = snapshot?.Running ?? 0,
            Total = snapshot?.Containers.Count ?? 0,
        };
        if (now - _hostsAt < HostsEvery)
        {
            // Entre as sondagens, só atualiza o host atual.
            _hosts = contexts.Select(c => c.Name == current.Name ? currentStatus
                : _hosts.FirstOrDefault(h => h.Context.Name == c.Name) ?? new HostStatus { Context = c }).ToList();
            Snapshot = Snapshot with { Hosts = _hosts };
            return;
        }
        _hostsAt = now;
        var results = await Task.WhenAll(contexts.Select(async c =>
        {
            if (c.Name == current.Name)
                return currentStatus;
            try
            {
                using var api = _apiFactory(c);
                using var timeout = Timeout(cancellationToken, c.Kind == EndpointKind.Ssh ? 15 : 6);
                var list = await api.ContainersAsync(timeout.Token).ConfigureAwait(false);
                return new HostStatus { Context = c, Online = true, Running = list.Count(x => x.IsRunning), Total = list.Count };
            }
            catch (Exception ex) when (IsConnectionError(ex, cancellationToken) || ex is DockerApiException)
            {
                return new HostStatus { Context = c, Online = false, Error = Explain(ex, c) };
            }
        })).ConfigureAwait(false);
        _hosts = results;
        Snapshot = Snapshot with { Hosts = _hosts };
    }

    // ---------- Escolha do host ----------

    /// <summary>Troca o host de todos os widgets. <c>null</c> volta a seguir o contexto do docker do PC.</summary>
    public async Task SelectContextAsync(string? name, CancellationToken cancellationToken = default)
    {
        SelectedContext = name;
        SaveSelected();
        _hostsAt = default;
        Snapshot = Snapshot with { State = DockerState.Connecting, Containers = [], Context = name is null ? null : Contexts.Find(name) };
        Changed?.Invoke();
        await TickAsync(cancellationToken).ConfigureAwait(false);
    }

    private string? LoadSelected()
    {
        try
        {
            if (!File.Exists(_statePath))
                return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(_statePath));
            return doc.RootElement.TryGetProperty("context", out var c) ? c.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SaveSelected()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath, JsonSerializer.Serialize(new Dictionary<string, string?> { ["context"] = SelectedContext }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Docker: não gravou o contexto escolhido");
        }
    }

    // ---------- Ações ----------

    private IDockerApi RequireApi() => _api ?? throw new InvalidOperationException("Docker não conectado");

    public async Task StartAsync(string id, CancellationToken cancellationToken = default)
    {
        await RequireApi().StartAsync(id, cancellationToken).ConfigureAwait(false);
        await TickAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(string id, CancellationToken cancellationToken = default)
    {
        await RequireApi().StopAsync(id, cancellationToken).ConfigureAwait(false);
        await TickAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RestartAsync(string id, CancellationToken cancellationToken = default)
    {
        await RequireApi().RestartAsync(id, cancellationToken).ConfigureAwait(false);
        _inspectAt = default;
        await TickAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ação de Compose: "up" (subir tudo), "restart" ou "down" (derrubar). Usa o <c>docker compose</c>; sem ele
    /// (Compose de fora, CLI ausente), sobe e para os containers do projeto pela API.
    /// </summary>
    public async Task ComposeAsync(string projectName, string verb, CancellationToken cancellationToken = default)
    {
        var project = Snapshot.Projects.FirstOrDefault(p => p.Name == projectName)
                      ?? throw new InvalidOperationException("Projeto não encontrado");
        var context = Snapshot.Context ?? throw new InvalidOperationException("Docker não conectado");
        try
        {
            await Cli.ComposeAsync(context, project, verb, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            var api = RequireApi();
            foreach (var c in project.Services)
            {
                switch (verb)
                {
                    case "up" when !c.IsRunning:
                        await api.StartAsync(c.Id, cancellationToken).ConfigureAwait(false);
                        break;
                    case "restart" when c.IsRunning:
                        await api.RestartAsync(c.Id, cancellationToken).ConfigureAwait(false);
                        break;
                    case "down" or "stop" when c.IsRunning:
                        await api.StopAsync(c.Id, cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
        }
        await TickAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Limpa imagens sem tag e o cache de build sem uso. Devolve os bytes liberados.</summary>
    public async Task<long> PruneAsync(CancellationToken cancellationToken = default)
    {
        var freed = await RequireApi().PruneAsync(cancellationToken).ConfigureAwait(false);
        _diskAt = _imagesAt = default;
        await TickAsync(cancellationToken).ConfigureAwait(false);
        return freed;
    }

    /// <summary>Abre o Docker Desktop (Engine local fechado).</summary>
    public bool StartEngine() => Cli.StartDesktop();

    public async Task RestartEngineAsync(CancellationToken cancellationToken = default)
    {
        await Cli.RestartDesktopAsync(cancellationToken).ConfigureAwait(false);
        await TickAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---------- Ajudas ----------

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken, int seconds)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        return cts;
    }

    internal static bool IsConnectionError(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or IOException or SocketException or TimeoutException or JsonException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>A falha em português, para a página do plugin e o widget Hosts.</summary>
    internal static string Explain(Exception ex, DockerContext context) => ex switch
    {
        OperationCanceledException or TimeoutException => "O Engine demorou demais para responder",
        System.ComponentModel.Win32Exception when context.Kind == EndpointKind.Ssh => "O ssh não está instalado no Windows",
        HttpRequestException or IOException when context.Kind == EndpointKind.Pipe => "O Docker Desktop está fechado",
        HttpRequestException or IOException when context.Kind == EndpointKind.Ssh =>
            "O SSH não conectou (a chave precisa entrar sem senha)",
        DockerApiException api => api.Message,
        _ => ex.Message,
    };

    public void Dispose()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _api?.Dispose();
        _tickLock.Dispose();
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                release();
        }
    }
}

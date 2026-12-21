using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Widgets;

namespace DockerWidget.Tests;

/// <summary>Um Docker Engine em memória: containers, stats que avançam, logs e as ações registradas.</summary>
internal sealed class FakeApi : IDockerApi
{
    public List<Container> Containers { get; } = [];
    public bool Down { get; set; }
    public List<string> Calls { get; } = [];
    public Dictionary<string, List<LogLine>> Logs { get; } = [];
    public DateTimeOffset Clock { get; set; } = new(2026, 12, 20, 5, 0, 0, TimeSpan.Zero);
    public int StatsReads { get; private set; }

    public void Dispose()
    {
    }

    private void Check()
    {
        if (Down)
            throw new HttpRequestException("pipe fechado");
    }

    public Task PingAsync(CancellationToken cancellationToken)
    {
        Check();
        return Task.CompletedTask;
    }

    public Task<EngineInfo> InfoAsync(CancellationToken cancellationToken)
    {
        Check();
        return Task.FromResult(new EngineInfo("27.4.0", "Docker Desktop", 4, 8L << 30));
    }

    public Task<IReadOnlyList<Container>> ContainersAsync(CancellationToken cancellationToken)
    {
        Check();
        return Task.FromResult<IReadOnlyList<Container>>(Containers.ToList());
    }

    /// <summary>Cada leitura avança 1 s e meio núcleo de CPU (50%), 1 MB recebido.</summary>
    public Task<StatsSample?> StatsAsync(string id, CancellationToken cancellationToken)
    {
        Check();
        StatsReads++;
        var n = StatsReads;
        return Task.FromResult<StatsSample?>(new StatsSample(Clock.AddSeconds(n), n * 500_000_000L, 100L << 20, 1L << 30, n * (1L << 20), 0));
    }

    public Task<InspectInfo?> InspectAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult<InspectInfo?>(new InspectInfo(3, false, 137, "connection refused"));

    public Task<DiskUsage> DiskUsageAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new DiskUsage { Images = 10L << 30, Volumes = 2L << 30, BuildCache = 1L << 30, Reclaimable = 3L << 30, ImageCount = 5 });

    public Task<IReadOnlyList<ImageInfo>> ImagesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImageInfo>>([new ImageInfo { Id = "sha256:a", Tag = "api:dev", Created = Clock, Size = 100L << 20 }]);

    public Task<int> ImageLayersAsync(string id, CancellationToken cancellationToken) => Task.FromResult(7);

    public Task<IReadOnlyList<LogLine>> LogsAsync(string id, DateTimeOffset? since, int tail, CancellationToken cancellationToken)
    {
        Check();
        var lines = Logs.TryGetValue(id, out var l) ? l : [];
        return Task.FromResult<IReadOnlyList<LogLine>>(since is { } s ? lines.Where(x => x.Time > s).ToList() : lines.TakeLast(tail).ToList());
    }

    private Task Act(string verb, string id)
    {
        Check();
        Calls.Add($"{verb} {id}");
        var i = Containers.FindIndex(c => c.Id == id);
        if (i >= 0)
            Containers[i] = Containers[i] with
            {
                State = verb == "stop" ? RunState.Exited : RunState.Running,
                Status = verb == "stop" ? "Exited (0) Less than a second ago" : "Up Less than a second",
                Health = Health.None,
                ExitCode = verb == "stop" ? 0 : null,
            };
        return Task.CompletedTask;
    }

    public Task StartAsync(string id, CancellationToken cancellationToken) => Act("start", id);
    public Task StopAsync(string id, CancellationToken cancellationToken) => Act("stop", id);
    public Task RestartAsync(string id, CancellationToken cancellationToken) => Act("restart", id);

    public Task<long> PruneAsync(CancellationToken cancellationToken)
    {
        Calls.Add("prune");
        return Task.FromResult(3L << 30);
    }
}

/// <summary>Roda nada: só anota os comandos.</summary>
internal sealed class FakeRunner : ICommandRunner
{
    public List<string> Commands { get; } = [];
    public bool Missing { get; set; }

    public Task<(int ExitCode, string Error)> RunAsync(string file, IReadOnlyList<string> args, string? workingDir, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (Missing)
            throw new System.ComponentModel.Win32Exception("não encontrado");
        Commands.Add(string.Join(' ', args));
        return Task.FromResult((0, ""));
    }

    public bool Launch(string file)
    {
        Commands.Add("launch " + file);
        return true;
    }
}

/// <summary>Sessão ligada ao Docker falso, com uma pasta de contextos temporária.</summary>
internal sealed class TestDocker : IDisposable
{
    public FakeApi Api { get; } = new();
    public Dictionary<string, FakeApi> Remotes { get; } = [];
    public FakeRunner Runner { get; } = new();
    public string Dir { get; } = Directory.CreateTempSubdirectory("owd-docker-").FullName;
    public DockerSession Session { get; }

    public TestDocker()
    {
        Environment.SetEnvironmentVariable("DOCKER_HOST", null);
        Environment.SetEnvironmentVariable("DOCKER_CONTEXT", null);
        Session = new DockerSession(c => c.Name is "default" or "desktop-linux" ? Api : Remotes.TryGetValue(c.Name, out var r) ? r : Api,
            new DockerContexts(Path.Combine(Dir, ".docker")), Runner, Path.Combine(Dir, "state.json"), runLoop: false);
        foreach (var c in Samples.Snapshot(Api.Clock).Containers)
            Api.Containers.Add(c with { Cpu = null, Memory = null, RestartCount = 0, HealthOutput = null });
    }

    /// <summary>Cria um contexto como o <c>docker context create</c> grava.</summary>
    public void AddContext(string name, string host)
    {
        var dir = Path.Combine(Dir, ".docker", "contexts", "meta", DockerContexts.HashOf(name));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"),
            "{\"Name\":\"" + name + "\",\"Metadata\":{\"Description\":\"teste\"},\"Endpoints\":{\"docker\":{\"Host\":\"" + host + "\",\"SkipTLSVerify\":false}}}");
    }

    public Task TickAsync() => Session.TickAsync();

    public void Dispose()
    {
        Session.Dispose();
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Teste que desenha com System.Drawing: só roda no Windows (no CI do GitHub roda).</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Desenho com System.Drawing só roda no Windows.";
    }
}

/// <summary>Variante com dados do <see cref="WindowsFactAttribute"/>.</summary>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Desenho com System.Drawing só roda no Windows.";
    }
}

[CollectionDefinition("Docker", DisableParallelization = true)]
public sealed class DockerCollection;

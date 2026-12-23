namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>
/// As últimas linhas de log de um container, atualizadas a cada 2 s enquanto algum widget segura um
/// <see cref="Handle"/>. Busca só o que chegou depois da última linha (since=) para não reler tudo.
/// </summary>
public sealed class LogTail
{
    public const int Keep = 400;

    private readonly DockerSession _session;
    private readonly object _gate = new();
    private readonly List<LogLine> _lines = [];
    private int _handles;
    private CancellationTokenSource? _loop;
    private DateTimeOffset? _since;

    internal LogTail(DockerSession session, string containerId)
    {
        _session = session;
        ContainerId = containerId;
    }

    public string ContainerId { get; }

    /// <summary>Ainda não leu nada (mostra "Carregando...").</summary>
    public bool Loaded { get; private set; }

    public string? Error { get; private set; }

    public IReadOnlyList<LogLine> Lines
    {
        get
        {
            lock (_gate)
                return _lines.ToList();
        }
    }

    /// <summary>Erros e avisos na última hora (das linhas guardadas).</summary>
    public (int Errors, int Warnings) CountLastHour()
    {
        var since = _session.Time.GetUtcNow() - TimeSpan.FromHours(1);
        lock (_gate)
            return (_lines.Count(l => l.Level == LogLevel.Error && (l.Time == DateTimeOffset.MinValue || l.Time >= since)),
                _lines.Count(l => l.Level == LogLevel.Warn && (l.Time == DateTimeOffset.MinValue || l.Time >= since)));
    }

    internal Handle Open()
    {
        lock (_gate)
        {
            if (++_handles == 1)
            {
                _loop = new CancellationTokenSource();
                _ = RunAsync(_loop.Token);
            }
        }
        return new Handle(this);
    }

    private void Close()
    {
        lock (_gate)
        {
            if (--_handles > 0)
                return;
            _loop?.Cancel();
            _loop?.Dispose();
            _loop = null;
            _lines.Clear();
            _since = null;
            Loaded = false;
        }
        _session.ForgetTail(ContainerId);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await ReadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _session.Time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Uma leitura (os testes chamam direto).</summary>
    internal async Task ReadAsync(CancellationToken cancellationToken)
    {
        if (_session.Api is not { } api)
            return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var lines = await api.LogsAsync(ContainerId, _since, 200, timeout.Token).ConfigureAwait(false);
            lock (_gate)
            {
                _lines.AddRange(lines);
                if (_lines.Count > Keep)
                    _lines.RemoveRange(0, _lines.Count - Keep);
                var last = _lines.LastOrDefault(l => l.Time != DateTimeOffset.MinValue);
                if (last is not null)
                    _since = last.Time;
            }
            var changed = !Loaded || lines.Count > 0 || Error is not null;
            Loaded = true;
            Error = null;
            if (changed)
                _session.RaiseChanged();
        }
        catch (Exception ex) when (DockerSession.IsConnectionError(ex, cancellationToken) || ex is DockerApiException)
        {
            var message = ex is DockerApiException d ? d.Message : "Sem resposta do Docker";
            if (Error != message)
            {
                Error = message;
                Loaded = true;
                _session.RaiseChanged();
            }
        }
    }

    /// <summary>Quem está olhando o log. Ao soltar o último, a cauda para.</summary>
    public sealed class Handle : IDisposable
    {
        private LogTail? _tail;

        internal Handle(LogTail tail) => _tail = tail;

        public LogTail Tail => _tail ?? throw new ObjectDisposedException(nameof(Handle));

        public void Dispose() => Interlocked.Exchange(ref _tail, null)?.Close();
    }
}

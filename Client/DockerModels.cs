namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>Em que pé está a conexão com o Docker Engine do contexto escolhido.</summary>
public enum DockerState
{
    /// <summary>Ninguém usa a sessão (nenhum widget no layout).</summary>
    Stopped,

    Connecting,

    Ready,

    /// <summary>O Engine não respondeu: Docker Desktop fechado, host remoto fora do ar, SSH sem chave.</summary>
    EngineDown,

    /// <summary>O contexto escolhido não existe mais (apagado com <c>docker context rm</c>).</summary>
    NoContext,
}

/// <summary>Como o plugin chega ao Engine.</summary>
public enum EndpointKind
{
    /// <summary>Named pipe do Docker Desktop no Windows (<c>npipe://</c>).</summary>
    Pipe,

    /// <summary>Socket Unix (Linux, WSL).</summary>
    Unix,

    /// <summary>TCP, com ou sem TLS (<c>tcp://</c>).</summary>
    Tcp,

    /// <summary>SSH (<c>ssh://usuario@host</c>): o <c>ssh</c> do Windows roda <c>docker system dial-stdio</c> no host.</summary>
    Ssh,
}

/// <summary>Estado de um container como o Engine devolve em <c>State</c>.</summary>
public enum RunState
{
    Created,
    Running,
    Paused,
    Restarting,
    Removing,
    Exited,
    Dead,
}

public enum Health
{
    None,
    Starting,
    Healthy,
    Unhealthy,
}

/// <summary>Um container, com os números de uso da última leitura de stats.</summary>
public sealed record Container
{
    public required string Id { get; init; }

    /// <summary>Nome sem a barra do começo.</summary>
    public required string Name { get; init; }

    public string Image { get; init; } = "";

    public RunState State { get; init; }

    /// <summary>Texto do Engine, em inglês ("Up 3 days (healthy)", "Exited (137) 2 hours ago").</summary>
    public string Status { get; init; } = "";

    public Health Health { get; init; }

    public int? ExitCode { get; init; }

    public DateTimeOffset Created { get; init; }

    /// <summary>Portas publicadas no host (só as que têm porta pública), sem repetir IPv4/IPv6.</summary>
    public IReadOnlyList<int> Ports { get; init; } = [];

    public string? ComposeProject { get; init; }

    public string? ComposeService { get; init; }

    public string? ComposeWorkingDir { get; init; }

    public string? ComposeConfigFiles { get; init; }

    /// <summary>CPU em % de UM núcleo, como o <c>docker stats</c> (pode passar de 100).</summary>
    public double? Cpu { get; init; }

    public long? Memory { get; init; }

    public long? MemoryLimit { get; init; }

    public long NetRx { get; init; }

    public long NetTx { get; init; }

    /// <summary>Do inspect, só nos que têm problema.</summary>
    public int RestartCount { get; init; }

    public bool OomKilled { get; init; }

    /// <summary>Última saída do healthcheck que falhou.</summary>
    public string? HealthOutput { get; init; }

    public bool IsRunning => State is RunState.Running or RunState.Restarting or RunState.Paused;

    /// <summary>Tem algo errado que merece alerta.</summary>
    public bool HasProblem => Health == Health.Unhealthy || State is RunState.Restarting or RunState.Dead || OomKilled
                              || (State == RunState.Exited && ExitCode is { } code && code != 0 && code != 143 && code != 130);
}

/// <summary>Espaço que o Docker ocupa (<c>/system/df</c>).</summary>
public sealed record DiskUsage
{
    public long Images { get; init; }
    public long Volumes { get; init; }
    public long BuildCache { get; init; }
    public long Containers { get; init; }

    /// <summary>O que a limpeza do plugin libera: imagens sem tag e o cache de build que não está em uso.</summary>
    public long Reclaimable { get; init; }

    public int ImageCount { get; init; }
    public int DanglingImages { get; init; }
    public int VolumeCount { get; init; }

    public long Total => Images + Volumes + BuildCache + Containers;
}

/// <summary>Uma imagem local.</summary>
public sealed record ImageInfo
{
    public required string Id { get; init; }

    /// <summary>"repo:tag", ou null para imagem sem tag.</summary>
    public string? Tag { get; init; }

    public DateTimeOffset Created { get; init; }

    public long Size { get; init; }

    public int Layers { get; init; }
}

/// <summary>Um contexto do Docker (<c>docker context ls</c>): um Engine que o plugin sabe alcançar.</summary>
public sealed record DockerContext
{
    public required string Name { get; init; }
    public required string Host { get; init; }
    public EndpointKind Kind { get; init; }
    public string? Description { get; init; }
    public bool SkipTlsVerify { get; init; }

    /// <summary>Pasta com ca.pem, cert.pem e key.pem, se o contexto usa TLS.</summary>
    public string? TlsDir { get; init; }

    /// <summary>Roda neste PC (named pipe ou socket): dá para abrir o Docker Desktop quando estiver fechado.</summary>
    public bool IsLocal => Kind is EndpointKind.Pipe or EndpointKind.Unix;
}

/// <summary>O estado de um host (contexto) para o widget Hosts.</summary>
public sealed record HostStatus
{
    public required DockerContext Context { get; init; }
    public bool? Online { get; init; }
    public int Running { get; init; }
    public int Total { get; init; }
    public string? Error { get; init; }
}

/// <summary>Projeto do Compose montado a partir das labels dos containers.</summary>
public sealed record ComposeProject(string Name, IReadOnlyList<Container> Services)
{
    public int Up => Services.Count(s => s.IsRunning);
    public bool HasProblem => Services.Any(s => s.HasProblem);
    public string? WorkingDir => Services.Select(s => s.ComposeWorkingDir).FirstOrDefault(d => !string.IsNullOrEmpty(d));
    public string? ConfigFiles => Services.Select(s => s.ComposeConfigFiles).FirstOrDefault(d => !string.IsNullOrEmpty(d));
}

public enum LogLevel
{
    Info,
    Warn,
    Error,
}

public sealed record LogLine(DateTimeOffset Time, LogLevel Level, string Text, bool Stderr);

/// <summary>Tudo que os widgets desenham, trocado de uma vez a cada leitura.</summary>
public sealed record DockerSnapshot
{
    public DockerState State { get; init; } = DockerState.Stopped;
    public DockerContext? Context { get; init; }

    /// <summary>O motivo da falha, para a página do plugin.</summary>
    public string? Message { get; init; }

    public string? Version { get; init; }
    public string? Os { get; init; }
    public int Cpus { get; init; }
    public long MemTotal { get; init; }

    public IReadOnlyList<Container> Containers { get; init; } = [];

    /// <summary>CPU somada dos containers, em % da máquina (0 a 100).</summary>
    public double Cpu { get; init; }

    /// <summary>As últimas leituras de <see cref="Cpu"/>, a mais nova no fim.</summary>
    public IReadOnlyList<double> CpuHistory { get; init; } = [];

    public long MemUsed { get; init; }

    /// <summary>Bytes por segundo, somando os containers.</summary>
    public double NetRxRate { get; init; }

    public double NetTxRate { get; init; }

    /// <summary>Quem mais recebeu e mandou desde a leitura anterior.</summary>
    public string? NetTop { get; init; }

    public DiskUsage? Disk { get; init; }

    public IReadOnlyList<ImageInfo> Images { get; init; } = [];

    public IReadOnlyList<HostStatus> Hosts { get; init; } = [];

    public DateTimeOffset UpdatedAt { get; init; }

    public int Running => Containers.Count(c => c.IsRunning);

    public int Problems => Containers.Count(c => c.HasProblem);

    public int StoppedCount => Containers.Count(c => !c.IsRunning);

    public ImageInfo? LatestImage => Images.Where(i => i.Tag is not null).MaxBy(i => i.Created);

    public int DanglingImages => Images.Count(i => i.Tag is null);

    public IReadOnlyList<ComposeProject> Projects => Containers
        .Where(c => c.ComposeProject is not null)
        .GroupBy(c => c.ComposeProject!)
        .Select(g => new ComposeProject(g.Key, g.OrderBy(c => c.ComposeService ?? c.Name, StringComparer.OrdinalIgnoreCase).ToList()))
        .OrderByDescending(p => p.Up > 0)
        .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public Container? Find(string? idOrName) => idOrName is null ? null
        : Containers.FirstOrDefault(c => c.Id == idOrName) ?? Containers.FirstOrDefault(c => c.Name == idOrName);

    /// <summary>O container com o pior problema (unhealthy antes de reiniciando antes de caído).</summary>
    public Container? WorstProblem => Containers.Where(c => c.HasProblem)
        .OrderBy(c => c.Health == Health.Unhealthy ? 0 : c.State == RunState.Restarting ? 1 : c.OomKilled ? 2 : 3)
        .ThenByDescending(c => c.RestartCount)
        .FirstOrDefault();

    /// <summary>A lista na ordem dos widgets: com problema, rodando (mais CPU antes), parados.</summary>
    public IReadOnlyList<Container> Ordered => Containers
        .OrderBy(c => c.HasProblem ? 0 : c.IsRunning ? 1 : 2)
        .ThenByDescending(c => c.Cpu ?? -1)
        .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();
}

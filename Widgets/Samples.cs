using OpenWigiDash.DockerPlugin.Client;

namespace OpenWigiDash.DockerPlugin.Widgets;

/// <summary>Os dados de exemplo do canvas, para o catálogo de widgets e as prévias.</summary>
public static class Samples
{
    private const long Mb = 1024 * 1024;
    private const long Gb = 1024 * Mb;

    public static DockerSnapshot Snapshot(DateTimeOffset now)
    {
        var local = new DockerContext { Name = "desktop-linux", Host = DockerContexts.DesktopLinuxPipe, Kind = EndpointKind.Pipe };
        Container C(string name, string image, RunState state, double? cpu, long mem, string status, string? project = "loja-dev",
            params int[] ports) => new()
        {
            Id = "id-" + name,
            Name = name,
            Image = image,
            State = state,
            Status = status,
            Health = status.Contains("(unhealthy)") ? Health.Unhealthy : status.Contains("(healthy)") ? Health.Healthy
                : status.Contains("starting") ? Health.Starting : Health.None,
            ExitCode = status.StartsWith("Exited (0)") ? 0 : null,
            Cpu = cpu,
            Memory = mem > 0 ? mem : null,
            MemoryLimit = 16 * Gb,
            Ports = ports,
            ComposeProject = project,
            ComposeService = name == "api-gateway" ? "api" : name,
            NetRx = Traffic(name),
            NetTx = Traffic(name) / 3,
        };
        // Tráfego desde que subiu (prévias de Rede Wide e Large).
        static long Traffic(string name) => name switch
        {
            "minio" => (long)(9.2 * Gb),
            "traefik" => (long)(2.6 * Gb),
            "api-gateway" => (long)(3.4 * Gb),
            "web" => (long)(1.8 * Gb),
            "postgres" => 820 * Mb,
            "keycloak" => 410 * Mb,
            "redis" => 260 * Mb,
            _ => 0,
        };
        var containers = new List<Container>
        {
            C("api-gateway", "loja/api:dev", RunState.Running, 92, 1126 * Mb, "Up 2 minutes (unhealthy)", "loja-dev", 8080) with
                { RestartCount = 3, HealthOutput = "curl: (7) Failed to connect to localhost port 8080" },
            C("postgres", "postgres:16-alpine", RunState.Running, 6, 312 * Mb, "Up 3 days (healthy)", "loja-dev", 5432),
            C("redis", "redis:7", RunState.Running, 1, 18 * Mb, "Up 3 days (healthy)", "loja-dev", 6379),
            C("web", "loja/web:dev", RunState.Running, 3, 204 * Mb, "Up 2 hours (healthy)", "loja-dev", 3000),
            C("minio", "minio/minio", RunState.Running, 12, 486 * Mb, "Up 3 days (healthy)", "loja-dev", 9000, 9001),
            C("worker", "loja/worker:dev", RunState.Exited, null, 0, "Exited (0) About an hour ago", "loja-dev"),
            C("mailpit", "axllent/mailpit", RunState.Running, 0.2, 22 * Mb, "Up 3 days", null, 8025),
            C("grafana", "grafana/grafana", RunState.Running, 1, 96 * Mb, "Up 5 days", "observabilidade", 3001),
            C("prometheus", "prom/prometheus", RunState.Running, 2, 188 * Mb, "Up 5 days", "observabilidade", 9090),
            C("traefik", "traefik:v3", RunState.Running, 1, 41 * Mb, "Up 5 days", "observabilidade", 80, 443),
            C("keycloak", "keycloak/keycloak:26", RunState.Running, 48, 610 * Mb, "Up 40 seconds (health: starting)", "auth", 8081),
            C("seed-db", "loja/seed:dev", RunState.Exited, null, 0, "Exited (0) 22 hours ago", null),
        };
        double[] history = [24, 28, 26, 34, 31, 42, 38, 46, 40, 33, 44, 49, 41, 36, 45, 41, 47, 44, 38, 40, 36, 42, 39, 37, 41, 38];
        return new DockerSnapshot
        {
            State = DockerState.Ready,
            Context = local,
            Version = "27.4.0",
            Os = "Docker Desktop",
            Cpus = 8,
            MemTotal = 16 * Gb,
            Containers = containers,
            Cpu = 38,
            CpuHistory = history,
            MemUsed = (long)(9.8 * Gb),
            NetRxRate = 12.4 * Mb,
            NetTxRate = 3.1 * Mb,
            NetTop = "minio",
            Disk = new DiskUsage
            {
                Images = (long)(31.8 * Gb), Volumes = (long)(13.5 * Gb), BuildCache = (long)(8.6 * Gb), Containers = (long)(7.3 * Gb),
                Reclaimable = (long)(14.8 * Gb), ImageCount = 34, DanglingImages = 3, VolumeCount = 18,
            },
            Images =
            [
                new ImageInfo { Id = "sha256:api", Tag = "api:dev", Created = now.AddMinutes(-2), Size = 412 * Mb, Layers = 12 },
                new ImageInfo { Id = "sha256:web", Tag = "loja/web:dev", Created = now.AddHours(-3), Size = 230 * Mb, Layers = 9 },
                new ImageInfo { Id = "sha256:worker", Tag = "loja/worker:dev", Created = now.AddHours(-20), Size = 198 * Mb, Layers = 8 },
                new ImageInfo { Id = "sha256:kc", Tag = "keycloak/keycloak:26", Created = now.AddDays(-4), Size = 452 * Mb, Layers = 11 },
                new ImageInfo { Id = "sha256:pg", Tag = "postgres:16-alpine", Created = now.AddDays(-9), Size = 251 * Mb, Layers = 10 },
                new ImageInfo { Id = "sha256:redis", Tag = "redis:7", Created = now.AddDays(-12), Size = 117 * Mb, Layers = 7 },
                new ImageInfo { Id = "sha256:x1", Tag = null, Created = now.AddDays(-1), Size = 400 * Mb },
                new ImageInfo { Id = "sha256:x2", Tag = null, Created = now.AddDays(-2), Size = 380 * Mb },
                new ImageInfo { Id = "sha256:x3", Tag = null, Created = now.AddDays(-3), Size = 120 * Mb },
            ],
            Hosts =
            [
                new HostStatus { Context = local, Online = true, Running = 10, Total = 12 },
                new HostStatus { Context = new DockerContext { Name = "homelab", Host = "ssh://dev@homelab", Kind = EndpointKind.Ssh }, Online = true, Running = 21, Total = 23 },
                new HostStatus { Context = new DockerContext { Name = "vps", Host = "tcp://vps.exemplo:2376", Kind = EndpointKind.Tcp }, Online = true, Running = 7, Total = 8 },
                new HostStatus { Context = new DockerContext { Name = "staging", Host = "ssh://deploy@staging", Kind = EndpointKind.Ssh }, Online = false, Error = "O SSH não conectou" },
            ],
            UpdatedAt = now,
        };
    }

    public static IReadOnlyList<LogLine> Logs(DateTimeOffset now)
    {
        (int Ago, string Text)[] raw =
        [
            (21, "INFO GET /v1/produtos 200 21ms"),
            (20, "INFO GET /v1/categorias 200 7ms"),
            (19, "INFO POST /v1/login 200 88ms"),
            (18, "INFO GET /v1/produtos 200 18ms"),
            (18, "INFO GET /v1/carrinho/8812 200 22ms"),
            (17, "WARN pool do postgres em 18/20 conexões"),
            (16, "INFO POST /v1/pedidos 201 64ms"),
            (15, "ERROR timeout ao chamar http://pagamentos:8080/cobrar (5000ms)"),
            (15, "WARN retry 1/3 pagamentos"),
            (14, "INFO GET /v1/frete?cep=01310-100 200 140ms"),
            (13, "ERROR heap 1,02 GB acima do limite de 1 GB (mem_limit)"),
            (13, "INFO GET /health 503 2ms"),
            (12, "INFO GET /v1/produtos?pagina=2 200 31ms"),
            (11, "WARN gc demorou 840ms"),
            (10, "INFO GET /v1/usuarios/me 200 9ms"),
            (9, "ERROR retry 3/3 falhou: pagamentos indisponível"),
            (9, "WARN circuit breaker de pagamentos ABERTO"),
            (8, "INFO GET /v1/produtos/552 200 12ms"),
            (7, "ERROR OOMKilled: container reiniciado pelo Docker (exit 137)"),
            (1, "INFO servidor ouvindo em :8080 · pronto em 5,8 s"),
        ];
        return raw.Select(r => new LogLine(now.AddSeconds(-r.Ago), DockerApi.LevelOf(r.Text), r.Text, false)).ToList();
    }
}

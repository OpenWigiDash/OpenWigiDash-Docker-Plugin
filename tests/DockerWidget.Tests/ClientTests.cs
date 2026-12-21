using System.Text;
using System.Text.Json;
using OpenWigiDash.DockerPlugin.Client;

namespace DockerWidget.Tests;

/// <summary>Leitura das respostas do Engine, dos contextos e os textos em português (rodam em qualquer sistema).</summary>
public sealed class ClientTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void ParsesContainersWithComposeLabelsHealthAndPorts()
    {
        var list = DockerApi.ParseContainers(Json("""
        [
          {"Id":"a1","Names":["/api-gateway"],"Image":"docker.io/library/redis:7","State":"running","Status":"Up 2 minutes (unhealthy)",
           "Created":1766200000,"Ports":[{"PrivatePort":8080,"PublicPort":8080,"Type":"tcp","IP":"0.0.0.0"},{"PrivatePort":8080,"PublicPort":8080,"Type":"tcp","IP":"::"},{"PrivatePort":9000,"Type":"tcp"}],
           "Labels":{"com.docker.compose.project":"loja-dev","com.docker.compose.service":"api","com.docker.compose.project.working_dir":"C:\\loja"}},
          {"Id":"b2","Names":["/worker"],"Image":"sha256:0123456789abcdef0123","State":"exited","Status":"Exited (137) 2 hours ago","Labels":null}
        ]
        """));
        Assert.Equal(2, list.Count);
        var api = list[0];
        Assert.Equal("api-gateway", api.Name);
        Assert.Equal("redis:7", api.Image);
        Assert.Equal(RunState.Running, api.State);
        Assert.Equal(Health.Unhealthy, api.Health);
        Assert.Equal([8080], api.Ports);
        Assert.Equal("loja-dev", api.ComposeProject);
        Assert.Equal("api", api.ComposeService);
        Assert.Equal(@"C:\loja", api.ComposeWorkingDir);
        Assert.True(api.HasProblem);
        var worker = list[1];
        Assert.Equal("0123456789ab", worker.Image);
        Assert.Equal(137, worker.ExitCode);
        Assert.True(worker.HasProblem);
        Assert.Null(worker.ComposeProject);
    }

    [Theory]
    [InlineData("Exited (0) 3 hours ago", false)]
    [InlineData("Exited (143) 3 hours ago", false)]
    [InlineData("Exited (1) 3 hours ago", true)]
    public void ExitCodeZeroOrSigtermIsNotAProblem(string status, bool problem)
    {
        var c = new Container { Id = "x", Name = "x", State = RunState.Exited, Status = status, ExitCode = DockerApi.ParseExitCode(status) };
        Assert.Equal(problem, c.HasProblem);
    }

    [Fact]
    public void CpuComesFromTheDifferenceBetweenTwoSamples()
    {
        var t = new DateTimeOffset(2026, 12, 20, 5, 0, 0, TimeSpan.Zero);
        var a = new StatsSample(t, 1_000_000_000, 0, 0, 0, 0);
        var b = new StatsSample(t.AddSeconds(2), 2_840_000_000, 0, 0, 0, 0);
        Assert.Null(DockerApi.CpuPercent(null, b));
        Assert.Equal(92, DockerApi.CpuPercent(a, b)!.Value, 3);
    }

    [Fact]
    public void ParsesLinuxStatsAndSubtractsTheFileCache()
    {
        var s = DockerApi.ParseStats(Json("""
        {"read":"2026-12-20T05:12:41.123Z","cpu_stats":{"cpu_usage":{"total_usage":5000}},
         "memory_stats":{"usage":400000000,"limit":1000000000,"stats":{"inactive_file":100000000}},
         "networks":{"eth0":{"rx_bytes":10,"tx_bytes":20},"eth1":{"rx_bytes":5,"tx_bytes":1}}}
        """))!;
        Assert.Equal(5000, s.CpuTotal);
        Assert.Equal(300000000, s.Memory);
        Assert.Equal(1000000000, s.MemoryLimit);
        Assert.Equal(15, s.NetRx);
        Assert.Equal(21, s.NetTx);
    }

    [Fact]
    public void ParsesDiskUsageAndWhatPruneFrees()
    {
        var d = DockerApi.ParseDiskUsage(Json("""
        {"LayersSize":1000,
         "Images":[{"RepoTags":["api:dev"],"Size":500,"SharedSize":0,"Containers":1},{"RepoTags":["<none>:<none>"],"Size":300,"SharedSize":100,"Containers":0},{"RepoTags":null,"Size":50,"Containers":0}],
         "Containers":[{"SizeRw":7}],
         "Volumes":[{"UsageData":{"Size":40,"RefCount":1}},{"UsageData":{"Size":-1}}],
         "BuildCache":[{"Size":60,"InUse":false,"Shared":false},{"Size":10,"InUse":true},{"Size":5,"Shared":true}]}
        """));
        Assert.Equal(1000, d.Images);
        Assert.Equal(40, d.Volumes);
        Assert.Equal(75, d.BuildCache);
        Assert.Equal(7, d.Containers);
        Assert.Equal(200 + 50 + 60, d.Reclaimable);
        Assert.Equal(3, d.ImageCount);
        Assert.Equal(2, d.DanglingImages);
        Assert.Equal(2, d.VolumeCount);
    }

    [Fact]
    public void SplitsMultiplexedLogsAndReadsLevelsAndTimes()
    {
        static byte[] Frame(byte stream, string text)
        {
            var body = Encoding.UTF8.GetBytes(text);
            return [stream, 0, 0, 0, (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length, .. body];
        }
        byte[] data =
        [
            .. Frame(1, "2026-12-20T05:12:41.000000001Z INFO GET /v1/produtos 200\n"),
            .. Frame(2, "2026-12-20T05:12:44.5Z \u001b[31mERROR\u001b[0m timeout ao chamar pagamentos\n2026-12-20T05:12:45Z level=warn msg=retry\n"),
        ];
        var lines = DockerApi.ParseLogs(data);
        Assert.Equal(3, lines.Count);
        Assert.Equal(LogLevel.Info, lines[0].Level);
        Assert.Equal("INFO GET /v1/produtos 200", lines[0].Text);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 5, 12, 41, TimeSpan.Zero), lines[0].Time.AddTicks(-lines[0].Time.Ticks % TimeSpan.TicksPerSecond));
        Assert.Equal(LogLevel.Error, lines[1].Level);
        Assert.Equal("ERROR timeout ao chamar pagamentos", lines[1].Text);
        Assert.True(lines[1].Stderr);
        Assert.Equal(LogLevel.Warn, lines[2].Level);
    }

    [Fact]
    public void RawTtyLogsAreReadAsText()
    {
        var lines = DockerApi.ParseLogs(Encoding.UTF8.GetBytes("2026-12-20T05:00:00Z pronto\r\n2026-12-20T05:00:01Z panic: nil map\n"));
        Assert.Equal(["pronto", "panic: nil map"], lines.Select(l => l.Text));
        Assert.Equal(LogLevel.Error, lines[1].Level);
    }

    [Theory]
    [InlineData("GET /health 200", LogLevel.Info)]
    [InlineData("[W] deprecated flag", LogLevel.Warn)]
    [InlineData("Unhandled exception: boom", LogLevel.Error)]
    [InlineData("errors=0 processed", LogLevel.Info)]
    public void GuessesTheLevel(string text, LogLevel level) => Assert.Equal(level, DockerApi.LevelOf(text));

    [Fact]
    public void ReadsInspectRestartsOomAndHealthOutput()
    {
        var i = DockerApi.ParseInspect(Json("""
        {"RestartCount":3,"State":{"OOMKilled":true,"ExitCode":137,"Health":{"Log":[{"ExitCode":0,"Output":"ok"},{"ExitCode":1,"Output":"curl: (7) Failed\n"}]}}}
        """));
        Assert.Equal(3, i.RestartCount);
        Assert.True(i.OomKilled);
        Assert.Equal(137, i.ExitCode);
        Assert.Equal("curl: (7) Failed", i.HealthOutput);
    }

    [Fact]
    public void ReadsContextsLikeDockerContextLs()
    {
        var dir = Directory.CreateTempSubdirectory("owd-ctx-").FullName;
        try
        {
            void Add(string name, string host)
            {
                var meta = Path.Combine(dir, "contexts", "meta", DockerContexts.HashOf(name));
                Directory.CreateDirectory(meta);
                File.WriteAllText(Path.Combine(meta, "meta.json"),
                    "{\"Name\":\"" + name + "\",\"Metadata\":{},\"Endpoints\":{\"docker\":{\"Host\":\"" + host + "\",\"SkipTLSVerify\":false}}}");
            }
            Add("vps", "tcp://vps.exemplo:2376");
            Add("homelab", "ssh://dev@homelab:2222");
            Directory.CreateDirectory(Path.Combine(dir, "contexts", "tls", DockerContexts.HashOf("vps"), "docker"));
            File.WriteAllText(Path.Combine(dir, "config.json"), """{"auths":{},"currentContext":"homelab"}""");
            var contexts = new DockerContexts(dir);
            var list = contexts.List();
            Assert.Equal(["default", "homelab", "vps"], list.Select(c => c.Name));
            Assert.Equal("homelab", contexts.CurrentName);
            Assert.Equal(EndpointKind.Ssh, list[1].Kind);
            Assert.Equal(EndpointKind.Tcp, list[2].Kind);
            Assert.NotNull(list[2].TlsDir);
            Assert.Null(list[1].TlsDir);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void KnowsTheDockerDesktopPipes()
    {
        Assert.Equal("docker_engine", DockerTransport.PipeName(DockerContexts.DefaultPipe));
        Assert.Equal("dockerDesktopLinuxEngine", DockerTransport.PipeName(DockerContexts.DesktopLinuxPipe));
        Assert.Equal(EndpointKind.Pipe, DockerContexts.KindOf(DockerContexts.DefaultPipe));
    }

    [Fact]
    public void SshRunsDialStdioWithoutPrompts()
    {
        var args = SshTarget.Parse("ssh://dev@homelab:2222").Arguments();
        Assert.Contains("BatchMode=yes", args);
        Assert.Equal(["-l", "dev"], args.SkipWhile(a => a != "-l").Take(2));
        Assert.Equal(["-p", "2222"], args.SkipWhile(a => a != "-p").Take(2));
        Assert.Equal(["homelab", "docker", "system", "dial-stdio"], args.SkipWhile(a => a != "--").Skip(1));
    }

    [Theory]
    [InlineData("Up 3 days (healthy)", RunState.Running, Health.Healthy, "up 3 dias")]
    [InlineData("Up About an hour", RunState.Running, Health.None, "up 1 h")]
    [InlineData("Up 40 seconds (health: starting)", RunState.Running, Health.Starting, "iniciando")]
    [InlineData("Exited (137) 2 hours ago", RunState.Exited, Health.None, "parado há 2 h · exit 137")]
    [InlineData("Exited (0) About an hour ago", RunState.Exited, Health.None, "parado há 1 h · exit 0")]
    public void StatusInPortuguese(string status, RunState state, Health health, string expected)
    {
        var c = new Container { Id = "x", Name = "x", State = state, Status = status, Health = health, ExitCode = DockerApi.ParseExitCode(status) };
        Assert.Equal(expected, Words.Status(c));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(18 * 1024 * 1024, "18 MB")]
    [InlineData(1126L * 1024 * 1024, "1,1 GB")]
    [InlineData(312L * 1024 * 1024, "312 MB")]
    public void BytesInPortuguese(long bytes, string text) => Assert.Equal(text, Words.Bytes(bytes));
}

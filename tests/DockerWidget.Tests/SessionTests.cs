using OpenWigiDash.DockerPlugin.Client;

namespace DockerWidget.Tests;

/// <summary>A sessão com um Docker falso: leitura, CPU, Engine fora, ações, Compose, hosts e logs.</summary>
public sealed class SessionTests : IDisposable
{
    private readonly TestDocker _docker = new();

    public void Dispose() => _docker.Dispose();

    [Fact]
    public async Task FirstReadIsReadyAndSecondHasCpu()
    {
        await _docker.TickAsync();
        var s = _docker.Session.Snapshot;
        Assert.Equal(DockerState.Ready, s.State);
        Assert.Equal("27.4.0", s.Version);
        Assert.Equal(12, s.Containers.Count);
        Assert.Equal(10, s.Running);
        Assert.Equal(7, s.LatestImage!.Layers);
        Assert.NotNull(s.Disk);
        Assert.All(s.Containers.Where(c => c.IsRunning), c => Assert.Equal(0, c.Cpu ?? 0));

        await _docker.TickAsync();
        s = _docker.Session.Snapshot;
        // O falso avança o contador de CPU em leituras seguidas; cada container tem CPU depois da segunda.
        Assert.All(s.Containers.Where(c => c.State == RunState.Running), c => Assert.True(c.Cpu > 0));
        Assert.InRange(s.Cpu, 0.01, 100);
        Assert.Equal(2, s.CpuHistory.Count);
        Assert.True(s.MemUsed > 0);
    }

    [Fact]
    public async Task UnhealthyContainersGetRestartCountFromInspect()
    {
        await _docker.TickAsync();
        var api = _docker.Session.Snapshot.Find("api-gateway")!;
        Assert.Equal(3, api.RestartCount);
        Assert.Equal("connection refused", api.HealthOutput);
        Assert.Equal("api-gateway", _docker.Session.Snapshot.WorstProblem!.Name);
    }

    [Fact]
    public async Task EngineDownAndBack()
    {
        _docker.Api.Down = true;
        await _docker.TickAsync();
        Assert.Equal(DockerState.EngineDown, _docker.Session.Snapshot.State);
        Assert.Empty(_docker.Session.Snapshot.Containers);
        _docker.Api.Down = false;
        await _docker.TickAsync();
        Assert.Equal(DockerState.Ready, _docker.Session.Snapshot.State);
    }

    [Fact]
    public async Task StopAndStartGoToTheEngineAndRefresh()
    {
        await _docker.TickAsync();
        var redis = _docker.Session.Snapshot.Find("redis")!;
        await _docker.Session.StopAsync(redis.Id);
        Assert.Contains("stop id-redis", _docker.Api.Calls);
        Assert.False(_docker.Session.Snapshot.Find("redis")!.IsRunning);
        await _docker.Session.StartAsync(redis.Id);
        Assert.True(_docker.Session.Snapshot.Find("redis")!.IsRunning);
    }

    [Fact]
    public async Task ComposeUsesTheCliInTheProjectFolder()
    {
        await _docker.TickAsync();
        await _docker.Session.ComposeAsync("loja-dev", "down");
        var command = Assert.Single(_docker.Runner.Commands);
        Assert.StartsWith("--context default compose -p loja-dev", command);
        Assert.EndsWith("down", command);
    }

    [Fact]
    public async Task ComposeWithoutCliStopsTheContainersThroughTheApi()
    {
        _docker.Runner.Missing = true;
        await _docker.TickAsync();
        await _docker.Session.ComposeAsync("observabilidade", "down");
        Assert.Equal(["stop id-grafana", "stop id-prometheus", "stop id-traefik"], _docker.Api.Calls.Order());
    }

    [Fact]
    public async Task PruneReturnsTheFreedSpace()
    {
        await _docker.TickAsync();
        Assert.Equal(3L << 30, await _docker.Session.PruneAsync());
        Assert.Contains("prune", _docker.Api.Calls);
    }

    [Fact]
    public async Task SelectingAHostSwitchesEveryWidgetAndIsRemembered()
    {
        _docker.AddContext("homelab", "ssh://dev@homelab");
        var remote = new FakeApi();
        remote.Containers.Add(new Container { Id = "h1", Name = "jellyfin", State = RunState.Running, Status = "Up 9 days" });
        _docker.Remotes["homelab"] = remote;
        await _docker.TickAsync();
        await _docker.Session.SelectContextAsync("homelab");
        Assert.Equal("homelab", _docker.Session.Snapshot.Context!.Name);
        Assert.Equal(["jellyfin"], _docker.Session.Snapshot.Containers.Select(c => c.Name));
        Assert.Contains("homelab", File.ReadAllText(Path.Combine(_docker.Dir, "state.json")));

        using var again = new DockerSession(_ => remote, new DockerContexts(Path.Combine(_docker.Dir, ".docker")), _docker.Runner,
            Path.Combine(_docker.Dir, "state.json"), runLoop: false);
        Assert.Equal("homelab", again.SelectedContext);
    }

    [Fact]
    public async Task MissingHostIsReported()
    {
        await _docker.Session.SelectContextAsync("sumiu");
        Assert.Equal(DockerState.NoContext, _docker.Session.Snapshot.State);
    }

    [Fact]
    public async Task HostsAreProbedOnlyWhileSomeoneWantsThem()
    {
        _docker.AddContext("vps", "tcp://vps:2376");
        var vps = new FakeApi { Down = true };
        _docker.Remotes["vps"] = vps;
        await _docker.TickAsync();
        Assert.Empty(_docker.Session.Snapshot.Hosts);
        using (_docker.Session.AcquireHosts())
        {
            await _docker.TickAsync();
            var hosts = _docker.Session.Snapshot.Hosts;
            Assert.Equal(["default", "vps"], hosts.Select(h => h.Context.Name));
            Assert.True(hosts[0].Online);
            Assert.Equal(10, hosts[0].Running);
            Assert.False(hosts[1].Online);
        }
    }

    [Fact]
    public async Task LogTailReadsOnlyNewLines()
    {
        await _docker.TickAsync();
        var t = _docker.Api.Clock;
        _docker.Api.Logs["id-api-gateway"] = [new LogLine(t, LogLevel.Info, "um", false), new LogLine(t.AddSeconds(1), LogLevel.Error, "dois", false)];
        using var handle = _docker.Session.Logs("id-api-gateway");
        await handle.Tail.ReadAsync(CancellationToken.None);
        Assert.Equal(["um", "dois"], handle.Tail.Lines.Select(l => l.Text));
        _docker.Api.Logs["id-api-gateway"].Add(new LogLine(t.AddSeconds(2), LogLevel.Warn, "tres", false));
        await handle.Tail.ReadAsync(CancellationToken.None);
        Assert.Equal(["um", "dois", "tres"], handle.Tail.Lines.Select(l => l.Text));
    }
}

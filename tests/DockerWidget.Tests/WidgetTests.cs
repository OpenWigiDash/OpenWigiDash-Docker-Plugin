using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Widgets;

namespace DockerWidget.Tests;

/// <summary>Manifestos e toques que não dependem de desenho (rodam em qualquer sistema).</summary>
[Collection("Docker")]
public sealed class WidgetTests : IDisposable
{
    private readonly TestDocker _docker = new();

    public WidgetTests() => DockerInstance.SessionOverride = _docker.Session;

    public void Dispose()
    {
        DockerInstance.SessionOverride = null;
        _docker.Dispose();
    }

    internal static DockerWidgetBase[] All() =>
    [
        new ContainersWidget(), new ContainerWidget(), new AlertWidget(), new TopWidget(), new HostUsageWidget(), new EngineWidget(),
        new HostsWidget(), new NetworkWidget(), new DiskWidget(), new ImagesWidget(), new LogsWidget(), new ComposeWidget(),
    ];

    private static TouchEvent Tap(int x = 10, int y = 10) => new(TouchKind.Tap, x, y, TimeSpan.FromMilliseconds(80));

    [Fact]
    public void ManifestsAreValidAndUnique()
    {
        var widgets = All();
        foreach (var w in widgets)
            Assert.Empty(w.Manifest.Validate());
        Assert.Equal(widgets.Length, widgets.Select(w => w.Manifest.Id).Distinct().Count());
        Assert.Equal(widgets.Length, widgets.Select(w => w.Manifest.Name).Distinct().Count());
        // Todos nos quatro tamanhos, como os extras da Steam.
        Assert.All(widgets, w => Assert.Equal([WidgetSize.Mini, WidgetSize.Small, WidgetSize.Wide, WidgetSize.Large], w.Manifest.SupportedSizes));
    }

    [Fact]
    public void AssemblyRegistersEveryWidget()
    {
        var registered = typeof(DockerWidgetBase).Assembly.GetCustomAttributes(typeof(OpenWigiWidgetAttribute), false)
            .Cast<OpenWigiWidgetAttribute>().Select(a => a.WidgetType).ToHashSet();
        var widgets = typeof(DockerWidgetBase).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(DockerWidgetBase)) && !t.IsAbstract).ToList();
        Assert.Equal(12, widgets.Count);
        Assert.All(widgets, w => Assert.Contains(w, registered));
    }

    [Fact]
    public async Task TapWhileEngineIsDownOpensDockerDesktop()
    {
        _docker.Api.Down = true;
        await _docker.TickAsync();
        Assert.Equal(DockerState.EngineDown, _docker.Session.Snapshot.State);

        var context = new FakeContext(WidgetSize.Small);
        var instance = await new ContainersWidget().CreateInstanceAsync(context, CancellationToken.None);
        context.Instance = instance;
        await instance.OnTouchAsync(Tap(), CancellationToken.None);
        // Sem o Docker Desktop instalado (CI no Linux), avisa em vez de abrir.
        var launched = _docker.Runner.Commands.Any(c => c.StartsWith("launch ", StringComparison.Ordinal));
        Assert.Equal(launched ? "Abrindo o Docker Desktop" : "Docker Desktop não encontrado", ((DockerInstance)instance).FlashText);
        await instance.DisposeAsync();
    }
}

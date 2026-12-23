using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Widgets;

namespace DockerWidget.Tests;

/// <summary>Cada widget desenha em todos os tamanhos, e os toques nos botões desenhados funcionam (só no Windows).</summary>
[Collection("Docker")]
public sealed class RenderTests : IDisposable
{
    private readonly TestDocker _docker = new();

    public RenderTests() => DockerInstance.SessionOverride = _docker.Session;

    public void Dispose()
    {
        DockerInstance.SessionOverride = null;
        _docker.Dispose();
    }

    public static TheoryData<string> Widgets => new(WidgetTests.All().Select(w => w.GetType().Name));

    private static DockerWidgetBase Make(string name) => WidgetTests.All().Single(w => w.GetType().Name == name);

    private static TouchEvent Touch(TouchKind kind, float x, float y) => new(kind, (int)x, (int)y, TimeSpan.FromMilliseconds(80));

    private async Task<(DockerInstance Instance, FakeContext Context)> Create(DockerWidgetBase widget, WidgetSize size)
    {
        var context = new FakeContext(size);
        var instance = (DockerInstance)await widget.CreateInstanceAsync(context, CancellationToken.None);
        context.Instance = instance;
        await _docker.TickAsync();
        await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
        return (instance, context);
    }

    [WindowsTheory]
    [MemberData(nameof(Widgets))]
    public async Task RendersEverySizeAndFrame(string name)
    {
        await _docker.TickAsync();
        var widget = Make(name);
        foreach (var size in widget.Manifest.SupportedSizes)
        {
            foreach (var inset in new[] { 0, 7 })
            {
                var context = new FakeContext(size) { Frame = inset == 0 ? TileFrame.Default : TileFrame.Framed with { Spacing = 3, Border = 4 } };
                var instance = await widget.CreateInstanceAsync(context, CancellationToken.None);
                context.Instance = instance;
                var frame = await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
                Assert.Equal(context.PixelSize, frame.Size);
                var preview = await widget.GetPreviewAsync(size, context.PixelSize, CancellationToken.None);
                Assert.Equal(context.PixelSize, preview!.Size);
                await instance.DisposeAsync();
            }
        }
    }

    [WindowsTheory]
    [MemberData(nameof(Widgets))]
    public async Task RendersWhenEngineIsDown(string name)
    {
        _docker.Api.Down = true;
        await _docker.TickAsync();
        var widget = Make(name);
        var context = new FakeContext(widget.Manifest.SupportedSizes[0]);
        var instance = await widget.CreateInstanceAsync(context, CancellationToken.None);
        var frame = await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
        Assert.Equal(context.PixelSize, frame.Size);
        await instance.DisposeAsync();
    }

    [WindowsFact]
    public async Task ContainersScreenStopNeedsLongPress()
    {
        var (instance, context) = await Create(new ContainersWidget(), WidgetSize.Large);
        await instance.OnTouchAsync(Touch(TouchKind.Tap, 200, 200), CancellationToken.None);
        Assert.True(context.IsFullscreen);
        await instance.RenderAsync(RenderReason.FullscreenChanged, CancellationToken.None);

        var stop = instance.Hits.First(h => h.HoldHint == "Segure para parar");
        var (x, y) = (stop.Rect.X + stop.Rect.Width / 2, stop.Rect.Y + stop.Rect.Height / 2);

        // Toque simples só avisa; não para nada.
        await instance.OnTouchAsync(Touch(TouchKind.Tap, x, y), CancellationToken.None);
        Assert.DoesNotContain(_docker.Api.Calls, c => c.StartsWith("stop", StringComparison.Ordinal));
        Assert.Equal("Segure para parar", instance.FlashText);

        await instance.OnTouchAsync(Touch(TouchKind.LongPress, x, y), CancellationToken.None);
        Assert.Contains(_docker.Api.Calls, c => c.StartsWith("stop", StringComparison.Ordinal));

        await instance.OnTouchAsync(new TouchEvent(TouchKind.SwipeDown, 500, 300, TimeSpan.Zero), CancellationToken.None);
        Assert.False(context.IsFullscreen);
        await instance.DisposeAsync();
    }

    [WindowsFact]
    public async Task EveryScreenRendersFullSize()
    {
        foreach (var widget in new DockerWidgetBase[] { new ContainersWidget(), new LogsWidget(), new ComposeWidget() })
        {
            var size = widget.Manifest.SupportedSizes[^1];
            var (instance, context) = await Create(widget, size);
            await instance.OnTouchAsync(Touch(TouchKind.Tap, 5, 5), CancellationToken.None);
            var frame = await instance.RenderAsync(RenderReason.FullscreenChanged, CancellationToken.None);
            Assert.Equal(context.PixelSize, frame.Size);
            await instance.DisposeAsync();
        }
    }
}

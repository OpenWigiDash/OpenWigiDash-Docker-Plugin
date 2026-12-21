using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Widgets;

namespace DockerWidget.Tests;

/// <summary>
/// O toque longo tem indicativo: segurar um botÃ£o de toque longo enche o botÃ£o, segurar um tile com toque longo mostra a
/// barra e o aviso, e em repouso hÃ¡ o relÃ³gio de "segure". Com OWD_PREVIEW apontando para uma pasta, salva as prÃ©vias
/// (repouso, 50% e completo) em OWD_PREVIEW\hold.
/// </summary>
[Collection("Docker")]
public sealed class HoldTests : IDisposable
{
    private readonly TestDocker _docker = new();

    public HoldTests() => DockerInstance.SessionOverride = _docker.Session;

    public void Dispose()
    {
        DockerInstance.SessionOverride = null;
        _docker.Dispose();
    }

    private static TouchEvent Touch(TouchKind kind, float x, float y, double progress = 0, int ms = 0) =>
        new(kind, (int)x, (int)y, TimeSpan.FromMilliseconds(ms), progress);

    private async Task<(DockerInstance Instance, FakeContext Context)> Create(DockerWidgetBase widget, WidgetSize size)
    {
        var context = new FakeContext(size);
        var instance = (DockerInstance)await widget.CreateInstanceAsync(context, CancellationToken.None);
        context.Instance = instance;
        await _docker.TickAsync();
        await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
        return (instance, context);
    }

    /// <summary>Quantos pixels mudaram dentro do retÃ¢ngulo entre dois quadros.</summary>
    private static int Changed(WidgetFrame a, WidgetFrame b, RectangleF r)
    {
        var pa = a.Pixels.ToArray();
        var pb = b.Pixels.ToArray();
        var n = 0;
        for (var y = (int)r.Top; y < (int)r.Bottom; y++)
            for (var x = (int)r.Left; x < (int)r.Right; x++)
            {
                var i = y * a.Stride + x * 4;
                if (Math.Abs(pa[i] - pb[i]) + Math.Abs(pa[i + 1] - pb[i + 1]) + Math.Abs(pa[i + 2] - pb[i + 2]) > 30)
                    n++;
            }
        return n;
    }

    private static void Save(WidgetFrame frame, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OWD_PREVIEW");
        if (string.IsNullOrEmpty(dir))
            return;
        dir = Path.Combine(dir, "hold");
        Directory.CreateDirectory(dir);
        using var bmp = new Bitmap(frame.Size.Width, frame.Size.Height, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        var src = frame.Pixels.ToArray();
        for (var y = 0; y < bmp.Height; y++)
            Marshal.Copy(src, y * frame.Stride, data.Scan0 + y * data.Stride, bmp.Width * 4);
        bmp.UnlockBits(data);
        bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
    }

    [WindowsFact]
    public async Task HoldButtonFillsWhilePressed()
    {
        var (instance, context) = await Create(new ContainersWidget(), WidgetSize.Large);
        await instance.OnTouchAsync(Touch(TouchKind.Tap, 200, 200), CancellationToken.None);
        Assert.True(context.IsFullscreen);
        var rest = await instance.RenderAsync(RenderReason.FullscreenChanged, CancellationToken.None);
        var stop = instance.Hits.First(h => h.HoldHint == "Segure para parar").Rect;
        var (x, y) = (stop.X + stop.Width / 2, stop.Y + stop.Height / 2);
        Save(rest, "botao-1-repouso");

        await instance.OnTouchAsync(Touch(TouchKind.PressStarted, x, y), CancellationToken.None);
        await instance.OnTouchAsync(Touch(TouchKind.PressProgress, x, y, 0.5, 300), CancellationToken.None);
        var half = await instance.RenderAsync(RenderReason.Requested, CancellationToken.None);
        Save(half, "botao-2-segurando-50");
        // O botÃ£o muda bem (enche e o rÃ³tulo vira "Segureâ€¦"); o resto da tela, nÃ£o.
        Assert.True(Changed(rest, half, stop) > stop.Width * stop.Height * 0.25, "o botÃ£o nÃ£o encheu");
        Assert.True(context.Renders > 0);

        await instance.OnTouchAsync(Touch(TouchKind.LongPress, x, y, 1, 600), CancellationToken.None);
        var done = await instance.RenderAsync(RenderReason.Requested, CancellationToken.None);
        Save(done, "botao-3-completo");
        Assert.Contains(_docker.Api.Calls, c => c.StartsWith("stop", StringComparison.Ordinal));
        await instance.OnTouchAsync(Touch(TouchKind.PressEnded, x, y), CancellationToken.None);
        await instance.DisposeAsync();
    }

    [WindowsFact]
    public async Task ReleasingEarlyClearsTheFill()
    {
        var (instance, context) = await Create(new ContainersWidget(), WidgetSize.Large);
        await instance.OnTouchAsync(Touch(TouchKind.Tap, 200, 200), CancellationToken.None);
        var rest = await instance.RenderAsync(RenderReason.FullscreenChanged, CancellationToken.None);
        var stop = instance.Hits.First(h => h.HoldHint == "Segure para parar").Rect;
        var (x, y) = (stop.X + stop.Width / 2, stop.Y + stop.Height / 2);
        await instance.OnTouchAsync(Touch(TouchKind.PressStarted, x, y), CancellationToken.None);
        await instance.OnTouchAsync(Touch(TouchKind.PressProgress, x, y, 0.4, 250), CancellationToken.None);
        await instance.OnTouchAsync(Touch(TouchKind.PressEnded, x, y), CancellationToken.None);
        var after = await instance.RenderAsync(RenderReason.Requested, CancellationToken.None);
        Assert.Equal(0, Changed(rest, after, stop));
        Assert.DoesNotContain(_docker.Api.Calls, c => c.StartsWith("stop", StringComparison.Ordinal));
        await instance.DisposeAsync();
    }

    [WindowsFact]
    public async Task TilesWithLongPressShowTheMarkerAndTheBar()
    {
        // Disco e Engine tÃªm toque longo no tile inteiro (limpar, reiniciar); o Mini do Container tambÃ©m, com um container.
        foreach (var (widget, size) in new (DockerWidgetBase, WidgetSize)[] { (new DiskWidget(), WidgetSize.Small), (new EngineWidget(), WidgetSize.Small) })
        {
            var (instance, context) = await Create(widget, size);
            Assert.NotNull(instance.TileHold);
            var rest = await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
            var w = context.PixelSize.Width;
            var h = context.PixelSize.Height;
            var name = widget.GetType().Name.Replace("Widget", "").ToLowerInvariant();
            Save(rest, $"tile-{name}-1-repouso");

            // Um ponto sem botÃ£o no tile (o meio de baixo).
            var (x, y) = (w / 2f, h - 6f);
            Assert.DoesNotContain(instance.Hits, hit => hit.Rect.Contains(x, y));
            await instance.OnTouchAsync(Touch(TouchKind.PressStarted, x, y), CancellationToken.None);
            await instance.OnTouchAsync(Touch(TouchKind.PressProgress, x, y, 0.5, 300), CancellationToken.None);
            var half = await instance.RenderAsync(RenderReason.Requested, CancellationToken.None);
            Save(half, $"tile-{name}-2-segurando-50");
            Assert.True(Changed(rest, half, new RectangleF(0, 0, w, h)) > w * h * 0.3, $"{name}: o tile nÃ£o mostrou o segurar");

            await instance.OnTouchAsync(Touch(TouchKind.PressEnded, x, y), CancellationToken.None);
            var after = await instance.RenderAsync(RenderReason.Requested, CancellationToken.None);
            Assert.Equal(0, Changed(rest, after, new RectangleF(0, 0, w, h)));
            await instance.DisposeAsync();
        }
    }

    [WindowsFact]
    public async Task TilesWithoutLongPressShowNothing()
    {
        var (instance, _) = await Create(new ContainersWidget(), WidgetSize.Small);
        Assert.Null(instance.TileHold);
        var rest = await instance.RenderAsync(RenderReason.Initial, CancellationToken.None);
        await instance.OnTouchAsync(Touch(TouchKind.PressStarted, 99, 70), CancellationToken.None);
        await instance.OnTouchAsync(Touch(TouchKind.PressProgress, 99, 70, 0.5, 300), CancellationToken.None);
        var half = await instance.RenderAsync(RenderReason.Requested, CancellationToken.None);
        Assert.Equal(0, Changed(rest, half, new RectangleF(0, 0, rest.Size.Width, rest.Size.Height)));
        await instance.OnTouchAsync(Touch(TouchKind.PressEnded, 99, 70), CancellationToken.None);
        await instance.DisposeAsync();
    }
}

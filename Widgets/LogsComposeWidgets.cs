using System.Drawing;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Rendering;
using OpenWigiDash.DockerPlugin.Settings;

[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.LogsWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.ComposeWidget))]

namespace OpenWigiDash.DockerPlugin.Widgets;

// ---------- Logs ----------

public sealed class LogsWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("88471417-d90f-4526-a127-6a73b8585fd6"),
        "Docker: Logs",
        "O log ao vivo de um container (o escolhido, ou o que tem problema), com erros e avisos coloridos. Toque para abrir " +
        "a tela cheia: trocar de container, filtrar erros, pausar e voltar nas linhas antigas.",
        AllSizes, fullscreen: true);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new LogsInstance(context);

    protected override TileStyle PreviewStyle => TileStyle.Logs;

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample)
    {
        var lines = Samples.Logs(DateTimeOffset.UtcNow);
        LogsInstance.DrawLogs(canvas, "api-gateway", lines, true, (lines.Count(l => l.Level == LogLevel.Error), lines.Count(l => l.Level == LogLevel.Warn)));
    }
}

public sealed class LogsOptions
{
    /// <summary>O container do log. Sem escolha: o que tem problema, senão o que mais usa CPU.</summary>
    public string? Name { get; set; }
}

public sealed class LogsInstance(IWidgetContext context) : DockerOptionsInstance<LogsOptions>(context)
{
    private LogTail.Handle? _handle;
    private string? _handleFor;

    public override string Label => "Logs";

    public override Type? OptionsComponent => typeof(LogsPickerPanel);

    protected override TileStyle TileStyle => TileStyle.Logs;

    /// <summary>O container mostrado agora.</summary>
    public Container? Target => Options.Name is { } name ? Snapshot.Find(name)
        : Snapshot.WorstProblem ?? Snapshot.Containers.Where(c => c.IsRunning).MaxBy(c => c.Cpu ?? 0) ?? Snapshot.Ordered.FirstOrDefault();

    private LogTail? Tail()
    {
        var k = Target;
        if (k is null)
        {
            Release();
            return null;
        }
        if (_handle is null || _handleFor != k.Id)
        {
            Release();
            _handle = Session.Logs(k.Id);
            _handleFor = k.Id;
        }
        return _handle.Tail;
    }

    private void Release()
    {
        _handle?.Dispose();
        _handle = null;
        _handleFor = null;
    }

    protected override void Draw(TileCanvas c)
    {
        var k = Target;
        if (k is null)
        {
            Parts.Centered(c, Options.Name is { } n ? $"{n} não existe neste host. Escolha outro nas configurações." : "Nenhum container neste host");
            return;
        }
        var tail = Tail();
        DrawLogs(c, k.Name, tail?.Lines ?? [], tail?.Loaded ?? false, tail?.CountLastHour() ?? (0, 0), tail?.Error);
    }

    internal static void DrawLogs(TileCanvas c, string name, IReadOnlyList<LogLine> lines, bool loaded, (int Errors, int Warnings) counts,
        string? error = null)
    {
        if (c.Compact)
        {
            // Mini: erros da última hora (vermelho se houver) e o container.
            var dot = counts.Errors > 0 ? DockerPalette.Bad : counts.Warnings > 0 ? DockerPalette.Warn : DockerPalette.Up;
            Parts.MiniStat(c, counts.Errors.ToString(), counts.Errors == 1 ? "erro" : "erros", DockerPalette.Text, dot: dot);
            return;
        }
        if (!c.Wide)
        {
            DrawLogsSmall(c, name, lines, loaded, counts, error);
            return;
        }
        // Wide e Large: título 19/700 "Logs · nome", linhas mono 13 (Large 14) com folga, e só os erros embaixo.
        var x = 16f;
        var w = c.Width - 32f;
        var y = 12f;
        c.Runs(x, y, w - 20, Align.Left, new Run("Logs · ", 19, Weight.Bold, DockerPalette.Text), new Run(name, 17, Weight.Bold, DockerPalette.Info));
        c.Dot(new PointF(x + w - 5, y + TileCanvas.Line(19) / 2), 10, DockerPalette.Up);
        y += TileCanvas.Line(19) + 8;
        var footer = TileCanvas.Line(14) + 8;
        var logPx = c.Tall ? 14f : 13f;
        var lineH = c.Tall ? 24f : 22f;
        var rows = Math.Max(1, (int)((c.Height - y - 12 - footer) / lineH));
        if (!loaded)
            c.Text("Carregando o log...", x, y, w, 15, Weight.Semibold, DockerPalette.Muted);
        else if (lines.Count == 0)
            c.Text(error ?? "Nada no log ainda", x, y, w, 15, Weight.Semibold, DockerPalette.Muted);
        LogLines(c, lines, x, y, w, rows, logPx, lineH, withTime: c.Tall);
        Counts(c, x, c.Height - 12 - TileCanvas.Line(14), w, counts, 14);
    }

    /// <summary>"2 erros · 1 aviso na última hora", com cor só onde há.</summary>
    private static void Counts(TileCanvas c, float x, float y, float w, (int Errors, int Warnings) counts, float px) =>
        c.Runs(x, y, w, Align.Left,
            new Run(Words.Plural(counts.Errors, "erro", "erros"), px, Weight.Bold, counts.Errors > 0 ? DockerPalette.BadSoft : DockerPalette.Muted),
            new Run(" · ", px, Weight.Semibold, DockerPalette.Muted),
            new Run(Words.Plural(counts.Warnings, "aviso", "avisos"), px, Weight.Bold, counts.Warnings > 0 ? DockerPalette.Warn : DockerPalette.Muted),
            new Run(" na última hora", px, Weight.Semibold, DockerPalette.Muted));

    /// <summary>As últimas <paramref name="rows"/> linhas, com a hora apagada e erros/avisos coloridos.</summary>
    private static float LogLines(TileCanvas c, IReadOnlyList<LogLine> lines, float x, float y, float w, int rows, float px, float lineH,
        bool withTime = true)
    {
        foreach (var line in lines.Skip(Math.Max(0, lines.Count - rows)))
        {
            var time = !withTime || line.Time == DateTimeOffset.MinValue ? "" : line.Time.ToLocalTime().ToString("HH:mm") + " ";
            var tw = c.MeasureCode(time, px);
            c.Code(time, x, y, tw + 1, px, DockerPalette.Time, lineHeight: lineH - 3);
            c.Code(line.Text, x + tw, y, w - tw, px, line.Level switch
            {
                LogLevel.Error => DockerPalette.BadSoft,
                LogLevel.Warn => DockerPalette.Hex(0xFCD34D),
                _ => DockerPalette.LogText,
            }, lineHeight: lineH - 3);
            y += lineH;
        }
        return y;
    }

    /// <summary>Small: "Logs" e o container no alto, as últimas 3 linhas (sem a hora) e os erros embaixo.</summary>
    private static void DrawLogsSmall(TileCanvas c, string name, IReadOnlyList<LogLine> lines, bool loaded, (int Errors, int Warnings) counts,
        string? error)
    {
        const float x = 12;
        var w = c.Width - 2 * x;
        var y = 10f;
        c.Text(name, x, y, w - 16, 16, Weight.Bold, DockerPalette.Text);
        c.Dot(new PointF(x + w - 5, y + TileCanvas.Line(16) / 2), 10, DockerPalette.Up);
        y += TileCanvas.Line(16) + 4;
        var fy = c.Height - 10 - TileCanvas.Line(14);
        const float lineH = 20;
        var rows = Math.Max(1, (int)((fy - 4 - y) / lineH));
        if (!loaded)
            c.Text("Carregando...", x, y, w, 15, Weight.Semibold, DockerPalette.Muted);
        else if (lines.Count == 0)
            c.Text(error ?? "Nada no log ainda", x, y, w, 15, Weight.Semibold, DockerPalette.Muted);
        LogLines(c, lines, x, y, w, rows, 13, lineH, withTime: false);
        c.Runs(x, fy, w, Align.Left,
            new Run(Words.Plural(counts.Errors, "erro", "erros"), 14, Weight.Bold, counts.Errors > 0 ? DockerPalette.BadSoft : DockerPalette.Muted),
            new Run(" · ", 14, Weight.Semibold, DockerPalette.Muted),
            new Run(Words.Plural(counts.Warnings, "aviso", "avisos"), 14, Weight.Bold, counts.Warnings > 0 ? DockerPalette.Warn : DockerPalette.Muted));
    }

    protected override Task OnTileTapAsync(CancellationToken cancellationToken) =>
        Target is { } k ? OpenScreenAsync(new LogsScreen(k.Name), cancellationToken) : Context.OpenPluginSettingsAsync(cancellationToken).AsTask();

    protected override void OnDisposing() => Release();
}

// ---------- Compose ----------

public sealed class ComposeWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("43e22d9b-7a83-4332-8f06-ebd499e709aa"),
        "Docker: Compose",
        "Um projeto do Docker Compose: quantos serviços estão no ar e quais caíram. Toque para a tela cheia com subir tudo, " +
        "reiniciar e derrubar (segurando), os serviços e a troca de projeto.",
        AllSizes, fullscreen: true);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new ComposeInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) =>
        ComposeInstance.DrawProject(canvas, sample.Projects.First(p => p.Name == "loja-dev"), null);
}

public sealed class ComposeOptions
{
    /// <summary>O projeto. Sem escolha: o primeiro com serviços no ar.</summary>
    public string? Project { get; set; }
}

public sealed class ComposeInstance(IWidgetContext context) : DockerOptionsInstance<ComposeOptions>(context)
{
    public override string Label => Options.Project ?? "Compose";

    public override Type? OptionsComponent => typeof(ComposePickerPanel);

    public ComposeProject? Project => Options.Project is { } name ? Snapshot.Projects.FirstOrDefault(p => p.Name == name)
        : Snapshot.Projects.FirstOrDefault();

    protected override void Draw(TileCanvas c)
    {
        if (Project is not { } p)
        {
            Parts.Centered(c, Options.Project is { } name ? $"O projeto {name} não tem containers neste host"
                : "Nenhum projeto do Compose neste host");
            return;
        }
        DrawProject(c, p, this);
    }

    internal static void DrawProject(TileCanvas c, ComposeProject p, ComposeInstance? owner)
    {
        if (c.Compact)
        {
            // Mini: serviços no ar / total e o nome do projeto.
            var dot = p.HasProblem ? DockerPalette.Bad : p.Up == p.Services.Count ? DockerPalette.Up : DockerPalette.Warn;
            Parts.MiniStat(c, $"{p.Up}/{p.Services.Count}", "no ar", DockerPalette.Text, dot: dot);
            return;
        }
        var x = 12f;
        var w = c.Width - 24f;
        var y = 12f;
        if (c.Tall)
        {
            DrawLarge(c, p, owner);
            return;
        }
        var leftW = c.Wide ? 170f : w;
        c.Text(p.Name, x, y, leftW, 17, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(17) + 2;
        c.Runs(x, y, leftW, Align.Left, new Run($"{p.Up}/{p.Services.Count}", 36, Weight.ExtraBold, DockerPalette.Text),
            new Run(" no ar", 16, Weight.Semibold, DockerPalette.Muted));
        y += TileCanvas.Line(36) + 4;
        Segments(c, p, new RectangleF(x, y, leftW, 8));
        var down = p.Services.Count(k => k.HasProblem);
        c.Text(down > 0 ? Words.Plural(down, "com problema", "com problema") : "Toque para abrir", x, c.Height - 12 - TileCanvas.Line(14), leftW, 14,
            Weight.Semibold, down > 0 ? DockerPalette.BadSoft : DockerPalette.Muted);
        if (!c.Wide)
            return;
        // Wide: até 8 serviços em duas colunas à direita.
        var rx = x + leftW + 16;
        var rw = c.Width - rx - 12;
        var colW = (rw - 10) / 2;
        var rowH = TileCanvas.Line(14) + 9;
        var rows = Math.Min(4, (int)((c.Height - 24) / rowH));
        foreach (var (k, i) in p.Services.Take(rows * 2).Select((k, i) => (k, i)))
        {
            var cx = rx + (i / rows) * (colW + 10);
            var cy = 12 + (i % rows) * rowH;
            c.Dot(new PointF(cx + 5, cy + TileCanvas.Line(14) / 2), 10, DockerPalette.Dot(k));
            c.Text(k.ComposeService ?? k.Name, cx + 16, cy, colW - 16, 14, Weight.Semibold, k.IsRunning ? DockerPalette.Text : DockerPalette.Muted);
        }
    }

    private static void Segments(TileCanvas c, ComposeProject p, RectangleF r)
    {
        var n = Math.Max(1, p.Services.Count);
        var gap = n > 12 ? 2f : 4f;
        var sw = (r.Width - gap * (n - 1)) / n;
        for (var i = 0; i < p.Services.Count; i++)
        {
            var k = p.Services[i];
            c.Fill(new RectangleF(r.X + i * (sw + gap), r.Y, sw, r.Height), k.HasProblem ? DockerPalette.Bad : k.IsRunning ? DockerPalette.Up : DockerPalette.OffDot, 2.5f);
        }
    }

    private static void DrawLarge(TileCanvas c, ComposeProject p, ComposeInstance? owner)
    {
        var x = 16f;
        var w = c.Width - 32f;
        var y = 12f;
        var upText = $"{p.Up}/{p.Services.Count} no ar";
        var uw = c.MeasureWidth(upText, 16, Weight.Bold) + 2;
        c.Text(p.Name, x, y, w - uw - 10, 19, Weight.Bold, DockerPalette.Text);
        c.Text(upText, x + w - uw, c.BaselineTop(y, 19, Weight.Bold, 16, Weight.Bold), uw, 16, Weight.Bold,
            p.HasProblem ? DockerPalette.Warn : DockerPalette.Up, Align.Right);
        y += TileCanvas.Line(19) + 6;
        Segments(c, p, new RectangleF(x, y, w, 6));
        y += 6 + 4;
        var bh = 36f;
        const float rowH = 36;
        var rows = Math.Min(5, (int)((c.Height - y - 12 - bh - 6) / rowH));
        foreach (var k in p.Services.Take(rows))
        {
            Parts.ContainerRow(c, k, new RectangleF(x - 8, y, w + 16, rowH), namePx: 15);
            y += rowH;
        }
        var by = c.Height - 12 - bh;
        var bw = (w - 12) / 3;
        var name = p.Name;
        c.Button(new RectangleF(x, by, bw, bh), "Subir", ButtonStyle.Go,
            () => owner!.ActAsync($"Subindo {name}...", $"{name} no ar", () => owner.Session.ComposeAsync(name, "up")), px: 15);
        c.Button(new RectangleF(x + bw + 6, by, bw, bh), "Reiniciar", ButtonStyle.Plain, null,
            () => owner!.ActAsync($"Reiniciando {name}...", $"{name} reiniciado", () => owner.Session.ComposeAsync(name, "restart")),
            "Segure para reiniciar tudo", px: 15);
        c.Button(new RectangleF(x + 2 * (bw + 6), by, bw, bh), "Derrubar", ButtonStyle.Danger, null,
            () => owner!.ActAsync($"Derrubando {name}...", $"{name} derrubado", () => owner.Session.ComposeAsync(name, "down")),
            "Segure para derrubar", px: 15);
    }

    protected override Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        if (Project is { } p)
            return OpenScreenAsync(new ComposeScreen(p.Name), cancellationToken);
        return Snapshot.Projects.Count > 0
            ? OpenScreenAsync(new PickScreen("Escolha o projeto", "do Docker Compose", PickScreen.Projects,
                choice => SaveOptionsAsync(new ComposeOptions { Project = choice.Key })), cancellationToken)
            : Task.CompletedTask;
    }
}

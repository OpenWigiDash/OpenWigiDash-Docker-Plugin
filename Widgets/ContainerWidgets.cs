using System.Drawing;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Rendering;
using OpenWigiDash.DockerPlugin.Settings;

[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.ContainersWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.ContainerWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.AlertWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.TopWidget))]

namespace OpenWigiDash.DockerPlugin.Widgets;

// ---------- Containers ----------

public sealed class ContainersWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("799140fe-16d8-4b96-9232-9e562fd20d7e"),
        "Docker: Containers",
        "Os containers do host com CPU e memória, os com problema primeiro. Toque para abrir a tela cheia com filtros e os " +
        "botões de parar, iniciar, reiniciar e ver o log de cada um.",
        AllSizes, fullscreen: true);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new ContainersInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => ContainersInstance.DrawTile(canvas, sample);
}

public sealed class ContainersInstance(IWidgetContext context) : DockerInstance(context)
{
    public override string Label => "Containers";

    protected override void Draw(TileCanvas canvas) => DrawTile(canvas, Snapshot);

    protected override Task OnTileTapAsync(CancellationToken cancellationToken) =>
        OpenScreenAsync(new ContainersScreen(), cancellationToken);

    internal static void DrawTile(TileCanvas c, DockerSnapshot s)
    {
        if (c.Compact)
        {
            // Mini: quantos rodam; a bolinha e o rótulo avisam se algum tem problema.
            Parts.MiniStat(c, s.Running.ToString(), s.Problems > 0 ? "problema" : "rodando", DockerPalette.Text,
                dot: s.Problems > 0 ? DockerPalette.Bad : DockerPalette.Up);
            return;
        }
        if (!c.Wide)
        {
            DrawCount(c, s);
            return;
        }
        // Wide e Large: título 19/700 com rodando/problema à direita, linhas de 40 (nome 15, CPU e memória 14).
        var pad = 12f;
        var x = 16f;
        var w = c.Width - 32f;
        c.Text("Containers", x, pad, 150, 19, Weight.Bold, DockerPalette.Text);
        Run[] counts = s.Problems > 0
            ? [new($"{s.Running} rodando", 15, Weight.Semibold, DockerPalette.Up), new($" · {s.Problems} problema", 15, Weight.Semibold, DockerPalette.Bad)]
            : [new($"{s.Running} rodando", 15, Weight.Semibold, DockerPalette.Up)];
        c.Runs(x + 140, c.BaselineTop(pad, 19, Weight.Bold, 15, Weight.Semibold), w - 140, Align.Right, counts);
        var top = pad + TileCanvas.Line(19) + 6;
        var footer = c.Tall ? TileCanvas.Line(14) + 6 : 0;
        const float rowH = 40;
        var rows = Math.Max(1, (int)((c.Height - top - pad - footer) / rowH));
        var list = s.Ordered;
        for (var i = 0; i < Math.Min(rows, list.Count); i++)
            Parts.ContainerRow(c, list[i], new RectangleF(x - 8, top + i * rowH, w + 16, rowH));
        if (list.Count == 0)
            c.Text("Nenhum container neste host", x, top + 8, w, 15, Weight.Semibold, DockerPalette.Muted);
        if (c.Tall)
        {
            var more = list.Count - rows;
            c.Text("Toque para ver todos" + (more > 0 ? $" · +{more}" : ""), x, c.Height - pad - TileCanvas.Line(14), w, 14, Weight.Semibold,
                DockerPalette.Muted);
        }
    }

    /// <summary>Small: o número de rodando, grande, e uma linha de estado.</summary>
    private static void DrawCount(TileCanvas c, DockerSnapshot s)
    {
        const float big = 48;
        var total = TileCanvas.Line(big) - 8 + TileCanvas.Line(16) + 2 + TileCanvas.Line(14);
        var y = (c.Height - total) / 2;
        c.Text(s.Running.ToString(), 0, y - 4, c.Width, big, Weight.ExtraBold, DockerPalette.Up, Align.Center);
        y += TileCanvas.Line(big) - 8;
        c.Text("rodando", 6, y, c.Width - 12, 16, Weight.Bold, DockerPalette.Text, Align.Center);
        y += TileCanvas.Line(16) + 2;
        if (s.Problems > 0)
            c.Text(Words.Plural(s.Problems, "com problema", "com problema"), 6, y, c.Width - 12, 14, Weight.Semibold, DockerPalette.BadSoft, Align.Center);
        else
            c.Text("todos saudáveis", 6, y, c.Width - 12, 14, Weight.Semibold, DockerPalette.Muted, Align.Center);
    }
}

// ---------- Container (atalho) ----------

public sealed class ContainerWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("e0ae43b7-d4c5-4f5f-b5e8-2f72c49add75"),
        "Docker: Container",
        "Atalho de um container escolhido (postgres, redis...) com a porta e o estado. Parado: toque para iniciar. Rodando: " +
        "toque abre o log e segurar para.",
        AllSizes, fullscreen: true);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new ContainerInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) =>
        ContainerInstance.DrawContainer(canvas, sample.Find("postgres")!, null);
}

public sealed class ContainerOptions
{
    /// <summary>Nome do container (sobrevive a recriar o container, o id não).</summary>
    public string? Name { get; set; }
}

public sealed class ContainerInstance(IWidgetContext context) : DockerOptionsInstance<ContainerOptions>(context)
{
    public override string Label => Options.Name ?? "Container";

    protected override string StateLabel => Options.Name ?? "Container";

    public override Type? OptionsComponent => typeof(ContainerPickerPanel);

    public Container? Target => Snapshot.Find(Options.Name);

    protected override void Draw(TileCanvas c)
    {
        if (Options.Name is null)
        {
            Parts.Centered(c, c.Compact ? "Toque para escolher" : "Toque para escolher o container");
            return;
        }
        if (Target is not { } k)
        {
            Parts.Centered(c, c.Compact ? $"{Options.Name}: não existe" : $"{Options.Name} não existe neste host. Toque para escolher outro.",
                DockerPalette.BadSoft);
            return;
        }
        DrawContainer(c, k, this);
    }

    internal static void DrawContainer(TileCanvas c, Container k, ContainerInstance? owner)
    {
        var dot = DockerPalette.Dot(k);
        if (c.Compact)
        {
            // Mini: bolinha 14, nome 15/700 e o estado 13, centrados.
            var total = 14 + 4 + TileCanvas.Line(15) + 2 + TileCanvas.Line(13);
            var y = (c.Height - total) / 2;
            c.Dot(new PointF(c.Width / 2f, y + 7), 14, dot);
            c.Text(k.Name, 3, y + 18, c.Width - 6, 15, Weight.Bold, DockerPalette.Text, Align.Center);
            c.Text(k.IsRunning ? "rodando" : k.HasProblem ? "caiu" : "parado", 3, y + 18 + TileCanvas.Line(15) + 2, c.Width - 6, 13, Weight.Semibold,
                DockerPalette.StatusText(k), Align.Center);
            return;
        }
        if (c.Wide)
        {
            DrawContainerBig(c, k, owner);
            return;
        }
        if (k.HasProblem)
            c.Glow(new RectangleF(0, 0, c.Width, c.Height), DockerPalette.Bad, 0.24f);
        // Small: nome 17/700, estado 14 e CPU · memória 14; dois botões de 32.
        var x = 12f;
        var w = c.Width - 24f;
        var top = 12f;
        c.Dot(new PointF(x + 6, top + TileCanvas.Line(17) / 2), 12, dot);
        c.Text(k.Name, x + 18, top, w - 18, 17, Weight.Bold, DockerPalette.Text);
        top += TileCanvas.Line(17) + 2;
        c.Text(Words.Status(k), x, top, w, 14, Weight.Semibold, DockerPalette.StatusText(k));
        top += TileCanvas.Line(14) + 2;
        if (k.IsRunning)
            c.Mono($"{Words.Percent(k.Cpu)} · {(k.Memory is { } m ? Words.Bytes(m) : "—")}", x, top, w, 14, DockerPalette.Soft);
        var bh = 32f;
        var row = new RectangleF(x, c.Height - 12 - bh, w, bh);
        var half = (row.Width - 6) / 2;
        if (k.IsRunning)
            c.Button(new RectangleF(row.X, row.Y, half, bh), "Parar", ButtonStyle.Plain, null,
                () => owner!.ActAsync($"Parando {k.Name}...", $"{k.Name} parado", () => owner.Session.StopAsync(k.Id)), "Segure para parar");
        else
            c.Button(new RectangleF(row.X, row.Y, half, bh), "Iniciar", ButtonStyle.Primary,
                () => owner!.ActAsync($"Iniciando {k.Name}...", $"{k.Name} iniciado", () => owner.Session.StartAsync(k.Id)));
        c.Button(new RectangleF(row.X + half + 6, row.Y, half, bh), "Logs", ButtonStyle.Plain,
            () => owner!.OpenScreenAsync(new LogsScreen(k.Name)));
    }

    /// <summary>
    /// Wide: nome, estado e CPU/memória à esquerda, imagem, portas e reinícios à direita, e os três botões embaixo.
    /// Large: o mesmo com CPU e memória em número grande, mais detalhes e a saída do healthcheck quando falha.
    /// </summary>
    private static void DrawContainerBig(TileCanvas c, Container k, ContainerInstance? owner)
    {
        if (k.HasProblem)
            c.Glow(new RectangleF(0, 0, c.Width, c.Height), DockerPalette.Bad, 0.24f);
        var tall = c.Tall;
        var pad = 16f;
        var w = c.Width - 2 * pad;
        var bh = tall ? 38f : 34f;
        var buttons = new RectangleF(pad, c.Height - 12 - bh, w, bh);
        var namePx = tall ? 24f : 19f;
        var y = 12f;
        var cpu = k.IsRunning ? Words.Percent(k.Cpu) : "—";
        var mem = k.IsRunning && k.Memory is { } m ? Words.Bytes(m) : "—";
        if (!tall)
        {
            // Wide: nome e estado à esquerda, CPU e memória grandes à direita; botões embaixo.
            var numW = 150f;
            c.Dot(new PointF(pad + 6, y + TileCanvas.Line(namePx) / 2), 12, DockerPalette.Dot(k));
            c.Text(k.Name, pad + 20, y, w - numW - 20, namePx, Weight.Bold, DockerPalette.Text);
            c.Text(Words.Status(k), pad, y + TileCanvas.Line(namePx) + 4, w - numW, 15, Weight.Semibold, DockerPalette.StatusText(k));
            c.Runs(c.Width - pad - numW, y, numW, Align.Right, new Run(cpu, 22, Weight.Bold, DockerPalette.Text, true),
                new Run(" CPU", 14, Weight.Semibold, DockerPalette.Muted));
            c.Runs(c.Width - pad - numW, y + TileCanvas.Line(22) + 2, numW, Align.Right, new Run(mem, 18, Weight.Bold, DockerPalette.Soft, true));
            Parts.ContainerButtons(c, owner, k, buttons, 15);
            return;
        }
        // Large: nome 24, estado 16, CPU e memória em 32 lado a lado, porta e imagem, e os botões.
        c.Dot(new PointF(pad + 7, y + TileCanvas.Line(namePx) / 2), 14, DockerPalette.Dot(k));
        c.Text(k.Name, pad + 22, y, w - 22, namePx, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(namePx) + 2;
        c.Text(Words.Status(k), pad, y, w, 16, Weight.Semibold, DockerPalette.StatusText(k));
        y += TileCanvas.Line(16) + 10;
        var half = (w - 14) / 2;
        c.Text(cpu, pad, y, half, 32, Weight.Bold, DockerPalette.Text);
        c.Text(mem, pad + half + 14, y, half, 32, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(32) - 2;
        c.Text("CPU", pad, y, half, 14, Weight.Semibold, DockerPalette.Muted);
        c.Text("memória", pad + half + 14, y, half, 14, Weight.Semibold, DockerPalette.Muted);
        y += TileCanvas.Line(14) + 12;
        var details = new List<(string, string, Color?)>
        {
            ("Portas", Words.Ports(k, "—").TrimStart(':'), null),
            ("Imagem", k.Image, DockerPalette.Soft),
        };
        if (k.HasProblem && k.HealthOutput is { } output)
            details = [("Healthcheck", output, DockerPalette.BadSoft), .. details];
        Parts.InfoRows(c, pad, y, w, details, 15, 6, buttons.Y - 6);
        Parts.ContainerButtons(c, owner, k, buttons, 15);
    }

    private Task PickAsync(CancellationToken cancellationToken) => OpenScreenAsync(new PickScreen("Escolha o container", "para este atalho",
        PickScreen.Containers, choice => SaveOptionsAsync(new ContainerOptions { Name = choice.Key })), cancellationToken);

    protected override Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        if (Options.Name is null || Target is null)
            return PickAsync(cancellationToken);
        var k = Target;
        // Mini: parado inicia, rodando abre o log. Small tem botões; fora deles, abre o log.
        if (!k.IsRunning && Context.PixelSize.Height < 100)
            return ActAsync($"Iniciando {k.Name}...", $"{k.Name} iniciado", () => Session.StartAsync(k.Id));
        return OpenScreenAsync(new LogsScreen(k.Name), cancellationToken);
    }

    protected internal override (string Hint, bool Destructive)? TileHold => Target is { } k
        ? k.IsRunning ? ("Segure para parar", true) : ("Segure para iniciar", false)
        : null;

    protected override Task OnTileHoldAsync(CancellationToken cancellationToken)
    {
        if (Target is not { } k)
            return PickAsync(cancellationToken);
        return k.IsRunning
            ? ActAsync($"Parando {k.Name}...", $"{k.Name} parado", () => Session.StopAsync(k.Id))
            : ActAsync($"Iniciando {k.Name}...", $"{k.Name} iniciado", () => Session.StartAsync(k.Id));
    }
}

// ---------- Alertas ----------

public sealed class AlertWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("e88b7a5d-d1e5-481d-9a98-2c1dd8319421"),
        "Docker: Alertas",
        "O container com problema: healthcheck falhando, reiniciando sem parar, sem memória ou saiu com erro. Ver o log com " +
        "um toque, reiniciar segurando. Sem problema, mostra que está tudo saudável.",
        AllSizes, fullscreen: true);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new AlertInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => AlertInstance.DrawAlert(canvas, sample, 0, null);
}

public sealed class AlertInstance(IWidgetContext context) : DockerInstance(context)
{
    private int _index;

    public override string Label => "Alertas";

    internal static IReadOnlyList<Container> Problems(DockerSnapshot s) =>
        s.Containers.Where(c => c.HasProblem)
            .OrderBy(c => c.Health == Health.Unhealthy ? 0 : c.State == RunState.Restarting ? 1 : c.OomKilled ? 2 : 3)
            .ThenByDescending(c => c.RestartCount).ThenBy(c => c.Name).ToList();

    protected override void Draw(TileCanvas c) => DrawAlert(c, Snapshot, _index, this);

    protected override Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        // Mais de um problema: o toque passa para o próximo.
        if (Problems(Snapshot).Count > 1)
        {
            _index++;
            Refresh();
        }
        return Task.CompletedTask;
    }

    internal static string Cause(Container k) => k switch
    {
        { Health: Health.Unhealthy } => "Healthcheck falhando",
        { State: RunState.Restarting } => "Reiniciando sem parar",
        { OomKilled: true } => "Morreu sem memória (OOM)",
        { State: RunState.Dead } => "Container morto",
        { ExitCode: { } code } => $"Saiu com erro (exit {code})",
        _ => "Com problema",
    };

    internal static void DrawAlert(TileCanvas c, DockerSnapshot s, int index, AlertInstance? owner)
    {
        var problems = Problems(s);
        if (problems.Count == 0)
        {
            DrawHealthy(c, s);
            return;
        }
        var at = ((index % problems.Count) + problems.Count) % problems.Count;
        var k = problems[at];
        if (c.Compact)
        {
            // Mini: quantos estão com problema, e o nome do primeiro.
            c.Glow(new RectangleF(0, 0, c.Width, c.Height), DockerPalette.Bad, 0.3f, 0.9f);
            Parts.MiniStat(c, problems.Count.ToString(), k.Name, DockerPalette.Text, dot: DockerPalette.Bad);
            return;
        }
        c.Glow(new RectangleF(0, 0, c.Width, c.Height), DockerPalette.Bad, 0.28f, 0.8f);
        var tall = c.Tall;
        var x = tall ? 16f : 12f;
        var w = c.Width - 2 * x;
        var y = 12f;
        var namePx = tall ? 24f : c.Wide ? 19f : 17f;
        var causePx = tall ? 17f : 15f;
        var bh = tall ? 38f : 32f;
        var row = new RectangleF(x, c.Height - 12 - bh, tall ? w : c.Wide ? Math.Min(w, 280) : w, bh);
        if (c.Wide)
        {
            var label = problems.Count > 1 ? $"Alerta · {at + 1} de {problems.Count}" : "Alerta";
            c.Label(label, x, y, w, DockerPalette.BadSoft);
            y += TileCanvas.Line(TileCanvas.LabelPx) + 3;
        }
        c.Text(k.Name, x, y, w, namePx, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(namePx) + 2;
        c.Text(Cause(k), x, y, w, causePx, Weight.Semibold, DockerPalette.BadSoft);
        y += TileCanvas.Line(causePx) + 6;
        if (tall)
        {
            // Large: reinícios e a saída do healthcheck, e os outros com problema (no máximo 2).
            var detail = new List<(string, string, Color?)>();
            if (k.RestartCount > 0)
                detail.Add(("Reinícios", k.RestartCount.ToString(), DockerPalette.Warn));
            if (k.ExitCode is { } code && !k.IsRunning)
                detail.Add(("Saída", $"exit {code}", DockerPalette.BadSoft));
            detail.Add(("Estado", Words.Status(k), DockerPalette.StatusText(k)));
            y = Parts.InfoRows(c, x, y, w, detail, 15, 6, row.Y - 8);
            if (k.HealthOutput is { } longOutput && row.Y - 8 - y >= TileCanvas.Line(14))
                y += c.Paragraph(longOutput, x, y, w, 14, Weight.Semibold, DockerPalette.Soft, Align.Left, 2) * TileCanvas.Line(14) + 8;
            var others = problems.Where(p => p != k).ToList();
            if (others.Count > 0 && row.Y - 6 - y >= TileCanvas.Line(TileCanvas.LabelPx) + 3 + TileCanvas.Line(15))
            {
                c.Label("Também com problema", x, y, w, DockerPalette.Muted);
                y += TileCanvas.Line(TileCanvas.LabelPx) + 3;
                foreach (var other in others.Take(2))
                {
                    if (y + TileCanvas.Line(15) > row.Y - 6)
                        break;
                    c.Dot(new PointF(x + 5, y + TileCanvas.Line(15) / 2), 10, DockerPalette.Dot(other));
                    c.Text(other.Name, x + 16, y, w - 16, 15, Weight.Semibold, DockerPalette.Text);
                    y += TileCanvas.Line(15) + 4;
                }
            }
        }
        else if (c.Wide && k.RestartCount > 0)
            c.Text(Words.Plural(k.RestartCount, "reinício", "reinícios"), x, y, w, 14, Weight.Semibold, DockerPalette.Soft);
        var half = (row.Width - 6) / 2;
        var buttonPx = tall ? 15f : 14f;
        c.Button(new RectangleF(row.X, row.Y, half, bh), "Logs", ButtonStyle.Plain, () => owner!.OpenScreenAsync(new LogsScreen(k.Name)), px: buttonPx);
        c.Button(new RectangleF(row.X + half + 6, row.Y, half, bh), "Reiniciar", ButtonStyle.Primary, null,
            () => owner!.ActAsync($"Reiniciando {k.Name}...", $"{k.Name} reiniciado", () => owner.Session.RestartAsync(k.Id)),
            "Segure para reiniciar", px: buttonPx);
    }

    private static void DrawHealthy(TileCanvas c, DockerSnapshot s)
    {
        if (c.Compact)
        {
            Parts.MiniStat(c, "OK", "saudável", DockerPalette.Up,
                icon: r => c.CheckIcon(r, DockerPalette.Up));
            return;
        }
        var icon = c.Tall ? 64f : 36f;
        var titlePx = c.Tall ? 26f : 19f;
        var subPx = c.Tall ? 17f : 15f;
        var total = icon + 8 + TileCanvas.Line(titlePx) + 2 + TileCanvas.Line(subPx);
        var y = (c.Height - total) / 2;
        var cx = c.Width / 2f;
        c.Dot(new PointF(cx, y + icon / 2), icon, DockerPalette.Alpha(DockerPalette.Up, 0.18));
        c.CheckIcon(new RectangleF(cx - icon * 0.35f, y + icon * 0.15f, icon * 0.7f, icon * 0.7f), DockerPalette.Up);
        y += icon + 8;
        c.Text("Tudo saudável", 8, y, c.Width - 16, titlePx, Weight.Bold, DockerPalette.Text, Align.Center);
        y += TileCanvas.Line(titlePx) + 2;
        c.Text(Words.Plural(s.Running, "rodando", "rodando") + " sem alerta", 8, y, c.Width - 16, subPx, Weight.Semibold,
            DockerPalette.Muted, Align.Center);
    }
}

// ---------- Quem mais consome ----------

public sealed class TopWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("9067bd57-d7d8-49f2-a52e-2f4be07b46e3"),
        "Docker: Quem mais consome",
        "Ranking dos containers que mais usam CPU agora, em barras. Toque para alternar entre CPU e memória.",
        AllSizes);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new TopInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => TopInstance.DrawTop(canvas, sample, memory: false);
}

public sealed class TopInstance(IWidgetContext context) : DockerInstance(context)
{
    public bool Memory { get; private set; }

    public override string Label => "Quem mais consome";

    protected override void Draw(TileCanvas c) => DrawTop(c, Snapshot, Memory);

    protected override Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        Memory = !Memory;
        Refresh();
        return Task.CompletedTask;
    }

    internal static void DrawTop(TileCanvas c, DockerSnapshot s, bool memory)
    {
        var running = s.Containers.Where(k => k.IsRunning).ToList();
        var ranked = memory
            ? running.OrderByDescending(k => k.Memory ?? 0).Select(k => (k, Value: (double)(k.Memory ?? 0))).ToList()
            : running.OrderByDescending(k => k.Cpu ?? 0).Select(k => (k, Value: k.Cpu ?? 0)).ToList();
        string Show(double value) => memory ? Words.Bytes(value) : Words.Percent(value);
        if (c.Compact)
        {
            // Mini: o primeiro do ranking, com o número grande.
            if (ranked.Count == 0)
                Parts.MiniStat(c, "—", memory ? "memória" : "CPU", DockerPalette.Muted);
            else
                Parts.MiniStat(c, Show(ranked[0].Value), ranked[0].k.Name, !memory && ranked[0].Value >= 80 ? DockerPalette.BadSoft : DockerPalette.Text);
            return;
        }
        var tall = c.Tall;
        var x = c.Wide ? 16f : 12f;
        var w = c.Width - 2 * x;
        var y = 12f;
        var titlePx = c.Wide ? 19f : 16f;
        c.Text(memory ? "Top memória" : "Top CPU", x, y, w, titlePx, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(titlePx) + 6;
        // Linhas grandes (nome 15, valor 15); no Small o nome vai em cima da barra, para caber.
        var rowPx = c.Wide ? 15f : 14f;
        if (!c.Wide)
        {
            var rowH = TileCanvas.Line(rowPx) + 12;
            var max = memory ? Math.Max(1, ranked.Count > 0 ? ranked[0].Value : 1) : Math.Max(100, ranked.Count > 0 ? ranked[0].Value : 100);
            foreach (var (k, value) in ranked.Take(Math.Max(1, (int)((c.Height - y - 6) / rowH))))
            {
                var valueW = c.MeasureMono(Show(value), rowPx) + 2;
                c.Text(k.Name, x, y, w - valueW - 6, rowPx, Weight.Semibold, DockerPalette.Text);
                c.Mono(Show(value), x + w - valueW, y, valueW, rowPx, DockerPalette.Text, Align.Right);
                var hot = !memory && value >= 80 || k.HasProblem;
                c.Bar(new RectangleF(x, y + TileCanvas.Line(rowPx) + 2, w, 6), value / max, hot ? DockerPalette.Bad : DockerPalette.Accent,
                    hot ? DockerPalette.RedDark : DockerPalette.AccentDark);
                y += rowH;
            }
        }
        else
        {
            var rowH = tall ? 40f : 30f;
            var rows = Math.Clamp((int)((c.Height - y - 8) / rowH), 1, tall ? 6 : 3);
            var max = memory ? Math.Max(1, ranked.Count > 0 ? ranked[0].Value : 1) : Math.Max(100, ranked.Count > 0 ? ranked[0].Value : 100);
            var nameW = tall ? 150f : 130f;
            var valueW = c.MeasureMono(memory ? "0000 MB" : "100%", rowPx) + 4;
            foreach (var (k, value) in ranked.Take(rows))
            {
                var barH = tall ? 12f : 10f;
                c.Text(k.Name, x, y + (rowH - TileCanvas.Line(rowPx)) / 2, nameW - 8, rowPx, Weight.Semibold, DockerPalette.Text);
                var hot = !memory && value >= 80 || k.HasProblem;
                c.Bar(new RectangleF(x + nameW, y + (rowH - barH) / 2, w - nameW - valueW - 8, barH), value / max,
                    hot ? DockerPalette.Bad : DockerPalette.Accent, hot ? DockerPalette.RedDark : DockerPalette.AccentDark);
                c.Mono(Show(value), x + w - valueW, y + (rowH - TileCanvas.Line(rowPx)) / 2, valueW, rowPx, DockerPalette.Text, Align.Right);
                y += rowH;
            }
        }
        if (ranked.Count == 0)
            c.Text("Nenhum container rodando", x, y, w, 15, Weight.Semibold, DockerPalette.Muted);
    }
}

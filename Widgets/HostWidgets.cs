using System.Drawing;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Rendering;
using OpenWigiDash.DockerPlugin.Settings;

[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.HostUsageWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.EngineWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.HostsWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.NetworkWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.DiskWidget))]
[assembly: OpenWigiWidget(typeof(OpenWigiDash.DockerPlugin.Widgets.ImagesWidget))]

namespace OpenWigiDash.DockerPlugin.Widgets;

// ---------- Uso do host ----------

public sealed class HostUsageWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("2613e6ba-f573-481a-8107-1868b0fa2046"),
        "Docker: Uso do host",
        "CPU dos containers com o gráfico dos últimos minutos, memória usada, containers rodando e o disco do Docker.",
        AllSizes);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new HostUsageInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => HostUsageInstance.DrawUsage(canvas, sample);
}

public sealed class HostUsageInstance(IWidgetContext context) : DockerInstance(context)
{
    public override string Label => "Uso do host";

    protected override void Draw(TileCanvas c) => DrawUsage(c, Snapshot);

    internal static void DrawUsage(TileCanvas c, DockerSnapshot s)
    {
        var host = s.Context?.Name ?? "Docker";
        if (c.Compact)
        {
            // Mini: o gráfico de CPU apagado no fundo e o número por cima.
            c.Sparkline(new RectangleF(0, c.Height * 0.45f, c.Width, c.Height * 0.55f), s.CpuHistory, 100, DockerPalette.Alpha(DockerPalette.Accent, 0.55),
                DockerPalette.Alpha(DockerPalette.Accent, 0.16));
            Parts.MiniStat(c, Words.Percent(s.Cpu), "CPU", DockerPalette.Text);
            return;
        }
        _ = host;
        var x = c.Wide ? 16f : 12f;
        var y = 10f;
        var meterW = 170f;
        var leftW = c.Wide && !c.Tall ? c.Width - 2 * x - meterW - 16 : c.Width - 2 * x;
        var bigPx = c.Tall ? 40f : 32f;
        c.Runs(x, y, leftW, Align.Left, new Run(Words.Percent(s.Cpu), bigPx, Weight.Bold, DockerPalette.Text, true),
            new Run("  CPU", 15, Weight.Semibold, DockerPalette.Muted));
        y += TileCanvas.Line(bigPx);
        var meters = Meters(s);
        var sparkBottom = c.Height - 10f;
        const float mh = 40;
        if (!c.Wide)
        {
            // Small: a memória numa linha embaixo do gráfico.
            sparkBottom -= TileCanvas.Line(15) + 4;
            c.Runs(x, c.Height - 10 - TileCanvas.Line(15), leftW, Align.Left, new Run("Mem ", 15, Weight.Semibold, DockerPalette.Muted),
                new Run(meters[0].Value, 15, Weight.Semibold, DockerPalette.Text, true));
        }
        else if (c.Tall)
            sparkBottom = c.Height - 12 - 2 * mh - 4;
        c.Sparkline(new RectangleF(x, y + 2, leftW, Math.Max(10, sparkBottom - y - 2)), s.CpuHistory, 100, DockerPalette.Accent,
            DockerPalette.Alpha(DockerPalette.Accent, 0.25));
        if (!c.Wide)
            return;
        if (c.Tall)
        {
            // Large: medidores embaixo do gráfico, em duas colunas.
            var colW = (c.Width - 2 * x - 16) / 2;
            for (var i = 0; i < Math.Min(4, meters.Count); i++)
                Meter(c, meters[i], new RectangleF(x + (i % 2) * (colW + 16), c.Height - 12 - 2 * mh + (i / 2) * mh, colW, mh - 6));
            return;
        }
        // Wide: memória e containers à direita (o disco tem widget próprio).
        var mx = c.Width - x - meterW;
        var my = (c.Height - 2 * mh) / 2;
        for (var i = 0; i < 2; i++)
            Meter(c, meters[i], new RectangleF(mx, my + i * mh, meterW, mh - 6));
    }

    internal sealed record MeterInfo(string Label, string Value, double Fraction, Color From, Color To);

    internal static IReadOnlyList<MeterInfo> Meters(DockerSnapshot s)
    {
        var list = new List<MeterInfo>
        {
            new("Memória", MemoryText(s),
                s.MemTotal > 0 ? (double)s.MemUsed / s.MemTotal : 0, DockerPalette.Purple, DockerPalette.PurpleDark),
            new("Rodando", $"{s.Running} / {s.Containers.Count}", s.Containers.Count > 0 ? (double)s.Running / s.Containers.Count : 0,
                DockerPalette.Up, DockerPalette.GreenDark),
        };
        if (s.Disk is { } d)
            list.Add(new MeterInfo("Disco", Words.Bytes(d.Total), d.Total > 0 ? 1 - (double)d.Reclaimable / d.Total : 0,
                DockerPalette.Accent, DockerPalette.AccentDark));
        else
            list.Add(new MeterInfo("Disco", "...", 0, DockerPalette.Accent, DockerPalette.AccentDark));
        list.Add(new MeterInfo("Pico CPU", Words.Percent(s.CpuHistory.Count > 0 ? s.CpuHistory.Max() : s.Cpu),
            (s.CpuHistory.Count > 0 ? s.CpuHistory.Max() : s.Cpu) / 100, DockerPalette.Warn, DockerPalette.Hex(0xD97706)));
        return list;
    }

    /// <summary>"9,8 / 16 GB" (a unidade uma vez só quando é a mesma), para caber ao lado do rótulo.</summary>
    private static string MemoryText(DockerSnapshot s)
    {
        if (s.MemTotal <= 0)
            return Words.Bytes(s.MemUsed);
        var (used, usedUnit) = Words.BytesSplit(s.MemUsed);
        var (total, totalUnit) = Words.BytesSplit(s.MemTotal);
        return usedUnit == totalUnit ? $"{used} / {total} {totalUnit}" : $"{used} {usedUnit} / {total} {totalUnit}";
    }

    private static void Meter(TileCanvas c, MeterInfo m, RectangleF r)
    {
        // O valor primeiro (inteiro, à direita); o rótulo fica com o que sobra e corta com reticências.
        const float px = 14;
        var vw = Math.Min(c.MeasureMono(m.Value, px) + 2, r.Width * 0.7f);
        c.Mono(m.Value, r.Right - vw, r.Y, vw, px, DockerPalette.Text, Align.Right);
        c.Text(m.Label, r.X, r.Y, r.Width - vw - 6, px, Weight.Semibold, DockerPalette.Muted);
        c.Bar(new RectangleF(r.X, r.Y + TileCanvas.Line(px) + 4, r.Width, 7), m.Fraction, m.From, m.To);
    }
}

// ---------- Engine ----------

public sealed class EngineWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("c9df4788-651c-4d0b-9bc1-3bf5290bdfb2"),
        "Docker: Engine",
        "Se o Docker está no ar, a versão e o host. Fechado: toque para abrir o Docker Desktop. Segure para reiniciar o " +
        "Docker Desktop.",
        AllSizes);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new EngineInstance(context);

    protected override TileStyle PreviewStyle => TileStyle.Active;

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => EngineInstance.DrawEngine(canvas, sample);
}

public sealed class EngineInstance(IWidgetContext context) : DockerInstance(context)
{
    public override string Label => "Engine";

    protected override TileStyle TileStyle => IsReady ? TileStyle.Active : TileStyle.Normal;

    protected override void Draw(TileCanvas c) => DrawEngine(c, Snapshot);

    internal static void DrawEngine(TileCanvas c, DockerSnapshot s)
    {
        var host = s.Context?.Name ?? "default";
        if (c.Compact)
        {
            var total = 24 + 4 + TileCanvas.Line(16);
            var y0 = (c.Height - total) / 2;
            c.CubeIcon(new RectangleF((c.Width - 24) / 2f, y0, 24, 24), Color.White);
            c.Text("Ativa", 4, y0 + 28, c.Width - 8, 16, Weight.Bold, DockerPalette.Text, Align.Center);
            return;
        }
        if (c.Wide)
        {
            DrawEngineBig(c, s, host);
            return;
        }
        var icon = 44f;
        var lines = icon + 6 + TileCanvas.Line(19) + 4 + TileCanvas.Line(15);
        var y = (c.Height - lines) / 2;
        c.CubeIcon(new RectangleF((c.Width - icon) / 2, y, icon, icon), Color.White);
        y += icon + 6;
        var title = "Engine ativa";
        var tw = c.MeasureWidth(title, 19, Weight.Bold);
        var left = (c.Width - tw - 16) / 2;
        c.Dot(new PointF(left + 5, y + TileCanvas.Line(19) / 2), 10, DockerPalette.Up);
        c.Text(title, left + 16, y, tw + 4, 19, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(19) + 4;
        c.Text("v" + (s.Version ?? "?"), 8, y, c.Width - 16, 15, Weight.Semibold, DockerPalette.Soft, Align.Center);
    }

    /// <summary>Wide: o cubo à esquerda e o estado ao lado. Large: o mesmo em cima e os detalhes do host embaixo.</summary>
    private static void DrawEngineBig(TileCanvas c, DockerSnapshot s, string host)
    {
        var tall = c.Tall;
        var pad = 16f;
        var icon = tall ? 60f : 64f;
        var top = tall ? 14 : (c.Height - icon) / 2;
        c.CubeIcon(new RectangleF(pad, top, icon, icon), Color.White, 1.4f);
        var tx = pad + icon + 16;
        var tw = c.Width - tx - pad;
        var titlePx = tall ? 24f : 22f;
        var block = TileCanvas.Line(titlePx) + 3 + TileCanvas.Line(16) + (tall ? 0 : 4 + TileCanvas.Line(16));
        var y = tall ? top + (icon - block) / 2 : (c.Height - block) / 2;
        c.Dot(new PointF(tx + 6, y + TileCanvas.Line(titlePx) / 2), 12, DockerPalette.Up);
        c.Text("Engine ativa", tx + 20, y, tw - 20, titlePx, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(titlePx) + 3;
        c.Text($"v{s.Version ?? "?"} · {host}", tx, y, tw, 16, Weight.Semibold, DockerPalette.Soft);
        y += TileCanvas.Line(16) + 4;
        if (!tall)
        {
            c.Runs(tx, y, tw, Align.Left, new Run($"{s.Running} rodando", 16, Weight.Semibold, DockerPalette.Up),
                new Run($" · {s.StoppedCount} parados", 16, Weight.Semibold, DockerPalette.Muted));
            return;
        }
        var rows = new List<(string, string, Color?)>
        {
            ("Rodando", $"{s.Running} de {s.Containers.Count}", DockerPalette.Up),
            ("Imagens", s.Images.Count.ToString(), null),
            ("CPUs", s.Cpus.ToString(), null),
            ("Memória", s.MemTotal > 0 ? Words.Bytes(s.MemTotal) : "—", null),
            ("Disco", s.Disk is { } d ? Words.Bytes(d.Total) : "...", null),
        };
        var hint = s.Context?.IsLocal != false ? "Segure para reiniciar" : "Toque para checar";
        var bottom = c.Height - 12 - TileCanvas.Line(14) - 8;
        Parts.InfoRows(c, pad, top + icon + 14, c.Width - 2 * pad, rows, 16, 7, bottom);
        c.Text(hint, pad, c.Height - 12 - TileCanvas.Line(14), c.Width - 2 * pad, 14, Weight.Semibold, DockerPalette.Muted, Align.Center);
    }

    protected override async Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        await Session.RefreshNowAsync(cancellationToken).ConfigureAwait(false);
        Flash(IsReady ? $"Respondendo · {Snapshot.Running} rodando" : StateText, IsReady);
    }

    protected internal override (string Hint, bool Destructive)? TileHold =>
        Snapshot.Context?.IsLocal == false ? null : ("Segure para reiniciar", false);

    protected override Task OnTileHoldAsync(CancellationToken cancellationToken)
    {
        if (Snapshot.Context?.IsLocal == false)
        {
            Flash("Reiniciar só no Docker deste PC", ok: false);
            return Task.CompletedTask;
        }
        return ActAsync("Reiniciando o Docker Desktop...", "Docker reiniciado", () => Session.RestartEngineAsync());
    }
}

// ---------- Hosts ----------

public sealed class HostsWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("8099b84d-66f9-43c4-b5de-012f57196876"),
        "Docker: Hosts",
        "Os hosts do Docker deste PC (contextos: local, homelab por SSH, VPS por TLS) com quantos containers rodam em cada. " +
        "Toque num host para todos os widgets passarem a mostrar ele. O Mini é o botão de um host só.",
        AllSizes, fullscreen: true);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new HostsInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample)
    {
        if (canvas.Compact)
        {
            canvas.FillBackground(new RectangleF(0, 0, canvas.Width, canvas.Height), TileStyle.Active);
            HostsInstance.DrawHost(canvas, sample.Hosts[0], true, new RectangleF(0, 0, canvas.Width, canvas.Height), null);
        }
        else
            HostsInstance.DrawHosts(canvas, sample.Hosts, sample.Context?.Name, null);
    }
}

public sealed class HostOptions
{
    /// <summary>Mini: o host deste botão. Sem escolha, o Mini mostra o host atual e o toque abre a lista.</summary>
    public string? Context { get; set; }
}

public sealed class HostsInstance : DockerOptionsInstance<HostOptions>
{
    private readonly IDisposable _hosts;

    public HostsInstance(IWidgetContext context) : base(context) => _hosts = Session.AcquireHosts();

    public override string Label => "Hosts";

    public override Type? OptionsComponent => typeof(HostPickerPanel);

    /// <summary>Os hosts aparecem mesmo com o atual fora do ar: o widget serve para trocar.</summary>
    protected override TileStyle TileStyle => Context.PixelSize.Height < 100 && IsCurrent(Options.Context) ? TileStyle.Active : TileStyle.Normal;

    private bool IsCurrent(string? name) => name is not null && Snapshot.Context?.Name == name;

    private IReadOnlyList<HostStatus> Hosts => Snapshot.Hosts.Count > 0 ? Snapshot.Hosts
        : Session.Contexts.List().Select(c => new HostStatus { Context = c, Online = c.Name == Snapshot.Context?.Name ? IsReady : null }).ToList();

    protected override void Draw(TileCanvas c)
    {
        if (c.Compact)
        {
            var name = Options.Context ?? Snapshot.Context?.Name;
            var host = Hosts.FirstOrDefault(h => h.Context.Name == name);
            if (host is null)
            {
                Parts.Centered(c, name is null ? "Toque para escolher" : $"{name}: não existe", DockerPalette.Muted);
                return;
            }
            DrawHost(c, host, IsCurrent(name), new RectangleF(0, 0, c.Width, c.Height), this);
            return;
        }
        DrawHosts(c, Hosts, Snapshot.Context?.Name, this);
    }

    /// <summary>Ao contrário dos outros, desenha também sem conexão (é por aqui que se troca de host).</summary>
    protected override bool DrawsWhenNotReady => true;

    internal static void DrawHosts(TileCanvas c, IReadOnlyList<HostStatus> hosts, string? current, HostsInstance? owner)
    {
        // Grade de mini-tiles: 2x2 no Small, 4x2 no Wide (canvas 817,448), 2x3 no Large com o endereço; gap 6.
        var big = c.Tall;
        var cols = c.Wide && !big ? 3 : big ? 2 : 1;
        var rows = big ? Math.Clamp((hosts.Count + 1) / 2, 2, 3) : 2;
        var cells = Parts.Grid(new RectangleF(4, 4, c.Width - 8, c.Height - 8), cols, rows, 6);
        foreach (var (h, i) in hosts.Take(cols * rows).Select((h, i) => (h, i)))
        {
            var r = cells[i];
            var active = h.Context.Name == current;
            using (var path = TileCanvas.RoundedRect(r, 8))
                c.FillBackground(r, active ? TileStyle.Active : TileStyle.Normal, path);
            DrawHost(c, h, active, r, owner, big);
        }
        if (hosts.Count <= 1 && !c.Compact)
        {
            var r = cells.Count > 1 ? cells[1] : cells[0];
            c.Paragraph("Só um host", r.X + 6, r.Y + (r.Height - TileCanvas.Line(14)) / 2, r.Width - 12, 14,
                Weight.Semibold, DockerPalette.Muted, Align.Center, 1);
        }
    }

    internal static void DrawHost(TileCanvas c, HostStatus h, bool active, RectangleF r, HostsInstance? owner, bool big = false)
    {
        if (big)
        {
            DrawHostBig(c, h, active, r, owner);
            return;
        }
        var name = h.Context.Name == "default" ? "Local" : h.Context.Name == "desktop-linux" ? "Local" : h.Context.Name;
        var dot = h.Online switch
        {
            true => DockerPalette.Up,
            false => DockerPalette.Bad,
            _ => DockerPalette.OffDot,
        };
        var info = h.Online switch
        {
            true => $"{h.Running} rodando",
            false => "offline",
            _ => h.Context.Kind switch { EndpointKind.Ssh => "ssh", EndpointKind.Tcp => "tcp", _ => "local" },
        };
        const float namePx = 15, infoPx = 13;
        var total = TileCanvas.Line(namePx) + 1 + TileCanvas.Line(infoPx);
        var y = r.Y + (r.Height - total) / 2;
        var tw = Math.Min(c.MeasureWidth(name, namePx, Weight.Bold), r.Width - 24);
        var left = r.X + (r.Width - tw - 15) / 2;
        c.Dot(new PointF(left + 5, y + TileCanvas.Line(namePx) / 2), 10, dot);
        c.Text(name, left + 15, y, tw + 2, namePx, Weight.Bold, DockerPalette.Text);
        c.Text(info, r.X + 2, y + TileCanvas.Line(namePx) + 1, r.Width - 4, infoPx, Weight.Semibold, active ? DockerPalette.Text : DockerPalette.Soft,
            Align.Center);
        if (owner is not null)
        {
            var target = h.Context.Name;
            c.Area(r, () => owner.SelectAsync(target));
        }
    }

    private static (string Name, Color Dot, string Info) Describe(HostStatus h)
    {
        var name = h.Context.Name is "default" or "desktop-linux" ? "Local" : h.Context.Name;
        var dot = h.Online switch { true => DockerPalette.Up, false => DockerPalette.Bad, _ => DockerPalette.OffDot };
        var info = h.Online switch
        {
            true => $"{h.Running} rodando",
            false => "offline",
            _ => "sem leitura",
        };
        return (name, dot, info);
    }

    /// <summary>Célula do Large: nome, contexto e tipo, containers e o endereço.</summary>
    private static void DrawHostBig(TileCanvas c, HostStatus h, bool active, RectangleF r, HostsInstance? owner)
    {
        var (name, dot, info) = Describe(h);
        var x = r.X + 10;
        var w = r.Width - 20;
        var total = TileCanvas.Line(18) + 3 + TileCanvas.Line(15);
        var y = r.Y + (r.Height - total) / 2;
        c.Dot(new PointF(x + 6, y + TileCanvas.Line(18) / 2), 12, dot);
        c.Text(name, x + 18, y, w - 18, 18, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(18) + 3;
        c.Text(info, x, y, w, 15, Weight.Semibold, active ? DockerPalette.Text : DockerPalette.Soft);
        if (owner is not null)
        {
            var target = h.Context.Name;
            c.Area(r, () => owner.SelectAsync(target));
        }
    }

    internal async Task SelectAsync(string name)
    {
        if (Snapshot.Context?.Name == name && IsReady)
        {
            Flash($"Já está em {name}", ok: true);
            return;
        }
        // O contexto que o docker do PC usa vira "seguir o docker" (null): mudar o docker muda os widgets juntos.
        var follow = name == Session.Contexts.CurrentName ? null : name;
        await ActAsync($"Conectando em {name}...", $"Mostrando {name}", () => Session.SelectContextAsync(follow)).ConfigureAwait(false);
    }

    protected override Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        // Só o Mini sem host escolhido cai aqui (os outros tocam num host).
        if (Options.Context is { } name)
            return SelectAsync(name);
        return OpenScreenAsync(new PickScreen("Escolha o host", "todos os widgets passam a mostrar ele",
            _ => Hosts.Select(h => new Choice(h.Context.Name, h.Context.Name, h.Context.Host,
                h.Online switch { true => DockerPalette.Up, false => DockerPalette.Bad, _ => DockerPalette.OffDot })).ToList(),
            choice => SelectAsync(choice.Key)), cancellationToken);
    }

    protected override void OnDisposing() => _hosts.Dispose();
}

// ---------- Rede ----------

public sealed class NetworkWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("799dc2f8-3122-4996-8ee7-55a6137a9ca3"),
        "Docker: Rede",
        "Quanto os containers estão baixando e enviando agora, somados, e qual container usa mais.",
        AllSizes);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new NetworkInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => NetworkInstance.DrawNetwork(canvas, sample);
}

public sealed class NetworkInstance(IWidgetContext context) : DockerInstance(context)
{
    public override string Label => "Rede";

    protected override void Draw(TileCanvas c) => DrawNetwork(c, Snapshot);

    internal static void DrawNetwork(TileCanvas c, DockerSnapshot s)
    {
        var (rx, rxUnit) = Words.RateSplit(s.NetRxRate);
        var (tx, txUnit) = Words.RateSplit(s.NetTxRate);
        if (c.Compact)
        {
            // Mini: só o número e a unidade (sem o "/s", que não cabe), uma linha para cada sentido.
            // Mini: o que está baixando, grande (sem o "/s"), e o rótulo.
            Parts.MiniStat(c, rx + " " + rxUnit.Replace("/s", ""), "baixando", DockerPalette.Text);
            return;
        }
        var tall = c.Tall;
        var x = tall ? 16f : 12f;
        var y = 12f;
        var leftW = c.Wide ? (tall ? c.Width - 2 * x : (c.Width - 2 * x) * 0.46f) : c.Width - 24;
        c.Text("Rede", x, y, leftW, c.Wide ? 19 : 16, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(c.Wide ? 19 : 16) + 8;
        var px = tall ? 34f : 26f;
        var icon = tall ? 24f : 18f;
        if (tall)
        {
            // Large: baixando e enviando lado a lado, grandes, e quem mais trafegou (até 5).
            var half = (leftW - 14) / 2;
            Line(c, x, y, true, rx, rxUnit, px, icon, half);
            Line(c, x + half + 14, y, false, tx, txUnit, px, icon, half);
            y += TileCanvas.Line(px);
            c.Text("baixando", x + icon + 8, y, half, 15, Weight.Semibold, DockerPalette.Muted);
            c.Text("enviando", x + half + 14 + icon + 8, y, half, 15, Weight.Semibold, DockerPalette.Muted);
            y += TileCanvas.Line(15) + 14;
            TrafficList(c, s, new RectangleF(x, y, leftW, c.Height - 12 - y), 15, 4);
            return;
        }
        Line(c, x, y, true, rx, rxUnit, px, icon, leftW);
        y += TileCanvas.Line(px) + 6;
        Line(c, x, y, false, tx, txUnit, px, icon, leftW);
        if (c.Wide)
        {
            // Wide: quem mais trafegou desde que subiu, à direita (3).
            var rx0 = x + leftW + 16;
            TrafficList(c, s, new RectangleF(rx0, 12, c.Width - rx0 - 12, c.Height - 24), 14, 3);
        }
    }

    /// <summary>Os containers que mais trafegaram (baixado + enviado desde que subiram), com barra.</summary>
    private static void TrafficList(TileCanvas c, DockerSnapshot s, RectangleF r, float px, int most)
    {
        c.Label("Mais tráfego", r.X, r.Y, r.Width);
        var y = r.Y + TileCanvas.Line(TileCanvas.LabelPx) + 6;
        var ranked = s.Containers.Where(k => k.NetRx + k.NetTx > 0).OrderByDescending(k => k.NetRx + k.NetTx).Take(most).ToList();
        if (ranked.Count == 0)
        {
            c.Text("Sem tráfego ainda", r.X, y, r.Width, px, Weight.Semibold, DockerPalette.Muted);
            return;
        }
        var max = (double)(ranked[0].NetRx + ranked[0].NetTx);
        var rowH = TileCanvas.Line(px) + 11;
        foreach (var k in ranked)
        {
            if (y + rowH > r.Bottom + 2)
                break;
            var total = k.NetRx + k.NetTx;
            var valueW = c.MeasureMono(Words.Bytes(total), px) + 2;
            c.Text(k.Name, r.X, y, r.Width - valueW - 6, px, Weight.Semibold, DockerPalette.Text);
            c.Mono(Words.Bytes(total), r.Right - valueW, y, valueW, px, DockerPalette.Soft, Align.Right);
            c.Bar(new RectangleF(r.X, y + TileCanvas.Line(px) + 3, r.Width, 5), total / max, DockerPalette.Up, DockerPalette.GreenDark, 2);
            y += rowH;
        }
    }

    private static void Line(TileCanvas c, float x, float y, bool down, string number, string unit, float px, float icon, float? width = null)
    {
        c.ArrowIcon(new RectangleF(x, y + (TileCanvas.Line(px) - icon) / 2, icon, icon), down ? DockerPalette.Up : DockerPalette.Info, down);
        c.Runs(x + icon + 8, y, (width ?? c.Width - x) - icon - 12, Align.Left, new Run(number, px, Weight.Bold, DockerPalette.Text, true),
            new Run(" " + unit, px > 30 ? 16 : 15, Weight.Semibold, DockerPalette.Muted));
    }
}

// ---------- Disco ----------

public sealed class DiskWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("25f731a8-d282-472d-9d9a-306c001f1df0"),
        "Docker: Disco",
        "Quanto o Docker ocupa (imagens, volumes, cache de build, containers) e quanto dá para liberar. Segure para limpar " +
        "imagens sem tag e o cache de build sem uso (volumes e containers ficam).",
        AllSizes);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new DiskInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => DiskInstance.DrawDisk(canvas, sample, null);
}

public sealed class DiskInstance(IWidgetContext context) : DockerInstance(context)
{
    public override string Label => "Disco";

    protected override void Draw(TileCanvas c) => DrawDisk(c, Snapshot, this);

    internal static IReadOnlyList<(string Label, long Value, Color Color)> DiskParts(DiskUsage d) =>
    [
        ("Imagens", d.Images, DockerPalette.Accent),
        ("Volumes", d.Volumes, DockerPalette.Purple),
        ("Cache de build", d.BuildCache, DockerPalette.Warn),
        ("Containers", d.Containers, DockerPalette.Slate),
    ];

    internal static void DrawDisk(TileCanvas c, DockerSnapshot s, DiskInstance? owner)
    {
        if (c.Compact)
        {
            // Mini: o total, e quanto dá para liberar.
            if (s.Disk is not { } md)
                Parts.MiniStat(c, "...", "disco", DockerPalette.Muted);
            else
                Parts.MiniStat(c, Words.Bytes(md.Total), "disco", DockerPalette.Text);
            return;
        }
        if (c.Tall)
        {
            DrawDiskLarge(c, s, owner);
            return;
        }
        var x = 12f;
        var w = c.Width - 24f;
        var y = 12f;
        if (s.Disk is not { } d)
        {
            c.Text("Disco", x, y, w, 16, Weight.Bold, DockerPalette.Text);
            c.Text("Calculando...", x, y + TileCanvas.Line(16) + 8, w, 15, Weight.Semibold, DockerPalette.Muted);
            return;
        }
        var (n, unit) = Words.BytesSplit(d.Total);
        var leftW = c.Wide ? w * 0.48f : w;
        c.Text("Disco do Docker", x, y, leftW, 15, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(15) + 2;
        c.Runs(x, y, leftW, Align.Left, new Run(n, 32, Weight.Bold, DockerPalette.Text, true), new Run(" " + unit, 16, Weight.Semibold, DockerPalette.Muted));
        y += TileCanvas.Line(32) + 4;
        var parts = DiskParts(d);
        c.StackBar(new RectangleF(x, y, leftW, 10), parts.Select(p => ((double)p.Value, p.Color)).ToList());
        var reclaim = d.Reclaimable > 0 ? $"Livra {Words.Bytes(d.Reclaimable)}" : "Nada para limpar";
        var reclaimColor = d.Reclaimable > 0 ? DockerPalette.Warn : DockerPalette.Muted;
        if (!c.Wide)
        {
            c.Text(reclaim, x, c.Height - 12 - TileCanvas.Line(15), w, 15, Weight.Semibold, reclaimColor);
            return;
        }
        // Wide: legenda das 3 maiores fatias à direita, o "livra" embaixo da barra e o botão.
        var lx = x + leftW + 18;
        var lw = w - leftW - 18;
        var ly = 12f;
        foreach (var (label, value, color) in parts.OrderByDescending(p => p.Value).Take(3))
        {
            c.Dot(new PointF(lx + 5, ly + TileCanvas.Line(14) / 2), 10, color);
            var vw = c.MeasureMono(Words.Bytes(value), 14) + 2;
            c.Text(label, lx + 16, ly, lw - 16 - vw - 4, 14, Weight.Semibold, DockerPalette.Muted);
            c.Mono(Words.Bytes(value), lx + lw - vw, ly, vw, 14, DockerPalette.Text, Align.Right);
            ly += TileCanvas.Line(14) + 6;
        }
        var b = new RectangleF(lx, c.Height - 12 - 32, lw, 32);
        c.Text(reclaim, x, b.Y + (32 - TileCanvas.Line(15)) / 2, leftW, 15, Weight.Semibold, reclaimColor);
        if (d.Reclaimable > 0)
            c.Button(b, "Limpar", ButtonStyle.Plain, null, () => owner!.PruneAsync(), "Segure para limpar", px: 14,
                icon: r => c.TrashIcon(r, DockerPalette.Text));
    }

    /// <summary>Large: o total grande, a barra larga, a legenda com valor, e o botão de limpar.</summary>
    private static void DrawDiskLarge(TileCanvas c, DockerSnapshot s, DiskInstance? owner)
    {
        const float pad = 16;
        var w = c.Width - 2 * pad;
        var y = 12f;
        c.Text("Disco do Docker", pad, y, w, 19, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(19) + 2;
        if (s.Disk is not { } d)
        {
            c.Text("Calculando...", pad, y + 6, w, 16, Weight.Semibold, DockerPalette.Muted);
            return;
        }
        var (n, unit) = Words.BytesSplit(d.Total);
        c.Runs(pad, y, w, Align.Left, new Run(n, 42, Weight.Bold, DockerPalette.Text, true), new Run(" " + unit, 18, Weight.Semibold, DockerPalette.Muted));
        y += TileCanvas.Line(42) + 4;
        var parts = DiskParts(d);
        c.StackBar(new RectangleF(pad, y, w, 12), parts.Select(p => ((double)p.Value, p.Color)).ToList(), 5);
        y += 12 + 12;
        foreach (var (label, value, color) in parts)
        {
            c.Dot(new PointF(pad + 6, y + TileCanvas.Line(16) / 2), 12, color);
            c.Text(label, pad + 20, y, w * 0.6f, 16, Weight.Semibold, DockerPalette.Muted);
            c.Mono(Words.Bytes(value), pad + w * 0.6f, y, w * 0.4f, 16, DockerPalette.Text, Align.Right);
            y += TileCanvas.Line(16) + 5;
        }
        var bh = 38f;
        var b = new RectangleF(pad + w - 140, c.Height - 12 - bh, 140, bh);
        c.Text(d.Reclaimable > 0 ? $"Livra {Words.Bytes(d.Reclaimable)}" : "Nada para limpar", pad, b.Y + (bh - TileCanvas.Line(16)) / 2,
            w - 150, 16, Weight.Semibold, d.Reclaimable > 0 ? DockerPalette.Warn : DockerPalette.Muted);
        if (d.Reclaimable > 0)
            c.Button(b, "Limpar", ButtonStyle.Plain, null, () => owner!.PruneAsync(), "Segure para limpar", px: 15,
                icon: r => c.TrashIcon(r, DockerPalette.Text));
    }

    internal Task PruneAsync() => ActAsync("Limpando...", "Limpo", async () =>
    {
        var freed = await Session.PruneAsync().ConfigureAwait(false);
        Flash($"Liberou {Words.Bytes(freed)}", ok: true, TimeSpan.FromSeconds(3));
    });

    protected internal override (string Hint, bool Destructive)? TileHold =>
        Snapshot.Disk is { Reclaimable: > 0 } ? ("Segure para limpar", true) : null;

    protected override Task OnTileHoldAsync(CancellationToken cancellationToken) =>
        Snapshot.Disk is { Reclaimable: > 0 } ? PruneAsync() : Task.CompletedTask;

    protected override Task OnTileTapAsync(CancellationToken cancellationToken)
    {
        if (Snapshot.Disk is { Reclaimable: > 0 })
            Flash("Segure para limpar", ok: true, TimeSpan.FromSeconds(1.6));
        return Task.CompletedTask;
    }
}

// ---------- Último build ----------

public sealed class ImagesWidget : DockerWidgetBase
{
    public override WidgetManifest Manifest { get; } = CreateManifest(
        new Guid("195ecd79-faba-4103-b821-af1726f4e1ab"),
        "Docker: Último build",
        "A imagem mais nova do host (o último build ou pull): quando, tamanho e camadas, e quantas imagens há, com as " +
        "sem tag.",
        AllSizes);

    protected override DockerInstance CreateInstance(IWidgetContext context) => new ImagesInstance(context);

    protected override void DrawPreview(TileCanvas canvas, DockerSnapshot sample) => ImagesInstance.DrawImages(canvas, sample, DateTimeOffset.UtcNow);
}

public sealed class ImagesInstance(IWidgetContext context) : DockerInstance(context)
{
    public override string Label => "Último build";

    protected override void Draw(TileCanvas c) => DrawImages(c, Snapshot, Now);

    internal static void DrawImages(TileCanvas c, DockerSnapshot s, DateTimeOffset now)
    {
        if (c.Compact)
        {
            // Mini: há quanto tempo foi o último build.
            if (s.LatestImage is not { } last)
                Parts.MiniStat(c, s.Images.Count.ToString(), "imagens", DockerPalette.Text, icon: r => c.CubeIcon(r, DockerPalette.Soft));
            else
            {
                var age = now - last.Created;
                Parts.MiniStat(c, Words.Ago(age).Replace("há ", ""), "build", age < TimeSpan.FromHours(1) ? DockerPalette.Up : DockerPalette.Text);
            }
            return;
        }
        if (c.Tall)
        {
            DrawImagesLarge(c, s, now);
            return;
        }
        var x = 12f;
        var w = c.Width - 24f;
        var leftW = c.Wide ? w * 0.5f : w;
        var y = 12f;
        c.Text("Último build", x, y, leftW, c.Wide ? 19 : 16, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(c.Wide ? 19 : 16) + 6;
        var latest = s.LatestImage;
        if (latest is null)
            c.Text(s.Images.Count == 0 ? "Nenhuma imagem" : "Só imagens sem tag", x, y, leftW, 15, Weight.Semibold, DockerPalette.Muted);
        else
        {
            // A tag sem o registro na frente (loja/api:dev em vez de ghcr.io/loja/api:dev) cabe com letra maior.
            c.Text(ShortTag(latest.Tag!), x, y, leftW, 16, Weight.Bold, DockerPalette.Text);
            y += TileCanvas.Line(16) + 4;
            var age = now - latest.Created;
            c.Text(Words.Ago(age), x, y, leftW, 15, Weight.Semibold, age < TimeSpan.FromHours(1) ? DockerPalette.Up : DockerPalette.Soft);
            y += TileCanvas.Line(15) + 4;
            c.Text(Words.Bytes(latest.Size), x, y, leftW, 15, Weight.Semibold, DockerPalette.Muted);
        }
        if (!c.Wide)
            return;
        // Wide: as outras imagens recentes à direita (3).
        var rx = x + leftW + 16;
        var rw = w - leftW - 16;
        var ry = 12f;
        c.Label("Recentes", rx, ry, rw);
        ry += TileCanvas.Line(TileCanvas.LabelPx) + 6;
        foreach (var image in s.Images.Where(i => i.Tag is not null && i != latest).OrderByDescending(i => i.Created).Take(3))
        {
            c.Text(ShortTag(image.Tag!), rx, ry, rw, 14, Weight.Semibold, DockerPalette.Text);
            ry += TileCanvas.Line(14) + 9;
        }
    }

    /// <summary>A tag sem o registro (ghcr.io/, docker.io/...) na frente.</summary>
    internal static string ShortTag(string tag)
    {
        var slash = tag.IndexOf('/');
        return slash > 0 && tag[..slash].Contains('.') ? tag[(slash + 1)..] : tag;
    }

    /// <summary>Large: o último build em destaque e as imagens recentes (até 4) com a idade.</summary>
    private static void DrawImagesLarge(TileCanvas c, DockerSnapshot s, DateTimeOffset now)
    {
        const float pad = 16;
        var w = c.Width - 2 * pad;
        var y = 12f;
        c.Text("Último build", pad, y, w, 19, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(19) + 8;
        var latest = s.LatestImage;
        if (latest is null)
        {
            c.Text(s.Images.Count == 0 ? "Nenhuma imagem" : "Só imagens sem tag", pad, y, w, 16, Weight.Semibold, DockerPalette.Muted);
            y += TileCanvas.Line(16) + 12;
        }
        else
        {
            c.CubeIcon(new RectangleF(pad, y + 2, 40, 40), DockerPalette.Soft, 1.4f);
            var tx = pad + 52;
            c.Text(ShortTag(latest.Tag!), tx, y, w - 52, 20, Weight.Bold, DockerPalette.Text);
            y += TileCanvas.Line(20) + 2;
            var age = now - latest.Created;
            c.Runs(tx, y, w - 52, Align.Left,
                new Run(Words.Ago(age), 16, Weight.Semibold, age < TimeSpan.FromHours(1) ? DockerPalette.Up : DockerPalette.Soft),
                new Run("  ·  " + Words.Bytes(latest.Size), 16, Weight.Semibold, DockerPalette.Muted));
            y += TileCanvas.Line(16) + 16;
        }
        c.Label("Recentes", pad, y, w);
        y += TileCanvas.Line(TileCanvas.LabelPx) + 6;
        var bottom = c.Height - 12;
        foreach (var image in s.Images.Where(i => i.Tag is not null && i != latest).OrderByDescending(i => i.Created).Take(4))
        {
            if (y + TileCanvas.Line(15) > bottom)
                break;
            var ago = Words.Ago(now - image.Created);
            var aw = c.MeasureWidth(ago, 15, Weight.Semibold) + 2;
            c.Text(ShortTag(image.Tag!), pad, y, w - aw - 10, 15, Weight.Semibold, DockerPalette.Text);
            c.Text(ago, pad + w - aw, y, aw, 15, Weight.Semibold, DockerPalette.Muted, Align.Right);
            y += TileCanvas.Line(15) + 9;
        }
    }
}

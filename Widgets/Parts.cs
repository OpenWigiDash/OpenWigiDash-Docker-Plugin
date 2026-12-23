using System.Drawing;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Rendering;

namespace OpenWigiDash.DockerPlugin.Widgets;

/// <summary>Peças de desenho que mais de um widget usa.</summary>
internal static class Parts
{
    public const float ScreenPad = 20;
    public const float FooterHeight = 38;

    /// <summary>
    /// Linha de container da lista: bolinha com anel, nome 15/600 e, à direita, CPU e memória 14. A imagem só aparece
    /// quando a linha é alta (<paramref name="r"/> com 48 px ou mais).
    /// </summary>
    public static void ContainerRow(TileCanvas c, Container k, RectangleF r, bool metrics = true, float namePx = 15)
    {
        if (k.HasProblem)
        {
            using var path = TileCanvas.RoundedRect(r, 6);
            c.Glow(r, DockerPalette.Bad, 0.2f, 0.85f, path);
        }
        var dot = DockerPalette.Dot(k);
        c.RingDot(new PointF(r.X + 8 + 5, r.Y + r.Height / 2), 10, dot, 3, k.HasProblem ? 64 : k.IsRunning ? 46 : 50);
        var right = r.Right - 8;
        const float metricPx = 14;
        if (metrics)
        {
            var mem = k.IsRunning ? k.Memory is { } m ? Words.Bytes(m) : "—" : "parado";
            var memW = c.MeasureMono("0000 MB", metricPx);
            var cpuW = c.MeasureMono("100%", metricPx);
            var my = r.Y + (r.Height - TileCanvas.Line(metricPx)) / 2;
            c.Mono(mem, right - memW, my, memW, metricPx, DockerPalette.Soft, Align.Right);
            c.Mono(k.IsRunning ? Words.Percent(k.Cpu) : "—", right - memW - 12 - cpuW, my, cpuW, metricPx, DockerPalette.Text, Align.Right);
            right -= memW + 12 + cpuW + 12;
        }
        var x = r.X + 8 + 10 + 10;
        var withImage = r.Height >= 48;
        var two = TileCanvas.Line(namePx) + (withImage ? TileCanvas.Line(13) : 0);
        var top = r.Y + (r.Height - two) / 2;
        c.Text(k.Name, x, top, right - x, namePx, Weight.Semibold, DockerPalette.Text);
        if (withImage)
            c.Mono(k.Image, x, top + TileCanvas.Line(namePx), right - x, 13, DockerPalette.MonoMuted);
    }

    /// <summary>Rodapé de dica da tela cheia (14/600, centrado).</summary>
    public static void Footer(TileCanvas c, string text) =>
        c.Text(text, ScreenPad, c.Height - FooterHeight + (FooterHeight - TileCanvas.Line(14)) / 2, c.Width - 2 * ScreenPad, 14, Weight.Semibold,
            DockerPalette.Muted, Align.Center);

    /// <summary>
    /// Mini (como os da Steam): só o número ou estado, grande, e um rótulo curto embaixo; a bolinha opcional marca o
    /// estado. Texto comprido é cortado com reticências.
    /// </summary>
    public static void MiniStat(TileCanvas c, string value, string label, Color valueColor, Action<RectangleF>? icon = null, Color? dot = null)
    {
        _ = icon; // Os Minis ficaram só com número e rótulo: ícone tirava espaço da letra.
        var bigPx = value.Length <= 4 ? 27f : value.Length <= 6 ? 22f : 18f;
        const float labelPx = 13;
        var block = TileCanvas.Line(bigPx) + TileCanvas.Line(labelPx);
        var y = (c.Height - block) / 2;
        if (dot is { } d)
        {
            var vw = Math.Min(c.MeasureWidth(value, bigPx, Weight.ExtraBold), c.Width - 24);
            var left = (c.Width - vw - 15) / 2;
            c.Dot(new PointF(left + 5, y + TileCanvas.Line(bigPx) / 2), 10, d);
            c.Text(value, left + 15, y, vw + 2, bigPx, Weight.ExtraBold, valueColor);
        }
        else
            c.Text(value, 3, y, c.Width - 6, bigPx, Weight.ExtraBold, valueColor, Align.Center);
        y += TileCanvas.Line(bigPx);
        c.Text(label, 3, y, c.Width - 6, labelPx, Weight.Semibold, DockerPalette.Soft, Align.Center);
    }

    /// <summary>Linhas "rótulo ........ valor" (valor semibold à direita); para no <paramref name="bottom"/>. Devolve o y depois da última.</summary>
    public static float InfoRows(TileCanvas c, float x, float y, float w, IEnumerable<(string Label, string Value, Color? Color)> rows, float px = 14,
        float gap = 5, float bottom = float.MaxValue)
    {
        foreach (var (label, value, color) in rows)
        {
            if (y + TileCanvas.Line(px) > bottom + 0.5f)
                break;
            var lw = Math.Min(c.MeasureWidth(label, px) + 12, w * 0.45f);
            c.Text(label, x, y, lw, px, Weight.Regular, DockerPalette.Muted);
            c.Mono(value, x + lw, y, w - lw, px, color ?? DockerPalette.Text, Align.Right);
            y += TileCanvas.Line(px) + gap;
        }
        return y;
    }

    /// <summary>Parar/Iniciar, Reiniciar e Logs lado a lado (atalho de container Wide e Large).</summary>
    public static void ContainerButtons(TileCanvas c, DockerInstance? owner, Container k, RectangleF row, float px)
    {
        var bw = (row.Width - 12) / 3;
        var name = k.Name;
        if (k.IsRunning)
            c.Button(new RectangleF(row.X, row.Y, bw, row.Height), "Parar", ButtonStyle.Plain, null,
                () => owner!.ActAsync($"Parando {name}...", $"{name} parado", () => owner.Session.StopAsync(k.Id)), "Segure para parar", px: px);
        else
            c.Button(new RectangleF(row.X, row.Y, bw, row.Height), "Iniciar", ButtonStyle.Primary,
                () => owner!.ActAsync($"Iniciando {name}...", $"{name} iniciado", () => owner.Session.StartAsync(k.Id)), px: px);
        c.Button(new RectangleF(row.X + bw + 6, row.Y, bw, row.Height), "Reiniciar", ButtonStyle.Plain, null,
            () => owner!.ActAsync($"Reiniciando {name}...", $"{name} reiniciado", () => owner.Session.RestartAsync(k.Id)), "Segure para reiniciar",
            px: px);
        c.Button(new RectangleF(row.X + 2 * (bw + 6), row.Y, bw, row.Height), "Logs", ButtonStyle.Plain,
            () => owner!.OpenScreenAsync(new LogsScreen(name)), px: px);
    }

    /// <summary>Aviso no meio da área de conteúdo (lista vazia, carregando).</summary>
    public static void Message(TileCanvas c, string text, RectangleF? area = null)
    {
        var a = area ?? new RectangleF(ScreenPad, TileCanvas.HeaderHeight, c.Width - 2 * ScreenPad, c.Height - TileCanvas.HeaderHeight - FooterHeight);
        var lines = c.CountLines(text, a.Width - 40, 18, Weight.Semibold);
        c.Paragraph(text, a.X + 20, a.Y + (a.Height - lines * TileCanvas.Line(18)) / 2, a.Width - 40, 18, Weight.Semibold, DockerPalette.Muted);
    }

    /// <summary>Texto centrado de configuração pendente, para tiles.</summary>
    public static void Centered(TileCanvas c, string text, Color? color = null)
    {
        var px = c.Compact ? 13f : 15f;
        var lines = c.CountLines(text, c.Width - 16, px, Weight.Semibold);
        c.Paragraph(text, 8, (c.Height - lines * TileCanvas.Line(px)) / 2, c.Width - 16, px, Weight.Semibold, color ?? DockerPalette.Muted);
    }

    /// <summary>Grade de cards da tela cheia: <paramref name="cols"/> x <paramref name="rows"/> dentro da área.</summary>
    public static IReadOnlyList<RectangleF> Grid(RectangleF area, int cols, int rows, float gap)
    {
        var w = (area.Width - gap * (cols - 1)) / cols;
        var h = (area.Height - gap * (rows - 1)) / rows;
        var list = new List<RectangleF>();
        for (var r = 0; r < rows; r++)
            for (var col = 0; col < cols; col++)
                list.Add(new RectangleF(area.X + col * (w + gap), area.Y + r * (h + gap), w, h));
        return list;
    }

    /// <summary>A área de conteúdo da tela cheia, entre o cabeçalho e o rodapé.</summary>
    public static RectangleF Body(TileCanvas c, float top = 14, float bottom = 0) =>
        new(ScreenPad, TileCanvas.HeaderHeight + top, c.Width - 2 * ScreenPad, c.Height - TileCanvas.HeaderHeight - top - FooterHeight - bottom);

    /// <summary>Chips alinhados à direita no cabeçalho; devolve as áreas na ordem dada.</summary>
    public static IReadOnlyList<RectangleF> HeaderChips(TileCanvas c, IReadOnlyList<(string Text, bool Active, Color? Dot, Func<Task> Tap)> chips)
    {
        var widths = chips.Select(ch => 24 + c.MeasureWidth(ch.Text, TileCanvas.ChipPx, Weight.Semibold) + (ch.Dot is null ? 0 : 14)).ToList();
        var x = c.Width - ScreenPad - widths.Sum() - 6 * (chips.Count - 1);
        var rects = new List<RectangleF>();
        for (var i = 0; i < chips.Count; i++)
        {
            var r = c.Chip(x, 11, chips[i].Text, chips[i].Active, chips[i].Dot);
            c.Area(r, chips[i].Tap);
            rects.Add(r);
            x = r.Right + 6;
        }
        return rects;
    }

    /// <summary>"Página 1 de 2 · " para o rodapé quando há mais de uma página.</summary>
    public static string PageText(int page, int pages) => pages > 1 ? $"Página {page + 1} de {pages} · deslize para o lado · " : "";

    /// <summary>
    /// Container + ações em card (tela de containers e de Compose): nome 17-19, uma linha de estado 15 e, no card grande,
    /// portas e CPU/memória 15; botões de 36 com texto 15.
    /// </summary>
    public static void ContainerCard(TileCanvas c, DockerInstance owner, Container k, RectangleF r, bool big, Func<string, Task> openLogs)
    {
        c.Card(r, 12, k.IsRunning || k.HasProblem ? TileStyle.Normal : TileStyle.Idle, k.HasProblem ? DockerPalette.Bad : null);
        var pad = 14f;
        var x = r.X + pad;
        var w = r.Width - 2 * pad;
        var y = r.Y + 12;
        var namePx = big ? 19f : 17f;
        const float body = 15;
        const float tagPx = 14;
        c.Dot(new PointF(x + 6, y + TileCanvas.Line(namePx) / 2), 12, DockerPalette.Dot(k));
        var tag = big
            ? k.HasProblem ? "COM PROBLEMA" : k.Health switch { Health.Healthy => "HEALTHY", Health.Starting => "INICIANDO", _ => k.IsRunning ? "RODANDO" : "PARADO" }
            : k.IsRunning ? Words.Percent(k.Cpu) : "";
        var tagWidth = tag.Length == 0 ? 0 : (big ? c.MeasureWidth(tag, tagPx, Weight.Bold) : c.MeasureMono(tag, tagPx)) + 2;
        if (big)
            c.Text(tag, r.Right - pad - tagWidth, y + (TileCanvas.Line(namePx) - TileCanvas.Line(tagPx)) / 2, tagWidth, tagPx, Weight.Bold,
                DockerPalette.StatusText(k));
        else if (tagWidth > 0)
            c.Mono(tag, r.Right - pad - tagWidth, y + (TileCanvas.Line(namePx) - TileCanvas.Line(tagPx)) / 2, tagWidth, tagPx, DockerPalette.Soft);
        c.Text(k.Name, x + 20, y, w - 20 - tagWidth - 8, namePx, Weight.Bold, DockerPalette.Text);
        y += TileCanvas.Line(namePx) + 4;
        if (big)
        {
            c.Mono(k.Image, x, y, w, body, DockerPalette.MonoMuted);
            y += TileCanvas.Line(body) + 6;
            c.Runs(x, y, w, Align.Left, new Run("Portas ", body, Weight.Regular, DockerPalette.Muted),
                new Run(Words.Ports(k, "—").TrimStart(':'), body, Weight.Semibold, DockerPalette.Text, true));
            y += TileCanvas.Line(body) + 4;
            c.Runs(x, y, w, Align.Left, new Run("CPU ", body, Weight.Regular, DockerPalette.Muted),
                new Run(k.IsRunning ? Words.Percent(k.Cpu) : "—", body, Weight.Semibold, DockerPalette.Text, true),
                new Run("   Mem ", body, Weight.Regular, DockerPalette.Muted),
                new Run(k.IsRunning && k.Memory is { } mem ? Words.Bytes(mem) : "—", body, Weight.Semibold, DockerPalette.Text, true));
        }
        else
            c.Text(Words.Status(k) + (k.IsRunning && k.Memory is { } m2 ? " · " + Words.Bytes(m2) : ""), x, y, w, body, Weight.Semibold,
                DockerPalette.StatusText(k));
        var bh = 36f;
        var buttons = new RectangleF(x, r.Bottom - 12 - bh, w, bh);
        var bw = (buttons.Width - 12) / 3;
        var name = k.Name;
        if (k.IsRunning)
            c.Button(new RectangleF(buttons.X, buttons.Y, bw, bh), "Parar", ButtonStyle.Plain, null,
                () => owner.ActAsync($"Parando {name}...", $"{name} parado", () => owner.Session.StopAsync(k.Id)), "Segure para parar", px: body);
        else
            c.Button(new RectangleF(buttons.X, buttons.Y, bw, bh), "Iniciar", ButtonStyle.Plain,
                () => owner.ActAsync($"Iniciando {name}...", $"{name} iniciado", () => owner.Session.StartAsync(k.Id)), px: body);
        c.Button(new RectangleF(buttons.X + bw + 6, buttons.Y, bw, bh), "Reiniciar", ButtonStyle.Plain, null,
            () => owner.ActAsync($"Reiniciando {name}...", $"{name} reiniciado", () => owner.Session.RestartAsync(k.Id)), "Segure para reiniciar",
            px: body);
        c.Button(new RectangleF(buttons.X + 2 * (bw + 6), buttons.Y, bw, bh), "Logs", ButtonStyle.Plain, () => openLogs(name), px: body);
    }
}

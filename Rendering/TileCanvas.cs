using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using OpenWigi.Sdk;

namespace OpenWigiDash.DockerPlugin.Rendering;

public enum TileStyle
{
    /// <summary>Tile comum: linear-gradient(160deg, #18406e, #133663 50%, #0f2b50).</summary>
    Normal,

    /// <summary>Destaque (Engine, host atual, filtro escolhido): linear-gradient(160deg, #1f6fc4, #1756a3).</summary>
    Active,

    /// <summary>Tela cheia: o fundo do painel.</summary>
    Screen,

    /// <summary>Tile de logs, mais escuro: linear-gradient(160deg, #0f2442, #0b1d36).</summary>
    Logs,

    /// <summary>Card de container parado: linear-gradient(160deg, #142c4c, #102440).</summary>
    Idle,
}

/// <summary>Pesos de fonte do canvas (CSS font-weight).</summary>
public enum Weight
{
    Regular = 400,
    Semibold = 600,
    Bold = 700,
    ExtraBold = 800,
}

public enum Align
{
    Left,
    Center,
    Right,
}

/// <summary>Um pedaço de texto com estilo próprio dentro de uma linha (ex.: "9 rodando · 1 com problema").</summary>
public readonly record struct Run(string Text, float Px, Weight Weight, Color Color, bool Mono = false);

/// <summary>Estilo de um botão desenhado.</summary>
public enum ButtonStyle
{
    /// <summary>rgba(255,255,255,.09).</summary>
    Plain,

    /// <summary>Azul #1f6fc4.</summary>
    Primary,

    /// <summary>Verde (subir tudo).</summary>
    Go,

    /// <summary>Vermelho suave (derrubar).</summary>
    Danger,
}

/// <summary>
/// Uma área que responde ao toque, registrada enquanto o quadro é desenhado: o desenho e o toque usam o mesmo
/// retângulo, então não há geometria repetida. <see cref="Hold"/> é a ação do toque longo (parar, limpar, derrubar);
/// tocar rápido num botão que só tem <see cref="Hold"/> mostra "segure para ...".
/// </summary>
public sealed record Hit(RectangleF Rect, Func<Task>? Tap, Func<Task>? Hold = null, string? HoldHint = null);

/// <summary>
/// Um quadro sendo desenhado, com as peças do canvas aprovado traduzidas para System.Drawing: degradês com o ângulo
/// do CSS, texto com as caixas de linha do CSS e reticências, texto monoespaçado (logs, números), barras, sparkline,
/// botões e as telas cheias (cabeçalho, paginação).
/// </summary>
public sealed class TileCanvas : IDisposable
{
    /// <summary>Altura da linha do canvas (font-size x 1.21, a "normal" da Inter), para as posições baterem.</summary>
    public const float LineFactor = 1.21f;

    private readonly Bitmap _bitmap;

    public TileCanvas(PixelSize size, WidgetTheme? theme = null, TileStyle style = TileStyle.Normal)
    {
        Size = size;
        _bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        G = Graphics.FromImage(_bitmap);
        G.SmoothingMode = SmoothingMode.AntiAlias;
        G.InterpolationMode = InterpolationMode.HighQualityBicubic;
        G.PixelOffsetMode = PixelOffsetMode.HighQuality;
        G.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        // Mistura como o navegador (sem correção de gama), senão as camadas translúcidas ficam bem mais fortes.
        G.CompositingQuality = CompositingQuality.AssumeLinear;
        FillBackground(new RectangleF(0, 0, size.Width, size.Height), style);
    }

    public Graphics G { get; }

    public PixelSize Size { get; }

    public int Width => Size.Width;

    public int Height => Size.Height;

    /// <summary>Tile baixo (Mini).</summary>
    public bool Compact => Height < 100;

    /// <summary>Tile largo (Wide, Large).</summary>
    public bool Wide => Width >= 300;

    /// <summary>Tile alto (Large).</summary>
    public bool Tall => Height >= 200;

    /// <summary>As áreas de toque registradas neste quadro.</summary>
    public List<Hit> Hits { get; } = [];

    /// <summary>Onde o dedo está segurando e quanto do toque longo já passou (0 a 1), para encher o botão.</summary>
    public (Point At, double Progress)? Pressed { get; set; }

    public WidgetFrame ToFrame()
    {
        G.Flush();
        var rect = new Rectangle(0, 0, _bitmap.Width, _bitmap.Height);
        var data = _bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[data.Stride * _bitmap.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return new WidgetFrame(Size, FramePixelFormat.Bgra32, pixels, data.Stride);
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }
    }

    /// <summary>Cópia do quadro (prévias e testes).</summary>
    public Bitmap Snapshot()
    {
        G.Flush();
        return new Bitmap(_bitmap);
    }

    public void Dispose()
    {
        G.Dispose();
        _bitmap.Dispose();
    }

    // ---------- Toque ----------

    /// <summary>Registra uma área de toque.</summary>
    public void Area(RectangleF rect, Func<Task>? tap, Func<Task>? hold = null, string? holdHint = null) =>
        Hits.Add(new Hit(rect, tap, hold, holdHint));

    // ---------- Fundo ----------

    public void FillBackground(RectangleF rect, TileStyle style, GraphicsPath? shape = null)
    {
        switch (style)
        {
            case TileStyle.Screen:
                Gradient(rect, 165, shape, (DockerPalette.ScreenTop, 0), (DockerPalette.ScreenUpper, 0.45f), (DockerPalette.ScreenMiddle, 0.7f),
                    (DockerPalette.ScreenBottom, 1));
                return;
            case TileStyle.Active:
                Gradient(rect, 160, shape, (DockerPalette.ActiveTop, 0), (DockerPalette.ActiveBottom, 1));
                break;
            case TileStyle.Logs:
                Gradient(rect, 160, shape, (DockerPalette.LogsTop, 0), (DockerPalette.LogsBottom, 1));
                break;
            case TileStyle.Idle:
                Gradient(rect, 160, shape, (DockerPalette.IdleTop, 0), (DockerPalette.IdleBottom, 1));
                break;
            default:
                Gradient(rect, 160, shape, (DockerPalette.TileTop, 0), (DockerPalette.TileMiddle, 0.5f), (DockerPalette.TileBottom, 1));
                break;
        }
        // box-shadow: inset 0 1px 0 rgba(255,255,255,.07): o brilho fino no alto do tile.
        if (shape is null)
        {
            using var shine = new SolidBrush(Color.FromArgb(18, 255, 255, 255));
            G.FillRectangle(shine, rect.X, rect.Y, rect.Width, 1);
        }
    }

    /// <summary>Faixa de alerta da esquerda para a direita: lg(90deg, cor a <paramref name="alpha"/>, transparente em <paramref name="until"/>).</summary>
    public void Glow(RectangleF rect, Color color, float alpha = 0.28f, float until = 0.8f, GraphicsPath? shape = null) =>
        Gradient(rect, 90, shape, (DockerPalette.Alpha(color, alpha), 0), (DockerPalette.Alpha(color, 0), until));

    /// <summary>
    /// linear-gradient do CSS: <paramref name="cssAngle"/> em graus (0 = para cima, 90 = para a direita, 180 = para
    /// baixo) e o comprimento da linha do degradê igual ao do CSS, para as paradas caírem nos mesmos lugares.
    /// </summary>
    public void Gradient(RectangleF rect, float cssAngle, GraphicsPath? shape, params (Color Color, float At)[] stops)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || stops.Length == 0)
            return;
        var rad = cssAngle * Math.PI / 180;
        var dx = (float)Math.Sin(rad);
        var dy = (float)-Math.Cos(rad);
        var length = Math.Abs(rect.Width * dx) + Math.Abs(rect.Height * dy);
        var cx = rect.X + rect.Width / 2;
        var cy = rect.Y + rect.Height / 2;
        const float pad = 2;
        var total = length + 2 * pad;
        var p1 = new PointF(cx - dx * total / 2, cy - dy * total / 2);
        var p2 = new PointF(cx + dx * total / 2, cy + dy * total / 2);
        var colors = new List<Color> { stops[0].Color };
        var positions = new List<float> { 0 };
        foreach (var (color, at) in stops)
        {
            colors.Add(color);
            positions.Add(Math.Clamp((pad + at * length) / total, positions[^1], 1));
        }
        colors.Add(stops[^1].Color);
        positions.Add(1);
        using var brush = new LinearGradientBrush(p1, p2, colors[0], colors[^1])
        {
            InterpolationColors = new ColorBlend { Colors = [.. colors], Positions = [.. positions] },
            WrapMode = WrapMode.TileFlipXY,
        };
        if (shape is not null)
            G.FillPath(brush, shape);
        else
            G.FillRectangle(brush, rect);
    }

    public void Fill(RectangleF rect, Color color, float radius = 0)
    {
        using var brush = new SolidBrush(color);
        if (radius <= 0)
        {
            G.FillRectangle(brush, rect);
            return;
        }
        using var path = RoundedRect(rect, radius);
        G.FillPath(brush, path);
    }

    // ---------- Texto ----------

    private sealed record FontSet(string Regular, string Semibold, FontStyle SemiboldStyle, string Bold, string ExtraBold, FontStyle ExtraBoldStyle);

    private static readonly Lazy<FontSet> Fonts = new(DetectFonts);

    /// <summary>Inter (a fonte do canvas) se estiver instalada; senão Segoe UI com Semibold e Black nos pesos 600 e 800.</summary>
    private static FontSet DetectFonts()
    {
        HashSet<string> names;
        try
        {
            using var installed = new InstalledFontCollection();
            names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException)
        {
            names = [];
        }
        if (names.Contains("Inter"))
        {
            return new FontSet("Inter",
                names.Contains("Inter SemiBold") ? "Inter SemiBold" : "Inter", names.Contains("Inter SemiBold") ? FontStyle.Regular : FontStyle.Bold,
                "Inter",
                names.Contains("Inter ExtraBold") ? "Inter ExtraBold" : "Inter", names.Contains("Inter ExtraBold") ? FontStyle.Regular : FontStyle.Bold);
        }
        return new FontSet("Segoe UI",
            names.Contains("Segoe UI Semibold") ? "Segoe UI Semibold" : "Segoe UI", names.Contains("Segoe UI Semibold") ? FontStyle.Regular : FontStyle.Bold,
            "Segoe UI",
            names.Contains("Segoe UI Black") ? "Segoe UI Black" : "Segoe UI", names.Contains("Segoe UI Black") ? FontStyle.Regular : FontStyle.Bold);
    }

    /// <summary>A família usada no texto normal (Inter ou Segoe UI).</summary>
    public static string FontFamilyName => Fonts.Value.Regular;

    /// <summary>
    /// Ajuste de leitura no painel (o mesmo que deixou o Spotify legível): texto pequeno sai um pouco maior (até 1,5 px
    /// a mais abaixo de 16 px) e mais grosso (normal vira semibold abaixo de 15 px). A caixa de linha não muda, então
    /// o layout continua o do canvas.
    /// </summary>
    public static float ReadablePx(float px)
    {
        px = Math.Max(px, MinPx);
        return px >= 16 ? px : px + Math.Min(1.5f, (16 - px) * 0.35f);
    }

    /// <summary>
    /// Menor tamanho de texto (antes do ajuste de leitura): 12 px, que sai com 13,4 px no painel. Texto que não cabe é
    /// cortado com reticências, nunca encolhido abaixo disto.
    /// </summary>
    public const float MinPx = 12;

    public static Weight ReadableWeight(float px, Weight weight) => weight == Weight.Regular && px < 15 ? Weight.Semibold : weight;

    /// <summary>
    /// Cor de texto mais clara no painel: tons claros (cinza-azulado, verde, azul) vão 22% em direção ao branco e a
    /// transparência some pela metade. Sombra e texto escuro ficam como estão.
    /// </summary>
    public static Color ReadableColor(Color color)
    {
        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255;
        if (luminance < 0.35 || color.A < 60)
            return color;
        const float k = 0.22f;
        int Lift(int v) => (int)Math.Round(v + (255 - v) * k);
        var alpha = color.A == 255 ? 255 : (int)Math.Round(color.A + (255 - color.A) * 0.5);
        return Color.FromArgb(alpha, Lift(color.R), Lift(color.G), Lift(color.B));
    }

    public static Font Font(float px, Weight weight = Weight.Regular)
    {
        weight = ReadableWeight(px, weight);
        px = ReadablePx(px);
        var f = Fonts.Value;
        // O Semibold do Segoe UI em 13 px ou menos fica bem mais leve que o 600 da Inter: nesses tamanhos vai em negrito.
        if (weight == Weight.Semibold && px <= 14.5f && f.Regular == "Segoe UI")
            weight = Weight.Bold;
        var (family, style) = weight switch
        {
            Weight.Semibold => (f.Semibold, f.SemiboldStyle),
            Weight.Bold => (f.Bold, FontStyle.Bold),
            Weight.ExtraBold => (f.ExtraBold, f.ExtraBoldStyle),
            _ => (f.Regular, FontStyle.Regular),
        };
        return new Font(family, px, style, GraphicsUnit.Pixel);
    }

    /// <summary>Altura da caixa de linha do canvas para um tamanho de fonte.</summary>
    public static float Line(float px) => px * LineFactor;

    private static StringFormat Format(Align align, bool wrap = false)
    {
        var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.Alignment = align switch { Align.Center => StringAlignment.Center, Align.Right => StringAlignment.Far, _ => StringAlignment.Near };
        format.LineAlignment = StringAlignment.Near;
        format.Trimming = wrap ? StringTrimming.EllipsisWord : StringTrimming.EllipsisCharacter;
        format.FormatFlags = (format.FormatFlags | StringFormatFlags.MeasureTrailingSpaces) & ~StringFormatFlags.NoClip;
        if (!wrap)
            format.FormatFlags |= StringFormatFlags.NoWrap;
        return format;
    }

    /// <summary>
    /// Uma linha de texto cuja caixa de linha (como no CSS) começa em <paramref name="y"/>, cortada com reticências se
    /// passar de <paramref name="width"/>. <paramref name="tracking"/> é o letter-spacing em em.
    /// </summary>
    public void Text(string text, float x, float y, float width, float px, Weight weight, Color color, Align align = Align.Left,
        float tracking = 0, float? lineHeight = null)
    {
        if (string.IsNullOrEmpty(text) || width <= 1)
            return;
        color = ReadableColor(color);
        using var font = Font(px, weight);
        var box = lineHeight ?? Line(px);
        var gdi = font.GetHeight(G);
        var top = y + (box - gdi) / 2;
        if (tracking != 0)
        {
            if (!TrackedText(text, font, x, top, width, color, align, tracking * px))
                Text(text, x, y, width, px, weight, color, align, 0, lineHeight);
            return;
        }
        using var brush = new SolidBrush(color);
        using var format = Format(align);
        G.DrawString(text, font, brush, new RectangleF(x, top, width, gdi + 2), format);
    }

    /// <summary>Texto com letter-spacing: desenha letra por letra (o GDI+ não tem espaçamento).</summary>
    private bool TrackedText(string text, Font font, float x, float top, float width, Color color, Align align, float spacing)
    {
        using var format = Format(Align.Left);
        var widths = text.Select(c => G.MeasureString(c.ToString(), font, PointF.Empty, format).Width).ToArray();
        var total = widths.Sum() + spacing * Math.Max(0, text.Length - 1);
        if (total > width)
            return false;
        var cursor = align switch { Align.Center => x + (width - total) / 2, Align.Right => x + width - total, _ => x };
        using var brush = new SolidBrush(color);
        for (var i = 0; i < text.Length; i++)
        {
            G.DrawString(text[i].ToString(), font, brush, cursor, top, format);
            cursor += widths[i] + spacing;
        }
        return true;
    }

    /// <summary>Texto com sombra (título em cima de capa).</summary>
    public void ShadowText(string text, float x, float y, float width, float px, Weight weight, Color color, Align align = Align.Left,
        float tracking = 0, float? lineHeight = null)
    {
        for (var i = 3; i >= 1; i--)
            Text(text, x, y + 2, width + i, px, weight, Color.FromArgb(40, 0, 0, 0), align, tracking, lineHeight);
        Text(text, x, y, width, px, weight, color, align, tracking, lineHeight);
    }

    /// <summary>Texto que quebra em até <paramref name="maxLines"/> linhas, com reticências no fim; devolve as linhas usadas.</summary>
    public int Paragraph(string text, float x, float y, float width, float px, Weight weight, Color color, Align align = Align.Center,
        int maxLines = 3, float lineHeight = 0)
    {
        if (string.IsNullOrEmpty(text) || width <= 1)
            return 0;
        using var font = Font(px, weight);
        var line = lineHeight > 0 ? lineHeight : Line(px);
        var lines = WrapLines(text, font, width, maxLines);
        using var brush = new SolidBrush(ReadableColor(color));
        using var format = Format(align);
        var gdi = font.GetHeight(G);
        for (var i = 0; i < lines.Count; i++)
            G.DrawString(lines[i], font, brush, new RectangleF(x, y + i * line + (line - gdi) / 2, width, gdi + 2), format);
        return lines.Count;
    }

    /// <summary>Quantas linhas o texto ocupa (até <paramref name="maxLines"/>).</summary>
    public int CountLines(string text, float width, float px, Weight weight, int maxLines = 3)
    {
        using var font = Font(px, weight);
        return WrapLines(text, font, width, maxLines).Count;
    }

    private List<string> WrapLines(string text, Font font, float width, int maxLines)
    {
        using var format = Format(Align.Left);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = "";
        for (var i = 0; i < words.Length; i++)
        {
            var attempt = current.Length == 0 ? words[i] : current + " " + words[i];
            if (current.Length > 0 && G.MeasureString(attempt, font, PointF.Empty, format).Width > width)
            {
                if (lines.Count == maxLines - 1)
                {
                    // Última linha: o resto vai junto e as reticências do desenho cortam.
                    current = string.Join(' ', [current, .. words[i..]]);
                    break;
                }
                lines.Add(current);
                current = words[i];
            }
            else
            {
                current = attempt;
            }
        }
        if (current.Length > 0)
            lines.Add(current);
        return lines;
    }

    /// <summary>Distância do topo da caixa de linha (do canvas) até a linha de base do texto.</summary>
    public float Baseline(float px, Weight weight)
    {
        using var font = Font(px, weight);
        var family = font.FontFamily;
        var em = family.GetEmHeight(font.Style);
        var ascent = family.GetCellAscent(font.Style) * px / em;
        return (Line(px) - font.GetHeight(G)) / 2 + ascent;
    }

    /// <summary>Topo da caixa de um texto de <paramref name="px"/> alinhado pela base com outro que começa em <paramref name="otherTop"/> (align-items: baseline).</summary>
    public float BaselineTop(float otherTop, float otherPx, Weight otherWeight, float px, Weight weight) =>
        otherTop + Baseline(otherPx, otherWeight) - Baseline(px, weight);

    public float MeasureWidth(string text, float px, Weight weight = Weight.Regular, float tracking = 0)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        using var font = Font(px, weight);
        using var format = Format(Align.Left);
        if (tracking == 0)
            return G.MeasureString(text, font, PointF.Empty, format).Width;
        return text.Sum(c => G.MeasureString(c.ToString(), font, PointF.Empty, format).Width) + tracking * px * (text.Length - 1);
    }

    /// <summary>
    /// Uma linha feita de pedaços com estilos diferentes, alinhados pela base. <paramref name="y"/> é o topo da caixa
    /// de linha do maior pedaço. Os últimos pedaços somem (com reticências no que sobra) se não couber.
    /// </summary>
    public float Runs(float x, float y, float width, Align align, params Run[] runs)
    {
        if (runs.Length == 0)
            return 0;
        var widths = runs.Select(r => r.Mono ? MeasureMono(r.Text, r.Px, r.Weight) : MeasureWidth(r.Text, r.Px, r.Weight)).ToArray();
        var total = widths.Sum();
        var start = align switch { Align.Center => x + (width - total) / 2, Align.Right => x + width - total, _ => x };
        start = Math.Max(start, x);
        var big = runs.MaxBy(r => r.Px);
        // Base comum: a da maior fonte dentro da caixa dela.
        var baseline = y + Baseline(big.Px, big.Weight);
        var cursor = start;
        for (var i = 0; i < runs.Length; i++)
        {
            var r = runs[i];
            var room = x + width - cursor;
            if (room <= 4)
                break;
            var top = baseline - Baseline(r.Px, r.Weight);
            if (r.Mono)
                Mono(r.Text, cursor, top, Math.Min(room, widths[i] + 1), r.Px, r.Color, Align.Left, r.Weight);
            else
                Text(r.Text, cursor, top, Math.Min(room, widths[i] + 1), r.Px, r.Weight, r.Color);
            cursor += widths[i];
        }
        return total;
    }



    // ---------- Texto monoespaçado (logs, números, imagens) ----------

    private static readonly Lazy<string> MonoFamily = new(() =>
    {
        try
        {
            using var installed = new InstalledFontCollection();
            var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in new[] { "JetBrains Mono", "Cascadia Mono", "Cascadia Code", "Consolas" })
                if (names.Contains(name))
                    return name;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException)
        {
        }
        return "Consolas";
    });

    /// <summary>Fonte monoespaçada de verdade: só para as linhas de log.</summary>
    public static Font CodeFont(float px, Weight weight = Weight.Regular)
    {
        px = ReadablePx(px);
        var bold = ReadableWeight(px, weight) >= Weight.Semibold;
        return new Font(MonoFamily.Value, px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }

    /// <summary>
    /// Números, nomes de imagem e tamanhos. Antes eram monoespaçados; no painel a mono fina ficava difícil de ler, então
    /// agora saem na fonte normal em semibold (como os números da Steam). Só o log continua mono (<see cref="Code"/>).
    /// </summary>
    public static Font MonoFont(float px, Weight weight = Weight.Regular) => Font(px, weight < Weight.Semibold ? Weight.Semibold : weight);

    /// <summary>Uma linha de número ou nome técnico (fonte normal, semibold), com a mesma caixa de linha do texto.</summary>
    public void Mono(string text, float x, float y, float width, float px, Color color, Align align = Align.Left, Weight weight = Weight.Regular,
        float? lineHeight = null) => Draw(MonoFont(px, weight), text, x, y, width, px, color, align, lineHeight);

    public float MeasureMono(string text, float px, Weight weight = Weight.Regular) => Measure(MonoFont(px, weight), text);

    /// <summary>Uma linha de log, monoespaçada.</summary>
    public void Code(string text, float x, float y, float width, float px, Color color, float? lineHeight = null) =>
        Draw(CodeFont(px), text, x, y, width, px, color, Align.Left, lineHeight);

    public float MeasureCode(string text, float px) => Measure(CodeFont(px), text);

    private void Draw(Font font, string text, float x, float y, float width, float px, Color color, Align align, float? lineHeight)
    {
        using (font)
        {
            if (string.IsNullOrEmpty(text) || width <= 1)
                return;
            var box = lineHeight ?? Line(px);
            var gdi = font.GetHeight(G);
            using var brush = new SolidBrush(ReadableColor(color));
            using var format = Format(align);
            G.DrawString(text, font, brush, new RectangleF(x, y + (box - gdi) / 2, width, gdi + 2), format);
        }
    }

    private float Measure(Font font, string text)
    {
        using (font)
        {
            if (string.IsNullOrEmpty(text))
                return 0;
            using var format = Format(Align.Left);
            return G.MeasureString(text, font, PointF.Empty, format).Width;
        }
    }

    /// <summary>Tamanho do rótulo em caixa alta (<see cref="Label"/>).</summary>
    public const float LabelPx = 12;

    /// <summary>Rótulo em caixa alta com espaçamento (12/600, .04em), como o .lbl do canvas.</summary>
    public void Label(string text, float x, float y, float width, Color? color = null, Align align = Align.Left) =>
        Text(text.ToUpperInvariant(), x, y, width, LabelPx, Weight.Semibold, color ?? DockerPalette.Muted, align, 0.04f);

    // ---------- Peças ----------

    public void Dot(PointF center, float diameter, Color color)
    {
        using var brush = new SolidBrush(color);
        G.FillEllipse(brush, center.X - diameter / 2, center.Y - diameter / 2, diameter, diameter);
    }

    /// <summary>Bolinha de status com o anel suave em volta (box-shadow 0 0 0 3px), como na lista de containers.</summary>
    public void RingDot(PointF center, float diameter, Color color, float ring = 3, int ringAlpha = 50)
    {
        Dot(center, diameter + ring * 2, Color.FromArgb(ringAlpha, color));
        Dot(center, diameter, color);
    }

    /// <summary>Barra com trilho #0a1e38 e o preenchimento em degradê horizontal.</summary>
    public void Bar(RectangleF rect, double value, Color from, Color to, float radius = 3)
    {
        Fill(rect, DockerPalette.Track, radius);
        var filled = rect with { Width = (float)(rect.Width * Math.Clamp(value, 0, 1)) };
        if (filled.Width < 1)
            return;
        using var path = RoundedRect(filled, Math.Min(radius, filled.Width / 2));
        Gradient(filled, 90, path, (from, 0), (to, 1));
    }

    /// <summary>Barra dividida em partes (disco: imagens, volumes, cache, containers), com o canto arredondado na ponta.</summary>
    public void StackBar(RectangleF rect, IReadOnlyList<(double Value, Color Color)> parts, float radius = 4)
    {
        using var path = RoundedRect(rect, radius);
        var state = G.Save();
        G.SetClip(path, CombineMode.Intersect);
        Fill(rect, DockerPalette.Track);
        var total = parts.Sum(p => Math.Max(0, p.Value));
        var x = rect.X;
        if (total > 0)
            foreach (var (value, color) in parts)
            {
                var w = (float)(rect.Width * Math.Max(0, value) / total);
                Fill(new RectangleF(x, rect.Y, w + 0.5f, rect.Height), color);
                x += w;
            }
        G.Restore(state);
    }

    /// <summary>Gráfico de linha com a área embaixo (CPU nos últimos minutos). Valores de 0 a <paramref name="max"/>.</summary>
    public void Sparkline(RectangleF rect, IReadOnlyList<double> values, double max, Color line, Color fill)
    {
        if (values.Count < 2 || rect.Width < 4 || rect.Height < 4)
        {
            using var pen = new Pen(Color.FromArgb(60, line), 1.5f) { DashStyle = DashStyle.Dash };
            G.DrawLine(pen, rect.X, rect.Bottom - 2, rect.Right, rect.Bottom - 2);
            return;
        }
        // Escala com folga: um pico de 10% não deve parecer 100%.
        var top = Math.Max(max, values.Max() * 1.15);
        var points = values.Select((v, i) => new PointF(
            rect.X + rect.Width * i / (values.Count - 1),
            rect.Bottom - 2 - (float)(Math.Clamp(v / top, 0, 1) * (rect.Height - 4)))).ToArray();
        using (var area = new GraphicsPath())
        {
            area.AddLines(points);
            area.AddLine(points[^1], new PointF(rect.Right, rect.Bottom));
            area.AddLine(new PointF(rect.Right, rect.Bottom), new PointF(rect.X, rect.Bottom));
            area.CloseFigure();
            using var brush = new SolidBrush(fill);
            G.FillPath(brush, area);
        }
        using var stroke = new Pen(line, 2) { LineJoin = LineJoin.Round };
        G.DrawLines(stroke, points);
    }

    /// <summary>
    /// Botão arredondado com o texto centrado, registrado como área de toque. Enquanto o dedo segura um botão de toque
    /// longo, ele enche da esquerda para a direita com o progresso.
    /// </summary>
    public RectangleF Button(RectangleF rect, string text, ButtonStyle style, Func<Task>? tap, Func<Task>? hold = null, string? holdHint = null,
        float px = 13, float radius = 6, Action<RectangleF>? icon = null)
    {
        using (var path = RoundedRect(rect, radius))
        {
            switch (style)
            {
                case ButtonStyle.Primary:
                    Fill(rect, DockerPalette.AccentDark, radius);
                    break;
                case ButtonStyle.Go:
                    Gradient(rect, 160, path, (DockerPalette.GreenDark, 0), (DockerPalette.GreenDeep, 1));
                    break;
                case ButtonStyle.Danger:
                    Fill(rect, DockerPalette.Alpha(DockerPalette.Bad, 0.2), radius);
                    break;
                default:
                    Fill(rect, DockerPalette.ButtonFill, radius);
                    break;
            }
            if (hold is not null && Pressed is { } p && rect.Contains(p.At))
            {
                // Segurando: enche da esquerda para a direita com cor forte (vermelho nas ações que param ou apagam)
                // e o rótulo vira "Segure…" (ou "Solte" quando completa).
                var progress = Math.Clamp(p.Progress, 0, 1);
                var fill = IsDestructive(text, style) ? DockerPalette.Bad : DockerPalette.Accent;
                var state = G.Save();
                G.SetClip(path, CombineMode.Intersect);
                Fill(rect, Color.FromArgb(255, 14, 20, 32));
                Fill(rect with { Width = (float)(rect.Width * progress) }, fill);
                G.Restore(state);
                using var pen = new Pen(fill, 2);
                G.DrawPath(pen, path);
                text = progress >= 1 ? "Solte" : "Segure…";
                icon = null;
            }
            else if (hold is not null && tap is null && icon is null)
                icon = r => HoldIcon(r, IsDestructive(text, style) ? DockerPalette.BadSoft : DockerPalette.Soft);
        }
        var color = style == ButtonStyle.Danger ? DockerPalette.Hex(0xFECACA) : DockerPalette.Text;
        if (Pressed is { } held && hold is not null && rect.Contains(held.At))
            color = Color.White;
        if (icon is null)
            Text(text, rect.X + 4, rect.Y + (rect.Height - Line(px)) / 2, rect.Width - 8, px, Weight.Semibold, color, Align.Center);
        else
        {
            var iconSize = px + 3;
            var textWidth = MeasureWidth(text, px, Weight.Semibold);
            var x = rect.X + (rect.Width - iconSize - 7 - textWidth) / 2;
            icon(new RectangleF(x, rect.Y + (rect.Height - iconSize) / 2, iconSize, iconSize));
            Text(text, x + iconSize + 7, rect.Y + (rect.Height - Line(px)) / 2, textWidth + 4, px, Weight.Semibold, color);
        }
        Area(rect, tap, hold, holdHint);
        return rect;
    }

    /// <summary>Ações de toque longo que param ou apagam: enchem de vermelho.</summary>
    private static bool IsDestructive(string text, ButtonStyle style) =>
        style == ButtonStyle.Danger || text is "Parar" or "Derrubar" or "Limpar";

    /// <summary>
    /// Ícone de "segure": um relógio (anel com ponteiros e a ponta aberta), ao lado do rótulo dos botões que só agem
    /// segurando e no canto dos tiles com toque longo.
    /// </summary>
    public void HoldIcon(RectangleF r, Color color)
    {
        var s = Math.Min(r.Width, r.Height);
        var box = new RectangleF(r.X + (r.Width - s) / 2 + 1, r.Y + (r.Height - s) / 2 + 1, s - 2, s - 2);
        using var pen = new Pen(color, Math.Max(1.6f, s / 9)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        G.DrawArc(pen, box, -60, 300);
        var c = new PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
        G.DrawLine(pen, c, new PointF(c.X, box.Y + box.Height * 0.22f));
        G.DrawLine(pen, c, new PointF(c.X + box.Width * 0.22f, c.Y));
    }

    /// <summary>
    /// Toque longo no tile inteiro: uma barra que enche embaixo e uma pílula no meio com o que vai acontecer
    /// ("Segure para parar") e, completo, "Solte".
    /// </summary>
    public void TileHold(double progress, string hint, bool destructive)
    {
        progress = Math.Clamp(progress, 0, 1);
        var fill = destructive ? DockerPalette.Bad : DockerPalette.Accent;
        Fill(new RectangleF(0, 0, Width, Height), Color.FromArgb(110, 0, 0, 0));
        var barH = Compact ? 7f : 10f;
        Fill(new RectangleF(0, Height - barH, Width, barH), Color.FromArgb(90, 255, 255, 255));
        Fill(new RectangleF(0, Height - barH, (float)(Width * progress), barH), fill);
        var text = progress >= 1 ? "Solte" : hint;
        var px = Compact ? 13f : 16f;
        var lines = Compact ? CountLines(text, Width - 12, px, Weight.Bold, 2) : 1;
        var tw = Compact ? Width - 8 : Math.Min(MeasureWidth(text, px, Weight.Bold) + 28, Width - 16);
        var th = lines * Line(px) + (Compact ? 8 : 14);
        var pill = new RectangleF((Width - tw) / 2, (Height - barH - th) / 2, tw, th);
        Fill(pill, Color.FromArgb(240, fill.R * 2 / 3, fill.G * 2 / 3, fill.B * 2 / 3), Compact ? 8 : th / 2);
        Paragraph(text, pill.X + 4, pill.Y + (pill.Height - lines * Line(px)) / 2, pill.Width - 8, px, Weight.Bold, Color.White, Align.Center, 2);
    }

    /// <summary>Botão quadrado arredondado com o degradê do tile (fechar, setas de página).</summary>
    public void SoftButton(RectangleF rect, float radius = 10)
    {
        using var path = RoundedRect(rect, radius);
        Gradient(rect, 160, path, (DockerPalette.TileTop, 0), (DockerPalette.TileMiddle, 1));
    }

    /// <summary>Card arredondado da tela cheia, como o .tile do canvas: degradê, linha clara no topo e a sombra.</summary>
    public void Card(RectangleF rect, float radius, TileStyle style = TileStyle.Normal, Color? glow = null)
    {
        Shadow(rect, radius, 2, 6, Color.FromArgb(77, 0, 0, 0));
        using var path = RoundedRect(rect, radius);
        FillBackground(rect, style, path);
        if (glow is { } g)
            Gradient(rect, 90, path, (DockerPalette.Alpha(g, 0.24), 0), (DockerPalette.Alpha(g, 0), 0.7f));
        var state = G.Save();
        G.SetClip(path, CombineMode.Intersect);
        using (var shine = new SolidBrush(Color.FromArgb(18, 255, 255, 255)))
            G.FillRectangle(shine, rect.X, rect.Y, rect.Width, 1);
        G.Restore(state);
    }

    /// <summary>Pílula de filtro ou de projeto (altura 34, raio 8, texto 12/600), opcionalmente com a bolinha.</summary>
    public const float ChipPx = 15;

    public RectangleF Chip(float x, float y, string text, bool active, Color? dot = null, string? extra = null, float height = 38)
    {
        const float px = ChipPx;
        var w = 24 + MeasureWidth(text, px, Weight.Semibold) + (dot is null ? 0 : 14) + (extra is null ? 0 : 6 + MeasureMono(extra, px));
        var rect = new RectangleF(x, y, w, height);
        Fill(rect, active ? DockerPalette.AccentDark : Color.FromArgb(20, 255, 255, 255), 8);
        var cx = x + 12;
        if (dot is { } d)
        {
            Dot(new PointF(cx + 4, y + height / 2), 8, d);
            cx += 14;
        }
        var tw = MeasureWidth(text, px, Weight.Semibold);
        Text(text, cx, y + (height - Line(px)) / 2, tw + 2, px, Weight.Semibold, DockerPalette.Text);
        if (extra is not null)
            Mono(extra, cx + tw + 6, y + (height - Line(px)) / 2, MeasureMono(extra, px) + 2, px, DockerPalette.Hex(0xC9D8EA));
        return rect;
    }

    // ---------- Ícones (traço, como os svg do canvas) ----------

    private Pen IconPen(Color color, float k, float stroke) =>
        new(color, stroke * k) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };

    /// <summary>Cubo (svg "M12 2.5 20.5 7v10L12 21.5 3.5 17V7z M3.5 7 12 11.5 20.5 7M12 11.5v10").</summary>
    public void CubeIcon(RectangleF r, Color color, float stroke = 1.6f)
    {
        var k = r.Width / 24;
        PointF P(float x, float y) => new(r.X + x * k, r.Y + y * k);
        using var pen = IconPen(color, k, stroke);
        G.DrawPolygon(pen, [P(12, 2.5f), P(20.5f, 7), P(20.5f, 17), P(12, 21.5f), P(3.5f, 17), P(3.5f, 7)]);
        G.DrawLines(pen, [P(3.5f, 7), P(12, 11.5f), P(20.5f, 7)]);
        G.DrawLine(pen, P(12, 11.5f), P(12, 21.5f));
    }

    /// <summary>Seta para baixo (download) ou para cima (upload).</summary>
    public void ArrowIcon(RectangleF r, Color color, bool down, float stroke = 2.4f)
    {
        var k = r.Width / 24;
        PointF P(float x, float y) => new(r.X + x * k, r.Y + y * k);
        using var pen = IconPen(color, k, stroke);
        if (down)
        {
            G.DrawLine(pen, P(12, 4), P(12, 20));
            G.DrawLines(pen, [P(5, 13), P(12, 20), P(19, 13)]);
        }
        else
        {
            G.DrawLine(pen, P(12, 20), P(12, 4));
            G.DrawLines(pen, [P(5, 11), P(12, 4), P(19, 11)]);
        }
    }

    public void PlayIcon(RectangleF r, Color color)
    {
        var k = r.Width / 24;
        using var brush = new SolidBrush(color);
        G.FillPolygon(brush, [new PointF(r.X + 7 * k, r.Y + 4 * k), new PointF(r.X + 7 * k, r.Y + 20 * k), new PointF(r.X + 20 * k, r.Y + 12 * k)]);
    }

    public void StopIcon(RectangleF r, Color color)
    {
        var k = r.Width / 24;
        Fill(new RectangleF(r.X + 6 * k, r.Y + 6 * k, 12 * k, 12 * k), color, 1.5f * k);
    }

    public void PauseIcon(RectangleF r, Color color)
    {
        var k = r.Width / 24;
        Fill(new RectangleF(r.X + 7 * k, r.Y + 5 * k, 3 * k, 14 * k), color);
        Fill(new RectangleF(r.X + 14 * k, r.Y + 5 * k, 3 * k, 14 * k), color);
    }

    /// <summary>Seta circular de reiniciar (svg "M20 12a8 8 0 1 1-2.3-5.6M20 4v5h-5").</summary>
    public void RestartIcon(RectangleF r, Color color, float stroke = 2.2f)
    {
        var k = r.Width / 24;
        PointF P(float x, float y) => new(r.X + x * k, r.Y + y * k);
        using var pen = IconPen(color, k, stroke);
        G.DrawArc(pen, r.X + 4 * k, r.Y + 4 * k, 16 * k, 16 * k, 0, 315);
        G.DrawLines(pen, [P(20, 4), P(20, 9), P(15, 9)]);
    }

    /// <summary>Visto (tudo saudável).</summary>
    public void CheckIcon(RectangleF r, Color color, float stroke = 2.6f)
    {
        var k = r.Width / 24;
        PointF P(float x, float y) => new(r.X + x * k, r.Y + y * k);
        using var pen = IconPen(color, k, stroke);
        G.DrawLines(pen, [P(5, 12.5f), P(10, 17.5f), P(19, 7)]);
    }

    /// <summary>Lixeira (limpar disco).</summary>
    public void TrashIcon(RectangleF r, Color color, float stroke = 2f)
    {
        var k = r.Width / 24;
        PointF P(float x, float y) => new(r.X + x * k, r.Y + y * k);
        using var pen = IconPen(color, k, stroke);
        G.DrawLine(pen, P(4, 7), P(20, 7));
        G.DrawLines(pen, [P(9, 7), P(9, 4), P(15, 4), P(15, 7)]);
        G.DrawLines(pen, [P(6, 7), P(7, 20), P(17, 20), P(18, 7)]);
    }

    /// <summary>Sombra de caixa (box-shadow) aproximada com camadas: deslocamento em y, desfoque e cor.</summary>
    public void Shadow(RectangleF rect, float radius, float offsetY, float blur, Color color, bool ellipse = false)
    {
        var steps = Math.Max(2, (int)Math.Ceiling(blur / 1.5f));
        for (var i = steps; i >= 1; i--)
        {
            var grow = blur / 2 * i / steps;
            var r = RectangleF.Inflate(rect with { Y = rect.Y + offsetY }, grow - blur / 4, grow - blur / 4);
            using var brush = new SolidBrush(Color.FromArgb(Math.Max(1, color.A / (steps + 1)), color));
            if (ellipse)
            {
                G.FillEllipse(brush, r);
            }
            else
            {
                using var path = RoundedRect(r, radius + grow);
                G.FillPath(brush, path);
            }
        }
    }

    /// <summary>Seta para baixo (svg "M6 9l6 6 6-6", traço 2.2).</summary>
    public void Chevron(RectangleF rect, Color color, float stroke = 2.2f)
    {
        var k = rect.Width / 24;
        using var pen = new Pen(color, stroke * k) { StartCap = LineCap.Flat, EndCap = LineCap.Flat, LineJoin = LineJoin.Miter };
        G.DrawLines(pen, [new PointF(rect.X + 6 * k, rect.Y + 9 * k), new PointF(rect.X + 12 * k, rect.Y + 15 * k), new PointF(rect.X + 18 * k, rect.Y + 9 * k)]);
    }


    // ---------- Tela cheia ----------

    public const float HeaderHeight = 60;

    /// <summary>
    /// Cabeçalho da tela cheia: faixa lg(#10202f, #142b41) de 60 px com a linha clara embaixo, o botão de fechar de
    /// 44x44 (seta para baixo) em 20,8, o título 20/700 e o subtítulo logo depois (pedaços coloridos).
    /// </summary>
    public void Header(string title, params Run[] subtitle) => Header(title, 330, subtitle);

    /// <summary>Cabeçalho com <paramref name="rightReserve"/> px livres à direita (botões, filtros, paginação).</summary>
    public void Header(string title, float rightReserve, params Run[] subtitle)
    {
        var rect = new RectangleF(0, 0, Width, HeaderHeight);
        Gradient(rect, 180, null, (DockerPalette.Header, 0), (DockerPalette.HeaderBottom, 1));
        using (var line = new SolidBrush(Color.FromArgb(20, 255, 255, 255)))
            G.FillRectangle(line, 0, HeaderHeight, Width, 1);
        var button = CloseButtonRect();
        SoftButton(button);
        Chevron(new RectangleF(button.X + 12, button.Y + 12, 20, 20), DockerPalette.Text);
        var titleX = button.Right + 14;
        var titleWidth = Math.Min(MeasureWidth(title, 22, Weight.Bold), Width - titleX - rightReserve - 20);
        Text(title, titleX, (HeaderHeight - Line(22)) / 2, titleWidth + 4, 22, Weight.Bold, DockerPalette.Text);
        if (subtitle.Length > 0)
        {
            var big = subtitle.Max(r => r.Px);
            Runs(titleX + titleWidth + 14, (HeaderHeight - Line(big)) / 2, Width - titleX - titleWidth - 14 - rightReserve, Align.Left, subtitle);
        }
    }

    public static RectangleF CloseButtonRect() => new(20, 8, 44, 44);

    /// <summary>As setas de página do cabeçalho: anterior e próxima, 52x44 no canto direito.</summary>
    public static (RectangleF Prev, RectangleF Next) PagerButtons(float width)
    {
        var next = new RectangleF(width - 20 - 52, 8, 52, 44);
        var prev = new RectangleF(next.X - 12 - 52 - 12 - PagerLabelWidth, 8, 52, 44);
        return (prev, next);
    }

    private const float PagerLabelWidth = 112;

    /// <summary>
    /// Paginação no canto direito do cabeçalho: seta para a página anterior, "1 de 2" com as bolinhas embaixo e seta
    /// para a próxima. Na primeira ou na última página a seta daquele lado fica apagada.
    /// </summary>
    public void Pager(int page, int pages)
    {
        if (pages <= 1)
            return;
        var (prev, next) = PagerButtons(Width);
        PagerArrow(prev, left: true, enabled: page > 0);
        PagerArrow(next, left: false, enabled: page < pages - 1);
        var labelX = prev.Right + 12;
        var shownDots = Math.Min(pages, 7);
        var hasDots = shownDots > 1;
        var labelY = hasDots ? 10f : (HeaderHeight - Line(15)) / 2;
        Text($"Página {page + 1} de {pages}", labelX, labelY, PagerLabelWidth, 15, Weight.Semibold, DockerPalette.Text, Align.Center);
        if (!hasDots)
            return;
        var first = Math.Clamp(page - shownDots / 2, 0, pages - shownDots);
        var dotsWidth = shownDots * 7 + (shownDots - 1) * 7;
        var dotsLeft = labelX + (PagerLabelWidth - dotsWidth) / 2;
        for (var i = 0; i < shownDots; i++)
        {
            var center = new PointF(dotsLeft + i * 14 + 3.5f, 44);
            if (first + i == page)
                Dot(center, 7, DockerPalette.Accent);
            else
                Dot(center, 7, Color.FromArgb(90, 255, 255, 255));
        }
    }

    private void PagerArrow(RectangleF rect, bool left, bool enabled)
    {
        var state = G.Save();
        if (!enabled)
        {
            using var path = RoundedRect(rect, 10);
            using var dim = new SolidBrush(Color.FromArgb(26, 255, 255, 255));
            G.FillPath(dim, path);
        }
        else
            SoftButton(rect);
        var color = enabled ? DockerPalette.Text : Color.FromArgb(70, DockerPalette.Text);
        var k = 22f / 24;
        var cx = rect.X + (rect.Width - 22) / 2;
        var cy = rect.Y + (rect.Height - 22) / 2;
        using var pen = new Pen(color, 2.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        PointF P(float x, float y) => new(cx + x * k, cy + y * k);
        if (left)
            G.DrawLines(pen, [P(15, 5), P(8, 12), P(15, 19)]);
        else
            G.DrawLines(pen, [P(9, 5), P(16, 12), P(9, 19)]);
        G.Restore(state);
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
using System.Drawing;
using OpenWigiDash.DockerPlugin.Client;

namespace OpenWigiDash.DockerPlugin.Rendering;

/// <summary>Cores do canvas aprovado: azul Docker escuro, tiles azul-marinho e os tons de status.</summary>
public static class DockerPalette
{
    // Fundo da tela cheia: linear-gradient(165deg, #0a1628, #0d2442 45%, #10305a 70%, #0c2240).
    public static readonly Color ScreenTop = Hex(0x0A1628);
    public static readonly Color ScreenUpper = Hex(0x0D2442);
    public static readonly Color ScreenMiddle = Hex(0x10305A);
    public static readonly Color ScreenBottom = Hex(0x0C2240);

    // Tile: linear-gradient(160deg, #18406e, #133663 50%, #0f2b50).
    public static readonly Color TileTop = Hex(0x18406E);
    public static readonly Color TileMiddle = Hex(0x133663);
    public static readonly Color TileBottom = Hex(0x0F2B50);

    // Destaque (Engine, host atual, filtro escolhido): linear-gradient(160deg, #1f6fc4, #1756a3).
    public static readonly Color ActiveTop = Hex(0x1F6FC4);
    public static readonly Color ActiveBottom = Hex(0x1756A3);

    // Tile de logs: linear-gradient(160deg, #0f2442, #0b1d36); área do log na tela cheia: #071225.
    public static readonly Color LogsTop = Hex(0x0F2442);
    public static readonly Color LogsBottom = Hex(0x0B1D36);
    public static readonly Color LogArea = Hex(0x071225);

    // Card parado: linear-gradient(160deg, #142c4c, #102440).
    public static readonly Color IdleTop = Hex(0x142C4C);
    public static readonly Color IdleBottom = Hex(0x102440);

    public static readonly Color Header = Hex(0x081426);
    public static readonly Color HeaderBottom = Hex(0x0C1F3A);

    public static readonly Color Text = Hex(0xE8EEF6);
    public static readonly Color Muted = Hex(0xC8D6E8);
    public static readonly Color MonoMuted = Hex(0xBFD0E4);
    public static readonly Color Soft = Hex(0xDBE8F8);
    public static readonly Color Time = Hex(0xA3B6CE);
    public static readonly Color LogText = Hex(0xD5E0EE);

    public static readonly Color Up = Hex(0x4ADE80);
    public static readonly Color Bad = Hex(0xF87171);
    public static readonly Color BadSoft = Hex(0xFCA5A5);
    public static readonly Color Warn = Hex(0xFBBF24);
    public static readonly Color Off = Hex(0x94A3B8);
    public static readonly Color OffDot = Hex(0x64748B);
    public static readonly Color Info = Hex(0x7CC4FA);
    public static readonly Color Accent = Hex(0x3AA7F5);
    public static readonly Color AccentDark = Hex(0x1F6FC4);
    public static readonly Color Purple = Hex(0xA78BFA);
    public static readonly Color PurpleDark = Hex(0x7C5CF0);
    public static readonly Color GreenDark = Hex(0x22A35A);
    public static readonly Color GreenDeep = Hex(0x1A8448);
    public static readonly Color RedDark = Hex(0xE04848);
    public static readonly Color Track = Hex(0x0A1E38);
    public static readonly Color Slate = Hex(0x64748B);

    /// <summary>Fundo dos botões comuns: rgba(255,255,255,.09).</summary>
    public static readonly Color ButtonFill = Color.FromArgb(23, 255, 255, 255);

    public static Color Dot(Container c) => c switch
    {
        { HasProblem: true } => Bad,
        { State: RunState.Running, Health: Health.Starting } => Warn,
        { State: RunState.Paused or RunState.Created } => Warn,
        { IsRunning: true } => Up,
        _ => OffDot,
    };

    /// <summary>Cor do texto de estado (cinza mais claro para parado, para ler no fundo escuro).</summary>
    public static Color StatusText(Container c) => Dot(c) == OffDot ? Off : Dot(c);

    public static Color Level(LogLevel level) => level switch
    {
        LogLevel.Error => Bad,
        LogLevel.Warn => Warn,
        _ => Info,
    };

    public static Color Alpha(Color c, double alpha) => Color.FromArgb((int)Math.Round(Math.Clamp(alpha, 0, 1) * 255), c);

    public static Color Hex(int rgb) => Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
}

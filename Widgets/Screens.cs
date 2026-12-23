using System.Drawing;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Rendering;

namespace OpenWigiDash.DockerPlugin.Widgets;

public enum ContainerFilter
{
    All,
    Running,
    Problem,
    Stopped,
}

/// <summary>Tela cheia de containers: filtros, cards com Parar/Iniciar, Reiniciar e Logs, 12 por página.</summary>
public sealed class ContainersScreen : Screen
{
    private const int Cols = 3, Rows = 3;

    public ContainerFilter Filter { get; set; }

    public int Page { get; private set; }

    private int _pages = 1;

    internal static IReadOnlyList<Container> Apply(DockerSnapshot s, ContainerFilter filter) => filter switch
    {
        ContainerFilter.Running => s.Ordered.Where(c => c.IsRunning).ToList(),
        ContainerFilter.Problem => s.Ordered.Where(c => c.HasProblem).ToList(),
        ContainerFilter.Stopped => s.Ordered.Where(c => !c.IsRunning).ToList(),
        _ => s.Ordered,
    };

    public override void Draw(TileCanvas c, DockerInstance owner)
    {
        var s = owner.Snapshot;
        c.Header("Containers", 500, Counts(s, 16));
        owner.CloseButton(c);
        Parts.HeaderChips(c,
        [
            ("Todos", Filter == ContainerFilter.All, null, () => SetFilter(ContainerFilter.All)),
            ("Rodando", Filter == ContainerFilter.Running, null, () => SetFilter(ContainerFilter.Running)),
            ("Com problema", Filter == ContainerFilter.Problem, null, () => SetFilter(ContainerFilter.Problem)),
            ("Parados", Filter == ContainerFilter.Stopped, null, () => SetFilter(ContainerFilter.Stopped)),
        ]);
        var list = Apply(s, Filter);
        var per = Cols * Rows;
        _pages = Math.Max(1, (list.Count + per - 1) / per);
        Page = Math.Clamp(Page, 0, _pages - 1);
        if (s.State != DockerState.Ready)
            Parts.Message(c, owner.StateText);
        else if (list.Count == 0)
            Parts.Message(c, Filter switch
            {
                ContainerFilter.Problem => "Nenhum container com problema.",
                ContainerFilter.Stopped => "Nenhum container parado.",
                ContainerFilter.Running => "Nenhum container rodando.",
                _ => "Nenhum container neste host.",
            });
        else
        {
            var cells = Parts.Grid(Parts.Body(c), Cols, Rows, 10);
            foreach (var (k, i) in list.Skip(Page * per).Take(per).Select((k, i) => (k, i)))
                Parts.ContainerCard(c, owner, k, cells[i], big: false, name => owner.OpenScreenAsync(new LogsScreen(name)));
        }
        Parts.Footer(c, Parts.PageText(Page, _pages) + "Segure para parar ou reiniciar");
        return;

        Task SetFilter(ContainerFilter f)
        {
            Filter = f;
            Page = 0;
            owner.Refresh();
            return Task.CompletedTask;
        }
    }

    internal static Run[] Counts(DockerSnapshot s, float px) =>
    [
        new($"{s.Running} rodando", px, Weight.Semibold, DockerPalette.Up),
        .. s.Problems > 0 ? new Run[] { new(" · ", px, Weight.Regular, DockerPalette.Muted), new($"{s.Problems} com problema", px, Weight.Semibold, DockerPalette.Bad) } : [],
        new($" · {s.StoppedCount} parados", px, Weight.Regular, DockerPalette.Muted),
    ];

    public override bool Swipe(TouchKind kind)
    {
        var page = kind switch
        {
            TouchKind.SwipeLeft => Page + 1,
            TouchKind.SwipeRight => Page - 1,
            _ => Page,
        };
        if (page == Page || page < 0 || page >= _pages)
            return false;
        Page = page;
        return true;
    }
}

/// <summary>
/// Tela cheia de logs: os containers à esquerda (toque troca), o log ao vivo à direita com erros destacados, filtros de
/// erro e aviso, pausar, e deslizar para cima para ver linhas mais antigas.
/// </summary>
public sealed class LogsScreen : Screen, IDisposable
{
    private const float LineHeight = 26;

    /// <summary>Texto do log na tela cheia (mono 15, sai com 15,4 px no painel).</summary>
    private const float LogPx = 15;
    private LogTail.Handle? _handle;
    private string? _handleFor;
    private IReadOnlyList<LogLine>? _frozen;

    public LogsScreen(string containerName) => ContainerName = containerName;

    public string ContainerName { get; private set; }

    public LogLevel? Only { get; private set; }

    public bool Paused => _frozen is not null;

    /// <summary>Quantas linhas acima do fim (0 = ao vivo, mostrando as últimas).</summary>
    public int Offset { get; private set; }

    private int _visible = 20;
    private int _available;

    private LogTail? EnsureTail(DockerInstance owner)
    {
        var k = owner.Snapshot.Find(ContainerName);
        if (k is null)
        {
            _handle?.Dispose();
            _handle = null;
            _handleFor = null;
            return null;
        }
        if (_handleFor != k.Id || _handle is null)
        {
            _handle?.Dispose();
            _handle = owner.Session.Logs(k.Id);
            _handleFor = k.Id;
        }
        return _handle.Tail;
    }

    public override void Draw(TileCanvas c, DockerInstance owner)
    {
        var s = owner.Snapshot;
        var tail = EnsureTail(owner);
        var (errors, warnings) = tail?.CountLastHour() ?? (0, 0);
        c.Header("Logs", 470, new Run(ContainerName, 16, Weight.Semibold, DockerPalette.Info, true),
            new Run(Paused ? "  · pausado" : "  · ao vivo", 15, Weight.Semibold, Paused ? DockerPalette.Warn : DockerPalette.Up));
        owner.CloseButton(c);
        Parts.HeaderChips(c,
        [
            ("Tudo", Only is null, null, () => SetOnly(null)),
            ($"Erros {errors}", Only == LogLevel.Error, DockerPalette.Bad, () => SetOnly(LogLevel.Error)),
            ($"Avisos {warnings}", Only == LogLevel.Warn, DockerPalette.Warn, () => SetOnly(LogLevel.Warn)),
            (Paused ? "Continuar" : "Pausar", Paused, null, TogglePause),
        ]);

        var body = Parts.Body(c, 14, 0);
        // Containers à esquerda: com problema e rodando antes, até caber.
        var sources = s.Ordered.Take((int)((body.Height + 6) / 52)).ToList();
        if (sources.All(k => k.Name != ContainerName) && s.Find(ContainerName) is { } current && sources.Count > 0)
            sources[^1] = current;
        for (var i = 0; i < sources.Count; i++)
        {
            var k = sources[i];
            var r = new RectangleF(body.X, body.Y + i * 52, 200, 46);
            var selected = k.Name == ContainerName;
            using (var path = TileCanvas.RoundedRect(r, 9))
                c.FillBackground(r, selected ? TileStyle.Active : TileStyle.Normal, path);
            c.Dot(new PointF(r.X + 16, r.Y + r.Height / 2), 10, DockerPalette.Dot(k));
            c.Text(k.Name, r.X + 30, r.Y + (r.Height - TileCanvas.Line(15)) / 2, r.Width - 40, 15, Weight.Semibold, DockerPalette.Text);
            var name = k.Name;
            c.Area(r, () =>
            {
                Select(name);
                owner.Refresh();
                return Task.CompletedTask;
            });
        }

        var area = new RectangleF(body.X + 200 + 12, body.Y, body.Width - 200 - 12, body.Height);
        c.Fill(area, DockerPalette.LogArea, 12);
        var inner = RectangleF.Inflate(area, -14, -12);
        _visible = Math.Max(1, (int)(inner.Height / LineHeight));
        if (tail is null)
        {
            Parts.Message(c, $"O container {ContainerName} não existe mais neste host.", area);
        }
        else if (!tail.Loaded)
        {
            Parts.Message(c, "Carregando o log...", area);
        }
        else
        {
            var all = _frozen ?? tail.Lines;
            var lines = Only is { } only ? all.Where(l => l.Level == only).ToList() : all;
            _available = lines.Count;
            Offset = Math.Clamp(Offset, 0, Math.Max(0, lines.Count - _visible));
            var shown = lines.Skip(Math.Max(0, lines.Count - _visible - Offset)).Take(_visible).ToList();
            if (shown.Count == 0)
                Parts.Message(c, tail.Error ?? (Only is null ? "O log está vazio." : "Nada com esse filtro no que foi lido."), area);
            var y = inner.Y;
            foreach (var line in shown)
            {
                if (line.Level == LogLevel.Error)
                    c.Fill(new RectangleF(inner.X - 6, y, inner.Width + 12, LineHeight - 2), DockerPalette.Alpha(DockerPalette.Bad, 0.14), 4);
                var time = line.Time == DateTimeOffset.MinValue ? "" : line.Time.ToLocalTime().ToString("HH:mm:ss");
                var x = inner.X;
                if (time.Length > 0)
                {
                    c.Code(time, x, y + 2, c.MeasureCode(time, LogPx) + 2, LogPx, DockerPalette.Time);
                    x += c.MeasureCode(time + "  ", LogPx);
                }
                c.Code(line.Text, x, y + 2, inner.Right - x, LogPx, line.Level switch
                {
                    LogLevel.Error => DockerPalette.BadSoft,
                    LogLevel.Warn => DockerPalette.Hex(0xFCD34D),
                    _ => DockerPalette.LogText,
                });
                y += LineHeight;
            }
            if (Offset > 0)
            {
                var back = new RectangleF(area.Right - 170, area.Bottom - 50, 156, 38);
                c.Button(back, "Voltar ao fim", ButtonStyle.Primary, () =>
                {
                    Offset = 0;
                    owner.Refresh();
                    return Task.CompletedTask;
                }, px: 15, radius: 8);
            }
        }
        Parts.Footer(c, "Toque num container para trocar · deslize para cima para voltar no log");
        return;

        Task SetOnly(LogLevel? level)
        {
            Only = level;
            Offset = 0;
            owner.Refresh();
            return Task.CompletedTask;
        }

        Task TogglePause()
        {
            _frozen = _frozen is null ? tail?.Lines : null;
            owner.Refresh();
            return Task.CompletedTask;
        }
    }

    public void Select(string name)
    {
        if (name == ContainerName)
            return;
        ContainerName = name;
        Offset = 0;
        _frozen = null;
    }

    public override bool Swipe(TouchKind kind)
    {
        switch (kind)
        {
            case TouchKind.SwipeUp when Offset + _visible < _available:
                Offset += Math.Max(1, _visible - 2);
                return true;
            case TouchKind.SwipeDown when Offset > 0:
                Offset = Math.Max(0, Offset - Math.Max(1, _visible - 2));
                return true;
            default:
                return false;
        }
    }

    public override void Closed() => Dispose();

    public void Dispose()
    {
        _handle?.Dispose();
        _handle = null;
        _handleFor = null;
    }
}

/// <summary>Tela cheia de um projeto do Compose: subir, reiniciar e derrubar, os serviços em cards e a troca de projeto.</summary>
public sealed class ComposeScreen(string project, Func<string, Task>? onSwitch = null) : Screen
{
    private const int Cols = 3, Rows = 2;

    public string Project { get; private set; } = project;

    public int Page { get; private set; }

    private int _pages = 1;

    public override void Draw(TileCanvas c, DockerInstance owner)
    {
        var s = owner.Snapshot;
        var p = s.Projects.FirstOrDefault(x => x.Name == Project);
        var dir = p?.WorkingDir is { } d ? ShortPath(d) : null;
        c.Header(Project, 420, p is null
            ? [new Run("não encontrado", 16, Weight.Semibold, DockerPalette.Muted)]
            : [new Run($"{p.Up} de {p.Services.Count} no ar", 16, Weight.Semibold, p.HasProblem ? DockerPalette.Warn : DockerPalette.Up),
               .. dir is null ? Array.Empty<Run>() : [new Run("  " + dir, 14, Weight.Regular, DockerPalette.MonoMuted, true)]]);
        owner.CloseButton(c);

        if (p is not null)
        {
            var name = p.Name;
            float bw = 132, x = c.Width - Parts.ScreenPad - 3 * bw - 16;
            c.Button(new RectangleF(x, 11, bw, 38), "Subir tudo", ButtonStyle.Go,
                () => owner.ActAsync($"Subindo {name}...", $"{name} no ar", () => owner.Session.ComposeAsync(name, "up")),
                px: 15, radius: 9, icon: r => c.PlayIcon(r, Color.White));
            c.Button(new RectangleF(x + bw + 8, 11, bw, 38), "Reiniciar", ButtonStyle.Plain, null,
                () => owner.ActAsync($"Reiniciando {name}...", $"{name} reiniciado", () => owner.Session.ComposeAsync(name, "restart")),
                "Segure para reiniciar tudo", px: 15, radius: 9, icon: r => c.RestartIcon(r, DockerPalette.Text));
            c.Button(new RectangleF(x + 2 * (bw + 8), 11, bw, 38), "Derrubar", ButtonStyle.Danger, null,
                () => owner.ActAsync($"Derrubando {name}...", $"{name} derrubado", () => owner.Session.ComposeAsync(name, "down")),
                "Segure para derrubar (compose down)", px: 15, radius: 9, icon: r => c.StopIcon(r, DockerPalette.Hex(0xFECACA)));
        }

        var body = Parts.Body(c, 16, 18);
        if (p is null)
            Parts.Message(c, $"O projeto {Project} não tem containers neste host. Toque noutro projeto embaixo.", body);
        else
        {
            var per = Cols * Rows;
            _pages = Math.Max(1, (p.Services.Count + per - 1) / per);
            Page = Math.Clamp(Page, 0, _pages - 1);
            var cells = Parts.Grid(body, Cols, Rows, 12);
            foreach (var (k, i) in p.Services.Skip(Page * per).Take(per).Select((k, i) => (k, i)))
                Parts.ContainerCard(c, owner, k, cells[i], big: true, n => owner.OpenScreenAsync(new LogsScreen(n)));
        }

        // Outros projetos embaixo, para trocar.
        var y = c.Height - 52 + 7;
        var label = "Outros projetos:";
        c.Text(label, Parts.ScreenPad, y + (38 - TileCanvas.Line(15)) / 2, 140, 15, Weight.Semibold, DockerPalette.Muted);
        var cx = Parts.ScreenPad + c.MeasureWidth(label, 15, Weight.Semibold) + 10;
        foreach (var other in s.Projects)
        {
            var dot = other.HasProblem ? DockerPalette.Bad : other.Up == other.Services.Count ? DockerPalette.Up
                : other.Up == 0 ? DockerPalette.OffDot : DockerPalette.Warn;
            var w = 24 + 14 + c.MeasureWidth(other.Name, TileCanvas.ChipPx, Weight.Semibold) + 6 + c.MeasureMono($"{other.Up}/{other.Services.Count}", TileCanvas.ChipPx);
            if (cx + w > c.Width - 230)
                break;
            var r = c.Chip(cx, y, other.Name, other.Name == Project, dot, $"{other.Up}/{other.Services.Count}");
            var target = other.Name;
            c.Area(r, async () =>
            {
                Project = target;
                Page = 0;
                if (onSwitch is not null)
                    await onSwitch(target).ConfigureAwait(false);
                owner.Refresh();
            });
            cx = r.Right + 8;
        }
        c.Text((_pages > 1 ? $"Pág. {Page + 1}/{_pages} · " : "") + "Derrubar: segure", c.Width - Parts.ScreenPad - 220,
            y + (38 - TileCanvas.Line(15)) / 2, 220, 15, Weight.Semibold, DockerPalette.Muted, Align.Right);
    }

    private static string ShortPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && path.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            path = "~" + path[home.Length..];
        return path.Replace('\\', '/');
    }

    public override bool Swipe(TouchKind kind)
    {
        var page = kind switch
        {
            TouchKind.SwipeLeft => Page + 1,
            TouchKind.SwipeRight => Page - 1,
            _ => Page,
        };
        if (page == Page || page < 0 || page >= _pages)
            return false;
        Page = page;
        return true;
    }
}

/// <summary>Uma opção da tela de escolher.</summary>
public sealed record Choice(string Key, string Title, string? Detail, Color Dot);

/// <summary>Tela de escolher pelo toque (container, projeto, host), em cards de 3 colunas.</summary>
public sealed class PickScreen(string title, string subtitle, Func<DockerSnapshot, IReadOnlyList<Choice>> choices, Func<Choice, Task> onPick) : Screen
{
    private const int Cols = 3, Rows = 4;
    public int Page { get; private set; }
    private int _pages = 1;

    public override void Draw(TileCanvas c, DockerInstance owner)
    {
        var list = choices(owner.Snapshot);
        c.Header(title, 200, new Run(subtitle, 16, Weight.Semibold, DockerPalette.Muted));
        owner.CloseButton(c);
        if (list.Count == 0)
        {
            Parts.Message(c, owner.IsReady ? "Nada para escolher neste host." : owner.StateText);
            return;
        }
        var per = Cols * Rows;
        _pages = Math.Max(1, (list.Count + per - 1) / per);
        Page = Math.Clamp(Page, 0, _pages - 1);
        var cells = Parts.Grid(Parts.Body(c), Cols, Rows, 10);
        foreach (var (item, i) in list.Skip(Page * per).Take(per).Select((x, i) => (x, i)))
        {
            var r = cells[i];
            c.Card(r, 10);
            c.Dot(new PointF(r.X + 18, r.Y + r.Height / 2), 12, item.Dot);
            var two = item.Detail is null ? TileCanvas.Line(17) : TileCanvas.Line(17) + TileCanvas.Line(14);
            var top = r.Y + (r.Height - two) / 2;
            c.Text(item.Title, r.X + 34, top, r.Width - 46, 17, Weight.Bold, DockerPalette.Text);
            if (item.Detail is { } detail)
                c.Mono(detail, r.X + 34, top + TileCanvas.Line(17), r.Width - 46, 14, DockerPalette.MonoMuted);
            var picked = item;
            c.Area(r, async () =>
            {
                await onPick(picked).ConfigureAwait(false);
                await owner.CloseScreenAsync().ConfigureAwait(false);
                owner.Flash(picked.Title, ok: true, TimeSpan.FromSeconds(1.6));
            });
        }
        Parts.Footer(c, Parts.PageText(Page, _pages) + "Toque para escolher · deslize para baixo para fechar");
    }

    public override bool Swipe(TouchKind kind)
    {
        var page = kind switch
        {
            TouchKind.SwipeLeft => Page + 1,
            TouchKind.SwipeRight => Page - 1,
            _ => Page,
        };
        if (page == Page || page < 0 || page >= _pages)
            return false;
        Page = page;
        return true;
    }

    /// <summary>As opções de container: com problema e rodando antes.</summary>
    public static IReadOnlyList<Choice> Containers(DockerSnapshot s) =>
        s.Ordered.Select(k => new Choice(k.Name, k.Name, k.Image + (k.Ports.Count > 0 ? " " + Words.Ports(k) : ""), DockerPalette.Dot(k))).ToList();

    public static IReadOnlyList<Choice> Projects(DockerSnapshot s) =>
        s.Projects.Select(p => new Choice(p.Name, p.Name, $"{p.Up}/{p.Services.Count} serviços",
            p.HasProblem ? DockerPalette.Bad : p.Up > 0 ? DockerPalette.Up : DockerPalette.OffDot)).ToList();
}

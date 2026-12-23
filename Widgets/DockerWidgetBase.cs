using System.ComponentModel;
using System.Drawing;
using Microsoft.Extensions.Logging;
using OpenWigi.Sdk;
using OpenWigiDash.DockerPlugin.Client;
using OpenWigiDash.DockerPlugin.Rendering;
using OpenWigiDash.DockerPlugin.Settings;

// Conexão (host, contextos): uma vez só, na página do plugin no manager.
[assembly: OpenWigiPluginSettings(typeof(DockerPluginSettings))]

namespace OpenWigiDash.DockerPlugin.Widgets;

/// <summary>
/// Base dos widgets do Docker. Cada função (containers, logs, Compose...) é um widget próprio no catálogo; todos usam a
/// mesma <see cref="DockerSession"/>.
/// </summary>
public abstract class DockerWidgetBase : IWidget
{
    protected const string Website = "https://github.com/OpenWigiDash/OpenWigiDash-Docker-Plugin";

    private IWidgetHost? _host;

    public abstract WidgetManifest Manifest { get; }

    protected abstract DockerInstance CreateInstance(IWidgetContext context);

    /// <summary>Desenho do catálogo ("Adicionar widget"), com dados de exemplo.</summary>
    protected abstract void DrawPreview(TileCanvas canvas, DockerSnapshot sample);

    public ValueTask LoadAsync(IWidgetHost host, CancellationToken cancellationToken)
    {
        _host = host;
        DockerSession.Shared.UseLogger(host.LoggerFactory);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<IWidgetInstance> CreateInstanceAsync(IWidgetContext context, CancellationToken cancellationToken)
    {
        var instance = CreateInstance(context);
        await instance.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        return instance;
    }

    public ValueTask<WidgetFrame?> GetPreviewAsync(WidgetSize size, PixelSize pixelSize, CancellationToken cancellationToken)
    {
        using var canvas = new TileCanvas(pixelSize, _host?.Theme ?? new WidgetTheme(), PreviewStyle);
        DrawPreview(canvas, Samples.Snapshot(DateTimeOffset.UtcNow));
        return ValueTask.FromResult<WidgetFrame?>(canvas.ToFrame());
    }

    protected virtual TileStyle PreviewStyle => TileStyle.Normal;

    /// <summary>Todos os widgets aceitam os quatro tamanhos (como os extras da Steam).</summary>
    protected static IReadOnlyList<WidgetSize> AllSizes { get; } = [WidgetSize.Mini, WidgetSize.Small, WidgetSize.Wide, WidgetSize.Large];

    protected static WidgetManifest CreateManifest(Guid id, string name, string description, IReadOnlyList<WidgetSize> sizes,
        bool fullscreen = false) => new()
    {
        Id = id,
        Name = name,
        Version = typeof(DockerWidgetBase).Assembly.GetName().Version ?? new Version(1, 0),
        Author = "devpedro-dias",
        Website = Website,
        Description = description,
        SupportedSizes = sizes,
        SupportsFullscreen = fullscreen,
    };
}

/// <summary>Uma tela cheia que um widget abre (containers, logs, Compose, escolher). Desenha e registra os toques.</summary>
public abstract class Screen
{
    /// <summary>Desenha no canvas de tela cheia (fundo já pintado).</summary>
    public abstract void Draw(TileCanvas c, DockerInstance owner);

    /// <summary>Deslizar para o lado (páginas). Devolve <c>true</c> se usou.</summary>
    public virtual bool Swipe(TouchKind kind) => false;

    /// <summary>A tela saiu da pilha (solta a cauda de log, por exemplo).</summary>
    public virtual void Closed()
    {
    }
}

/// <summary>
/// Instância de um widget do Docker. Desenha o estado da conexão (Engine fechado, conectando) até a sessão ficar
/// pronta; depois desenha o widget e guarda as áreas de toque que o desenho registrou. Um toque cai na área de cima;
/// toque longo dispara a ação de segurar (parar, reiniciar, limpar), e enquanto o dedo segura o botão enche.
/// </summary>
public abstract class DockerInstance : IWidgetInstance
{
    private IDisposable? _lease;
    private (string Text, bool Ok, DateTimeOffset Until)? _flash;
    private bool _flashRunning;
    private readonly object _hitGate = new();
    private List<Hit> _hits = [];
    private (Point At, double Progress)? _pressed;
    private bool _pressTile;
    private int _pressId;
    private readonly System.Diagnostics.Stopwatch _pressClock = new();

    /// <summary>
    /// Tempo do toque longo do painel. Começa num palpite e é corrigido pelo primeiro <see cref="TouchKind.PressProgress"/>
    /// que chegar (Duration / Progress), para a barra chegar ao fim junto com o toque longo de verdade.
    /// </summary>
    private static TimeSpan s_holdTime = TimeSpan.FromMilliseconds(600);
    private readonly TouchGuard _touchGuard = new();
    private readonly Stack<Screen> _screens = new();
    private bool _busy;

    protected DockerInstance(IWidgetContext context)
    {
        Context = context;
        Session.Changed += OnChanged;
        _lease = Session.Acquire();
    }

    public IWidgetContext Context { get; }

    /// <summary>Os testes trocam pela sessão ligada a um Docker falso.</summary>
    internal static DockerSession? SessionOverride { get; set; }

    public DockerSession Session { get; } = SessionOverride ?? DockerSession.Shared;

    public DockerSnapshot Snapshot => Session.Snapshot;

    public DateTimeOffset Now => Context.Host.Time.GetUtcNow();

    /// <summary>Algo que a tela de configurações mostra mudou.</summary>
    public event Action? Changed;

    /// <summary>Nome curto, usado nos estados de sessão.</summary>
    public abstract string Label { get; }

    public virtual Type? OptionsComponent => null;

    public Type? SettingsComponent => typeof(DockerSettings);

    protected internal virtual ValueTask LoadSettingsAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public bool IsReady => Snapshot.State == DockerState.Ready;

    /// <summary>A tela cheia aberta (a de cima da pilha).</summary>
    internal Screen? CurrentScreen
    {
        get
        {
            lock (_screens)
                return _screens.Count > 0 ? _screens.Peek() : null;
        }
    }

    protected abstract void Draw(TileCanvas canvas);

    /// <summary>Desenha o próprio conteúdo mesmo sem conexão (o widget Hosts, que serve para trocar de host).</summary>
    protected virtual bool DrawsWhenNotReady => false;

    /// <summary>Estilo do fundo do tile (o de logs é mais escuro, o de destaque é azul).</summary>
    protected virtual TileStyle TileStyle => TileStyle.Normal;

    /// <summary>Toque em lugar sem botão: em geral abre a tela cheia.</summary>
    protected virtual Task OnTileTapAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Toque longo em lugar sem botão.</summary>
    protected virtual Task OnTileHoldAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// O que o toque longo no tile inteiro faz agora ("Segure para parar"), para o marcador no canto e a barra que enche
    /// ao segurar; <c>null</c> quando segurar o tile não faz nada.
    /// </summary>
    protected internal virtual (string Hint, bool Destructive)? TileHold => null;

    public ValueTask<WidgetFrame> RenderAsync(RenderReason reason, CancellationToken cancellationToken)
    {
        var screen = Context.IsFullscreen ? CurrentScreen : null;
        using var canvas = new TileCanvas(Context.PixelSize, Context.Theme, screen is not null ? TileStyle.Screen : TileStyle);
        var pressed = _pressed;
        var pressTile = _pressTile;
        canvas.Pressed = pressTile ? null : pressed;
        try
        {
            if (screen is not null)
                screen.Draw(canvas, this);
            else if (!IsReady && !DrawsWhenNotReady)
                DrawSessionState(canvas);
            else
            {
                Draw(canvas);
                if (TileHold is { } th)
                {
                    if (pressTile && pressed is { } p)
                        canvas.TileHold(p.Progress, th.Hint, th.Destructive);
                    else
                    {
                        // Em repouso: o relógio de "segure" no canto de cima, à direita.
                        var s = canvas.Compact ? 12f : 14f;
                        canvas.HoldIcon(new RectangleF(canvas.Width - s - 4, 4, s, s),
                            DockerPalette.Alpha(th.Destructive ? DockerPalette.BadSoft : DockerPalette.Soft, 0.85));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            Context.Logger.LogWarning(ex, "Docker: desenho de {Widget} falhou", Label);
        }
        DrawFlash(canvas);
        lock (_hitGate)
            _hits = canvas.Hits.ToList();
        return ValueTask.FromResult(canvas.ToFrame());
    }

    /// <summary>Texto do estado da sessão quando o widget ainda não pode mostrar o conteúdo.</summary>
    public string StateText => Snapshot.State switch
    {
        DockerState.EngineDown => Snapshot.Context?.IsLocal == false ? $"{Snapshot.Context.Name} fora do ar" : "Docker fechado",
        DockerState.NoContext => "Host não existe mais",
        _ => "Conectando...",
    };

    private string? StateHint => Snapshot.State switch
    {
        DockerState.EngineDown when Snapshot.Context?.IsLocal != false => "Toque para abrir o Docker Desktop",
        DockerState.EngineDown or DockerState.NoContext => "Toque para escolher o host",
        _ => null,
    };

    protected virtual string StateLabel => Label;

    private void DrawSessionState(TileCanvas c)
    {
        var w = c.Width;
        var h = c.Height;
        var bad = Snapshot.State is DockerState.EngineDown or DockerState.NoContext;
        if (c.Compact)
        {
            var top = (h - TileCanvas.Line(15) - 2 - TileCanvas.Line(13)) / 2;
            c.Text(StateLabel, 4, top, w - 8, 15, Weight.Bold, DockerPalette.Text, Align.Center);
            c.Text(StateText, 4, top + TileCanvas.Line(15) + 2, w - 8, 13, Weight.Semibold, bad ? DockerPalette.BadSoft : DockerPalette.Muted,
                Align.Center);
            return;
        }
        var hint = StateHint;
        var title = c.Tall ? 24f : 19f;
        var body = c.Tall ? 17f : 15f;
        const float hintPx = 14;
        var lines = c.CountLines(StateText, w - 32, body, Weight.Semibold, 2);
        var hintLines = hint is null ? 0 : c.CountLines(hint, w - 24, hintPx, Weight.Semibold, 2);
        var height = TileCanvas.Line(title) + 6 + lines * TileCanvas.Line(body) + (hint is null ? 0 : 8 + TileCanvas.Line(hintPx) * hintLines);
        var y = (h - height) / 2;
        c.Text(StateLabel, 12, y, w - 24, title, Weight.Bold, DockerPalette.Text, Align.Center);
        y += TileCanvas.Line(title) + 6;
        c.Paragraph(StateText, 16, y, w - 32, body, Weight.Semibold, bad ? DockerPalette.BadSoft : DockerPalette.Muted, Align.Center, 2);
        y += lines * TileCanvas.Line(body) + 8;
        if (hint is not null)
            c.Paragraph(hint, 12, y, w - 24, hintPx, Weight.Semibold, DockerPalette.Info, Align.Center, 2);
    }

    private async Task OnStateTapAsync(CancellationToken cancellationToken)
    {
        switch (Snapshot.State)
        {
            case DockerState.EngineDown when Snapshot.Context?.IsLocal != false:
                if (Session.StartEngine())
                    Flash("Abrindo o Docker Desktop", ok: true, TimeSpan.FromSeconds(3));
                else
                    Flash("Docker Desktop não encontrado", ok: false);
                _ = Session.RefreshNowAsync(CancellationToken.None);
                break;
            case DockerState.EngineDown or DockerState.NoContext:
                await Context.OpenPluginSettingsAsync(cancellationToken).ConfigureAwait(false);
                break;
            default:
                _ = Session.RefreshNowAsync(CancellationToken.None);
                break;
        }
    }

    // ---------- Toque ----------

    public async ValueTask OnTouchAsync(TouchEvent touch, CancellationToken cancellationToken)
    {
        if (_touchGuard.Filter(touch, Now) is not { } t)
            return;
        try
        {
            await HandleTouchAsync(t, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsActionError(ex))
        {
            Context.Logger.LogWarning(ex, "Docker: toque em {Widget} falhou", Label);
            Flash(ShortError(ex), ok: false, TimeSpan.FromSeconds(3));
        }
    }

    private async Task HandleTouchAsync(TouchEvent touch, CancellationToken cancellationToken)
    {
        var screen = Context.IsFullscreen ? CurrentScreen : null;
        switch (touch.Kind)
        {
            case TouchKind.PressStarted:
            {
                // Só anima onde segurar faz algo: um botão com toque longo, ou o tile inteiro (TileHold).
                var at = new Point(touch.X, touch.Y);
                var target = HitAt(at.X, at.Y);
                var tile = target is null && screen is null && IsReady && TileHold is not null;
                _pressId++;
                if (target?.Hold is null && !tile)
                {
                    _pressed = null;
                    return;
                }
                _pressed = (at, 0);
                _pressTile = tile;
                _pressClock.Restart();
                _ = AnimatePressAsync(_pressId);
                return;
            }
            case TouchKind.PressProgress:
                // O painel informa o progresso: serve para acertar o tempo do toque longo.
                if (touch.Progress is > 0.05 and < 1 && touch.Duration > TimeSpan.Zero)
                    s_holdTime = TimeSpan.FromTicks((long)(touch.Duration.Ticks / touch.Progress));
                if (_pressed is { } p && touch.Progress > p.Progress)
                {
                    _pressed = (p.At, Math.Min(touch.Progress, 0.97));
                    Context.RequestRender();
                }
                return;
            case TouchKind.PressEnded:
                _pressId++;
                if (_pressed is not null)
                {
                    _pressed = null;
                    Context.RequestRender();
                }
                return;
            case TouchKind.SwipeLeft or TouchKind.SwipeRight or TouchKind.SwipeUp or TouchKind.SwipeDown:
                // A tela usa primeiro (o log desce para as linhas novas); senão, deslizar para baixo fecha.
                if (screen?.Swipe(touch.Kind) == true)
                    Refresh();
                else if (touch.Kind == TouchKind.SwipeDown && Context.IsFullscreen)
                    await CloseScreenAsync(all: true, cancellationToken).ConfigureAwait(false);
                return;
        }

        if (Context.IsFullscreen && screen is null)
        {
            // Tela cheia sem tela própria (o host abriu): qualquer toque fecha.
            if (touch.Kind == TouchKind.Tap)
                await Context.RequestFullscreenAsync(false, cancellationToken).ConfigureAwait(false);
            return;
        }

        var hit = HitAt(touch.X, touch.Y);
        if (touch.Kind == TouchKind.LongPress)
        {
            _pressed = null;
            _pressId++;
            if (hit?.Hold is { } hold)
                await RunGuardedAsync(hold).ConfigureAwait(false);
            else if (hit is null && screen is null && IsReady)
                await OnTileHoldAsync(cancellationToken).ConfigureAwait(false);
            Refresh();
            return;
        }
        if (touch.Kind != TouchKind.Tap)
            return;

        if (screen is null && !IsReady && !DrawsWhenNotReady)
        {
            await OnStateTapAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        if (hit?.Tap is { } tap)
            await RunGuardedAsync(tap).ConfigureAwait(false);
        else if (hit?.Hold is not null)
            Flash(hit.HoldHint ?? "Segure para confirmar", ok: true, TimeSpan.FromSeconds(1.6));
        else if (screen is null)
            await OnTileTapAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Enche a barra do toque longo por conta própria (~30 quadros/s), sem depender do painel mandar
    /// <see cref="TouchKind.PressProgress"/>. Para em 97%: o "Solte" e a ação vêm com o toque longo de verdade.
    /// </summary>
    private async Task AnimatePressAsync(int id)
    {
        try
        {
            while (id == _pressId && _pressed is { } p)
            {
                var progress = Math.Min(0.97, _pressClock.Elapsed.TotalMilliseconds / Math.Max(150, s_holdTime.TotalMilliseconds));
                if (progress > p.Progress)
                    _pressed = (p.At, progress);
                Context.RequestRender();
                if (progress >= 0.97)
                    return;
                await Task.Delay(33).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    /// <summary>Os alvos do último quadro desenhado (para os testes acharem os botões).</summary>
    internal IReadOnlyList<Hit> Hits
    {
        get
        {
            lock (_hitGate)
                return _hits.ToList();
        }
    }

    private Hit? HitAt(int x, int y)
    {
        lock (_hitGate)
        {
            // A última registrada fica por cima (botão dentro de card).
            for (var i = _hits.Count - 1; i >= 0; i--)
                if (RectangleF.Inflate(_hits[i].Rect, 3, 3).Contains(x, y))
                    return _hits[i];
        }
        return null;
    }

    /// <summary>Uma ação por vez: dois toques seguidos não mandam parar duas vezes.</summary>
    private async Task RunGuardedAsync(Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Roda uma ação no Docker com o retorno no rodapé: "Parando..." enquanto roda, depois o resultado.</summary>
    protected internal async Task ActAsync(string working, string done, Func<Task> action)
    {
        Flash(working, ok: true, TimeSpan.FromSeconds(60));
        try
        {
            await action().ConfigureAwait(false);
            Flash(done, ok: true, TimeSpan.FromSeconds(1.6));
        }
        catch (Exception ex) when (IsActionError(ex))
        {
            Context.Logger.LogWarning(ex, "Docker: {Action} falhou", working);
            Flash(ShortError(ex), ok: false, TimeSpan.FromSeconds(3.5));
        }
    }

    internal static bool IsActionError(Exception ex) =>
        ex is DockerApiException or HttpRequestException or IOException or TimeoutException or InvalidOperationException or Win32Exception
            or OperationCanceledException or UnauthorizedAccessException;

    private static string ShortError(Exception ex)
    {
        var text = ex switch
        {
            DockerApiException d => d.Message,
            OperationCanceledException or TimeoutException => "Demorou demais",
            HttpRequestException or IOException => "Sem resposta do Docker",
            _ => ex.Message,
        };
        text = text.Split('\n')[0].Trim();
        return text.Length > 70 ? text[..67] + "..." : text;
    }

    // ---------- Telas cheias ----------

    /// <summary>Abre uma tela cheia (ou empilha outra em cima da aberta).</summary>
    protected internal async Task OpenScreenAsync(Screen screen, CancellationToken cancellationToken = default)
    {
        lock (_screens)
            _screens.Push(screen);
        if (!Context.IsFullscreen && !await Context.RequestFullscreenAsync(true, cancellationToken).ConfigureAwait(false))
        {
            lock (_screens)
                _screens.Clear();
            screen.Closed();
            Flash("Tela cheia desligada neste widget", ok: false);
            return;
        }
        Refresh();
    }

    /// <summary>Fecha a tela de cima (ou todas). Sem nenhuma, sai da tela cheia.</summary>
    protected internal async Task CloseScreenAsync(bool all = false, CancellationToken cancellationToken = default)
    {
        bool empty;
        lock (_screens)
        {
            if (_screens.Count > 0)
                _screens.Pop().Closed();
            if (all)
                while (_screens.Count > 0)
                    _screens.Pop().Closed();
            empty = _screens.Count == 0;
        }
        if (empty)
            await Context.RequestFullscreenAsync(false, cancellationToken).ConfigureAwait(false);
        Refresh();
    }

    public virtual ValueTask OnFullscreenChangedAsync(bool fullscreen, CancellationToken cancellationToken)
    {
        if (!fullscreen)
            lock (_screens)
                while (_screens.Count > 0)
                    _screens.Pop().Closed();
        return ValueTask.CompletedTask;
    }

    /// <summary>Botão de fechar do cabeçalho (o mesmo lugar em todas as telas).</summary>
    internal void CloseButton(TileCanvas c) =>
        c.Area(RectangleF.Inflate(TileCanvas.CloseButtonRect(), 8, 0), () => CloseScreenAsync());

    // ---------- Retorno ----------

    /// <summary>Faixa curta no rodapé do tile (azul: feito ou em andamento; vermelho: falhou).</summary>
    protected internal void Flash(string text, bool ok, TimeSpan? length = null)
    {
        _flash = (text, ok, Now + (length ?? TimeSpan.FromSeconds(ok ? 1.2 : 2)));
        Refresh();
        if (_flashRunning)
            return;
        _flashRunning = true;
        _ = ClearFlashAsync();
    }

    private async Task ClearFlashAsync()
    {
        try
        {
            while (_flash is { } f && Now < f.Until)
                await Task.Delay(TimeSpan.FromMilliseconds(200), Context.Host.Time, Context.Stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _flash = null;
            _flashRunning = false;
            Refresh();
        }
    }

    /// <summary>O texto do retorno na tela agora (os testes olham).</summary>
    internal string? FlashText => _flash?.Text;

    private void DrawFlash(TileCanvas c)
    {
        if (_flash is not { } f)
            return;
        var height = c.Compact ? 26f : Math.Clamp(c.Height / 4.5f, 30, 40);
        var rect = new RectangleF(0, c.Height - height, c.Width, height);
        if (f.Ok)
            c.Gradient(rect, 90, null, (DockerPalette.ActiveTop, 0), (DockerPalette.ActiveBottom, 1));
        else
            c.Fill(rect, DockerPalette.RedDark);
        var px = c.Compact ? 13f : 15f;
        c.Text(f.Text, 6, rect.Y + (height - TileCanvas.Line(px)) / 2, c.Width - 12, px, Weight.Semibold, Color.White, Align.Center);
    }

    /// <summary>Redesenha e avisa a tela de configurações.</summary>
    protected internal void Refresh()
    {
        Context.RequestRender();
        Changed?.Invoke();
    }

    private void OnChanged() => Refresh();

    // ---------- Ciclo de vida ----------

    public ValueTask OnSleepAsync(CancellationToken cancellationToken)
    {
        // Tela em repouso: solta a sessão (se ninguém mais usa, o Docker para de ser lido).
        Interlocked.Exchange(ref _lease, null)?.Dispose();
        return ValueTask.CompletedTask;
    }

    public ValueTask OnWakeAsync(CancellationToken cancellationToken)
    {
        _lease ??= Session.Acquire();
        return ValueTask.CompletedTask;
    }

    protected virtual void OnDisposing()
    {
    }

    public ValueTask DisposeAsync()
    {
        OnDisposing();
        lock (_screens)
            while (_screens.Count > 0)
                _screens.Pop().Closed();
        Session.Changed -= OnChanged;
        Interlocked.Exchange(ref _lease, null)?.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Instância com opções próprias, guardadas como JSON na chave <c>options</c> (vão junto ao duplicar).</summary>
public abstract class DockerOptionsInstance<TOptions>(IWidgetContext context) : DockerInstance(context)
    where TOptions : class, new()
{
    private const string OptionsKey = "options";

    public TOptions Options { get; private set; } = new();

    protected internal override async ValueTask LoadSettingsAsync(CancellationToken cancellationToken) =>
        Options = await Context.Settings.GetJsonAsync(OptionsKey, new TOptions(), cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public virtual async Task SaveOptionsAsync(TOptions options)
    {
        Options = options;
        await Context.Settings.SetJsonAsync(OptionsKey, options).ConfigureAwait(false);
        Refresh();
    }
}

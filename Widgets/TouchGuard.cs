using OpenWigi.Sdk;

namespace OpenWigiDash.DockerPlugin.Widgets;

/// <summary>
/// Separa toque de arrastar. O reconhecedor do painel manda <see cref="TouchKind.Tap"/> mesmo quando o dedo encostou,
/// segurou e arrastou devagar; sem este filtro, rolar a lista apertava o botão que estava embaixo do dedo.
/// Regras (as mesmas do plugin do Spotify):
/// <list type="bullet">
/// <item>dedo que andou mais que <see cref="Slop"/> px não é toque: se andou claramente para o lado, vira deslizar;
/// senão é ignorado;</item>
/// <item>toque logo depois de um deslizar (<see cref="AfterSwipe"/>) é ignorado;</item>
/// <item>toque que chega depois de um segurar (long-press) é ignorado: o segurar já fez a ação dele;</item>
/// <item>segurar depois de arrastar é ignorado.</item>
/// </list>
/// </summary>
public sealed class TouchGuard
{
    /// <summary>Andou mais que isso (px): é arrastar, não tocar.</summary>
    public const float Slop = 14;

    /// <summary>Distância mínima, na direção principal, para um arrastar virar troca de página.</summary>
    public const float SwipeDistance = 40;

    /// <summary>Por quanto tempo, depois de um deslizar, um toque é ignorado.</summary>
    public static readonly TimeSpan AfterSwipe = TimeSpan.FromMilliseconds(600);

    private int _downX, _downY, _lastX, _lastY;
    private float _moved;
    private bool _pressed, _started, _longPressed;
    private DateTimeOffset _swipedAt = DateTimeOffset.MinValue;

    /// <summary>O quanto o dedo já andou neste toque.</summary>
    public float Moved => _moved;

    /// <summary>O gesto que o widget deve tratar, ou <c>null</c> para ignorar.</summary>
    public TouchEvent? Filter(TouchEvent touch, DateTimeOffset now)
    {
        switch (touch.Kind)
        {
            case TouchKind.PressStarted:
                (_downX, _downY, _lastX, _lastY, _moved, _pressed, _started, _longPressed) = (touch.X, touch.Y, touch.X, touch.Y, 0, true, true, false);
                return touch;
            case TouchKind.SwipeLeft or TouchKind.SwipeRight or TouchKind.SwipeUp or TouchKind.SwipeDown:
                _swipedAt = now;
                _moved = Math.Max(_moved, Slop + 1);
                return touch;
        }

        Track(touch);
        switch (touch.Kind)
        {
            case TouchKind.PressProgress:
                return touch;
            case TouchKind.PressEnded:
                _pressed = false;
                return touch;
            case TouchKind.LongPress:
                if (_moved > Slop)
                    return null;
                _longPressed = true;
                return touch;
            case TouchKind.Tap or TouchKind.DoubleTap:
                if (_longPressed)
                {
                    if (touch.Kind == TouchKind.Tap)
                        _longPressed = false;
                    return null;
                }
                if (now - _swipedAt < AfterSwipe)
                    return null;
                var moved = _moved;
                if (touch.Kind == TouchKind.Tap)
                    _started = false;
                if (moved <= Slop)
                    return touch;
                // Arrastou: só vale como troca de página se foi claramente para o lado.
                var dx = _lastX - _downX;
                var dy = _lastY - _downY;
                if (Math.Abs(dx) >= SwipeDistance && Math.Abs(dx) >= Math.Abs(dy) * 1.2f)
                {
                    _swipedAt = now;
                    return touch with { Kind = dx < 0 ? TouchKind.SwipeLeft : TouchKind.SwipeRight, X = _downX, Y = _downY };
                }
                return null;
            default:
                return touch;
        }
    }

    private void Track(TouchEvent touch)
    {
        // Sem o "encostou" deste toque não há de onde medir.
        if (!_started || (!_pressed && touch.Kind is not (TouchKind.Tap or TouchKind.DoubleTap)))
            return;
        // Alguns eventos podem vir sem posição (0,0); esses não contam como movimento.
        if (touch.X == 0 && touch.Y == 0)
            return;
        var distance = MathF.Sqrt(MathF.Pow(touch.X - _downX, 2) + MathF.Pow(touch.Y - _downY, 2));
        if (distance > _moved)
        {
            _moved = distance;
            (_lastX, _lastY) = (touch.X, touch.Y);
        }
        else if (touch.Kind is TouchKind.PressEnded or TouchKind.Tap)
            (_lastX, _lastY) = Math.Abs(touch.X - _downX) >= Math.Abs(_lastX - _downX) ? (touch.X, touch.Y) : (_lastX, _lastY);
    }
}

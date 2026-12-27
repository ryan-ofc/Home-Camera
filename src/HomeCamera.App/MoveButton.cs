using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HomeCamera.App;

public enum MoveDirection
{
    None,
    Left,
    Up,
    Right,
    Down
}

/// <summary>
/// Botão único com uma seta para cada lado, que move a câmera enquanto está apertado. Vale a seta do lado em que o
/// mouse está, mesmo fora do botão, então dá para mudar de direção sem soltar. Também aceita as setas do teclado.
/// </summary>
public sealed class MoveButton : Button
{
    private static readonly DependencyPropertyKey AimPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Aim), typeof(MoveDirection), typeof(MoveButton), new PropertyMetadata(MoveDirection.None));

    public static readonly DependencyProperty AimProperty = AimPropertyKey.DependencyProperty;

    private bool _isHeld;
    private Key _heldKey;
    private MoveDirection _moving;

    /// <summary>A seta em destaque: a que está sendo usada ou a que o clique usaria.</summary>
    public MoveDirection Aim => (MoveDirection)GetValue(AimProperty);

    /// <summary>A direção mudou. <see cref="MoveDirection.None"/> quer dizer parar.</summary>
    public event Action<MoveDirection>? Moved;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_heldKey == Key.None)
            Update(FindDirection(e.GetPosition(this)), _isHeld);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_isHeld && _heldKey == Key.None)
            Update(MoveDirection.None, isMoving: false);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        // Sem a captura, o app não ficaria sabendo quando o botão do mouse fosse solto fora daqui.
        _isHeld = IsMouseCaptured;
        _heldKey = Key.None;
        Update(FindDirection(e.GetPosition(this)), _isHeld);
    }

    // Acontece ao soltar o mouse, e também se o app perder o foco ou o botão for desativado.
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isHeld = false;
        Update(IsMouseOver ? Aim : MoveDirection.None, isMoving: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var direction = e.Key switch
        {
            Key.Left => MoveDirection.Left,
            Key.Up => MoveDirection.Up,
            Key.Right => MoveDirection.Right,
            Key.Down => MoveDirection.Down,
            _ => MoveDirection.None
        };

        if (direction == MoveDirection.None)
        {
            base.OnKeyDown(e);
            return;
        }

        e.Handled = true;
        if (_isHeld)
            return;

        _heldKey = e.Key;
        Update(direction, isMoving: true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == _heldKey)
            ReleaseKey();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ReleaseKey();
    }

    private void ReleaseKey()
    {
        if (_heldKey == Key.None)
            return;

        _heldKey = Key.None;
        Update(MoveDirection.None, isMoving: false);
    }

    private MoveDirection FindDirection(Point point)
    {
        var (x, y) = (point.X - ActualWidth / 2, point.Y - ActualHeight / 2);
        return Math.Abs(x) > Math.Abs(y)
            ? x < 0 ? MoveDirection.Left : MoveDirection.Right
            : y < 0 ? MoveDirection.Up : MoveDirection.Down;
    }

    private void Update(MoveDirection aim, bool isMoving)
    {
        SetValue(AimPropertyKey, aim);

        var moving = isMoving ? aim : MoveDirection.None;
        if (_moving == moving)
            return;

        _moving = moving;
        Moved?.Invoke(moving);
    }
}

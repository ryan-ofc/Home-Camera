namespace HomeCamera.Mobile;

public enum MoveDirection
{
    None,
    Left,
    Up,
    Right,
    Down
}

/// <summary>
/// Botão único com uma seta para cada lado, que move a câmera enquanto o dedo está nele. Vale a seta do lado em que o
/// dedo está, então dá para mudar de direção sem soltar.
/// </summary>
public sealed class MovePad : GraphicsView, IDrawable
{
    private MoveDirection _direction;

    public MovePad()
    {
        Drawable = this;
        StartInteraction += (_, e) => Follow(e);
        DragInteraction += (_, e) => Follow(e);
        EndInteraction += (_, _) => Release();
        CancelInteraction += (_, _) => Release();
    }

    /// <summary>A direção mudou. <see cref="MoveDirection.None"/> quer dizer parar.</summary>
    public event Action<MoveDirection>? Moved;

    /// <summary>Solta a seta, por exemplo quando o app sai da tela com o dedo ainda no botão.</summary>
    public void Release() => Set(MoveDirection.None);

    private void Follow(TouchEventArgs e)
    {
        if (!IsEnabled || e.Touches.Length == 0)
            return;

        var x = e.Touches[0].X - Width / 2;
        var y = e.Touches[0].Y - Height / 2;

        Set(Math.Abs(x) > Math.Abs(y)
            ? x < 0 ? MoveDirection.Left : MoveDirection.Right
            : y < 0 ? MoveDirection.Up : MoveDirection.Down);
    }

    private void Set(MoveDirection direction)
    {
        if (_direction == direction)
            return;

        _direction = direction;
        Invalidate();
        Moved?.Invoke(direction);
    }

    public void Draw(ICanvas canvas, RectF area)
    {
        var center = area.Center;
        var radius = Math.Min(area.Width, area.Height) / 2;

        canvas.FillColor = Color.FromArgb("#2B2B2B");
        canvas.FillCircle(center, radius);
        canvas.StrokeSize = radius / 14;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeLineJoin = LineJoin.Round;

        DrawArrow(canvas, center, radius, MoveDirection.Left, -1, 0);
        DrawArrow(canvas, center, radius, MoveDirection.Up, 0, -1);
        DrawArrow(canvas, center, radius, MoveDirection.Right, 1, 0);
        DrawArrow(canvas, center, radius, MoveDirection.Down, 0, 1);
    }

    private void DrawArrow(ICanvas canvas, PointF center, float radius, MoveDirection direction, int x, int y)
    {
        var (tip, head) = (radius * 0.72f, radius * 0.2f);
        var end = new PointF(center.X + x * tip, center.Y + y * tip);
        var neck = new PointF(end.X - x * head, end.Y - y * head);

        // Com uma seta em uso, as outras ficam fracas.
        canvas.StrokeColor = Colors.White.WithAlpha(
            !IsEnabled ? 0.25f : _direction == MoveDirection.None || _direction == direction ? 1 : 0.35f);

        canvas.DrawLine(center, end);
        canvas.DrawLine(end, new PointF(neck.X + y * head, neck.Y + x * head));
        canvas.DrawLine(end, new PointF(neck.X - y * head, neck.Y - x * head));
    }
}

using Microsoft.Maui.Controls.Shapes;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace HomeCamera.Mobile;

/// <summary>Botão com um ícone e o nome da ação embaixo.</summary>
public sealed class IconButton : Grid
{
    private const double DisabledOpacity = 0.35;

    private readonly Path _icon = new()
    {
        WidthRequest = 26,
        HeightRequest = 26,
        Aspect = Stretch.Uniform,
        StrokeThickness = 1.8,
        StrokeLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        HorizontalOptions = LayoutOptions.Center
    };

    private readonly Label _text = new() { FontSize = 11, HorizontalTextAlignment = TextAlignment.Center };
    private string? _shape;

    public IconButton()
    {
        WidthRequest = 62;
        HeightRequest = 58;
        RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)];
        BackgroundColor = Colors.Transparent;
        _icon.InputTransparent = _text.InputTransparent = true;
        this.Add(_icon);
        this.Add(_text, row: 1);

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (IsEnabled)
                Clicked?.Invoke(this, EventArgs.Empty);
        };
        GestureRecognizers.Add(tap);
    }

    public event EventHandler? Clicked;

    /// <param name="description">O que os leitores de tela falam.</param>
    public void Show(string icon, string text, string description, bool isEnabled, bool isActive = false)
    {
        if (_shape != icon)
        {
            _shape = icon;
            _icon.Data = (Geometry)new PathGeometryConverter().ConvertFromInvariantString(icon)!;
        }

        var color = isActive ? Color.FromArgb("#FF5252") : Colors.White;
        _icon.Stroke = new SolidColorBrush(color);
        _text.TextColor = color;
        _text.Text = text;
        IsEnabled = isEnabled;
        Opacity = isEnabled ? 1 : DisabledOpacity;
        SemanticProperties.SetDescription(this, description);
    }
}

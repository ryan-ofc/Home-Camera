using HomeCamera.Core;

namespace HomeCamera.Mobile;

/// <summary>Todas as câmeras ao vivo. Tocar em uma abre a tela dela.</summary>
public partial class DashboardPage : ContentPage, IScreen
{
    private readonly CameraList _cameras;
    private readonly List<CameraView> _views = [];
    private bool _isOnTop;
    private bool _isRunning;

    public DashboardPage(CameraList cameras)
    {
        InitializeComponent();
        _cameras = cameras;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _isOnTop = true;
        Resume();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _isOnTop = false;
        Pause();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        Arrange(width, height);
    }

    public async void Resume()
    {
        if (!_isOnTop || _isRunning)
            return;

        _isRunning = true;
        await _cameras.LoadAsync();
        if (!_isRunning)
            return;

        var shown = _cameras.Items.Where(i => i.Camera.ShowInLayout).ToList();
        Tiles.Clear();
        _views.Clear();
        foreach (var item in shown)
            Tiles.Add(BuildTile(item));

        Arrange(Width, Height);

        EmptyPanel.IsVisible = shown.Count == 0;
        EmptyText.Text = _cameras.Items.Count == 0
            ? "Nenhuma câmera ainda."
            : "Todas as câmeras estão fora do painel. Abra Dispositivos para mostrar uma.";
        FindButton.IsVisible = AddButton.IsVisible = _cameras.Items.Count == 0;
        DeviceDisplay.Current.KeepScreenOn = shown.Count > 0;
    }

    public void Pause()
    {
        _isRunning = false;
        DeviceDisplay.Current.KeepScreenOn = false;
        foreach (var view in _views)
            view.Close();
    }

    private Grid BuildTile(CameraItem item)
    {
        // O toque abre a câmera, e lá é possível tentar de novo ou corrigir a senha.
        var view = new CameraView { CanRetry = false };
        _views.Add(view);

        var name = new Label
        {
            Text = item.Name,
            TextColor = Colors.White,
            BackgroundColor = Color.FromArgb("#99000000"),
            Padding = new Thickness(8, 4),
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start
        };

        // Por cima de tudo, para o toque valer no quadro inteiro.
        var touch = new Grid { BackgroundColor = Colors.Transparent };
        SemanticProperties.SetDescription(touch, "Abrir " + item.Name);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (_isRunning && Navigation.NavigationStack[^1] == this)
                await Navigation.PushAsync(new LivePage(_cameras, item));
        };
        touch.GestureRecognizers.Add(tap);

        view.Open(item, StreamQuality.Light);
        return [view, name, touch];
    }

    // Uma coluna com o celular em pé e duas com ele deitado, cada quadro no formato 16:9.
    private void Arrange(double width, double height)
    {
        if (width <= 0 || Tiles.Count == 0)
            return;

        var columns = width > height && Tiles.Count > 1 ? 2 : 1;
        var tileWidth = (width - (columns - 1) * Tiles.ColumnSpacing) / columns;
        var tileHeight = Math.Min(tileWidth * 9 / 16, height);

        Tiles.ColumnDefinitions = [.. Enumerable.Range(0, columns).Select(_ => new ColumnDefinition(GridLength.Star))];
        Tiles.RowDefinitions = [.. Enumerable.Range(0, (Tiles.Count + columns - 1) / columns)
            .Select(_ => new RowDefinition(tileHeight))];

        for (var i = 0; i < Tiles.Count; i++)
        {
            Grid.SetRow((BindableObject)Tiles[i], i / columns);
            Grid.SetColumn((BindableObject)Tiles[i], i % columns);
        }
    }

    private async void DevicesItem_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new DevicesPage(_cameras));

    private async void FindButton_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new FinderPage(_cameras));

    private async void AddButton_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new CameraPage(_cameras));
}

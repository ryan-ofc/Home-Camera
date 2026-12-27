namespace HomeCamera.Mobile;

/// <summary>Todas as câmeras salvas, com o estado e as opções de cada uma.</summary>
public partial class DevicesPage : ContentPage, IScreen
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

    private readonly CameraList _cameras;
    private CancellationTokenSource? _running;
    private bool _isOnTop;

    public DevicesPage(CameraList cameras)
    {
        InitializeComponent();
        _cameras = cameras;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _isOnTop = true;
        ShowRows();
        Resume();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _isOnTop = false;
        Pause();
    }

    public void Resume()
    {
        if (!_isOnTop || _running is not null)
            return;

        _running = new CancellationTokenSource();
        _ = CheckAsync(_running.Token);
    }

    public void Pause()
    {
        _running?.Cancel();
        _running = null;
    }

    // Aqui nenhum vídeo está aberto, então o estado vem de perguntar a cada câmera se ela responde.
    private async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.WhenAll(_cameras.Items.ToList().Select(i => i.CheckAsync(ct)));
                await Task.Delay(CheckInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Saiu da tela.
        }
    }

    private void ShowRows()
    {
        var rows = _cameras.Items.Where(i => i.Camera.Matches(SearchBox.Text ?? "")).ToList();
        BindableLayout.SetItemsSource(Rows, rows);
        EmptyText.IsVisible = rows.Count == 0;
        EmptyText.Text = _cameras.Items.Count == 0 ? "Nenhuma câmera ainda." : "Nenhuma câmera com esse nome ou IP.";
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) => ShowRows();

    private async void FindButton_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new FinderPage(_cameras));

    private async void AddButton_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new CameraPage(_cameras));

    private async void Row_Tapped(object? sender, TappedEventArgs e)
    {
        const string open = "Abrir";
        const string reboot = "Reiniciar";
        const string configure = "Configurar";
        const string remove = "Remover";
        var item = (CameraItem)((BindableObject)sender!).BindingContext;
        var toggle = item.Camera.ShowInLayout ? "Tirar do painel" : "Mostrar no painel";

        // Só o ONVIF tem o comando de reiniciar.
        string[] options = item.Camera.RtspUrl is null ? [open, toggle, configure, reboot] : [open, toggle, configure];
        var choice = await DisplayActionSheetAsync(item.Name, "Cancelar", remove, options);

        if (choice == open)
            await Navigation.PushAsync(new LivePage(_cameras, item));
        else if (choice == toggle)
            Try(() => _cameras.SetShown(item, !item.Camera.ShowInLayout));
        else if (choice == configure)
            await Navigation.PushAsync(new CameraPage(_cameras, item));
        else if (choice == reboot)
            await RebootAsync(item);
        else if (choice == remove)
            await RemoveAsync(item);
    }

    private async Task RebootAsync(CameraItem item)
    {
        if (await DisplayAlertAsync("Reiniciar câmera",
                $"Reiniciar \"{item.Name}\"? Ela fica um ou dois minutos fora do ar.", "Reiniciar", "Cancelar"))
            await item.RebootAsync();
    }

    private async Task RemoveAsync(CameraItem item)
    {
        if (await DisplayAlertAsync("Remover câmera",
                $"Remover \"{item.Name}\" e apagar a senha guardada?", "Remover", "Cancelar"))
            Try(() => _cameras.Remove(item));

        ShowRows();
    }

    private async void Try(Action change)
    {
        try
        {
            change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await DisplayAlertAsync("Home Camera", "Não foi possível salvar: " + ex.Message, "OK");
        }
    }
}

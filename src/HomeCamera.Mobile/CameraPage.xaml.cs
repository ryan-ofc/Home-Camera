using HomeCamera.Core;

namespace HomeCamera.Mobile;

/// <summary>Formulário para adicionar ou configurar uma câmera.</summary>
public partial class CameraPage : ContentPage
{
    private readonly CameraList _cameras;
    private readonly CameraItem? _item;
    private readonly string _currentPassword = "";
    private readonly string? _deviceId;
    private readonly string? _deviceAddress;
    private readonly CancellationTokenSource _closed = new();

    public CameraPage(CameraList cameras)
    {
        InitializeComponent();
        _cameras = cameras;
        PortEntry.Text = Camera.DefaultOnvifPort.ToString();
    }

    public CameraPage(CameraList cameras, CameraItem item) : this(cameras)
    {
        var camera = item.Camera;
        _item = item;
        _currentPassword = item.Credentials.Password;
        (_deviceId, _deviceAddress) = (camera.DeviceId, camera.Address);

        Title = "Configurar câmera";
        NameEntry.Text = camera.Name;
        HostEntry.Text = camera.Host;
        PortEntry.Text = camera.OnvifPort.ToString();
        UserEntry.Text = camera.Username;
        RtspEntry.Text = camera.RtspUrl;
        InvertPanSwitch.IsToggled = camera.InvertPan;
        InvertTiltSwitch.IsToggled = camera.InvertTilt;
        MovePanel.IsVisible = item.CanMove || camera.InvertPan || camera.InvertTilt;
        KeepPasswordHint.IsVisible = _currentPassword.Length > 0;
    }

    /// <summary>Formulário já preenchido com o endereço de uma câmera achada na rede.</summary>
    public CameraPage(CameraList cameras, FoundCamera found) : this(cameras)
    {
        (_deviceId, _deviceAddress) = (found.DeviceId, found.Host);

        if (found.OnvifPort is { } port)
        {
            HostEntry.Text = found.Host;
            PortEntry.Text = port.ToString();
        }
        else
        {
            RtspEntry.Text = $"rtsp://{found.Host}:554/";
            ShowStatus("Esta câmera não respondeu por ONVIF. Complete a URL com o caminho do vídeo, que está no manual dela.",
                isError: false);
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _closed.Cancel();
    }

    private async void TestButton_Clicked(object? sender, EventArgs e)
    {
        if (!TryReadForm(out var camera, out var credentials))
            return;

        TestButton.IsEnabled = false;
        ShowStatus("Testando...", isError: false);

        try
        {
            var best = await CameraProbe.CheckAsync(camera, credentials, _closed.Token);
            ShowStatus(best switch
            {
                null => "A câmera respondeu. O usuário e a senha só são conferidos ao abrir o vídeo.",
                { Width: > 0 } => $"Conexão OK. Melhor vídeo: {best.Width}x{best.Height}.",
                _ => "Conexão OK."
            }, isError: false);
        }
        catch (CameraException ex)
        {
            ShowStatus(ex.Message, isError: true);
        }
        catch (OperationCanceledException)
        {
            // Saiu da tela durante o teste.
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private async void SaveButton_Clicked(object? sender, EventArgs e)
    {
        if (!TryReadForm(out var camera, out var credentials))
            return;

        SaveButton.IsEnabled = false;
        try
        {
            if (_item is null)
                await _cameras.AddAsync(camera, credentials);
            else
                await _cameras.UpdateAsync(_item, camera, credentials);

            await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            ShowStatus("Não foi possível salvar: " + ex.Message, isError: true);
            SaveButton.IsEnabled = true;
        }
    }

    private bool TryReadForm(out Camera camera, out CameraCredentials credentials)
    {
        // Porta que não é número vira 0, e o Validate a recusa.
        _ = int.TryParse(Read(PortEntry), out var port);
        var rtspUrl = Read(RtspEntry);

        camera = new Camera(
            _item?.Camera.Id ?? Guid.NewGuid(), Read(NameEntry), Read(HostEntry), port, Read(UserEntry),
            rtspUrl.Length > 0 ? rtspUrl : null, _item?.Camera.ShowInLayout ?? true,
            InvertPan: InvertPanSwitch.IsToggled, InvertTilt: InvertTiltSwitch.IsToggled);
        credentials = new CameraCredentials(
            camera.Username, string.IsNullOrEmpty(PasswordEntry.Text) ? _currentPassword : PasswordEntry.Text);

        if (camera.Validate() is { } error)
        {
            ShowStatus(error, isError: true);
            return false;
        }

        // Em outro endereço pode estar outro aparelho, então a identificação é descoberta de novo.
        if (camera.Address == _deviceAddress)
            camera = camera with { DeviceId = _deviceId };

        return true;
    }

    private void ShowStatus(string text, bool isError)
    {
        StatusLabel.Text = text;
        StatusLabel.TextColor = isError ? Colors.OrangeRed : Colors.White;
        StatusLabel.IsVisible = true;
    }

    private static string Read(Entry entry) => entry.Text?.Trim() ?? "";
}

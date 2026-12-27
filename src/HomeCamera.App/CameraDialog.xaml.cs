using System.Windows;
using System.Windows.Media;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>Formulário para adicionar ou configurar uma câmera.</summary>
public partial class CameraDialog : Window
{
    private readonly Guid _id;
    private readonly bool _showInLayout;
    private readonly string _currentPassword;
    private readonly string? _deviceId;
    private readonly string? _deviceAddress;
    private readonly CancellationTokenSource _closed = new();

    /// <param name="canMove">Se a câmera é motorizada. Nas outras, as opções de movimento só confundiriam.</param>
    public CameraDialog(Camera? camera = null, CameraCredentials? credentials = null, bool canMove = false)
    {
        InitializeComponent();

        _id = camera?.Id ?? Guid.NewGuid();
        _showInLayout = camera?.ShowInLayout ?? true;
        _currentPassword = credentials?.Password ?? "";
        _deviceId = camera?.DeviceId;
        _deviceAddress = camera?.Address;
        PortBox.Text = (camera?.OnvifPort ?? Camera.DefaultOnvifPort).ToString();

        if (camera is not null)
        {
            Title = "Configurações da câmera";
            NameBox.Text = camera.Name;
            HostBox.Text = camera.Host;
            UserBox.Text = camera.Username;
            RtspBox.Text = camera.RtspUrl;
            AdvancedExpander.IsExpanded = camera.RtspUrl is not null;
            InvertPanBox.IsChecked = camera.InvertPan;
            InvertTiltBox.IsChecked = camera.InvertTilt;
            MovePanel.Visibility = canMove || camera.InvertPan || camera.InvertTilt ? Visibility.Visible : Visibility.Collapsed;
            KeepPasswordHint.Visibility = _currentPassword.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        Loaded += (_, _) => NameBox.Focus();
        Closed += (_, _) => _closed.Cancel();
    }

    /// <summary>Formulário já preenchido com o endereço de uma câmera achada na rede.</summary>
    public CameraDialog(FoundCamera found) : this()
    {
        _deviceId = found.DeviceId;
        _deviceAddress = found.Host;

        if (found.OnvifPort is { } port)
        {
            HostBox.Text = found.Host;
            PortBox.Text = port.ToString();
        }
        else
        {
            RtspBox.Text = $"rtsp://{found.Host}:554/";
            AdvancedExpander.IsExpanded = true;
            ShowStatus("Esta câmera não respondeu por ONVIF. Complete a URL com o caminho do vídeo, que está no manual dela.",
                isError: false);
        }
    }

    /// <summary>Preenchidos quando o diálogo fecha com Salvar.</summary>
    public Camera? Camera { get; private set; }

    public CameraCredentials? Credentials { get; private set; }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadForm(out var camera, out var credentials))
            return;

        TestButton.IsEnabled = false;
        ShowStatus("Testando...", isError: false);

        try
        {
            ShowStatus(await TestAsync(camera, credentials, _closed.Token), isError: false);
        }
        catch (CameraException ex)
        {
            ShowStatus(ex.Message, isError: true);
        }
        catch (OperationCanceledException)
        {
            // O diálogo foi fechado durante o teste.
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private static async Task<string> TestAsync(Camera camera, CameraCredentials credentials, CancellationToken ct) =>
        await CameraProbe.CheckAsync(camera, credentials, ct) switch
        {
            null => "A câmera respondeu. O usuário e a senha só são conferidos ao abrir o vídeo.",
            { Width: > 0 } best => $"Conexão OK. Melhor vídeo: {best.Width}x{best.Height}.",
            _ => "Conexão OK."
        };

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadForm(out var camera, out var credentials))
            return;

        Camera = camera;
        Credentials = credentials;
        DialogResult = true;
    }

    private bool TryReadForm(out Camera camera, out CameraCredentials credentials)
    {
        // Porta que não é número vira 0, e o Validate a recusa.
        _ = int.TryParse(PortBox.Text.Trim(), out var port);
        var rtspUrl = RtspBox.Text.Trim();

        camera = new Camera(
            _id, NameBox.Text.Trim(), HostBox.Text.Trim(), port, UserBox.Text.Trim(),
            rtspUrl.Length > 0 ? rtspUrl : null, _showInLayout,
            InvertPan: InvertPanBox.IsChecked == true, InvertTilt: InvertTiltBox.IsChecked == true);
        credentials = new CameraCredentials(
            camera.Username, SecretBox.Password.Length > 0 ? SecretBox.Password : _currentPassword);

        if (camera.Validate() is not { } error)
        {
            // Em outro endereço pode estar outro aparelho, então a identificação é descoberta de novo.
            if (camera.Address == _deviceAddress)
                camera = camera with { DeviceId = _deviceId };

            return true;
        }

        ShowStatus(error, isError: true);
        return false;
    }

    private void ShowStatus(string text, bool isError)
    {
        StatusText.Text = text;
        if (isError)
            StatusText.Foreground = Brushes.OrangeRed;
        else
            StatusText.ClearValue(ForegroundProperty);
    }
}

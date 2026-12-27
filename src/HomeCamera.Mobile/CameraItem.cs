using System.ComponentModel;
using HomeCamera.Core;

namespace HomeCamera.Mobile;

/// <summary>Uma câmera salva e o que se sabe dela agora. É também a linha da tela Dispositivos.</summary>
public sealed class CameraItem(Camera camera, CameraCredentials credentials) : IWatchedCamera, INotifyPropertyChanged
{
    private static readonly TimeSpan RebootTimeout = TimeSpan.FromMinutes(4);

    private int _rebootCount;
    private bool _isRebooting;

    public Camera Camera { get; private set; } = camera;

    public CameraCredentials Credentials { get; private set; } = credentials;

    public CameraState State { get; private set; }

    public string Message { get; private set; } = "Conectando...";

    public bool IsConnected { get; private set; }

    /// <summary>Se a câmera disse que é motorizada. Só se sabe depois que o vídeo abre pela primeira vez.</summary>
    public bool CanMove { get; set; }

    /// <summary>O IP anterior, quando o app o corrigiu sozinho.</summary>
    public string? PreviousAddress { get; private set; }

    /// <summary>
    /// A ligação atual com a câmera. A próxima espera por ela, porque câmeras baratas aceitam poucas de uma vez.
    /// </summary>
    public Task Connection { get; set; } = Task.CompletedTask;

    public event EventHandler? ConnectionChanged;

    /// <summary>O endereço ou o login mudou, e o vídeo precisa abrir de novo.</summary>
    public event Action? Replaced;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => Camera.Name;

    public string AddressText => Camera.Address + (PreviousAddress is null ? "" : " · IP atualizado");

    /// <summary>O andamento do reinício, ou vazio.</summary>
    public string Notice { get; private set; } = "";

    public bool HasNotice => Notice.Length > 0;

    public string StatusText => this switch
    {
        { IsConnected: false } => Message,
        { Camera.ShowInLayout: true } => "Conectada, no painel",
        _ => "Conectada, fora do painel"
    };

    public Color StatusColor => this switch
    {
        { State: CameraState.Connecting, IsConnected: false } => Colors.Gray,
        { IsConnected: false } => Colors.OrangeRed,
        { Camera.ShowInLayout: true } => Colors.LimeGreen,
        _ => Colors.Orange
    };

    public string OptionsLabel => "Opções de " + Name;

    public void Report(CameraState state, string message)
    {
        // "Conectando" mantém o que se sabia: abrir a câmera em outra tela não deve parecer uma queda.
        var wasConnected = IsConnected;
        if (state != CameraState.Connecting)
            IsConnected = state == CameraState.Live;

        State = state;
        Message = message;

        // O reinício termina quando a câmera cai e volta.
        if (_isRebooting && IsConnected && !wasConnected)
            SetReboot(rebooting: false, "A câmera reiniciou e está conectada.");
        else if (!_isRebooting && IsConnected != wasConnected)
            Notice = "";

        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        Refresh();
    }

    public void SetDeviceId(string deviceId) => Camera = Camera with { DeviceId = deviceId };

    public void SetShown(bool shown)
    {
        Camera = Camera with { ShowInLayout = shown };
        Refresh();
    }

    public void Replace(Camera camera, CameraCredentials credentials, string? previousAddress = null)
    {
        Camera = camera;
        Credentials = credentials;
        PreviousAddress = previousAddress;
        IsConnected = false;
        Notice = "";
        Report(CameraState.Connecting, "Conectando...");
        Replaced?.Invoke();
    }

    /// <summary>Confere se a câmera responde, sem abrir o vídeo.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        // Insistir com a senha errada pode bloquear a conta na câmera.
        if (State == CameraState.Failed)
            return;

        var camera = Camera;
        var (state, message) = (CameraState.Live, "Conectada");
        try
        {
            await CameraProbe.CheckAsync(camera, Credentials, ct);
        }
        catch (CameraAuthException ex)
        {
            (state, message) = (CameraState.Failed, ex.Message);
        }
        catch (CameraException ex)
        {
            (state, message) = (CameraState.Retrying, ex.Message);
        }

        if (camera == Camera && !ct.IsCancellationRequested)
            Report(state, message);
    }

    public async Task RebootAsync()
    {
        var reboot = ++_rebootCount;
        SetReboot(rebooting: true, "Enviando o comando...");

        try
        {
            using var onvif = new OnvifClient(Camera.Host, Camera.OnvifPort, Credentials);
            await onvif.RebootAsync();
            SetReboot(rebooting: true, "Reiniciando. A câmera volta sozinha em um ou dois minutos.");
        }
        catch (CameraException ex)
        {
            SetReboot(rebooting: false, ex.Message);
            return;
        }

        await Task.Delay(RebootTimeout);

        // Pode já ter terminado, e até haver um reinício mais novo em andamento.
        if (_isRebooting && reboot == _rebootCount)
            SetReboot(rebooting: false, IsConnected
                ? "A câmera recebeu o comando, mas não reiniciou."
                : "A câmera ainda não voltou. Confira se ela está ligada e na rede.");
    }

    private void SetReboot(bool rebooting, string notice)
    {
        _isRebooting = rebooting;
        Notice = notice;
        Refresh();
    }

    // Sem nome, avisa que qualquer campo pode ter mudado.
    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

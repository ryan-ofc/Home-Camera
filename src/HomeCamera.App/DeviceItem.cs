using System.ComponentModel;
using System.Windows;
using HomeCamera.Core;

namespace HomeCamera.App;

public enum DeviceStatus
{
    /// <summary>Conectada e aparecendo no layout: bolinha verde.</summary>
    Shown,

    /// <summary>Conectada, mas fora do layout: bolinha vermelha.</summary>
    Hidden,

    /// <summary>Sem conexão: X vermelho.</summary>
    Offline
}

/// <summary>Linha da lista Dispositivos. Lê tudo do quadro da câmera, que é quem conhece o estado.</summary>
public sealed class DeviceItem : INotifyPropertyChanged
{
    private static readonly TimeSpan RebootTimeout = TimeSpan.FromMinutes(4);

    private bool _isOpen;
    private bool _isRebooting;
    private bool _wasConnected;
    private int _rebootCount;

    public DeviceItem(CameraTile tile)
    {
        Tile = tile;
        tile.ConnectionChanged += (_, _) => OnConnectionChanged();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public CameraTile Tile { get; }

    public string Name => Tile.Camera.Name;

    public string Address => Tile.Camera.Address;

    public string AddressText => Tile.PreviousAddress is null ? Address : Address + " · IP atualizado";

    // Com uma câmera ampliada, as outras ficam fora do layout até voltar para a grade.
    public bool IsShown => Tile.Visibility == Visibility.Visible;

    public DeviceStatus Status =>
        !Tile.IsConnected ? DeviceStatus.Offline
        : IsShown ? DeviceStatus.Shown
        : DeviceStatus.Hidden;

    public string StatusText => (Status switch
    {
        DeviceStatus.Shown => "Conectada, no layout",
        DeviceStatus.Hidden => "Conectada, fora do layout",
        _ => "Não conectada. " + Tile.StateMessage
    }) + (Tile.PreviousAddress is { } previous ? $"\nO IP mudou e foi corrigido. Antes era {previous}" : "");

    public string RowHint => $"{StatusText}\nDois cliques para {ToggleText.ToLowerInvariant()}";

    public string OptionsLabel => "Opções de " + Name;

    public string ToggleText => IsShown ? "Desabilitar" : "Habilitar";

    public string ToggleHint => IsShown ? "Tira a câmera do layout" : "Mostra a câmera no layout";

    /// <summary>Só o ONVIF tem o comando de reiniciar.</summary>
    public bool CanReboot => Tile.Camera.RtspUrl is null && !_isRebooting;

    public string RebootHint => Tile.Camera.RtspUrl is null
        ? "Reinicia o aparelho. A câmera fica um ou dois minutos fora do ar"
        : "Não disponível: câmeras cadastradas por URL RTSP não aceitam este comando";

    /// <summary>Aviso no quadro de opções, ou vazio.</summary>
    public string Notice { get; private set; } = "";

    /// <summary>Se o quadro de opções está aberto.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (_isOpen == value)
                return;

            _isOpen = value;
            if (!value && !_isRebooting)
                Notice = "";

            Refresh();
            if (value)
                Opened?.Invoke(this);
        }
    }

    public event Action<DeviceItem>? Opened;

    /// <summary>Se a câmera aparece no resultado da pesquisa.</summary>
    public bool IsMatch { get; private set; } = true;

    public void ApplySearch(string search)
    {
        IsMatch = Tile.Camera.Matches(search);
        Refresh();
    }

    /// <summary>É o texto que os leitores de tela falam para a linha.</summary>
    public override string ToString() => Name;

    public async Task RebootAsync()
    {
        var reboot = ++_rebootCount;
        SetReboot(rebooting: true, "Enviando o comando...");

        try
        {
            await Tile.RebootAsync();
            SetReboot(rebooting: true, "Reiniciando. A câmera volta sozinha em um ou dois minutos.");
        }
        catch (CameraException ex)
        {
            SetReboot(rebooting: false, ex.Message);
            return;
        }

        await Task.Delay(RebootTimeout);

        // Pode já ter terminado, e até haver um reinício mais novo em andamento.
        if (!_isRebooting || reboot != _rebootCount)
            return;

        SetReboot(rebooting: false, Tile.IsConnected
            ? "A câmera recebeu o comando, mas não reiniciou."
            : "A câmera ainda não voltou. Confira se ela está ligada e na rede.");
    }

    // O reinício termina quando a câmera cai e volta.
    private void OnConnectionChanged()
    {
        var returned = Tile.IsConnected && !_wasConnected;
        _wasConnected = Tile.IsConnected;

        if (_isRebooting && returned)
            SetReboot(rebooting: false, "A câmera reiniciou e está conectada.");
        else
            Refresh();
    }

    private void SetReboot(bool rebooting, string notice)
    {
        _isRebooting = rebooting;
        Notice = notice;
        Refresh();
    }

    /// <summary>Avisa a tela de que qualquer campo pode ter mudado.</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

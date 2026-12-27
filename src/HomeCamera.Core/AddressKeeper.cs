using System.Net.Sockets;

namespace HomeCamera.Core;

/// <summary>Uma câmera salva e o estado da conexão dela.</summary>
public interface IWatchedCamera
{
    Camera Camera { get; }

    bool IsConnected { get; }

    event EventHandler? ConnectionChanged;
}

/// <summary>
/// Cuida para que cada câmera seja achada mesmo quando o roteador muda o IP dela: guarda a identificação do aparelho
/// enquanto ela está conectada e a procura na rede quando some. Tudo acontece na thread da tela, onde deve ser criado.
/// </summary>
public sealed class AddressKeeper
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OfflineBeforeSearch = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SearchInterval = TimeSpan.FromMinutes(3);

    private readonly CameraFinder _finder;
    private readonly Dictionary<IWatchedCamera, DateTime> _offlineSince = [];
    private readonly HashSet<IWatchedCamera> _connected = [];
    private DateTime _lastSearch = DateTime.MinValue;
    private bool _isSearching;

    public AddressKeeper(CameraFinder? finder = null)
    {
        _finder = finder ?? new CameraFinder();
        _ = CheckAsync();
    }

    /// <summary>Descobriu a identificação da câmera conectada.</summary>
    public event Action<IWatchedCamera, string>? Identified;

    /// <summary>Achou câmeras ao procurar as que sumiram.</summary>
    public event Action<IReadOnlyList<FoundCamera>>? Found;

    public void Watch(IWatchedCamera camera)
    {
        _offlineSince[camera] = DateTime.UtcNow;
        camera.ConnectionChanged += OnConnectionChanged;
    }

    public void Forget(IWatchedCamera camera)
    {
        camera.ConnectionChanged -= OnConnectionChanged;
        _offlineSince.Remove(camera);
        _connected.Remove(camera);
    }

    private void OnConnectionChanged(object? sender, EventArgs e)
    {
        var camera = (IWatchedCamera)sender!;

        if (!camera.IsConnected)
        {
            _connected.Remove(camera);
            _offlineSince.TryAdd(camera, DateTime.UtcNow);
        }
        else if (_connected.Add(camera))
        {
            _offlineSince.Remove(camera);
            _ = IdentifyAsync(camera);
        }
    }

    private async Task IdentifyAsync(IWatchedCamera camera)
    {
        var address = camera.Camera.Address;

        string? id;
        try
        {
            id = await _finder.IdentifyAsync(address);
        }
        catch (SocketException)
        {
            return;
        }

        // A câmera pode ter sido removida ou mudada enquanto a resposta não vinha.
        if (id is null || !_connected.Contains(camera) || camera.Camera.Address != address || camera.Camera.DeviceId == id)
            return;

        // Outro aparelho responde neste IP: o roteador trocou os endereços, e a imagem é da câmera errada.
        if (camera.Camera.DeviceId is not null)
            await SearchAsync([camera]);
        else
            Identified?.Invoke(camera, id);
    }

    private async Task CheckAsync()
    {
        using var timer = new PeriodicTimer(CheckInterval);
        while (await timer.WaitForNextTickAsync())
            await SearchMissingAsync();
    }

    private async Task SearchMissingAsync()
    {
        var now = DateTime.UtcNow;
        if (now - _lastSearch < SearchInterval)
            return;

        var missing = _offlineSince
            .Where(p => p.Key.Camera.DeviceId is not null && now - p.Value >= OfflineBeforeSearch)
            .Select(p => p.Key)
            .ToList();

        if (missing.Count > 0)
            await SearchAsync(missing);
    }

    private async Task SearchAsync(IReadOnlyList<IWatchedCamera> cameras)
    {
        if (_isSearching)
            return;

        _isSearching = true;
        _lastSearch = DateTime.UtcNow;

        try
        {
            // Além da rede onde ela estava, pergunta na deste aparelho: a operadora pode ter mudado a faixa de IPs.
            var networks = cameras.Select(c => NetworkRange.Around(c.Camera.Address)).OfType<NetworkRange>();
            var found = await _finder.AskAsync(networks, askLocalNetwork: true);

            if (found.Count > 0)
                Found?.Invoke(found);
        }
        catch (SocketException)
        {
            // Sem rede agora. A próxima verificação tenta de novo.
        }
        finally
        {
            _isSearching = false;
        }
    }
}

using System.Net.Sockets;
using System.Windows.Threading;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>
/// Cuida para que cada câmera seja achada mesmo quando o roteador muda o IP dela: guarda a identificação do aparelho
/// enquanto ela está conectada e a procura na rede quando some. Tudo acontece na thread da tela.
/// </summary>
public sealed class AddressKeeper
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OfflineBeforeSearch = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SearchInterval = TimeSpan.FromMinutes(3);

    private readonly CameraFinder _finder = new();
    private readonly Dictionary<CameraTile, DateTime> _offlineSince = [];
    private readonly HashSet<CameraTile> _connected = [];
    private DateTime _lastSearch = DateTime.MinValue;
    private bool _isSearching;

    public AddressKeeper()
    {
        var timer = new DispatcherTimer { Interval = CheckInterval };
        timer.Tick += (_, _) => _ = SearchMissingAsync();
        timer.Start();
    }

    /// <summary>Descobriu a identificação da câmera conectada.</summary>
    public event Action<CameraTile, string>? Identified;

    /// <summary>Achou câmeras ao procurar as que sumiram.</summary>
    public event Action<IReadOnlyList<FoundCamera>>? Found;

    public void Watch(CameraTile tile)
    {
        _offlineSince[tile] = DateTime.UtcNow;
        tile.ConnectionChanged += OnConnectionChanged;
    }

    public void Forget(CameraTile tile)
    {
        tile.ConnectionChanged -= OnConnectionChanged;
        _offlineSince.Remove(tile);
        _connected.Remove(tile);
    }

    private void OnConnectionChanged(object? sender, EventArgs e)
    {
        var tile = (CameraTile)sender!;

        if (!tile.IsConnected)
        {
            _connected.Remove(tile);
            _offlineSince.TryAdd(tile, DateTime.UtcNow);
        }
        else if (_connected.Add(tile))
        {
            _offlineSince.Remove(tile);
            _ = IdentifyAsync(tile);
        }
    }

    private async Task IdentifyAsync(CameraTile tile)
    {
        var address = tile.Camera.Address;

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
        if (id is null || !_connected.Contains(tile) || tile.Camera.Address != address || tile.Camera.DeviceId == id)
            return;

        // Outro aparelho responde neste IP: o roteador trocou os endereços, e a imagem é da câmera errada.
        if (tile.Camera.DeviceId is not null)
            await SearchAsync([tile]);
        else
            Identified?.Invoke(tile, id);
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

    private async Task SearchAsync(IReadOnlyList<CameraTile> tiles)
    {
        if (_isSearching)
            return;

        _isSearching = true;
        _lastSearch = DateTime.UtcNow;

        try
        {
            // Além da rede onde ela estava, pergunta na deste PC: a operadora pode ter mudado a faixa de IPs.
            var networks = tiles.Select(t => NetworkRange.Around(t.Camera.Address)).OfType<NetworkRange>();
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

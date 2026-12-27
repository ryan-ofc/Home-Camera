using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>Grade com todas as câmeras ao vivo.</summary>
public partial class MainWindow : Window
{
    private static readonly TimeSpan RecordingCloseTimeout = TimeSpan.FromSeconds(10);

    private readonly CameraStore _store;
    private readonly CredentialStore _credentials = new();
    private readonly CredentialStore _voiceCredentials = new(CredentialStore.VoicePrefix);
    private readonly List<CameraTile> _tiles = [];
    private readonly AddressKeeper _addresses = new();

    public MainWindow(CameraStore store, IEnumerable<Camera> cameras)
    {
        InitializeComponent();

        _store = store;
        Devices.RebootRequested += RebootCamera;
        Devices.ToggleRequested += ToggleShown;
        Devices.RemoveRequested += device => RemoveCamera(device.Tile);
        Devices.ConfigureRequested += device => ConfigureCamera(device.Tile);

        Devices.Finder.DescribeCamera = DescribeFound;
        Devices.Finder.Found += MoveCameras;
        Devices.Finder.AddRequested += found => AddCamera(new CameraDialog(found));
        _addresses.Found += MoveCameras;
        _addresses.Identified += SaveDeviceId;

        foreach (var camera in cameras)
            AddTile(camera, _credentials.Load(camera.Id) ?? new CameraCredentials(camera.Username, ""));

        ArrangeTiles();
    }

    // Um MP4 que não foi encerrado não abre, então o app espera as gravações terminarem.
    protected override void OnClosed(EventArgs e)
    {
        Task.WaitAll([.. _tiles.Select(t => t.StopRecordingAsync())], RecordingCloseTimeout);
        base.OnClosed(e);
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => AddCamera(new CameraDialog());

    private void FindButton_Click(object sender, RoutedEventArgs e) => Devices.OpenFinder();

    private void AddCamera(CameraDialog dialog)
    {
        dialog.Owner = this;
        if (dialog.ShowDialog() != true)
            return;

        var camera = dialog.Camera!;
        var saved = TrySave(() =>
        {
            _credentials.Save(camera.Id, dialog.Credentials!);
            _store.Save([.. _tiles.Select(t => t.Camera), camera]);
        });

        if (!saved)
            return;

        AddTile(camera, dialog.Credentials!);
        ArrangeTiles();
        Devices.Finder.Refresh();
    }

    private FinderRow DescribeFound(FoundCamera found)
    {
        var saved = CameraMatcher.FindSaved([.. _tiles.Select(t => t.Camera)], found);
        var tile = _tiles.Find(t => t.Camera == saved);
        return new FinderRow(found, saved?.Name, tile?.PreviousAddress is not null);
    }

    // Corrige as câmeras salvas que apareceram em outro IP.
    private async void MoveCameras(IReadOnlyList<FoundCamera> found)
    {
        var moved = CameraMatcher.FindMoved([.. _tiles.Select(t => t.Camera)], found)
            .ToDictionary(m => m.Camera.Id, m => m.NewHost);

        if (moved.Count == 0)
            return;

        SaveQuietly(_tiles.Select(t =>
            moved.TryGetValue(t.Camera.Id, out var host) ? t.Camera.WithAddress(host) : t.Camera));

        var updates = _tiles.Where(t => moved.ContainsKey(t.Camera.Id))
            .Select(t => t.MoveAsync(moved[t.Camera.Id]))
            .ToList();

        Devices.Refresh();
        Devices.ApplyFilter();
        await Task.WhenAll(updates);
    }

    private void SaveDeviceId(IWatchedCamera camera, string deviceId)
    {
        ((CameraTile)camera).SetDeviceId(deviceId);
        SaveQuietly(_tiles.Select(t => t.Camera));
    }

    // O usuário não pediu esta gravação. Se ela falhar, o app descobre tudo de novo na próxima vez.
    private void SaveQuietly(IEnumerable<Camera> cameras)
    {
        try
        {
            _store.Save(cameras);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async void ConfigureCamera(CameraTile tile)
    {
        var current = _credentials.Load(tile.Camera.Id) ?? new CameraCredentials(tile.Camera.Username, "");
        var dialog = new CameraDialog(tile.Camera, current, tile.CanMove) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        var camera = dialog.Camera!;
        var saved = TrySave(() =>
        {
            if (dialog.Credentials != current)
                _credentials.Save(camera.Id, dialog.Credentials!);

            _store.Save(_tiles.Select(t => t == tile ? camera : t.Camera));
        });

        if (!saved)
            return;

        // Só o movimento mudou: não há por que derrubar o vídeo nem a gravação.
        if (dialog.Credentials == current
            && camera == tile.Camera with { InvertPan = camera.InvertPan, InvertTilt = camera.InvertTilt })
        {
            tile.SetInversion(camera.InvertPan, camera.InvertTilt);
            return;
        }

        // O endereço pode ser agora o de outra câmera, que não deve entrar no mesmo vídeo.
        await tile.StopRecordingAsync();
        var update = tile.UpdateAsync(camera, dialog.Credentials!);
        Devices.Refresh();
        Devices.ApplyFilter();
        await update;
    }

    private async void RebootCamera(DeviceItem device)
    {
        var answer = MessageBox.Show(this,
            $"Reiniciar \"{device.Name}\"? Ela fica um ou dois minutos fora do ar.", "Reiniciar câmera",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes)
            await device.RebootAsync();
    }

    private async void RemoveCamera(CameraTile tile)
    {
        var answer = MessageBox.Show(this,
            $"Remover \"{tile.Camera.Name}\" e apagar a senha guardada?", "Remover câmera",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        var saved = TrySave(() =>
        {
            _store.Save(_tiles.Where(t => t != tile).Select(t => t.Camera));
            _credentials.Delete(tile.Camera.Id);
            _voiceCredentials.Delete(tile.Camera.Id);
        });

        if (!saved)
            return;

        if (tile.IsExpanded)
            ToggleExpanded(tile);

        _tiles.Remove(tile);
        TilesGrid.Children.Remove(tile);
        Devices.Remove(tile);
        _addresses.Forget(tile);
        Devices.Finder.Refresh();
        ArrangeTiles();
        await tile.CloseAsync();
    }

    private void AddTile(Camera camera, CameraCredentials credentials)
    {
        var tile = new CameraTile(camera, credentials);
        tile.ExpandRequested += (_, _) => ToggleExpanded(tile);

        _tiles.Add(tile);
        TilesGrid.Children.Add(tile);
        Devices.Add(tile);
        _addresses.Watch(tile);
        tile.Start();
    }

    private async void ToggleExpanded(CameraTile tile)
    {
        var change = tile.SetExpandedAsync(!tile.IsExpanded);
        ArrangeTiles();
        await change;
    }

    private async void ToggleShown(DeviceItem device)
    {
        var tile = device.Tile;
        var show = !device.IsShown;

        var saved = TrySave(() => _store.Save(
            _tiles.Select(t => t == tile ? t.Camera with { ShowInLayout = show } : t.Camera)));

        if (!saved)
            return;

        // Mexer no layout com uma câmera ampliada volta para a grade.
        if (_tiles.Find(t => t.IsExpanded) is { } expanded)
            ToggleExpanded(expanded);

        var change = tile.SetShownAsync(show);
        ArrangeTiles();
        await change;
    }

    private void ArrangeTiles()
    {
        var expanded = _tiles.Find(t => t.IsExpanded);
        var shown = expanded is null ? _tiles.FindAll(t => t.Camera.ShowInLayout) : [expanded];

        foreach (var tile in _tiles)
            tile.Visibility = shown.Contains(tile) ? Visibility.Visible : Visibility.Collapsed;

        TilesGrid.Columns = (int)Math.Ceiling(Math.Sqrt(shown.Count));
        EmptyPanel.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AllHiddenText.Visibility = _tiles.Count > 0 && shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Devices.Refresh();
    }

    private bool TrySave(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            MessageBox.Show(this, "Não foi possível salvar: " + ex.Message, "Home Camera",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _tiles.Find(t => t.IsExpanded) is { } expanded)
        {
            ToggleExpanded(expanded);
            e.Handled = true;
        }
    }
}

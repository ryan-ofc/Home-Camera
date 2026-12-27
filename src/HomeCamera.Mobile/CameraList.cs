using HomeCamera.Core;
using HomeCamera.Mobile.Device;

namespace HomeCamera.Mobile;

/// <summary>As câmeras cadastradas no celular.</summary>
public sealed class CameraList
{
    private readonly CameraStore _store = new(Path.Combine(FileSystem.AppDataDirectory, "cameras.json"));
    private readonly PasswordStore _passwords = new("camera:");
    private readonly List<CameraItem> _items = [];
    private AddressKeeper? _addresses;

    public IReadOnlyList<CameraItem> Items => _items;

    public CameraFinder Finder { get; } = new(findLocalAddress: LocalNetwork.FindAddress);

    public async Task LoadAsync()
    {
        if (_addresses is not null)
            return;

        _addresses = new AddressKeeper(Finder);
        _addresses.Found += Move;
        _addresses.Identified += (camera, deviceId) =>
        {
            ((CameraItem)camera).SetDeviceId(deviceId);
            SaveQuietly();
        };

        foreach (var camera in _store.Load())
            Add(new CameraItem(camera, new CameraCredentials(camera.Username, await _passwords.LoadAsync(camera.Id) ?? "")));
    }

    public async Task AddAsync(Camera camera, CameraCredentials credentials)
    {
        await _passwords.SaveAsync(camera.Id, credentials.Password);
        _store.Save([.. _items.Select(i => i.Camera), camera]);
        Add(new CameraItem(camera, credentials));
    }

    public async Task UpdateAsync(CameraItem item, Camera camera, CameraCredentials credentials)
    {
        if (credentials != item.Credentials)
            await _passwords.SaveAsync(camera.Id, credentials.Password);

        _store.Save(_items.Select(i => i == item ? camera : i.Camera));
        item.Replace(camera, credentials);
    }

    public void SetShown(CameraItem item, bool shown)
    {
        _store.Save(_items.Select(i => i == item ? i.Camera with { ShowInLayout = shown } : i.Camera));
        item.SetShown(shown);
    }

    public void Remove(CameraItem item)
    {
        _store.Save(_items.Where(i => i != item).Select(i => i.Camera));
        _passwords.Delete(item.Camera.Id);
        VoiceLogin.Delete(item.Camera.Id);
        _items.Remove(item);
        _addresses?.Forget(item);
    }

    /// <summary>Corrige as câmeras salvas que apareceram em outro IP.</summary>
    public void Move(IReadOnlyList<FoundCamera> found)
    {
        var moved = CameraMatcher.FindMoved([.. _items.Select(i => i.Camera)], found);
        foreach (var (camera, host) in moved)
        {
            _items.Find(i => i.Camera.Id == camera.Id)!
                .Replace(camera.WithAddress(host), _items.Find(i => i.Camera.Id == camera.Id)!.Credentials, camera.Address);
        }

        if (moved.Count > 0)
            SaveQuietly();
    }

    public FinderRow Describe(FoundCamera found)
    {
        var saved = CameraMatcher.FindSaved([.. _items.Select(i => i.Camera)], found);
        var item = _items.Find(i => i.Camera == saved);
        return new FinderRow(found, saved?.Name, item?.PreviousAddress is not null);
    }

    private void Add(CameraItem item)
    {
        _items.Add(item);
        _addresses!.Watch(item);
    }

    // O usuário não pediu esta gravação. Se ela falhar, o app descobre tudo de novo na próxima vez.
    private void SaveQuietly()
    {
        try
        {
            _store.Save(_items.Select(i => i.Camera));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

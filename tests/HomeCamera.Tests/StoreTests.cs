using HomeCamera.Core;

namespace HomeCamera.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "HomeCameraTests-" + Guid.NewGuid());

    [Fact]
    public void CameraStore_WithoutFile_LoadsEmptyList() =>
        Assert.Empty(new CameraStore(Path.Combine(_folder, "cameras.json")).Load());

    [Fact]
    public void CameraStore_LoadsWhatWasSaved()
    {
        var store = new CameraStore(Path.Combine(_folder, "cameras.json"));
        Camera[] cameras =
        [
            new(Guid.NewGuid(), "Portão", "192.168.0.10", 80, "admin"),
            new(Guid.NewGuid(), "Quintal", "", RtspUrl: "rtsp://192.168.0.11/live", ShowInLayout: false)
        ];

        store.Save([]);
        store.Save(cameras);

        Assert.Equal(cameras, store.Load());
    }

    [Fact]
    public void CameraStore_FileFromBeforeShowInLayout_ShowsTheCamera()
    {
        var store = new CameraStore(Path.Combine(_folder, "cameras.json"));
        Directory.CreateDirectory(_folder);
        File.WriteAllText(store.FilePath,
            """[{"Id":"11111111-1111-1111-1111-111111111111","Name":"Portão","Host":"192.168.0.10","OnvifPort":80,"Username":"admin","RtspUrl":null}]""");

        Assert.True(store.Load().Single().ShowInLayout);
    }

    // Prefixo próprio: o teste usa o cofre real do Windows, sem tocar nas senhas do app.
    [Theory]
    [InlineData("sênha ç 123")]
    [InlineData("")]
    public void CredentialStore_SavesLoadsAndDeletes(string password)
    {
        var store = new CredentialStore("HomeCameraTests:");
        var id = Guid.NewGuid();
        var credentials = new CameraCredentials("admin", password);

        try
        {
            store.Save(id, credentials);
            Assert.Equal(credentials, store.Load(id));
        }
        finally
        {
            store.Delete(id);
        }

        Assert.Null(store.Load(id));
        store.Delete(id);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}

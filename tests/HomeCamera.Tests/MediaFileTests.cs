using HomeCamera.Core;

namespace HomeCamera.Tests;

public sealed class MediaFileTests : IDisposable
{
    private static readonly DateTime Time = new(2026, 12, 26, 15, 12, 28);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "HomeCameraTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Portão", "Portão 2026-12-26 15-12-28.jpg")]
    [InlineData("..\\Sala: 1/2", "..-Sala- 1-2 2026-12-26 15-12-28.jpg")]
    public void Create_UsesCameraNameAndTime(string camera, string expected)
    {
        using var file = MediaFile.Create([_folder], camera, Time, ".jpg");

        Assert.Equal(Path.Combine(_folder, expected), file.Name);
    }

    [Fact]
    public void Create_TwiceInTheSameSecond_KeepsBothPhotos()
    {
        MediaFile.Create([_folder], "Portão", Time, ".jpg").Dispose();
        MediaFile.Create([_folder], "Portão", Time, ".jpg").Dispose();

        Assert.Equal(["Portão 2026-12-26 15-12-28 (2).jpg", "Portão 2026-12-26 15-12-28.jpg"],
            Directory.GetFiles(_folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Create_WithHugeName_StillFits()
    {
        using var file = MediaFile.Create([_folder], new string('a', 500), Time, ".jpg");

        Assert.True(Path.GetFileName(file.Name).Length < 120);
    }

    [Fact]
    public void Create_WhenFolderIsBlocked_UsesTheNext()
    {
        // Um arquivo no lugar da pasta impede criá-la, como faz a proteção do Windows.
        Directory.CreateDirectory(_folder);
        var blocked = Path.Combine(_folder, "bloqueada");
        File.WriteAllText(blocked, "");
        var next = Path.Combine(_folder, "reserva");

        using var file = MediaFile.Create([blocked, next], "Portão", Time, ".jpg");

        Assert.Equal(next, Path.GetDirectoryName(file.Name));
        Assert.Throws<IOException>(() => MediaFile.Create([blocked], "Portão", Time, ".jpg"));
    }

    [Fact]
    public void DefaultFolders_AreOutsideTheFoldersWindowsProtects()
    {
        Environment.SpecialFolder[] protectedByWindows =
        [
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Favorites
        ];

        Assert.All(MediaFile.DefaultFolders, folder => Assert.DoesNotContain(protectedByWindows,
            special => folder.StartsWith(Environment.GetFolderPath(special) + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}

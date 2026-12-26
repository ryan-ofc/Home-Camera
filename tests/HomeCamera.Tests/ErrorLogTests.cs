using HomeCamera.Core;

namespace HomeCamera.Tests;

public sealed class ErrorLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

    private string FilePath => Path.Combine(_folder, "erros.txt");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Write_KeepsPreviousErrors()
    {
        var log = new ErrorLog("1.2.3", FilePath);

        Assert.True(log.Write(new InvalidOperationException("primeiro")));
        Assert.True(log.Write(new InvalidOperationException("segundo")));

        var text = File.ReadAllText(FilePath);
        Assert.Contains("Home Camera 1.2.3", text);
        Assert.Contains("primeiro", text);
        Assert.Contains("segundo", text);
    }

    [Theory]
    [InlineData("rtsp://admin:segredo@192.168.0.10:554/x")]
    [InlineData("rtsp://admin:segre@do@192.168.0.10:554/x")]
    public void Write_HidesPasswords(string address)
    {
        new ErrorLog("1", FilePath).Write(new InvalidOperationException($"Falhou em {address} agora"));

        var text = File.ReadAllText(FilePath);
        Assert.DoesNotContain("segre", text);
        Assert.Contains("rtsp://***@192.168.0.10:554/x agora", text);
    }

    [Fact]
    public void Write_WhenFileIsTooBig_StartsAgain()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, new string('x', 1024 * 1024 + 1));

        new ErrorLog("1", FilePath).Write(new InvalidOperationException("novo"));

        Assert.InRange(new FileInfo(FilePath).Length, 1, 1000);
    }

    [Fact]
    public void Write_WhenFolderIsNotAllowed_ReturnsFalse()
    {
        Directory.CreateDirectory(FilePath);

        Assert.False(new ErrorLog("1", FilePath).Write(new InvalidOperationException("x")));
    }
}

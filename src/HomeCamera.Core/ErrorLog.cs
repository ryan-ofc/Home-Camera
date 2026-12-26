using System.Text.RegularExpressions;

namespace HomeCamera.Core;

/// <summary>Registra os erros imprevistos em um arquivo (por padrão, %APPDATA%\HomeCamera\erros.txt).</summary>
/// <param name="version">Versão do app, que ajuda a entender o relato.</param>
public sealed partial class ErrorLog(string version, string? path = null)
{
    private const long MaxSize = 1024 * 1024;

    private readonly Lock _lock = new();

    public string FilePath { get; } = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HomeCamera", "erros.txt");

    /// <summary>Acrescenta o erro ao arquivo. Retorna false se não deu para gravar.</summary>
    public bool Write(Exception error)
    {
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} · Home Camera {version} · {Environment.OSVersion.VersionString}\n" +
            $"{HidePasswords(error.ToString())}\n\n";

        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

                // Um erro que se repete não pode encher o disco.
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxSize)
                    File.WriteAllText(FilePath, text);
                else
                    File.AppendAllText(FilePath, text);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Os endereços de vídeo levam o usuário e a senha: rtsp://usuario:senha@ip.
    private static string HidePasswords(string text) => LoginInAddress().Replace(text, "://***@");

    [GeneratedRegex(@"://[^\s/]*@")]
    private static partial Regex LoginInAddress();
}

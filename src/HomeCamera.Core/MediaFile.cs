using System.Globalization;

namespace HomeCamera.Core;

/// <summary>Cria os arquivos das fotos e dos vídeos, com nome da câmera, data e hora.</summary>
public static class MediaFile
{
    private const int MaxNameLength = 80;

    /// <summary>
    /// Onde salvar, em ordem de preferência. Ficam fora de Imagens e Documentos de propósito: a proteção contra
    /// ransomware do Windows (Acesso Controlado a Pastas) impede apps que ela não conhece de gravar ali.
    /// </summary>
    public static IReadOnlyList<string> DefaultFolders { get; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Home Camera"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HomeCamera", "Fotos")
    ];

    /// <summary>
    /// Abre um arquivo novo na primeira pasta que aceitar, criando-a se preciso.
    /// Nunca substitui um arquivo que já existe.
    /// </summary>
    public static FileStream Create(IReadOnlyList<string> folders, string cameraName, DateTime time, string extension)
    {
        foreach (var folder in folders.SkipLast(1))
        {
            try
            {
                return Create(folder, cameraName, time, extension);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Pasta bloqueada: tenta a próxima.
            }
        }

        return Create(folders[^1], cameraName, time, extension);
    }

    private static FileStream Create(string folder, string cameraName, DateTime time, string extension)
    {
        Directory.CreateDirectory(folder);
        var name = BuildName(cameraName, time);

        for (var copy = 1; ; copy++)
        {
            var path = Path.Combine(folder, copy == 1 ? name + extension : $"{name} ({copy}){extension}");

            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Dois arquivos no mesmo segundo: tenta o próximo número.
            }
        }
    }

    /// <summary>O nome do arquivo, sem a extensão.</summary>
    public static string BuildName(string cameraName, DateTime time) =>
        $"{Clean(cameraName)} {time.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)}";

    // O nome da câmera é livre, mas o Windows não aceita alguns caracteres em arquivos.
    private static string Clean(string name)
    {
        var clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim();
        return clean.Length > MaxNameLength ? clean[..MaxNameLength] : clean;
    }
}

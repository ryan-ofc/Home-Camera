using System.Text.Json;

namespace HomeCamera.Core;

/// <summary>Guarda a lista de câmeras em um arquivo JSON (por padrão, %APPDATA%\HomeCamera\cameras.json).</summary>
public sealed class CameraStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string FilePath { get; } = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HomeCamera", "cameras.json");

    public List<Camera> Load()
    {
        if (!File.Exists(FilePath))
            return [];

        return JsonSerializer.Deserialize<List<Camera>>(File.ReadAllText(FilePath)) ?? [];
    }

    public void Save(IEnumerable<Camera> cameras)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

        // Grava ao lado e troca no fim: uma queda no meio da escrita não estraga a lista atual.
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(cameras, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
    }
}

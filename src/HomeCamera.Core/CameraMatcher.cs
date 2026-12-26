namespace HomeCamera.Core;

/// <summary>Liga as câmeras achadas na rede às que já estão salvas.</summary>
public static class CameraMatcher
{
    /// <summary>
    /// As câmeras salvas que estão em outro IP. Só entram as reconhecidas pela identificação do aparelho; na dúvida,
    /// como em câmeras baratas que repetem a mesma identificação, nada muda.
    /// </summary>
    public static IReadOnlyList<(Camera Camera, string NewHost)> FindMoved(
        IReadOnlyCollection<Camera> saved, IReadOnlyCollection<FoundCamera> found)
    {
        var moved = new List<(Camera, string)>();

        foreach (var camera in saved.Where(c => c.DeviceId is not null))
        {
            var places = found.Where(f => f.DeviceId == camera.DeviceId).ToList();

            if (places is [var place] && place.Host != camera.Address
                && saved.Count(c => c.DeviceId == camera.DeviceId) == 1)
            {
                moved.Add((camera, place.Host));
            }
        }

        return moved;
    }

    /// <summary>A câmera salva que corresponde à achada, ou null se ela for nova.</summary>
    public static Camera? FindSaved(IReadOnlyCollection<Camera> saved, FoundCamera found) =>
        saved.FirstOrDefault(c => c.Address == found.Host)
        ?? (found.DeviceId is null ? null : saved.FirstOrDefault(c => c.DeviceId == found.DeviceId));
}

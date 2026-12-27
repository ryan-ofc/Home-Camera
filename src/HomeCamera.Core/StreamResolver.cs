namespace HomeCamera.Core;

public enum StreamQuality
{
    /// <summary>Menor resolução: leve o bastante para várias câmeras lado a lado.</summary>
    Light,

    /// <summary>Maior resolução que a câmera tem.</summary>
    Best
}

/// <summary>O vídeo a abrir.</summary>
/// <param name="HasOtherQuality">Se a câmera tem mais de uma qualidade para escolher.</param>
/// <param name="MoveProfile">O perfil a usar nos comandos de movimento, ou null se a câmera não se move.</param>
public sealed record ResolvedStream(Uri Uri, bool HasOtherQuality, string? MoveProfile = null);

/// <summary>Descobre qual URL RTSP abrir para uma câmera.</summary>
public static class StreamResolver
{
    public static async Task<ResolvedStream> ResolveAsync(
        Camera camera, CameraCredentials credentials, StreamQuality quality, CancellationToken ct = default)
    {
        if (camera.RtspUrl is not null)
            return new ResolvedStream(new Uri(camera.RtspUrl), HasOtherQuality: false);

        using var onvif = new OnvifClient(camera.Host, camera.OnvifPort, credentials);
        var streams = await onvif.GetStreamsAsync(ct);
        var stream = Choose(streams, quality);

        // Há câmeras que só ligam o movimento a um dos perfis.
        var moveProfile = stream.MoveProfile ?? streams.FirstOrDefault(s => s.MoveProfile is not null)?.MoveProfile;
        return new ResolvedStream(stream.Uri, HasQualities(streams), moveProfile);
    }

    /// <summary>Se a menor e a maior qualidade são vídeos diferentes. Há câmeras que só têm um.</summary>
    public static bool HasQualities(IReadOnlyList<CameraStream> streams) =>
        Choose(streams, StreamQuality.Light).Uri != Choose(streams, StreamQuality.Best).Uri;

    /// <summary>Monta a URL com o login, só para abrir o vídeo. Não deve ser gravada nem mostrada.</summary>
    public static Uri WithCredentials(Uri uri, CameraCredentials credentials)
    {
        if (credentials.Username.Length == 0)
            return uri;

        return new UriBuilder(uri)
        {
            UserName = Uri.EscapeDataString(credentials.Username),
            Password = Uri.EscapeDataString(credentials.Password)
        }.Uri;
    }

    public static CameraStream Choose(IReadOnlyList<CameraStream> streams, StreamQuality quality)
    {
        if (streams.Count == 0)
            throw new CameraException("A câmera não informou nenhum vídeo.");

        // Sem as resoluções, vale a convenção: o primeiro perfil é o principal e o último é o mais leve.
        if (streams.Any(s => s.Width == 0 || s.Height == 0))
            return quality == StreamQuality.Best ? streams[0] : streams[^1];

        return quality == StreamQuality.Best
            ? streams.MaxBy(s => s.Width * s.Height)!
            : streams.MinBy(s => s.Width * s.Height)!;
    }
}

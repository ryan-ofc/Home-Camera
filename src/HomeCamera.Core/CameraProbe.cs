using System.Net.Sockets;

namespace HomeCamera.Core;

/// <summary>Verifica se uma câmera responde, sem abrir o vídeo.</summary>
public static class CameraProbe
{
    private const int DefaultRtspPort = 554;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Devolve o melhor vídeo da câmera, ou null em câmeras com URL fixa: nelas só dá para saber que a porta
    /// responde, sem conferir o usuário e a senha.
    /// </summary>
    /// <exception cref="CameraException">A câmera não respondeu ou recusou o login.</exception>
    public static async Task<CameraStream?> CheckAsync(
        Camera camera, CameraCredentials credentials, CancellationToken ct = default)
    {
        if (camera.RtspUrl is null)
        {
            using var onvif = new OnvifClient(camera.Host, camera.OnvifPort, credentials);
            return StreamResolver.Choose(await onvif.GetStreamsAsync(ct), StreamQuality.Best);
        }

        var uri = new Uri(camera.RtspUrl);
        var port = uri.Port > 0 ? uri.Port : DefaultRtspPort;

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, port, ct).AsTask().WaitAsync(ConnectTimeout, ct);
            return null;
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException)
        {
            throw new CameraException($"Sem resposta de {uri.Host}:{port}. Confira a URL e a rede.", ex);
        }
    }
}

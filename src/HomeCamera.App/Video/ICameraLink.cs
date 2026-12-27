using HomeCamera.Core;

namespace HomeCamera.App.Video;

/// <summary>Ligação com uma câmera, com ou sem vídeo. Os eventos chegam em threads de segundo plano.</summary>
public interface ICameraLink : IAsyncDisposable
{
    event Action<CameraState, string>? StateChanged;

    void Start();
}

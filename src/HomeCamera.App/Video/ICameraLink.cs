namespace HomeCamera.App.Video;

public enum CameraState
{
    Connecting,

    /// <summary>Conectada: mandando vídeo ou, fora do layout, respondendo.</summary>
    Live,

    /// <summary>Caiu e vai tentar de novo sozinha.</summary>
    Retrying,

    /// <summary>Parou de vez: só volta depois que o usuário corrigir o cadastro.</summary>
    Failed
}

/// <summary>Ligação com uma câmera, com ou sem vídeo. Os eventos chegam em threads de segundo plano.</summary>
public interface ICameraLink : IAsyncDisposable
{
    event Action<CameraState, string>? StateChanged;

    void Start();
}

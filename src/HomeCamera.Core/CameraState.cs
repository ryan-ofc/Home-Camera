namespace HomeCamera.Core;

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

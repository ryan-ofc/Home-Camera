namespace HomeCamera.Mobile;

/// <summary>Tela que usa a rede ou a câmera enquanto aparece.</summary>
public interface IScreen
{
    void Resume();

    /// <summary>A tela, ou o app inteiro, saiu da frente.</summary>
    void Pause();
}

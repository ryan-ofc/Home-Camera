namespace HomeCamera.Core;

/// <summary>
/// Gira uma câmera motorizada enquanto um botão está apertado. Se os pedidos chegam mais rápido do que a câmera
/// responde, vale o último, e o de parar nunca se perde.
/// </summary>
/// <param name="profile">O perfil que aceita movimento, em <see cref="ResolvedStream.MoveProfile"/>.</param>
/// <param name="failed">Recebe o motivo quando a câmera não obedece. É chamado fora da thread da tela.</param>
public sealed class CameraMover(
    Camera camera, CameraCredentials credentials, string profile, Action<string> failed,
    HttpMessageHandler? handler = null) : IAsyncDisposable
{
    // Um toque rápido ainda precisa mover um pouco.
    private static readonly TimeSpan MinMove = TimeSpan.FromMilliseconds(200);

    // As câmeras param sozinhas depois de alguns segundos, que é a proteção para quando a conexão cai no meio.
    private static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan PrepareInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StopRetryDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);
    private const int StopAttempts = 3;

    private static readonly (double Pan, double Tilt) Still = (0, 0);

    private readonly OnvifClient _onvif = new(camera.Host, camera.OnvifPort, credentials, handler);
    private readonly SemaphoreSlim _changed = new(0);
    private readonly Lock _lock = new();
    private (double Pan, double Tilt) _wanted;
    private Task _loop = Task.CompletedTask;
    private bool _isRunning;
    private DateTime _prepared = DateTime.MinValue;

    /// <summary>Troca esquerda e direita, como em <see cref="Camera.InvertPan"/>. Vale a partir do próximo movimento.</summary>
    public bool InvertPan { get; set; } = camera.InvertPan;

    /// <summary>Troca cima e baixo, como em <see cref="Camera.InvertTilt"/>. Vale a partir do próximo movimento.</summary>
    public bool InvertTilt { get; set; } = camera.InvertTilt;

    /// <summary>Começa a girar, muda de direção ou, com tudo em zero, para.</summary>
    /// <param name="pan">De -1 (esquerda) a 1 (direita).</param>
    /// <param name="tilt">De -1 (baixo) a 1 (cima).</param>
    public void Move(double pan, double tilt)
    {
        lock (_lock)
        {
            _wanted = (InvertPan ? 0 - pan : pan, InvertTilt ? 0 - tilt : tilt);

            if (_isRunning)
            {
                _changed.Release();
            }
            else if (_wanted != Still)
            {
                var first = _wanted;
                _isRunning = true;
                _loop = Task.Run(() => RunAsync(first));
            }
        }
    }

    public void Stop() => Move(0, 0);

    private async Task RunAsync((double Pan, double Tilt) direction)
    {
        try
        {
            await PrepareAsync();

            while (true)
            {
                if (direction == Still)
                {
                    await StopCameraAsync();
                }
                else
                {
                    await _onvif.MoveAsync(profile, direction.Pan, direction.Tilt);
                    await Task.Delay(MinMove);
                    await _changed.WaitAsync(RenewInterval);
                }

                lock (_lock)
                {
                    if (direction == Still && _wanted == Still)
                    {
                        _isRunning = false;
                        return;
                    }

                    direction = _wanted;
                }
            }
        }
        catch (Exception ex)
        {
            // A resposta pode ter se perdido com a câmera já girando.
            if (direction != Still)
                await TryStopAsync();

            // Se a câmera reiniciou, o relógio dela pode ter mudado.
            _prepared = DateTime.MinValue;

            lock (_lock)
            {
                _wanted = Still;
                _isRunning = false;
            }

            failed(ex is CameraException ? ex.Message : "Não foi possível mover a câmera: " + ex.Message);
        }
    }

    // Refeito de tempos em tempos, porque o login depende do relógio da câmera.
    private async Task PrepareAsync()
    {
        if (DateTime.UtcNow - _prepared < PrepareInterval)
            return;

        await _onvif.PrepareMoveAsync();
        _prepared = DateTime.UtcNow;
    }

    private async Task StopCameraAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _onvif.StopAsync(profile);
                return;
            }
            catch (CameraException ex) when (attempt < StopAttempts && ex is not CameraAuthException)
            {
                await Task.Delay(StopRetryDelay);
            }
        }
    }

    private async Task TryStopAsync()
    {
        try
        {
            await _onvif.StopAsync(profile);
        }
        catch (Exception)
        {
            // O motivo que interessa é o da primeira falha.
        }
    }

    /// <summary>Para a câmera, se estiver girando, e encerra.</summary>
    public async ValueTask DisposeAsync()
    {
        Stop();
        await Task.WhenAny(_loop, Task.Delay(CloseTimeout));
        _onvif.Dispose();
    }
}

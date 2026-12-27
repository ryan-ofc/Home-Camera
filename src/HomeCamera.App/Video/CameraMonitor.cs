using HomeCamera.Core;

namespace HomeCamera.App.Video;

/// <summary>Acompanha uma câmera fora do layout: confere de tempos em tempos se ela responde, sem baixar vídeo.</summary>
public sealed class CameraMonitor(Camera camera, CameraCredentials credentials) : ICameraLink
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _cts = new();
    private Task _loop = Task.CompletedTask;

    public event Action<CameraState, string>? StateChanged;

    public void Start() => _loop = Task.Run(() => RunAsync(_cts.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                try
                {
                    await CameraProbe.CheckAsync(camera, credentials, ct);
                    Report(CameraState.Live, "Conectada");
                }
                catch (CameraAuthException ex)
                {
                    // Insistir com a senha errada pode bloquear a conta na câmera.
                    Report(CameraState.Failed, ex.Message);
                    return;
                }
                catch (CameraException ex)
                {
                    Report(CameraState.Retrying, ex.Message);
                }

                await Task.Delay(CheckInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A câmera voltou para o layout, foi removida ou o app fechou.
        }
        catch (Exception ex)
        {
            Report(CameraState.Failed, "Erro inesperado: " + ex.Message);
        }
    }

    private void Report(CameraState state, string message) => StateChanged?.Invoke(state, message);

    public async ValueTask DisposeAsync()
    {
        StateChanged = null;
        await _cts.CancelAsync();
        await _loop;
        _cts.Dispose();
    }
}

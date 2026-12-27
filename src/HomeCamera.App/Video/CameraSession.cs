using HomeCamera.Core;

namespace HomeCamera.App.Video;

/// <summary>
/// Mantém uma câmera ao vivo: conecta, vigia se os quadros continuam chegando e reconecta quando param.
/// </summary>
public sealed class CameraSession(
    Camera camera, CameraCredentials credentials, StreamQuality quality, FrameBuffer buffer)
    : ICameraLink
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _cts = new();
    private Task _loop = Task.CompletedTask;

    public event Action<CameraState, string>? StateChanged;

    public event Action? FrameArrived;

    /// <summary>Descobriu o vídeo e o que a câmera oferece.</summary>
    public event Action<ResolvedStream>? Resolved;

    /// <summary>O endereço do vídeo aberto por último.</summary>
    public Uri? StreamUri { get; private set; }

    public void Start() => _loop = Task.Run(() => RunAsync(_cts.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        var retryDelay = MinRetryDelay;

        while (!ct.IsCancellationRequested)
        {
            string problem;

            try
            {
                Report(CameraState.Connecting, "Conectando...");
                var stream = await StreamResolver.ResolveAsync(camera, credentials, quality, ct);
                StreamUri = stream.Uri;
                Resolved?.Invoke(stream);

                using var player = new VideoPlayer(stream.Uri, credentials, buffer, () => FrameArrived?.Invoke());
                player.Play();
                problem = await WatchAsync(player, ct);

                if (player.FrameCount > 0)
                    retryDelay = MinRetryDelay;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (CameraAuthException ex)
            {
                // Insistir com a senha errada pode bloquear a conta na câmera.
                Report(CameraState.Failed, ex.Message);
                return;
            }
            catch (CameraException ex)
            {
                problem = ex.Message;
            }
            catch (Exception ex)
            {
                Report(CameraState.Failed, "Erro inesperado: " + ex.Message);
                return;
            }

            Report(CameraState.Retrying, $"{problem} Nova tentativa em {retryDelay.TotalSeconds:0} s.");

            try
            {
                await Task.Delay(retryDelay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }

    // Só retorna quando o vídeo para, com o motivo.
    private async Task<string> WatchAsync(VideoPlayer player, CancellationToken ct)
    {
        var lastCount = 0L;
        var lastChange = Environment.TickCount64;

        while (true)
        {
            await Task.Delay(PollInterval, ct);

            var count = player.FrameCount;
            if (count != lastCount)
            {
                if (lastCount == 0)
                    Report(CameraState.Live, "Ao vivo");

                lastCount = count;
                lastChange = Environment.TickCount64;
            }

            if (player.Ended)
                return count == 0 ? "Não foi possível abrir o vídeo. Confira o endereço, o usuário e a senha." : "A câmera encerrou o vídeo.";

            var silence = TimeSpan.FromMilliseconds(Environment.TickCount64 - lastChange);
            if (silence > (count == 0 ? FirstFrameTimeout : StallTimeout))
                return count == 0 ? "A câmera não enviou imagem." : "A imagem parou.";
        }
    }

    private void Report(CameraState state, string message) => StateChanged?.Invoke(state, message);

    public async ValueTask DisposeAsync()
    {
        StateChanged = null;
        FrameArrived = null;
        Resolved = null;
        await _cts.CancelAsync();
        await _loop;
        _cts.Dispose();
    }
}

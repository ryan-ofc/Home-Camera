using System.Net.Sockets;

namespace HomeCamera.Core;

/// <summary>Mantém o som de uma câmera chegando, e reconecta se ele cair.</summary>
/// <param name="findUri">Diz o endereço atual do vídeo, que muda se a câmera trocar de IP.</param>
/// <param name="received">Recebe as amostras e quantas são por segundo.</param>
/// <param name="openDecoder">Escolhe como abrir o som, ou null se não sabe. Sem ele, só o G.711 é aceito.</param>
public sealed class AudioReceiver(
    Func<Uri?> findUri, CameraCredentials credentials, Action<short[], int> received,
    Func<AudioTrack, ISoundDecoder?>? openDecoder = null) : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _cts = new();
    private Task _loop = Task.CompletedTask;

    /// <summary>Termina quando é encerrado, ou sozinho se não adianta insistir: a câmera não tem som.</summary>
    public Task Completion => _loop;

    public void Start() => _loop = Task.Run(() => RunAsync(_cts.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (findUri() is { } uri && !await ReceiveAsync(uri, ct))
                    return;
            }
            catch (CameraAuthException)
            {
                // Insistir pode bloquear a conta na câmera.
                return;
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                // Caiu, demorou ou foi encerrado.
            }
            catch (Exception)
            {
                // Um defeito no som não pode custar o vídeo que está sendo gravado: ele segue mudo.
                return;
            }

            await Task.Delay(RetryDelay, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // Retorna false se não adianta tentar de novo.
    private async Task<bool> ReceiveAsync(Uri uri, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);

        using var client = await RtspClient.OpenAsync(uri, credentials, AudioTrack.Parse, timeout.Token);
        if (client is null)
            return false;

        using var decoder = (openDecoder ?? G711Decoder.TryOpen)((AudioTrack)client.Track);
        if (decoder is null)
            return false;

        await client.ReadAsync(packet =>
        {
            timeout.CancelAfter(Timeout);
            var (samples, rate) = decoder.Decode(packet.Payload.Span);
            if (samples.Length > 0)
                received(samples, rate);
        }, timeout.Token);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        await _loop;
        _cts.Dispose();
    }
}

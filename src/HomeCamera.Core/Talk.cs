using System.Threading.Channels;

namespace HomeCamera.Core;

/// <summary>Leva o microfone deste aparelho até a câmera.</summary>
public static class Talk
{
    // Um segundo. Se a rede travar, perde-se o começo em vez de a voz chegar cada vez mais atrasada.
    private const int MaxQueuedBlocks = TalkClient.SampleRate / TalkClient.BlockSize;

    /// <summary>Fala até ser cancelado.</summary>
    /// <param name="openMicrophone">
    /// Liga o microfone. Recebe quem quer cada bloco de <see cref="TalkClient.BlockSize"/> amostras e quem avisar se ele
    /// sumir.
    /// </param>
    /// <param name="started">Avisa que a câmera já está ouvindo. Chamado fora da thread da tela.</param>
    /// <exception cref="CameraException">Não foi possível falar, ou a conversa caiu. A mensagem diz por quê.</exception>
    public static async Task RunAsync(
        string host, CameraCredentials credentials, Func<Action<short[]>, Action, IDisposable> openMicrophone,
        Action started, CancellationToken ct)
    {
        using var client = await TalkClient.OpenAsync(host, credentials, ct).ConfigureAwait(false);
        var voice = Channel.CreateBounded<short[]>(
            new BoundedChannelOptions(MaxQueuedBlocks) { FullMode = BoundedChannelFullMode.DropOldest });

        // O microfone só liga depois que a câmera aceita.
        using var microphone = openMicrophone(
            samples => voice.Writer.TryWrite(samples), () => voice.Writer.TryComplete());
        started();

        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watching = client.WatchAsync(end.Token);
        var sending = SendAsync(client, voice.Reader, end.Token);

        try
        {
            await await Task.WhenAny(watching, sending).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            throw new CameraException("A conexão de voz com a câmera caiu.", ex);
        }
        finally
        {
            await end.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(watching, sending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task SendAsync(TalkClient client, ChannelReader<short[]> voice, CancellationToken ct)
    {
        await foreach (var samples in voice.ReadAllAsync(ct).ConfigureAwait(false))
            await client.SendVoiceAsync(samples, ct).ConfigureAwait(false);

        throw new CameraException("O microfone foi desconectado.");
    }
}

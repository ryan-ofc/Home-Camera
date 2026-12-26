namespace HomeCamera.Core;

/// <summary>
/// O som de uma câmera, dividido entre quem precisa dele. Ouvir e gravar ao mesmo tempo usa uma conexão só: câmeras
/// baratas aceitam poucas.
/// </summary>
/// <param name="findUri">Diz o endereço atual do vídeo.</param>
/// <param name="findCredentials">Diz o usuário e a senha atuais.</param>
/// <param name="openDecoder">Escolhe como abrir o som. Sem ele, só o G.711 é aceito.</param>
public sealed class CameraSound(
    Func<Uri?> findUri, Func<CameraCredentials> findCredentials, Func<AudioTrack, ISoundDecoder?>? openDecoder = null)
{
    private readonly Lock _lock = new();
    private volatile Listener[] _listeners = [];
    private AudioReceiver? _receiver;

    /// <summary>Recebe o som até o retorno ser descartado. A conexão abre com o primeiro e fecha com o último.</summary>
    /// <param name="received">Recebe as amostras e quantas são por segundo. Chamado fora da thread da tela.</param>
    /// <param name="unavailable">Avisa que não haverá som: a câmera não tem, ou o formato não é aceito.</param>
    public IDisposable Listen(Action<short[], int> received, Action? unavailable = null)
    {
        var listener = new Listener(this, received, unavailable);

        lock (_lock)
        {
            _listeners = [.. _listeners, listener];

            // Se a conexão anterior desistiu, tenta outra vez.
            if (_receiver is null or { Completion.IsCompleted: true })
                Connect();
        }

        return listener;
    }

    private void Connect()
    {
        var receiver = new AudioReceiver(findUri, findCredentials(), Deliver, openDecoder);
        _receiver = receiver;
        receiver.Start();
        _ = NotifyWhenOverAsync(receiver);
    }

    private void Deliver(short[] samples, int rate)
    {
        foreach (var listener in _listeners)
            listener.Received(samples, rate);
    }

    private async Task NotifyWhenOverAsync(AudioReceiver receiver)
    {
        await receiver.Completion.ConfigureAwait(false);

        Listener[] listeners;
        lock (_lock)
            listeners = _receiver == receiver ? _listeners : [];

        foreach (var listener in listeners)
            listener.Unavailable?.Invoke();
    }

    private void Remove(Listener listener)
    {
        AudioReceiver? unused = null;

        lock (_lock)
        {
            _listeners = [.. _listeners.Where(l => l != listener)];
            if (_listeners.Length == 0)
                (unused, _receiver) = (_receiver, null);
        }

        // Fecha sem esperar: quem parou de ouvir não precisa saber quando a câmera respondeu.
        _ = unused?.DisposeAsync().AsTask();
    }

    private sealed class Listener(CameraSound sound, Action<short[], int> received, Action? unavailable) : IDisposable
    {
        public Action<short[], int> Received => received;

        public Action? Unavailable => unavailable;

        public void Dispose() => sound.Remove(this);
    }
}

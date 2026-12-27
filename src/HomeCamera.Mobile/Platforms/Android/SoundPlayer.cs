using Android.Media;

namespace HomeCamera.Mobile.Device;

/// <summary>Toca o som ao vivo no celular.</summary>
public sealed class SoundPlayer : IDisposable
{
    // Folga para a rede, que entrega os blocos em ritmo irregular.
    private const double MarginSeconds = 0.1;

    // Acima disso o som ficaria atrás da imagem: o excesso é descartado.
    private const double MaxQueuedSeconds = 0.4;

    private readonly Lock _lock = new();
    private readonly AudioTrack _track;
    private bool _ended;

    public SoundPlayer(int rate)
    {
        var size = Math.Max(
            AudioTrack.GetMinBufferSize(rate, ChannelOut.Mono, Encoding.Pcm16bit),
            (int)(rate * MaxQueuedSeconds) * sizeof(short));

        _track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Media)!
                .SetContentType(AudioContentType.Movie)!
                .Build()!)
            .SetAudioFormat(new AudioFormat.Builder()
                .SetEncoding(Encoding.Pcm16bit)!
                .SetSampleRate(rate)!
                .SetChannelMask(ChannelOut.Mono)!
                .Build()!)
            .SetBufferSizeInBytes(size)
            .Build();

        _track.Play();
        Play(new short[(int)(rate * MarginSeconds)]);
    }

    public void Play(short[] samples)
    {
        lock (_lock)
        {
            // Com a fila cheia, o Android aceita só o que cabe.
            if (!_ended)
                _track.Write(samples, 0, samples.Length, WriteMode.NonBlocking);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_ended)
                return;

            _ended = true;
            _track.Pause();
            _track.Flush();
            _track.Release();
        }
    }
}

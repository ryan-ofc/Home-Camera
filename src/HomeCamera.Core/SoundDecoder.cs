namespace HomeCamera.Core;

/// <summary>Abre o som comprimido de uma câmera.</summary>
public interface ISoundDecoder : IDisposable
{
    /// <summary>Abre um pacote. Pode não render som, por exemplo quando ele traz só parte de um bloco.</summary>
    /// <returns>As amostras, em um canal, e quantas são por segundo.</returns>
    (short[] Samples, int Rate) Decode(ReadOnlySpan<byte> packet);
}

/// <summary>Abre o G.711, o som mais comum nas câmeras.</summary>
public sealed class G711Decoder : ISoundDecoder
{
    private readonly AudioTrack _track;

    private G711Decoder(AudioTrack track) => _track = track;

    /// <summary>Retorna null se o som está em outro formato.</summary>
    public static ISoundDecoder? TryOpen(AudioTrack track) =>
        AudioSamples.IsSupported(track.Codec) ? new G711Decoder(track) : null;

    public (short[] Samples, int Rate) Decode(ReadOnlySpan<byte> packet) =>
        (AudioSamples.Decode(packet, _track.Codec, _track.Channels), _track.SampleRate);

    public void Dispose()
    {
    }
}

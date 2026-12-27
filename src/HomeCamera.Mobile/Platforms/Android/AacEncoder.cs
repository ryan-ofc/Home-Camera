using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;

namespace HomeCamera.Mobile.Device;

/// <summary>Comprime o som em AAC, o formato que os vídeos MP4 usam.</summary>
public sealed class AacEncoder : IDisposable
{
    private const string Type = "audio/mp4a-latm";
    private const int BitRate = 48000;
    private const int MaxInput = 16 * 1024;
    private const long WaitMicroseconds = 10_000;

    private readonly MediaCodec _codec;
    private readonly MediaCodec.BufferInfo _info = new();
    private readonly Action<ByteBuffer, MediaCodec.BufferInfo> _encoded;
    private readonly int _rate;
    private long _written;

    /// <param name="encoded">Recebe cada bloco pronto.</param>
    public AacEncoder(int rate, Action<ByteBuffer, MediaCodec.BufferInfo> encoded)
    {
        _rate = rate;
        _encoded = encoded;

        var format = MediaFormat.CreateAudioFormat(Type, rate, 1);
        format.SetInteger(MediaFormat.KeyAacProfile, (int)MediaCodecProfileType.Aacobjectlc);
        format.SetInteger(MediaFormat.KeyBitRate, BitRate);
        format.SetInteger(MediaFormat.KeyMaxInputSize, MaxInput);

        _codec = MediaCodec.CreateEncoderByType(Type)!;
        _codec.Configure(format, null, null, MediaCodecConfigFlags.Encode);
        _codec.Start();
    }

    /// <summary>O formato que o arquivo precisa conhecer. Só aparece depois do primeiro som.</summary>
    public MediaFormat? Format { get; private set; }

    public void Write(ReadOnlySpan<short> samples)
    {
        while (samples.Length > 0)
        {
            var index = WaitInput();
            var buffer = _codec.GetInputBuffer(index)!;
            var count = Math.Min(samples.Length, buffer.Remaining() / sizeof(short));
            buffer.Put(MemoryMarshal.AsBytes(samples[..count]).ToArray());
            _codec.QueueInputBuffer(index, 0, count * sizeof(short), Time, MediaCodecBufferFlags.None);
            _written += count;
            samples = samples[count..];
            Drain(0);
        }
    }

    /// <summary>Entrega o que ainda estava sendo comprimido.</summary>
    public void Complete()
    {
        _codec.QueueInputBuffer(WaitInput(), 0, 0, Time, MediaCodecBufferFlags.EndOfStream);
        for (var i = 0; i < 100 && !Drain(WaitMicroseconds); i++)
        {
        }
    }

    private long Time => _written * 1_000_000 / _rate;

    private int WaitInput()
    {
        while (true)
        {
            var index = _codec.DequeueInputBuffer(WaitMicroseconds);
            if (index >= 0)
                return index;

            Drain(0);
        }
    }

    // Retorna true quando não vem mais nada.
    private bool Drain(long wait)
    {
        while (true)
        {
            var index = _codec.DequeueOutputBuffer(_info, wait);
            if (index == (int)MediaCodecInfoState.OutputFormatChanged)
            {
                Format = _codec.OutputFormat;
                continue;
            }

            if (index < 0)
                return false;

            // A configuração já está no formato.
            if (_info.Size > 0 && (_info.Flags & MediaCodecBufferFlags.CodecConfig) == 0)
                _encoded(_codec.GetOutputBuffer(index)!, _info);

            _codec.ReleaseOutputBuffer(index, false);
            if ((_info.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                return true;
        }
    }

    public void Dispose()
    {
        _codec.Stop();
        _codec.Release();
    }
}

using System.Runtime.InteropServices;
using HomeCamera.Core;
using static HomeCamera.App.Video.MediaFoundation;

namespace HomeCamera.App.Video;

/// <summary>Abre som em AAC com o decodificador que já vem no Windows.</summary>
public sealed class AacDecoder : ISoundDecoder
{
    private const int NeedMoreInput = unchecked((int)0xC00D6D72);
    private const int FormatChanged = unchecked((int)0xC00D6D61);
    private const int MaxFailures = 50;

    private readonly AacUnpacker _unpacker;
    private readonly IMFTransform _decoder;
    private int _rate;
    private int _channels;
    private long _time;
    private int _failures;

    /// <summary>Escolhe como abrir o som de uma câmera. Retorna null se o app não conhece o formato.</summary>
    public static ISoundDecoder? TryOpenAny(AudioTrack track) => G711Decoder.TryOpen(track) ?? TryOpen(track);

    private static AacDecoder? TryOpen(AudioTrack track)
    {
        if (AacUnpacker.TryCreate(track) is not { } unpacker)
            return null;

        try
        {
            return new AacDecoder(track, unpacker);
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException)
        {
            // Windows N, que vem sem a Media Foundation, ou uma variação que ela não aceita.
            return null;
        }
    }

    private AacDecoder(AudioTrack track, AacUnpacker unpacker)
    {
        _unpacker = unpacker;
        MFStartup(ApiVersion, 0);
        IMFTransform? decoder = null;

        try
        {
            decoder = (IMFTransform)Activator.CreateInstance(Type.GetTypeFromCLSID(AacDecoderClass, throwOnError: true)!)!;

            MFCreateMediaType(out var input);
            input.SetGUID(MajorType, Audio);
            input.SetGUID(Subtype, Aac);
            input.SetUINT32(AudioSampleRate, (uint)track.SampleRate);
            input.SetUINT32(AudioChannels, (uint)track.Channels);

            // O fim da estrutura HEAACWAVEINFO, zerado para "blocos puros", e depois a configuração.
            byte[] userData = [.. new byte[12], .. unpacker.Config];
            input.SetBlob(UserData, userData, (uint)userData.Length);
            decoder.SetInputType(0, input, 0);

            _decoder = decoder;
            ChooseOutput();
        }
        catch
        {
            if (decoder is not null)
                Marshal.ReleaseComObject(decoder);

            MFShutdown();
            throw;
        }
    }

    // A taxa e os canais só são certos aqui: no HE-AAC, a câmera anuncia a metade.
    private void ChooseOutput()
    {
        for (uint i = 0; ; i++)
        {
            // Quando a lista acaba, dá um erro, que quem abriu trata como formato não aceito.
            _decoder.GetOutputAvailableType(0, i, out var type);
            type.GetGUID(Subtype, out var format);
            type.GetUINT32(AudioBitsPerSample, out var bits);
            if (format != Pcm || bits != 16)
                continue;

            _decoder.SetOutputType(0, type, 0);
            type.GetUINT32(AudioSampleRate, out var rate);
            type.GetUINT32(AudioChannels, out var channels);
            (_rate, _channels) = ((int)rate, (int)channels);
            return;
        }
    }

    public (short[] Samples, int Rate) Decode(ReadOnlySpan<byte> packet)
    {
        var samples = new List<short>();

        foreach (var block in _unpacker.Unpack(packet))
        {
            try
            {
                Send(block);
                while (Receive(samples))
                {
                }

                _failures = 0;
            }
            catch (COMException) when (++_failures < MaxFailures)
            {
                // Um bloco estragado vira uma falha curta. Se todos falham, o erro sobe e o app avisa que não há som.
            }
        }

        return ([.. samples], _rate);
    }

    private void Send(byte[] block)
    {
        var (sample, buffer) = CreateSample(block.Length);

        try
        {
            buffer.Lock(out var data, out _, out _);
            Marshal.Copy(block, 0, data, block.Length);
            buffer.Unlock();
            buffer.SetCurrentLength((uint)block.Length);
            sample.SetSampleTime(_time++);
            _decoder.ProcessInput(0, sample, 0);
        }
        finally
        {
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }
    }

    // Retorna false quando o decodificador precisa de mais dados.
    private bool Receive(List<short> samples)
    {
        _decoder.GetOutputStreamInfo(0, out var info);
        var (sample, buffer) = CreateSample((int)info.Size);

        try
        {
            var output = new OutputBuffer { Sample = sample };
            var result = _decoder.ProcessOutput(0, 1, ref output, out _);

            if (result == NeedMoreInput)
                return false;

            if (result == FormatChanged)
            {
                ChooseOutput();
                return true;
            }

            Marshal.ThrowExceptionForHR(result);
            buffer.Lock(out var data, out _, out var length);
            var mixed = new short[length / sizeof(short)];
            Marshal.Copy(data, mixed, 0, mixed.Length);
            buffer.Unlock();

            for (var i = 0; i + _channels <= mixed.Length; i += _channels)
            {
                var sum = 0;
                for (var channel = 0; channel < _channels; channel++)
                    sum += mixed[i + channel];

                samples.Add((short)(sum / _channels));
            }

            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }
    }

    private static (IMFSample, IMFMediaBuffer) CreateSample(int size)
    {
        MFCreateMemoryBuffer((uint)size, out var buffer);
        MFCreateSample(out var sample);
        sample.AddBuffer(buffer);
        return (sample, buffer);
    }

    public void Dispose()
    {
        Marshal.ReleaseComObject(_decoder);
        MFShutdown();
    }
}

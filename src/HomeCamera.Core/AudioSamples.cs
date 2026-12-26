namespace HomeCamera.Core;

/// <summary>Converte entre o som das câmeras e amostras de 16 bits.</summary>
public static class AudioSamples
{
    /// <summary>Se dá para converter. O G.711 (PCMA e PCMU) é o que quase toda câmera usa.</summary>
    public static bool IsSupported(string codec) => codec is "PCMA" or "PCMU";

    /// <summary>Abre o G.711 em um canal só.</summary>
    public static short[] Decode(ReadOnlySpan<byte> data, string codec, int channels)
    {
        var samples = new short[data.Length / channels];

        for (var i = 0; i < samples.Length; i++)
        {
            var sum = 0;
            for (var channel = 0; channel < channels; channel++)
                sum += codec == "PCMA" ? DecodeALaw(data[i * channels + channel]) : DecodeMuLaw(data[i * channels + channel]);

            samples[i] = (short)(sum / channels);
        }

        return samples;
    }

    /// <summary>Fecha amostras em G.711 A-law, o PCMA.</summary>
    public static byte[] EncodeALaw(ReadOnlySpan<short> samples)
    {
        var data = new byte[samples.Length];
        for (var i = 0; i < data.Length; i++)
            data[i] = EncodeALaw(samples[i]);

        return data;
    }

    private static byte EncodeALaw(int sample)
    {
        // O A-law guarda 13 bits: um de sinal, três de faixa e quatro de valor dentro dela.
        var sign = sample >= 0 ? 0x80 : 0;
        var magnitude = (sample >= 0 ? sample : -sample - 1) >> 4;
        var exponent = Math.Max(0, 28 - int.LeadingZeroCount(magnitude));
        var value = magnitude >> Math.Max(0, exponent - 1) & 0x0F;
        return (byte)((sign | exponent << 4 | value) ^ 0x55);
    }

    private static int DecodeALaw(byte value)
    {
        value ^= 0x55;
        var exponent = (value & 0x70) >> 4;
        var magnitude = ((value & 0x0F) << 4) + 8;
        if (exponent > 0)
            magnitude = (magnitude + 0x100) << (exponent - 1);

        return (value & 0x80) != 0 ? magnitude : -magnitude;
    }

    private static int DecodeMuLaw(byte value)
    {
        value = (byte)~value;
        var magnitude = ((((value & 0x0F) << 3) + 0x84) << ((value & 0x70) >> 4)) - 0x84;
        return (value & 0x80) != 0 ? -magnitude : magnitude;
    }
}

/// <summary>Muda a taxa do som, bloco a bloco: as câmeras usam 8 kHz, e o AAC do MP4 pede 48 kHz.</summary>
public sealed class AudioResampler(int fromRate, int toRate)
{
    private double _position;
    private short _previous;

    public int FromRate => fromRate;

    public short[] Convert(ReadOnlySpan<short> input)
    {
        var step = (double)fromRate / toRate;
        var output = new List<short>((int)(input.Length / step) + 1);

        // A posição 0 é a última amostra do bloco anterior, para não haver estalo na emenda.
        for (; _position < input.Length; _position += step)
        {
            var index = (int)_position;
            var before = index == 0 ? _previous : input[index - 1];
            output.Add((short)(before + (input[index] - before) * (_position - index)));
        }

        _position -= input.Length;
        if (input.Length > 0)
            _previous = input[^1];

        return [.. output];
    }
}

/// <summary>
/// Encaixa os blocos de som no tempo do vídeo. A rede atrasa e adianta os blocos, então pequenas diferenças são
/// ignoradas; as grandes viram silêncio ou corte.
/// </summary>
public sealed class AudioPacer(int sampleRate)
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(200);

    private bool _hasSound;

    public long Written { get; private set; }

    /// <param name="start">Em que ponto do vídeo o bloco começa.</param>
    /// <returns>Quanto silêncio gravar antes do bloco e quantas amostras dele pular.</returns>
    public (int Silence, int Skip) Place(TimeSpan start, int count)
    {
        var difference = (long)(start.TotalSeconds * sampleRate) - Written;
        var tolerance = _hasSound ? (long)(Tolerance.TotalSeconds * sampleRate) : 0;
        if (Math.Abs(difference) <= tolerance)
            difference = 0;

        var silence = (int)Math.Max(0, difference);
        var skip = (int)Math.Min(count, Math.Max(0, -difference));
        _hasSound |= skip < count;
        Written += silence + count - skip;
        return (silence, skip);
    }

    /// <summary>Quanto silêncio falta para o som chegar a esse ponto do vídeo.</summary>
    public int FillTo(TimeSpan position)
    {
        var missing = (int)Math.Max(0, (long)(position.TotalSeconds * sampleRate) - Written);
        Written += missing;
        return missing;
    }
}

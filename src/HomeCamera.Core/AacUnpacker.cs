namespace HomeCamera.Core;

/// <summary>
/// Separa os blocos de AAC que vêm nos pacotes RTP (RFC 3640). Um pacote pode trazer vários blocos, ou só parte de um.
/// </summary>
public sealed class AacUnpacker
{
    private const int MaxBlock = 8 * 1024;

    private readonly int _sizeBits;
    private readonly int _indexBits;
    private readonly int _deltaBits;
    private byte[]? _partial;
    private int _partialCount;

    private AacUnpacker(byte[] config, int sizeBits, int indexBits, int deltaBits)
    {
        Config = config;
        (_sizeBits, _indexBits, _deltaBits) = (sizeBits, indexBits, deltaBits);
    }

    /// <summary>A configuração do AAC (AudioSpecificConfig), que o decodificador precisa conhecer antes.</summary>
    public byte[] Config { get; }

    /// <summary>Retorna null se o som não é AAC ou se falta a configuração dele.</summary>
    public static AacUnpacker? TryCreate(AudioTrack track)
    {
        if (track.Codec != "MPEG4-GENERIC")
            return null;

        var fields = track.Parameters.Split(';', StringSplitOptions.TrimEntries)
            .Select(f => f.Split('=', 2))
            .Where(f => f.Length == 2)
            .DistinctBy(f => f[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(f => f[0], f => f[1], StringComparer.OrdinalIgnoreCase);

        int Read(string name) => int.TryParse(fields.GetValueOrDefault(name), out var value) ? value : 0;

        var (size, index, delta) = (Read("sizelength"), Read("indexlength"), Read("indexdeltalength"));
        if (size is < 1 or > 16 || index is < 0 or > 16 || delta is < 0 or > 16)
            return null;

        try
        {
            var config = Convert.FromHexString(fields.GetValueOrDefault("config", ""));
            return config.Length >= 2 ? new AacUnpacker(config, size, index, delta) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Os blocos que este pacote completa. Um pacote defeituoso é ignorado.</summary>
    public List<byte[]> Unpack(ReadOnlySpan<byte> packet)
    {
        var blocks = new List<byte[]>();
        if (packet.Length < 2)
            return blocks;

        // Primeiro vêm os tamanhos de todos os blocos, contados em bits, e depois os dados.
        var headerBits = packet[0] << 8 | packet[1];
        var headers = packet[2..];
        var dataStart = (headerBits + 7) / 8;
        if (dataStart > headers.Length)
            return blocks;

        var data = headers[dataStart..];
        var position = 0;

        for (var isFirst = true; ; isFirst = false)
        {
            var otherBits = isFirst ? _indexBits : _deltaBits;
            if (position + _sizeBits + otherBits > headerBits)
                return blocks;

            var size = ReadBits(headers, position, _sizeBits);
            position += _sizeBits + otherBits;

            if (size > data.Length || _partial is not null)
            {
                Join(data, size, blocks);
                return blocks;
            }

            if (size > 0)
                blocks.Add(data[..size].ToArray());

            data = data[size..];
        }
    }

    // Um bloco maior que o pacote vem em partes, todas com o tamanho total no cabeçalho.
    private void Join(ReadOnlySpan<byte> data, int size, List<byte[]> blocks)
    {
        if (_partial?.Length != size)
        {
            _partial = null;
            _partialCount = 0;

            if (size > MaxBlock)
                return;

            _partial = new byte[size];
        }

        var count = Math.Min(data.Length, size - _partialCount);
        data[..count].CopyTo(_partial.AsSpan(_partialCount));
        _partialCount += count;

        if (_partialCount < size)
            return;

        blocks.Add(_partial);
        _partial = null;
        _partialCount = 0;
    }

    private static int ReadBits(ReadOnlySpan<byte> data, int position, int count)
    {
        var value = 0;
        for (var i = position; i < position + count; i++)
            value = value << 1 | data[i / 8] >> (7 - i % 8) & 1;

        return value;
    }
}

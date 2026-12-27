namespace HomeCamera.Core;

/// <summary>Uma imagem comprimida, pronta para gravar.</summary>
/// <param name="Data">Os blocos da imagem, cada um depois da marca 00 00 00 01.</param>
/// <param name="IsKey">Se ela abre sozinha. As outras dependem das anteriores.</param>
public sealed record VideoFrame(byte[] Data, bool IsKey);

/// <summary>
/// Remonta as imagens H.264 (RFC 6184) e H.265 (RFC 7798) que vêm divididas nos pacotes RTP. Se faltar um pacote,
/// espera a próxima imagem completa, para não gravar borrões.
/// </summary>
/// <param name="completed">Recebe cada imagem, quando a seguinte começa.</param>
public sealed class VideoUnpacker(bool isH265, Action<VideoFrame> completed)
{
    private const int MaxFrame = 8 * 1024 * 1024;

    // Os blocos que descrevem o vídeo: VPS, SPS e PPS no H.265, SPS e PPS no H.264.
    private static readonly int[] H265Sets = [32, 33, 34];
    private static readonly int[] H264Sets = [7, 8];
    private static readonly byte[] StartMark = [0, 0, 0, 1];

    private readonly Dictionary<int, byte[]> _sets = [];
    private readonly MemoryStream _frame = new();
    private MemoryStream? _fragment;
    private ushort? _lastSequence;
    private bool _isKey;
    private bool _waitsKey = true;

    /// <summary>A descrição do vídeo, na ordem que os decodificadores pedem, ou null se ainda não chegou inteira.</summary>
    public IReadOnlyList<byte[]>? ParameterSets
    {
        get
        {
            var types = isH265 ? H265Sets : H264Sets;
            return types.All(_sets.ContainsKey) ? [.. types.Select(t => (byte[])[.. StartMark, .. _sets[t]])] : null;
        }
    }

    public void Add(RtpPacket packet)
    {
        if (_lastSequence is { } last && packet.Sequence != (ushort)(last + 1))
            Discard();

        _lastSequence = packet.Sequence;
        var data = packet.Payload.Span;
        if (data.Length < 3)
            return;

        if (isH265)
            AddH265(data);
        else
            AddH264(data);
    }

    private void AddH264(ReadOnlySpan<byte> data)
    {
        switch (data[0] & 0x1F)
        {
            case 24:
                AddGroup(data[1..]);
                break;
            case 28:
                AddFragment(data[1], [(byte)(data[0] & 0xE0 | data[1] & 0x1F)], data[2..]);
                break;
            default:
                AddBlock(data);
                break;
        }
    }

    private void AddH265(ReadOnlySpan<byte> data)
    {
        switch (data[0] >> 1 & 0x3F)
        {
            case 48:
                AddGroup(data[2..]);
                break;
            case 49:
                AddFragment(data[2], [(byte)(data[0] & 0x81 | (data[2] & 0x3F) << 1), data[1]], data[3..]);
                break;
            default:
                AddBlock(data);
                break;
        }
    }

    // Vários blocos pequenos no mesmo pacote, cada um com o tamanho antes.
    private void AddGroup(ReadOnlySpan<byte> data)
    {
        while (data.Length > 2)
        {
            var size = data[0] << 8 | data[1];
            if (size > data.Length - 2)
                return;

            AddBlock(data.Slice(2, size));
            data = data[(2 + size)..];
        }
    }

    // Um bloco grande dividido em vários pacotes. O primeiro bit marca o começo, e o segundo, o fim.
    private void AddFragment(byte marks, ReadOnlySpan<byte> header, ReadOnlySpan<byte> data)
    {
        if ((marks & 0x80) != 0)
        {
            _fragment = new MemoryStream();
            _fragment.Write(header);
        }

        if (_fragment is null)
            return;

        _fragment.Write(data);
        if (_fragment.Length > MaxFrame)
        {
            Discard();
        }
        else if ((marks & 0x40) != 0)
        {
            var block = _fragment.ToArray();
            _fragment = null;
            AddBlock(block);
        }
    }

    private void AddBlock(ReadOnlySpan<byte> block)
    {
        if (block.Length < 3)
            return;

        var type = isH265 ? block[0] >> 1 & 0x3F : block[0] & 0x1F;
        var isImage = isH265 ? type < 32 : type is >= 1 and <= 5;

        // Uma imagem pode vir em vários blocos. Só o primeiro tem esta marca.
        var startsImage = isImage && (block[isH265 ? 2 : 1] & 0x80) != 0;
        if (startsImage || !isImage)
            Complete();

        if (isImage)
        {
            _isKey |= isH265 ? type is >= 16 and <= 21 : type == 5;
            _frame.Write(StartMark);
            _frame.Write(block);
            if (_frame.Length > MaxFrame)
                Discard();
        }
        else if ((isH265 ? H265Sets : H264Sets).Contains(type))
        {
            _sets[type] = block.ToArray();
        }
    }

    private void Complete()
    {
        if (_frame.Length > 0 && (_isKey || !_waitsKey))
        {
            _waitsKey = false;
            completed(new VideoFrame(_frame.ToArray(), _isKey));
        }

        _frame.SetLength(0);
        _isKey = false;
    }

    private void Discard()
    {
        _fragment = null;
        _frame.SetLength(0);
        _isKey = false;
        _waitsKey = true;
    }
}

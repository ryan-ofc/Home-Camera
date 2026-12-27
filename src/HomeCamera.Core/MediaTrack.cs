namespace HomeCamera.Core;

/// <summary>Uma faixa que a câmera oferece, de vídeo ou de som, como descrita por ela.</summary>
/// <param name="Control">Endereço da faixa, completo ou relativo.</param>
public abstract record MediaTrack(int PayloadType, string Control)
{
    /// <summary>Lê a primeira faixa de um tipo na descrição SDP. Retorna null se não há, ou se está incompleta.</summary>
    protected static Description? Read(string sdp, string kind, Func<int, string> defaultFormat)
    {
        var lines = sdp.Split('\n', StringSplitOptions.TrimEntries).AsEnumerable();
        lines = lines.SkipWhile(l => !l.StartsWith($"m={kind} ")).ToList();
        if (lines.FirstOrDefault()?.Split(' ') is not { Length: >= 4 } media || !int.TryParse(media[3], out var type))
            return null;

        lines = lines.Skip(1).TakeWhile(l => !l.StartsWith("m=")).ToList();
        var parts = (Find(lines, $"a=rtpmap:{type} ") ?? defaultFormat(type)).Split('/');
        if (parts.Length < 2 || !int.TryParse(parts[1], out var rate) || rate <= 0)
            return null;

        var channels = parts.Length > 2 && int.TryParse(parts[2], out var count) && count > 0 ? count : 1;
        return new Description(type, parts[0].ToUpperInvariant(), rate, channels,
            Find(lines, "a=control:") ?? "", Find(lines, $"a=fmtp:{type} ") ?? "");
    }

    private static string? Find(IEnumerable<string> lines, string prefix) =>
        lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];

    protected sealed record Description(
        int PayloadType, string Codec, int Rate, int Channels, string Control, string Parameters);
}

/// <summary>O som que a câmera oferece.</summary>
/// <param name="Codec">Nome em maiúsculas, como PCMA.</param>
/// <param name="Parameters">Detalhes do formato, que o AAC exige.</param>
public sealed record AudioTrack(
    int PayloadType, string Codec, int SampleRate, int Channels, string Control, string Parameters = "")
    : MediaTrack(PayloadType, Control)
{
    /// <summary>Lê a descrição SDP. Retorna null se a câmera não tem som.</summary>
    public static AudioTrack? Parse(string sdp) =>
        // Os tipos 0 e 8 são fixos, então algumas câmeras não os descrevem.
        Read(sdp, "audio", type => type switch { 0 => "PCMU/8000", 8 => "PCMA/8000", _ => "" }) is { } track
            ? new AudioTrack(track.PayloadType, track.Codec, track.Rate, track.Channels, track.Control, track.Parameters)
            : null;
}

/// <summary>O vídeo que a câmera oferece, em H.264 ou H.265.</summary>
public sealed record VideoTrack(int PayloadType, bool IsH265, string Control) : MediaTrack(PayloadType, Control)
{
    /// <summary>Lê a descrição SDP. Retorna null se não há vídeo, ou se está em outro formato.</summary>
    public static VideoTrack? Parse(string sdp) =>
        Read(sdp, "video", _ => "") is { Codec: "H264" or "H265" } track
            ? new VideoTrack(track.PayloadType, track.Codec == "H265", track.Control)
            : null;
}

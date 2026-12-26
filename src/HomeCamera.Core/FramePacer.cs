namespace HomeCamera.Core;

/// <summary>
/// Diz quantas vezes gravar cada quadro. A câmera manda quadros em ritmo irregular, mas o arquivo tem ritmo fixo:
/// repetindo ou pulando quadros, o vídeo fica com a duração real.
/// </summary>
public sealed class FramePacer(double framesPerSecond)
{
    // Acima disso a câmera caiu: o tempo sem imagem fica de fora, em vez de virar uma cena congelada.
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(1);

    private TimeSpan? _last;
    private TimeSpan _position;
    private long _written;

    /// <summary>Em que ponto do vídeo o último quadro ficou.</summary>
    public TimeSpan Position => _position;

    /// <summary>Quanto vídeo já foi gravado.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(_written / framesPerSecond);

    /// <param name="now">Quando o quadro chegou, em qualquer relógio que só avance.</param>
    public int CountFor(TimeSpan now)
    {
        if (_last is { } last)
        {
            var gap = now - last;
            _position += gap > MaxGap ? TimeSpan.FromSeconds(1 / framesPerSecond) : gap;
        }

        _last = now;
        var total = (long)Math.Round(_position.TotalSeconds * framesPerSecond) + 1;
        var count = (int)Math.Max(0, total - _written);
        _written += count;
        return count;
    }
}

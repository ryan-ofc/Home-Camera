namespace HomeCamera.Core;

/// <summary>
/// Diz em que ponto do vídeo fica cada imagem que chega. A rede entrega as imagens aos trancos, então os intervalos
/// são suavizados, sem deixar o vídeo se afastar do tempo real.
/// </summary>
public sealed class FrameTimeline
{
    // Acima disso a câmera caiu: o tempo sem imagem fica de fora, em vez de virar uma cena congelada. Em um Wi-Fi fraco,
    // é comum as imagens atrasarem até dois segundos e chegarem todas juntas.
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(1);
    private const double IntervalWeight = 0.05;
    private const double CorrectionWeight = 0.1;

    private TimeSpan? _last;
    private TimeSpan _arrived;
    private TimeSpan _interval;

    /// <summary>Onde ficou a última imagem.</summary>
    public TimeSpan Position { get; private set; }

    /// <param name="now">Quando a imagem chegou, em qualquer relógio que só avance.</param>
    public TimeSpan Place(TimeSpan now)
    {
        if (_last is { } last)
        {
            var gap = now - last;
            if (gap > MaxGap)
                gap = _interval;

            _arrived += gap;
            _interval = _interval == TimeSpan.Zero ? gap : _interval + (gap - _interval) * IntervalWeight;
            var step = _interval + (_arrived - Position - _interval) * CorrectionWeight;
            Position += step > MinInterval ? step : MinInterval;
        }

        _last = now;
        return Position;
    }
}

namespace HomeCamera.Core;

/// <summary>
/// Diz quando cada bloco de som foi enviado. A chegada vem aos trancos, e a hora de tocar é regular, mas tem uma folga
/// que o player não informa e às vezes muda. A diferença mais comum entre as duas mostra o tamanho dela.
/// </summary>
public sealed class SoundClock
{
    // O bastante para passar por um tranco, e curto para esquecer logo uma folga que mudou.
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private readonly Queue<(TimeSpan Arrival, TimeSpan Offset)> _recent = [];

    /// <param name="playTime">Quando o bloco deve começar a tocar.</param>
    /// <param name="arrival">Quando ele chegou, que é logo depois de terminar.</param>
    /// <param name="length">Quanto ele dura.</param>
    public TimeSpan Place(TimeSpan playTime, TimeSpan arrival, TimeSpan length)
    {
        _recent.Enqueue((arrival, arrival - length - playTime));
        while (_recent.Peek().Arrival < arrival - Window)
            _recent.Dequeue();

        // A mediana, e não a média, para um tranco não mudar nada.
        return playTime + _recent.Select(r => r.Offset).Order().ElementAt(_recent.Count / 2);
    }
}

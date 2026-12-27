using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HomeCamera.App.Video;

/// <summary>
/// Último quadro recebido, em BGR de 24 bits. A thread do vídeo escreve e a da interface lê.
/// </summary>
public sealed class FrameBuffer
{
    private const int BytesPerPixel = 3;
    private const int RateSamples = 60;
    private const int MinRateSamples = 10;
    private const double DefaultRate = 15;
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private byte[] _pixels = [];
    private int _width;
    private int _height;
    private readonly Queue<long> _arrivals = new();
    private long _lastArrival;

    public void Write(IntPtr source, int width, int height)
    {
        lock (_lock)
        {
            var size = width * height * BytesPerPixel;
            if (_pixels.Length != size)
                _pixels = new byte[size];

            Marshal.Copy(source, _pixels, 0, size);
            _width = width;
            _height = height;
            CountArrival();
        }
    }

    // Uma pausa longa é reconexão ou troca de vídeo: o ritmo anterior não vale mais.
    private void CountArrival()
    {
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastArrival, now) > MaxGap)
            _arrivals.Clear();

        _lastArrival = now;
        _arrivals.Enqueue(now);
        if (_arrivals.Count > RateSamples)
            _arrivals.Dequeue();
    }

    /// <summary>Quantos quadros chegam por segundo. É medido, porque muitas câmeras informam errado.</summary>
    public double FramesPerSecond
    {
        get
        {
            lock (_lock)
            {
                if (_arrivals.Count < MinRateSamples)
                    return DefaultRate;

                var span = Stopwatch.GetElapsedTime(_arrivals.Peek(), _lastArrival);
                return Math.Clamp(Math.Round((_arrivals.Count - 1) / span.TotalSeconds), 5, 30);
            }
        }
    }

    /// <summary>Copia o quadro para <paramref name="pixels"/>. Retorna false se nenhum chegou ainda.</summary>
    public bool Read(ref byte[] pixels, out int width, out int height)
    {
        lock (_lock)
        {
            (width, height) = (_width, _height);
            if (width == 0)
                return false;

            if (pixels.Length != _pixels.Length)
                pixels = new byte[_pixels.Length];

            _pixels.CopyTo(pixels, 0);
            return true;
        }
    }

    /// <summary>Copia o quadro para o bitmap, criando um novo quando a resolução muda.</summary>
    public WriteableBitmap? Draw(WriteableBitmap? bitmap)
    {
        lock (_lock)
        {
            if (_width == 0)
                return bitmap;

            if (bitmap is null || bitmap.PixelWidth != _width || bitmap.PixelHeight != _height)
                bitmap = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Bgr24, null);

            bitmap.WritePixels(new Int32Rect(0, 0, _width, _height), _pixels, _width * BytesPerPixel, 0);
            return bitmap;
        }
    }
}

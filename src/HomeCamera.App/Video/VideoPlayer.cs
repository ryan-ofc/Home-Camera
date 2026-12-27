using HomeCamera.Core;
using OpenCvSharp;

namespace HomeCamera.App.Video;

/// <summary>
/// Uma conexão RTSP. Lê em uma thread própria e entrega cada quadro no <see cref="FrameBuffer"/>.
/// </summary>
/// <remarks>
/// Cada quadro é mostrado assim que chega, sem olhar o horário que a câmera informa. Câmeras baratas mandam
/// horários errados, e players comuns, como o VLC, esperam por eles e ficam com a imagem parada.
/// </remarks>
public sealed class VideoPlayer : IDisposable
{
    // CAP_PROP_OPEN_TIMEOUT_MSEC e CAP_PROP_READ_TIMEOUT_MSEC: o OpenCvSharp não dá nome a elas.
    private const int OpenTimeoutProperty = 53;
    private const int ReadTimeoutProperty = 54;

    // CAP_PROP_N_THREADS. Com várias threads, o FFmpeg segura um quadro em cada uma, e a imagem chega quase um
    // segundo depois do som.
    private const int ThreadsProperty = 70;
    private const int Threads = 1;

    private const int OpenTimeoutMs = 10_000;
    private const int ReadTimeoutMs = 6_000;

    private readonly string _url;
    private readonly FrameBuffer _buffer;
    private readonly Action _frameArrived;
    private long _frameCount;
    private volatile bool _ended;
    private volatile bool _stopRequested;

    public VideoPlayer(Uri uri, CameraCredentials credentials, FrameBuffer buffer, Action frameArrived)
    {
        _url = StreamResolver.WithCredentials(uri, credentials).AbsoluteUri;
        _buffer = buffer;
        _frameArrived = frameArrived;
    }

    /// <summary>Quantos quadros já chegaram. Parar de subir significa que a imagem congelou.</summary>
    public long FrameCount => Interlocked.Read(ref _frameCount);

    /// <summary>A câmera encerrou o vídeo ou a conexão falhou.</summary>
    public bool Ended => _ended;

    public void Play() => new Thread(ReadFrames) { IsBackground = true, Name = "Vídeo RTSP" }.Start();

    private void ReadFrames()
    {
        try
        {
            int[] options =
            [
                OpenTimeoutProperty, OpenTimeoutMs, ReadTimeoutProperty, ReadTimeoutMs, ThreadsProperty, Threads,
            ];
            using var capture = new VideoCapture(_url, VideoCaptureAPIs.FFMPEG, options);
            using var frame = new Mat();

            while (!_stopRequested && capture.IsOpened() && capture.Read(frame) && !frame.Empty())
            {
                if (_stopRequested)
                    break;

                _buffer.Write(frame.Data, frame.Width, frame.Height);
                Interlocked.Increment(ref _frameCount);
                _frameArrived();
            }
        }
        catch (OpenCVException)
        {
            // Tratado como conexão encerrada: quem usa o player vê Ended e tenta de novo.
        }
        finally
        {
            _ended = true;
        }
    }

    /// <summary>Pede para parar sem esperar: abrir ou ler de uma câmera fora do ar pode levar segundos.</summary>
    public void Dispose() => _stopRequested = true;
}

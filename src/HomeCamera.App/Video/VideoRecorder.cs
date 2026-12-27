using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using HomeCamera.Core;
using OpenCvSharp;

namespace HomeCamera.App.Video;

/// <param name="Path">O arquivo, ou null se nada foi gravado.</param>
/// <param name="Problem">Por que parou sozinha, ou null se foi a pedido.</param>
/// <param name="HasSound">Se o som da câmera entrou. Sem ele, o vídeo fica mudo.</param>
public sealed record RecordingResult(string? Path, TimeSpan Duration, string? Problem, bool HasSound);

/// <summary>
/// Grava em MP4 os quadros que chegam ao <see cref="FrameBuffer"/> e o som da câmera, em uma thread própria.
/// </summary>
/// <param name="cameraSound">O som, que vem em outra conexão: o OpenCV só entrega imagem.</param>
/// <remarks>Se a câmera cair, a gravação espera por ela e continua no mesmo arquivo.</remarks>
public sealed class VideoRecorder(FrameBuffer buffer, string cameraName, CameraSound cameraSound)
{
    private const long MinFreeBytes = 500L * 1024 * 1024;
    private static readonly TimeSpan DiskCheckInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromMilliseconds(250);

    // Quanto esperar por som atrasado antes de gravar silêncio no lugar.
    private static readonly TimeSpan SoundPatience = TimeSpan.FromSeconds(1);

    private readonly AutoResetEvent _frameArrived = new(initialState: true);
    private readonly TaskCompletionSource<RecordingResult> _finished =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Stopwatch _clock = new();
    private readonly ConcurrentQueue<SoundBlock> _sound = new();
    private readonly AudioPacer _soundPacer = new(Mp4Writer.AudioRate);
    private AudioResampler? _resampler;
    private bool _hasSound;
    private volatile bool _stopRequested;
    private long _durationTicks;

    public TimeSpan Duration => new(Interlocked.Read(ref _durationTicks));

    /// <summary>Termina quando o arquivo está fechado e pronto para abrir.</summary>
    public Task<RecordingResult> Finished => _finished.Task;

    public void Start() => new Thread(Run) { IsBackground = true, Name = "Gravação" }.Start();

    public void OnFrameArrived() => _frameArrived.Set();

    public Task StopAsync()
    {
        _stopRequested = true;
        return Finished;
    }

    private void Run()
    {
        string? path = null;
        string? problem;

        try
        {
            using (var file = MediaFile.Create(MediaFile.DefaultFolders, cameraName, DateTime.Now, ".mp4"))
                path = file.Name;

            problem = Record(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "Não foi possível criar o arquivo. Confira se há espaço livre no disco.";
        }
        catch (COMException)
        {
            problem = "O Windows não conseguiu continuar o vídeo. Confira se há espaço livre no disco.";
        }
        catch (Exception ex)
        {
            problem = "Erro inesperado: " + ex.Message;
        }

        if (path is not null && Duration == TimeSpan.Zero)
        {
            TryDelete(path);
            path = null;
        }

        _finished.SetResult(new RecordingResult(path, Duration, problem, _hasSound));
    }

    // Retorna o motivo quando para sozinha.
    private string? Record(string path)
    {
        var pixels = Array.Empty<byte>();
        if (!buffer.Read(ref pixels, out var width, out var height))
            return "A câmera ainda não enviou imagem.";

        if (!HasFreeSpace(path))
            return "Há pouco espaço livre no disco.";

        var framesPerSecond = buffer.FramesPerSecond;
        using var writer = Open(path, width, height, framesPerSecond);
        if (writer is null)
            return "O Windows não tem o codificador de vídeo. Nas edições N, instale o Media Feature Pack.";

        _clock.Start();
        using var listener = cameraSound.Listen(
            (samples, rate) => _sound.Enqueue(new SoundBlock(_clock.Elapsed, samples, rate)));

        var problem = WriteFrames(writer, path, framesPerSecond, ref pixels, width, height);
        writer.Complete();
        return problem;
    }

    private string? WriteFrames(
        Mp4Writer writer, string path, double framesPerSecond, ref byte[] pixels, int firstWidth, int firstHeight)
    {
        var pacer = new FramePacer(framesPerSecond);
        var nextDiskCheck = DiskCheckInterval;

        while (!_stopRequested)
        {
            if (!_frameArrived.WaitOne(SignalTimeout) || !buffer.Read(ref pixels, out var width, out var height))
                continue;

            if (width != firstWidth || height != firstHeight)
                return "A resolução do vídeo mudou.";

            var now = _clock.Elapsed;
            if (now > nextDiskCheck)
            {
                if (!HasFreeSpace(path))
                    return "Há pouco espaço livre no disco.";

                nextDiskCheck = now + DiskCheckInterval;
            }

            using var frame = Mat.FromPixelData(height, width, MatType.CV_8UC3, pixels);
            for (var count = pacer.CountFor(now); count > 0; count--)
                writer.Write(frame);

            WriteSound(writer, now, pacer.Position);
            WriteSilence(writer, _soundPacer.FillTo(pacer.Position - SoundPatience));
            Interlocked.Exchange(ref _durationTicks, pacer.Duration.Ticks);
        }

        // Som e imagem precisam terminar juntos.
        WriteSilence(writer, _soundPacer.FillTo(pacer.Duration));
        return null;
    }

    /// <param name="now">Quando o último quadro chegou.</param>
    /// <param name="position">Em que ponto do vídeo ele ficou.</param>
    private void WriteSound(Mp4Writer writer, TimeSpan now, TimeSpan position)
    {
        while (_sound.TryDequeue(out var block))
        {
            if (_resampler?.FromRate != block.Rate)
                _resampler = new AudioResampler(block.Rate, Mp4Writer.AudioRate);

            var samples = _resampler.Convert(block.Samples);
            var length = TimeSpan.FromSeconds((double)block.Samples.Length / block.Rate);

            // O bloco chega quando termina. O que veio durante uma queda da imagem cai antes do já gravado e é pulado.
            var (silence, skip) = _soundPacer.Place(position - (now - block.Arrival) - length, samples.Length);
            WriteSilence(writer, silence);

            if (skip < samples.Length)
            {
                writer.WriteAudio(samples, skip, samples.Length - skip);
                _hasSound = true;
            }
        }
    }

    private static void WriteSilence(Mp4Writer writer, int count)
    {
        var silence = new short[Math.Min(count, Mp4Writer.AudioRate)];
        for (; count > 0; count -= silence.Length)
            writer.WriteAudio(silence, 0, Math.Min(count, silence.Length));
    }

    private sealed record SoundBlock(TimeSpan Arrival, short[] Samples, int Rate);

    private static Mp4Writer? Open(string path, int width, int height, double framesPerSecond)
    {
        try
        {
            return new Mp4Writer(path, width, height, framesPerSecond);
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException)
        {
            return null;
        }
    }

    private static bool HasFreeSpace(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace > MinFreeBytes;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Pasta de rede: não dá para saber.
            return true;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sobra um arquivo vazio, sem outro prejuízo.
        }
    }
}

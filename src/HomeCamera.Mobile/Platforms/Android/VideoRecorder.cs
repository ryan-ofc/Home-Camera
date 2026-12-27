using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Android.Media;
using HomeCamera.Core;
using Java.Nio;
using Environment = Android.OS.Environment;
using StatFs = Android.OS.StatFs;

namespace HomeCamera.Mobile.Device;

/// <param name="File">O arquivo, ou null se nada foi gravado.</param>
/// <param name="Problem">Por que parou sozinha, ou null se foi a pedido.</param>
/// <param name="HasSound">Se o som da câmera entrou. Sem ele, o vídeo fica mudo.</param>
public sealed record RecordingResult(GalleryFile? File, TimeSpan Duration, string? Problem, bool HasSound);

/// <summary>
/// Grava em MP4 as imagens que a câmera envia, sem as comprimir de novo: não perde qualidade e quase não gasta bateria.
/// </summary>
/// <remarks>Se a câmera cair, a gravação espera por ela e continua no mesmo arquivo.</remarks>
public sealed class VideoRecorder(string cameraName, int width, int height)
{
    private const long MinFreeBytes = 500L * 1024 * 1024;
    private static readonly TimeSpan DiskCheckInterval = TimeSpan.FromSeconds(5);

    // Quanto esperar por som atrasado antes de gravar silêncio no lugar.
    private static readonly TimeSpan SoundPatience = TimeSpan.FromSeconds(1);

    // O bastante para o codificador de som dizer o formato, que o arquivo exige antes de começar.
    private static readonly TimeSpan FirstSilence = TimeSpan.FromMilliseconds(500);

    private readonly Channel<(TimeSpan Arrival, RelayedFrame Image)> _images =
        Channel.CreateUnbounded<(TimeSpan, RelayedFrame)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentQueue<(TimeSpan Time, short[] Samples)> _sound = new();
    private readonly AudioPacer _soundPacer = new(CameraView.SoundRate);
    private readonly FrameTimeline _timeline = new();
    private readonly List<(byte[] Data, long Time)> _earlySound = [];
    private readonly MediaCodec.BufferInfo _info = new();
    private MediaMuxer? _muxer;
    private AacEncoder? _encoder;
    private IReadOnlyList<byte[]> _sets = [];
    private int _videoTrack;
    private int _soundTrack;
    private bool _isStarted;
    private bool _hasSound;
    private long _durationTicks;
    private TimeSpan _nextDiskCheck;

    public TimeSpan Duration => new(Interlocked.Read(ref _durationTicks));

    /// <summary>Termina quando o arquivo está pronto na galeria.</summary>
    public Task<RecordingResult> Finished { get; private set; } = null!;

    public void Start() => Finished = Task.Run(RunAsync);

    public Task StopAsync()
    {
        _images.Writer.TryComplete();
        return Finished;
    }

    /// <summary>Recebe cada imagem, em qualquer thread.</summary>
    public void OnImage(RelayedFrame image) => _images.Writer.TryWrite((Now, image));

    /// <summary>Recebe o som, em qualquer thread.</summary>
    /// <param name="time">Quando ele começa, no relógio do <see cref="Stopwatch"/>.</param>
    public void OnSound(short[] samples, TimeSpan time)
    {
        if (!Finished.IsCompleted)
            _sound.Enqueue((time, samples));
    }

    private static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    private async Task<RecordingResult> RunAsync()
    {
        GalleryFile? file = null;
        string? problem = null;

        try
        {
            if (!HasFreeSpace())
                return new RecordingResult(null, TimeSpan.Zero, "Há pouco espaço livre no celular.", false);

            file = GalleryFile.Create(cameraName, DateTime.Now, isVideo: true);
            using var output = file.Open();
            _muxer = new MediaMuxer(output.FileDescriptor!, MuxerOutputType.Mpeg4);
            _encoder = new AacEncoder(CameraView.SoundRate, WriteEncoded);

            await foreach (var (arrival, image) in _images.Reader.ReadAllAsync().ConfigureAwait(false))
                Write(arrival, image);

            if (_isStarted)
            {
                // Som e imagem precisam terminar juntos.
                WriteSilence(_soundPacer.FillTo(Duration));
                _encoder.Complete();
                _muxer.Stop();
            }
        }
        catch (RecordingException ex)
        {
            problem = ex.Message;
            TryFinish();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.Lang.Exception)
        {
            problem = "O celular não conseguiu continuar o vídeo. Confira se há espaço livre.";
            TryFinish();
        }
        catch (Exception ex)
        {
            problem = "Erro inesperado: " + ex.Message;
            TryFinish();
        }
        finally
        {
            _images.Writer.TryComplete();
            _encoder?.Dispose();
            _muxer?.Release();
        }

        if (file is not null && !_isStarted)
        {
            file.Delete();
            file = null;
            problem ??= "A câmera ainda não tinha enviado uma imagem completa.";
        }

        file?.Publish();
        return new RecordingResult(file, Duration, problem, _hasSound);
    }

    // Um MP4 que não foi encerrado não abre: salva o que já foi gravado.
    private void TryFinish()
    {
        if (!_isStarted)
            return;

        try
        {
            _muxer!.Stop();
        }
        catch (Java.Lang.Exception)
        {
            _isStarted = false;
        }
    }

    private void Write(TimeSpan now, RelayedFrame image)
    {
        var frame = image.Frame;
        if (!_isStarted)
        {
            // As outras imagens dependem das anteriores, que ficaram de fora.
            if (!frame.IsKey)
                return;

            Open(image);
        }
        else if (!_sets.Zip(image.Sets).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second)))
        {
            throw new RecordingException("O formato do vídeo mudou.");
        }

        if (now > _nextDiskCheck)
        {
            if (!HasFreeSpace())
                throw new RecordingException("Há pouco espaço livre no celular.");

            _nextDiskCheck = now + DiskCheckInterval;
        }

        // A imagem só fica completa quando a seguinte começa, então ela chegou um intervalo antes.
        var interval = -_timeline.Position;
        var position = _timeline.Place(now);
        interval += position;
        _info.Set(0, frame.Data.Length, (long)position.TotalMicroseconds,
            frame.IsKey ? MediaCodecBufferFlags.KeyFrame : MediaCodecBufferFlags.None);
        _muxer!.WriteSampleData(_videoTrack, ByteBuffer.Wrap(frame.Data)!, _info);

        WriteSound(now - interval, position);
        WriteSilence(_soundPacer.FillTo(position - SoundPatience));
        Interlocked.Exchange(ref _durationTicks, position.Ticks);
    }

    private void Open(RelayedFrame image)
    {
        var sets = image.Sets;

        // Som e imagem começam juntos: o que chegou antes da primeira imagem fica de fora.
        _sound.Clear();
        WriteSilence(_soundPacer.FillTo(FirstSilence));
        if (_encoder!.Format is not { } soundFormat)
            throw new RecordingException("O celular não tem o codificador de som.");

        var format = MediaFormat.CreateVideoFormat(image.IsH265 ? "video/hevc" : "video/avc", width, height);
        if (image.IsH265)
        {
            format.SetByteBuffer("csd-0", ByteBuffer.Wrap([.. sets.SelectMany(s => s)]));
        }
        else
        {
            format.SetByteBuffer("csd-0", ByteBuffer.Wrap(sets[0]));
            format.SetByteBuffer("csd-1", ByteBuffer.Wrap(sets[1]));
        }

        _sets = sets;
        _videoTrack = _muxer!.AddTrack(format);
        _soundTrack = _muxer.AddTrack(soundFormat);
        _muxer.Start();
        _isStarted = true;

        foreach (var (data, time) in _earlySound)
        {
            _info.Set(0, data.Length, time, MediaCodecBufferFlags.None);
            _muxer.WriteSampleData(_soundTrack, ByteBuffer.Wrap(data)!, _info);
        }

        _earlySound.Clear();
    }

    private void WriteEncoded(ByteBuffer data, MediaCodec.BufferInfo info)
    {
        if (_isStarted)
        {
            _muxer!.WriteSampleData(_soundTrack, data, info);
            return;
        }

        var copy = new byte[info.Size];
        data.Position(info.Offset);
        data.Get(copy);
        _earlySound.Add((copy, info.PresentationTimeUs));
    }

    /// <param name="arrival">Quando a última imagem chegou.</param>
    /// <param name="position">Em que ponto do vídeo ela ficou.</param>
    private void WriteSound(TimeSpan arrival, TimeSpan position)
    {
        while (_sound.TryDequeue(out var block))
        {
            // O que veio durante uma queda da imagem cai antes do já gravado e é pulado.
            var (silence, skip) = _soundPacer.Place(position - (arrival - block.Time), block.Samples.Length);
            WriteSilence(silence);

            if (skip < block.Samples.Length)
            {
                _encoder!.Write(block.Samples.AsSpan(skip));
                _hasSound = true;
            }
        }
    }

    private void WriteSilence(int count)
    {
        if (count > 0)
            _encoder!.Write(new short[count]);
    }

    private static bool HasFreeSpace() =>
        new StatFs(Environment.ExternalStorageDirectory!.Path).AvailableBytes > MinFreeBytes;

    /// <summary>A gravação não pode continuar. A mensagem é feita para ser mostrada ao usuário.</summary>
    private sealed class RecordingException(string message) : Exception(message);
}

using System.Runtime.InteropServices;
using OpenCvSharp;
using static HomeCamera.App.Video.MediaFoundation;

namespace HomeCamera.App.Video;

/// <summary>Grava quadros BGR e som em um MP4 com H.264 e AAC, que abre em qualquer aparelho.</summary>
/// <remarks>
/// Usa o Windows direto porque o gravador do OpenCV não deixa escolher o tamanho do arquivo: em 2304×1296 ele passava
/// de 15 GB por hora.
/// </remarks>
public sealed class Mp4Writer : IDisposable
{
    private const double BitsPerPixel = 0.12;
    private const uint MinBitrate = 1_000_000;
    private const uint AacBytesPerSecond = 12_000;
    private const int BytesPerSample = sizeof(short);

    /// <summary>Taxa que <see cref="WriteAudio"/> espera, em um canal.</summary>
    public const int AudioRate = 48_000;

    private readonly IMFSinkWriter _writer;
    private readonly uint _stream;
    private readonly uint _audioStream;
    private readonly Rect _area;
    private readonly long _frameTicks;
    private long _count;
    private long _audioCount;

    /// <exception cref="COMException">O Windows não tem o codificador ou não aceita esse tamanho.</exception>
    /// <exception cref="DllNotFoundException">Windows N, que vem sem a Media Foundation.</exception>
    public Mp4Writer(string path, int width, int height, double framesPerSecond)
    {
        // O H.264 só aceita medidas pares.
        _area = new Rect(0, 0, width & ~1, height & ~1);
        _frameTicks = (long)(TimeSpan.TicksPerSecond / framesPerSecond);

        MFStartup(ApiVersion, 0);
        IMFSinkWriter? writer = null;

        try
        {
            MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out writer);

            var output = CreateType(H264, framesPerSecond);
            var bitrate = _area.Width * _area.Height * framesPerSecond * BitsPerPixel;
            output.SetUINT32(AverageBitrate, Math.Max(MinBitrate, (uint)bitrate));

            writer.AddStream(output, out _stream);
            writer.SetInputMediaType(_stream, CreateType(Iyuv, framesPerSecond), IntPtr.Zero);

            var sound = CreateAudioType(Aac);
            sound.SetUINT32(AudioBytesPerSecond, AacBytesPerSecond);
            writer.AddStream(sound, out _audioStream);
            writer.SetInputMediaType(_audioStream, CreateAudioType(Pcm), IntPtr.Zero);
            writer.BeginWriting();
            _writer = writer;
        }
        catch
        {
            if (writer is not null)
                Marshal.ReleaseComObject(writer);

            MFShutdown();
            throw;
        }
    }

    private IMFMediaType CreateType(Guid format, double framesPerSecond)
    {
        MFCreateMediaType(out var type);
        type.SetGUID(MajorType, MediaFoundation.Video);
        type.SetGUID(Subtype, format);
        type.SetUINT32(InterlaceMode, ProgressiveFrames);
        type.SetUINT64(FrameSize, Pack((uint)_area.Width, (uint)_area.Height));
        type.SetUINT64(FrameRate, Pack((uint)Math.Round(framesPerSecond * 1000), 1000));
        type.SetUINT64(PixelAspectRatio, Pack(1, 1));
        return type;
    }

    private static IMFMediaType CreateAudioType(Guid format)
    {
        MFCreateMediaType(out var type);
        type.SetGUID(MajorType, Audio);
        type.SetGUID(Subtype, format);
        type.SetUINT32(AudioChannels, 1);
        type.SetUINT32(AudioSampleRate, AudioRate);
        type.SetUINT32(AudioBitsPerSample, BytesPerSample * 8);

        if (format == Pcm)
        {
            type.SetUINT32(AudioBlockAlignment, BytesPerSample);
            type.SetUINT32(AudioBytesPerSecond, AudioRate * BytesPerSample);
        }

        return type;
    }

    private static ulong Pack(uint high, uint low) => ((ulong)high << 32) | low;

    public void Write(Mat frame)
    {
        WriteSample(_stream, _area.Width * _area.Height * 3 / 2, _count++ * _frameTicks, _frameTicks, data =>
        {
            using var source = new Mat(frame, _area);
            using var target = Mat.FromPixelData(_area.Height * 3 / 2, _area.Width, MatType.CV_8UC1, data);
            Cv2.CvtColor(source, target, ColorConversionCodes.BGR2YUV_I420);
        });
    }

    public void WriteAudio(short[] samples, int start, int count)
    {
        var time = _audioCount * TimeSpan.TicksPerSecond / AudioRate;
        _audioCount += count;
        var end = _audioCount * TimeSpan.TicksPerSecond / AudioRate;

        WriteSample(_audioStream, count * BytesPerSample, time, end - time,
            data => Marshal.Copy(samples, start, data, count));
    }

    private void WriteSample(uint stream, int size, long time, long duration, Action<IntPtr> fill)
    {
        MFCreateMemoryBuffer((uint)size, out var buffer);
        MFCreateSample(out var sample);

        try
        {
            buffer.Lock(out var data, out _, out _);
            fill(data);
            buffer.Unlock();
            buffer.SetCurrentLength((uint)size);

            sample.AddBuffer(buffer);
            sample.SetSampleTime(time);
            sample.SetSampleDuration(duration);
            _writer.WriteSample(stream, sample);
        }
        finally
        {
            // Cada quadro ocupa alguns megabytes: esperar o coletor de lixo faria a memória disparar.
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }
    }

    /// <summary>Escreve o índice do arquivo. Sem ele, o vídeo não abre.</summary>
    /// <exception cref="COMException">O disco encheu ou a pasta sumiu.</exception>
    public void Complete() => _writer.Complete();

    public void Dispose()
    {
        Marshal.ReleaseComObject(_writer);
        MFShutdown();
    }
}

using System.Runtime.InteropServices;
using HomeCamera.Core;

namespace HomeCamera.App.Video;

/// <summary>O microfone padrão do Windows, já na taxa que as câmeras usam.</summary>
public sealed class Microphone : IDisposable
{
    private const int DefaultDevice = -1;
    private const int BufferCount = 4;
    private const uint EventCallback = 0x50000;
    private const uint DoneFlag = 1;
    private const int DataSize = TalkClient.BlockSize * sizeof(short);

    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromMilliseconds(500);

    private readonly AutoResetEvent _signal = new(initialState: false);
    private readonly Action<short[]> _heard;
    private readonly Action _stopped;
    private readonly IntPtr[] _buffers = new IntPtr[BufferCount];
    private readonly IntPtr _device;
    private readonly Thread _thread;
    private volatile bool _stopRequested;

    /// <param name="heard">Recebe cada bloco de <see cref="TalkClient.BlockSize"/> amostras, em uma thread própria.</param>
    /// <param name="stopped">Avisa que o microfone sumiu, por exemplo por ter sido desconectado.</param>
    /// <exception cref="CameraException">Não há microfone, ou o Windows não deixou usá-lo.</exception>
    public Microphone(Action<short[]> heard, Action stopped)
    {
        _heard = heard;
        _stopped = stopped;

        var format = new WaveFormat
        {
            Format = 1,
            Channels = 1,
            SamplesPerSecond = TalkClient.SampleRate,
            BytesPerSecond = TalkClient.SampleRate * sizeof(short),
            BlockAlign = sizeof(short),
            BitsPerSample = 8 * sizeof(short)
        };

        if (waveInOpen(out _device, DefaultDevice, in format, _signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero,
                EventCallback) != 0)
        {
            _signal.Dispose();
            throw new CameraException(
                "O Windows não liberou um microfone. Confira se há um conectado e se ele está permitido em Configurações > Privacidade e segurança > Microfone.");
        }

        var isReady = true;
        for (var i = 0; i < BufferCount; i++)
        {
            _buffers[i] = Marshal.AllocHGlobal(HeaderSize + DataSize);
            Marshal.StructureToPtr(
                new WaveHeader { Data = _buffers[i] + HeaderSize, Length = DataSize }, _buffers[i], fDeleteOld: false);
            isReady &= waveInPrepareHeader(_device, _buffers[i], HeaderSize) == 0
                && waveInAddBuffer(_device, _buffers[i], HeaderSize) == 0;
        }

        if (!isReady || waveInStart(_device) != 0)
        {
            Close();
            throw new CameraException("O Windows não conseguiu ligar o microfone.");
        }

        _thread = new Thread(Listen) { IsBackground = true, Name = "Microfone" };
        _thread.Start();
    }

    private void Listen()
    {
        var next = 0;

        while (!_stopRequested)
        {
            _signal.WaitOne(SignalTimeout);

            // Os blocos ficam prontos sempre na mesma ordem.
            while (!_stopRequested && Marshal.PtrToStructure<WaveHeader>(_buffers[next]) is var header
                   && (header.Flags & DoneFlag) != 0)
            {
                if (header.Recorded == DataSize)
                {
                    var samples = new short[TalkClient.BlockSize];
                    Marshal.Copy(header.Data, samples, 0, samples.Length);
                    _heard(samples);
                }

                if (waveInAddBuffer(_device, _buffers[next], HeaderSize) != 0)
                {
                    _stopped();
                    return;
                }

                next = (next + 1) % BufferCount;
            }
        }
    }

    private void Close()
    {
        waveInReset(_device);
        foreach (var buffer in _buffers)
        {
            waveInUnprepareHeader(_device, buffer, HeaderSize);
            Marshal.FreeHGlobal(buffer);
        }

        waveInClose(_device);
        _signal.Dispose();
    }

    public void Dispose()
    {
        _stopRequested = true;
        _signal.Set();
        _thread.Join();
        Close();
    }

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(
        out IntPtr device, int id, in WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr device);

    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr device);

    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr device);
}

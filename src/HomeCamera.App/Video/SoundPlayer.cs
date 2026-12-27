using System.Runtime.InteropServices;

namespace HomeCamera.App.Video;

/// <summary>Toca o som ao vivo na saída padrão do Windows, que converte a taxa da câmera para a da placa.</summary>
/// <param name="failed">Avisa, uma vez, que não há saída de som.</param>
public sealed class SoundPlayer(Action failed) : IDisposable
{
    // Folga para a rede, que entrega os blocos em ritmo irregular.
    private const double MarginSeconds = 0.1;

    // Acima disso o som ficaria atrás da imagem: o excesso é descartado.
    private const double MaxQueuedSeconds = 0.4;

    private const int DefaultDevice = -1;
    private const uint DoneFlag = 1;

    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

    private readonly Lock _lock = new();
    private readonly Queue<Block> _queue = new();
    private IntPtr _device;
    private int _rate;
    private int _queuedSamples;
    private bool _ended;

    public void Play(short[] samples, int rate)
    {
        var hasFailed = false;

        lock (_lock)
        {
            if (_ended || samples.Length == 0)
                return;

            if (_rate != rate)
                Close();

            if (_device == IntPtr.Zero && !Open(rate))
            {
                _ended = hasFailed = true;
            }
            else
            {
                FreePlayed();
                if (_queue.Count == 0)
                    Send(new short[(int)(rate * MarginSeconds)]);

                // Se a saída sumiu, por exemplo um fone desconectado, o próximo bloco abre a nova.
                if (_queuedSamples < rate * MaxQueuedSeconds && !Send(samples))
                    Close();
            }
        }

        if (hasFailed)
            failed();
    }

    private bool Open(int rate)
    {
        var format = new WaveFormat
        {
            Format = 1,
            Channels = 1,
            SamplesPerSecond = (uint)rate,
            BytesPerSecond = (uint)rate * sizeof(short),
            BlockAlign = sizeof(short),
            BitsPerSample = 8 * sizeof(short)
        };

        _rate = rate;
        return waveOutOpen(out _device, DefaultDevice, in format, IntPtr.Zero, IntPtr.Zero, 0) == 0;
    }

    private bool Send(short[] samples)
    {
        var size = samples.Length * sizeof(short);
        var header = Marshal.AllocHGlobal(HeaderSize + size);
        var data = header + HeaderSize;
        Marshal.Copy(samples, 0, data, samples.Length);
        Marshal.StructureToPtr(new WaveHeader { Data = data, Length = (uint)size }, header, fDeleteOld: false);

        if (waveOutPrepareHeader(_device, header, HeaderSize) != 0 || waveOutWrite(_device, header, HeaderSize) != 0)
        {
            waveOutUnprepareHeader(_device, header, HeaderSize);
            Marshal.FreeHGlobal(header);
            return false;
        }

        _queue.Enqueue(new Block(header, samples.Length));
        _queuedSamples += samples.Length;
        return true;
    }

    private void FreePlayed()
    {
        while (_queue.TryPeek(out var block) &&
               (Marshal.PtrToStructure<WaveHeader>(block.Header).Flags & DoneFlag) != 0)
            Free(_queue.Dequeue());
    }

    private void Free(Block block)
    {
        waveOutUnprepareHeader(_device, block.Header, HeaderSize);
        Marshal.FreeHGlobal(block.Header);
        _queuedSamples -= block.Samples;
    }

    private void Close()
    {
        if (_device == IntPtr.Zero)
            return;

        // Devolve todos os blocos, mesmo os que não tocaram.
        waveOutReset(_device);
        while (_queue.TryDequeue(out var block))
            Free(block);

        waveOutClose(_device);
        _device = IntPtr.Zero;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _ended = true;
            Close();
        }
    }

    private readonly record struct Block(IntPtr Header, int Samples);

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(
        out IntPtr device, int id, in WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr device);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr device);
}

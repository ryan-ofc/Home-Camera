using Android.Media;
using HomeCamera.Core;

namespace HomeCamera.Mobile.Device;

/// <summary>O microfone do celular, já na taxa que as câmeras usam.</summary>
public sealed class Microphone : IDisposable
{
    private readonly AudioRecord _record;
    private readonly Action<short[]> _heard;
    private readonly Action _stopped;
    private readonly Thread _thread;
    private volatile bool _stopRequested;

    /// <param name="heard">Recebe cada bloco de <see cref="TalkClient.BlockSize"/> amostras, em uma thread própria.</param>
    /// <param name="stopped">Avisa que o microfone parou, por exemplo porque outro app o tomou.</param>
    /// <exception cref="CameraException">O Android não deixou usar o microfone.</exception>
    public Microphone(Action<short[]> heard, Action stopped)
    {
        _heard = heard;
        _stopped = stopped;

        var size = Math.Max(
            AudioRecord.GetMinBufferSize(TalkClient.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit),
            TalkClient.BlockSize * sizeof(short) * 4);
        _record = new AudioRecord(AudioSource.Mic, TalkClient.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit, size);

        if (_record.State == State.Initialized)
            _record.StartRecording();

        if (_record.RecordingState != RecordState.Recording)
        {
            _record.Release();
            throw new CameraException("O Android não ligou o microfone. Confira se outro app está usando.");
        }

        _thread = new Thread(Listen) { IsBackground = true, Name = "Microfone" };
        _thread.Start();
    }

    private void Listen()
    {
        while (!_stopRequested)
        {
            var samples = new short[TalkClient.BlockSize];
            if (_record.Read(samples, 0, samples.Length) != samples.Length)
            {
                if (!_stopRequested)
                    _stopped();

                return;
            }

            _heard(samples);
        }
    }

    public void Dispose()
    {
        _stopRequested = true;
        _record.Stop();
        _thread.Join();
        _record.Release();
    }
}

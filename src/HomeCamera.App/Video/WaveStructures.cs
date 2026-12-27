using System.Runtime.InteropServices;

namespace HomeCamera.App.Video;

/// <summary>WAVEFORMATEX, usado para tocar e para captar som.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct WaveFormat
{
    public ushort Format;
    public ushort Channels;
    public uint SamplesPerSecond;
    public uint BytesPerSecond;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort ExtraSize;
}

/// <summary>WAVEHDR: um bloco de som entregue ao Windows.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WaveHeader
{
    public IntPtr Data;
    public uint Length;
    public uint Recorded;
    public IntPtr User;
    public uint Flags;
    public uint Loops;
    public IntPtr Next;
    public IntPtr Reserved;
}

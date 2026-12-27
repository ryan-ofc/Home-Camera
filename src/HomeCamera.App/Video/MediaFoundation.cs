using System.Runtime.InteropServices;

namespace HomeCamera.App.Video;

/// <summary>
/// As partes usadas da Media Foundation, os codificadores que já vêm no Windows. A ordem dos métodos é a da API
/// e não pode mudar; os que não são usados só guardam o lugar.
/// </summary>
internal static class MediaFoundation
{
    public const uint ApiVersion = 0x00020070;
    public const uint ProgressiveFrames = 2;

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid AverageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");

    public static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid Iyuv = new("56555949-0000-0010-8000-00aa00389b71");

    public static readonly Guid AudioChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid AudioSampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid AudioBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid AudioBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid AudioBlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");

    public static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
    public static readonly Guid Aac = new("00001610-0000-0010-8000-00aa00389b71");
    public static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");

    /// <summary>No AAC: o formato dos blocos e a configuração.</summary>
    public static readonly Guid UserData = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");

    public static readonly Guid AacDecoderClass = new("32d186a7-218f-4c75-8876-dd77273a8999");

    [DllImport("mfplat.dll", PreserveSig = false)]
    public static extern void MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", PreserveSig = false)]
    public static extern void MFShutdown();

    [DllImport("mfplat.dll", PreserveSig = false)]
    public static extern void MFCreateMediaType(out IMFMediaType type);

    [DllImport("mfplat.dll", PreserveSig = false)]
    public static extern void MFCreateSample(out IMFSample sample);

    [DllImport("mfplat.dll", PreserveSig = false)]
    public static extern void MFCreateMemoryBuffer(uint size, out IMFMediaBuffer buffer);

    [DllImport("mfreadwrite.dll", PreserveSig = false)]
    public static extern void MFCreateSinkWriterFromURL(
        [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr stream, IntPtr attributes, out IMFSinkWriter writer);
}

[ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType
{
    void GetItem(); void GetItemType(); void CompareItem(); void Compare();
    void GetUINT32(in Guid key, out uint value);
    void GetUINT64(); void GetDouble();
    void GetGUID(in Guid key, out Guid value);
    void GetStringLength(); void GetString(); void GetAllocatedString();
    void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem();
    void DeleteItem(); void DeleteAllItems();
    void SetUINT32(in Guid key, uint value);
    void SetUINT64(in Guid key, ulong value);
    void SetDouble();
    void SetGUID(in Guid key, in Guid value);
    void SetString();
    void SetBlob(in Guid key, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] value, uint size);
}

[ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample
{
    void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64();
    void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
    void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem();
    void DeleteItem(); void DeleteAllItems(); void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID();
    void SetString(); void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount();
    void GetItemByIndex(); void CopyAllItems();
    void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
    void SetSampleTime(long time);
    void GetSampleDuration();
    void SetSampleDuration(long duration);
    void GetBufferCount(); void GetBufferByIndex(); void ConvertToContiguousBuffer();
    void AddBuffer(IMFMediaBuffer buffer);
}

[ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    void Lock(out IntPtr data, out uint maxLength, out uint currentLength);
    void Unlock();
    void GetCurrentLength();
    void SetCurrentLength(uint length);
}

[ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSinkWriter
{
    void AddStream(IMFMediaType target, out uint stream);
    void SetInputMediaType(uint stream, IMFMediaType input, IntPtr parameters);
    void BeginWriting();
    void WriteSample(uint stream, IMFSample sample);
    void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
    void Complete();
}

[ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFTransform
{
    void GetStreamLimits(); void GetStreamCount(); void GetStreamIDs(); void GetInputStreamInfo();
    void GetOutputStreamInfo(uint stream, out OutputStreamInfo info);
    void GetAttributes(); void GetInputStreamAttributes(); void GetOutputStreamAttributes(); void DeleteInputStream();
    void AddInputStreams(); void GetInputAvailableType();
    void GetOutputAvailableType(uint stream, uint index, out IMFMediaType type);
    void SetInputType(uint stream, IMFMediaType type, uint flags);
    void SetOutputType(uint stream, IMFMediaType type, uint flags);
    void GetInputCurrentType(); void GetOutputCurrentType(); void GetInputStatus(); void GetOutputStatus();
    void SetOutputBounds(); void ProcessEvent(); void ProcessMessage();
    void ProcessInput(uint stream, IMFSample sample, uint flags);

    // Pedir mais dados é resposta normal, não um erro.
    [PreserveSig]
    int ProcessOutput(uint flags, uint count, ref OutputBuffer output, out uint status);
}

[StructLayout(LayoutKind.Sequential)]
internal struct OutputStreamInfo
{
    public uint Flags;
    public uint Size;
    public uint Alignment;
}

[StructLayout(LayoutKind.Sequential)]
internal struct OutputBuffer
{
    public uint Stream;
    [MarshalAs(UnmanagedType.Interface)] public IMFSample Sample;
    public uint Status;
    public IntPtr Events;
}

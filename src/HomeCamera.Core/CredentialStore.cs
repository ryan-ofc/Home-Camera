using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace HomeCamera.Core;

/// <summary>
/// Guarda as senhas no Gerenciador de Credenciais do Windows, no cofre do usuário atual.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CredentialStore(string prefix = "HomeCamera:")
{
    /// <summary>Para o login de voz, que em algumas câmeras é diferente do login do vídeo.</summary>
    public const string VoicePrefix = "HomeCamera:voz:";

    private const uint TypeGeneric = 1;
    private const uint PersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public void Save(Guid cameraId, CameraCredentials credentials)
    {
        var blob = Encoding.Unicode.GetBytes(credentials.Password);
        var blobPtr = Marshal.AllocHGlobal(blob.Length);

        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);

            var native = new NativeCredential
            {
                Type = TypeGeneric,
                TargetName = Target(cameraId),
                UserName = credentials.Username,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr,
                Persist = PersistLocalMachine
            };

            if (!CredWriteW(ref native, 0))
                throw new Win32Exception();
        }
        finally
        {
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    public CameraCredentials? Load(Guid cameraId)
    {
        if (!CredReadW(Target(cameraId), TypeGeneric, 0, out var ptr))
        {
            var error = Marshal.GetLastWin32Error();
            return error == ErrorNotFound ? null : throw new Win32Exception(error);
        }

        try
        {
            var native = Marshal.PtrToStructure<NativeCredential>(ptr);
            var password = native.CredentialBlobSize == 0
                ? ""
                : Marshal.PtrToStringUni(native.CredentialBlob, (int)native.CredentialBlobSize / sizeof(char));

            return new CameraCredentials(native.UserName ?? "", password);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public void Delete(Guid cameraId)
    {
        if (CredDeleteW(Target(cameraId), TypeGeneric, 0))
            return;

        var error = Marshal.GetLastWin32Error();
        if (error != ErrorNotFound)
            throw new Win32Exception(error);
    }

    private string Target(Guid cameraId) => prefix + cameraId;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}

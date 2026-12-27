using HomeCamera.Core;

namespace HomeCamera.Mobile;

/// <summary>Guarda as senhas no armazenamento seguro do Android, nunca em arquivo.</summary>
public sealed class PasswordStore(string prefix)
{
    public Task SaveAsync(Guid cameraId, string password) => SecureStorage.SetAsync(prefix + cameraId, password);

    public async Task<string?> LoadAsync(Guid cameraId)
    {
        try
        {
            return await SecureStorage.GetAsync(prefix + cameraId);
        }
        catch (Exception)
        {
            // A chave do aparelho mudou, e o que foi guardado com a antiga não abre mais.
            return null;
        }
    }

    public void Delete(Guid cameraId) => SecureStorage.Remove(prefix + cameraId);
}

/// <summary>O login de voz, que em algumas câmeras é diferente do login do vídeo.</summary>
public static class VoiceLogin
{
    private static readonly PasswordStore Users = new("voz-usuario:");
    private static readonly PasswordStore Passwords = new("voz:");

    public static async Task SaveAsync(Guid cameraId, CameraCredentials credentials)
    {
        await Users.SaveAsync(cameraId, credentials.Username);
        await Passwords.SaveAsync(cameraId, credentials.Password);
    }

    public static async Task<CameraCredentials?> LoadAsync(Guid cameraId) =>
        await Users.LoadAsync(cameraId) is { } user && await Passwords.LoadAsync(cameraId) is { } password
            ? new CameraCredentials(user, password)
            : null;

    public static void Delete(Guid cameraId)
    {
        Users.Delete(cameraId);
        Passwords.Delete(cameraId);
    }
}

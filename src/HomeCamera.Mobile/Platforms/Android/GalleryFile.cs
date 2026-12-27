using Android.Content;
using Android.Media;
using Android.OS;
using Android.Provider;
using HomeCamera.Core;
using Environment = Android.OS.Environment;
using Uri = Android.Net.Uri;

namespace HomeCamera.Mobile.Device;

/// <summary>
/// Uma foto ou um vídeo novo na galeria, no álbum Home Camera. Só aparece lá depois de <see cref="Publish"/>.
/// </summary>
public sealed class GalleryFile
{
    private const string Album = "Home Camera";

    private readonly string? _path;
    private Uri? _uri;

    private GalleryFile(string type, string? path, Uri? uri) => (Type, _path, _uri) = (type, path, uri);

    /// <summary>O tipo do arquivo, como image/jpeg.</summary>
    public string Type { get; }

    private static ContentResolver Resolver => Android.App.Application.Context.ContentResolver!;

    /// <summary>Pede a permissão que o Android 8 e o 9 exigem. Nos outros não há o que pedir.</summary>
    public static async Task<bool> RequestPermissionAsync() =>
        OperatingSystem.IsAndroidVersionAtLeast(29)
        || await Permissions.RequestAsync<Permissions.StorageWrite>() == PermissionStatus.Granted;

    /// <exception cref="IOException">O Android não deixou criar o arquivo.</exception>
    public static GalleryFile Create(string cameraName, DateTime time, bool isVideo)
    {
        var (type, extension) = isVideo ? ("video/mp4", ".mp4") : ("image/jpeg", ".jpg");
        var folder = (isVideo ? Environment.DirectoryMovies : Environment.DirectoryPictures)!;

        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
#pragma warning disable CA1422 // A forma antiga, só para o Android 8 e o 9.
            var root = Environment.GetExternalStoragePublicDirectory(folder)!.AbsolutePath;
#pragma warning restore CA1422
            using var file = MediaFile.Create([Path.Combine(root, Album)], cameraName, time, extension);
            return new GalleryFile(type, file.Name, uri: null);
        }

        var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, MediaFile.BuildName(cameraName, time) + extension);
        values.Put(MediaStore.IMediaColumns.MimeType, type);
        values.Put(MediaStore.IMediaColumns.RelativePath, $"{folder}/{Album}");
        values.Put(MediaStore.IMediaColumns.IsPending, 1);

        var collection = isVideo ? MediaStore.Video.Media.ExternalContentUri : MediaStore.Images.Media.ExternalContentUri;
        return new GalleryFile(type, path: null, Resolver.Insert(collection!, values)
            ?? throw new IOException("O Android não criou o arquivo."));
    }

    public ParcelFileDescriptor Open() =>
        (_path is not null
            ? ParcelFileDescriptor.Open(new Java.IO.File(_path), ParcelFileMode.ReadWrite)
            : Resolver.OpenFileDescriptor(_uri!, "rw"))
        ?? throw new IOException("O Android não abriu o arquivo.");

    /// <summary>Mostra o arquivo pronto na galeria.</summary>
    public void Publish()
    {
        if (_path is not null || !OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            MediaScannerConnection.ScanFile(
                Android.App.Application.Context, [_path!], [Type], new ScanListener(uri => _uri = uri));
            return;
        }

        var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.IsPending, 0);
        Resolver.Update(_uri!, values, null, null);
    }

    public void Delete()
    {
        if (_path is not null)
            File.Delete(_path);
        else
            Resolver.Delete(_uri!, null, null);
    }

    /// <summary>Abre o arquivo no app de galeria do celular.</summary>
    public void Show()
    {
        if (_uri is null)
            return;

        try
        {
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(_uri, Type);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            Platform.CurrentActivity?.StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            // Sem um app de galeria, o arquivo continua salvo.
        }
    }

    private sealed class ScanListener(Action<Uri?> scanned)
        : Java.Lang.Object, MediaScannerConnection.IOnScanCompletedListener
    {
        public void OnScanCompleted(string? path, Uri? uri) => scanned(uri);
    }
}

using Android.Graphics;
using Android.OS;
using Android.Views;

namespace HomeCamera.Mobile.Device;

/// <summary>Tira a foto do quadro que está na tela, no tamanho em que ele aparece.</summary>
public static class Photo
{
    private const int Quality = 95;

    /// <param name="video">O componente que mostra o vídeo.</param>
    /// <param name="width">A largura do vídeo, para saber onde ficam as faixas pretas.</param>
    /// <param name="height">A altura do vídeo.</param>
    /// <param name="cameraName">O nome que vai no arquivo.</param>
    /// <exception cref="IOException">Não foi possível copiar a imagem ou salvar o arquivo.</exception>
    public static async Task<GalleryFile> TakeAsync(
        Android.Views.View video, int width, int height, string cameraName)
    {
        var time = DateTime.Now;
        var surface = FindSurface(video) ?? throw new IOException("Não há vídeo na tela.");
        using var bitmap = Bitmap.CreateBitmap(surface.Width, surface.Height, Bitmap.Config.Argb8888!)!;
        var copied = new TaskCompletionSource<int>();
        PixelCopy.Request(
            surface, bitmap, new CopyListener(copied.SetResult), new Handler(Looper.MainLooper!));

        if (await copied.Task != (int)PixelCopyResult.Success)
            throw new IOException("O Android não copiou a imagem.");

        return await Task.Run(() =>
        {
            using var photo = RemoveBars(bitmap, width, height);
            return Save(photo, cameraName, time);
        });
    }

    // O vídeo fica centralizado, com faixas pretas onde o formato da tela é diferente do dele.
    private static Bitmap RemoveBars(Bitmap screen, int width, int height)
    {
        var scale = Math.Min((double)screen.Width / width, (double)screen.Height / height);
        var photoWidth = Math.Min((int)Math.Round(width * scale), screen.Width);
        var photoHeight = Math.Min((int)Math.Round(height * scale), screen.Height);
        return Bitmap.CreateBitmap(
            screen, (screen.Width - photoWidth) / 2, (screen.Height - photoHeight) / 2, photoWidth, photoHeight)!;
    }

    private static GalleryFile Save(Bitmap bitmap, string cameraName, DateTime time)
    {
        var file = GalleryFile.Create(cameraName, time, isVideo: false);
        try
        {
            using (var descriptor = file.Open())
            using (var output = new Android.Runtime.OutputStreamInvoker(
                new ParcelFileDescriptor.AutoCloseOutputStream(descriptor)))
            {
                if (!bitmap.Compress(Bitmap.CompressFormat.Jpeg!, Quality, output))
                    throw new IOException("O Android não gravou a foto.");
            }

            file.Publish();
            return file;
        }
        catch
        {
            file.Delete();
            throw;
        }
    }

    private static SurfaceView? FindSurface(Android.Views.View view) => view switch
    {
        SurfaceView surface => surface,
        ViewGroup group => Enumerable.Range(0, group.ChildCount)
            .Select(i => FindSurface(group.GetChildAt(i)!))
            .FirstOrDefault(s => s is not null),
        _ => null
    };

    private sealed class CopyListener(Action<int> finished) : Java.Lang.Object, PixelCopy.IOnPixelCopyFinishedListener
    {
        public void OnPixelCopyFinished(int result) => finished(result);
    }
}

using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using HomeCamera.Core;

namespace HomeCamera.App;

public partial class App : Application
{
    private static readonly ErrorLog Errors =
        new(Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");

    private readonly HashSet<string> _shownErrors = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WatchErrors();

        // Permite testar com outra lista de câmeras sem mexer na do usuário.
        var store = new CameraStore(Environment.GetEnvironmentVariable("HOMECAMERA_FILE"));
        List<Camera> cameras;

        try
        {
            cameras = store.Load();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Abrir com a lista vazia faria o próximo salvamento apagar as câmeras do arquivo.
            MessageBox.Show(
                $"Não foi possível ler a lista de câmeras em {store.FilePath}.\n\n{ex.Message}\n\n" +
                "Corrija ou apague o arquivo e abra de novo.",
                "Home Camera", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        new MainWindow(store, cameras).Show();
    }

    private void WatchErrors()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;

            // Sem a janela aberta, o app ficaria rodando sem ninguém ver.
            var isOpen = MainWindow is { IsLoaded: true };
            ShowError(e.Exception, isOpen
                ? "O app continua aberto. Se algo parar de funcionar, feche e abra de novo."
                : "O app não conseguiu abrir.");

            if (!isOpen)
                Shutdown(1);
        };

        // Fora da thread da tela não dá para continuar: o Windows fecha o app em seguida.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error)
                ShowError(error, "O app vai ser fechado.");
        };

        TaskScheduler.UnobservedTaskException += (_, e) => Errors.Write(e.Exception);
    }

    private void ShowError(Exception error, string consequence)
    {
        var isSaved = Errors.Write(error);

        // Um erro que se repete não pode abrir uma janela atrás da outra.
        lock (_shownErrors)
        {
            if (!_shownErrors.Add(error.GetType() + error.StackTrace))
                return;
        }

        var details = isSaved
            ? $"Os detalhes ficaram em:\n{Errors.FilePath}\n\n" +
              "Se quiser relatar o problema, envie esse arquivo. Ele pode citar o endereço da câmera."
            : error.Message;

        MessageBox.Show($"Aconteceu um erro inesperado. {consequence}\n\n{details}",
            "Home Camera", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

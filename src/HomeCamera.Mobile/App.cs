namespace HomeCamera.Mobile;

public sealed class App : Application
{
    private static readonly Color Surface = Color.FromArgb("#1A1A1A");

    public App()
    {
        // Sempre escuro, como a tela do vídeo, seja qual for o modo do celular.
        UserAppTheme = AppTheme.Dark;
        Resources.Add(new Style(typeof(ContentPage))
        {
            ApplyToDerivedTypes = true,
            Setters = { new Setter { Property = VisualElement.BackgroundColorProperty, Value = Surface } }
        });
        Resources.Add(new Style(typeof(Button))
        {
            Setters =
            {
                new Setter { Property = VisualElement.BackgroundColorProperty, Value = Color.FromArgb("#2563EB") },
                new Setter { Property = Button.TextColorProperty, Value = Colors.White }
            }
        });
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var navigation = new NavigationPage(new DashboardPage(new CameraList()))
        {
            BarBackgroundColor = Surface,
            BarTextColor = Colors.White
        };
        var window = new Window(navigation) { Title = "Home Camera" };

        // Fora da tela, o vídeo só gastaria bateria e dados.
        window.Stopped += (_, _) => (navigation.CurrentPage as IScreen)?.Pause();
        window.Resumed += (_, _) => (navigation.CurrentPage as IScreen)?.Resume();
        return window;
    }
}

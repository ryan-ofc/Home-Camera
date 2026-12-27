using System.Windows;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>Pede o login de voz, que em algumas câmeras não é o mesmo do vídeo.</summary>
public partial class VoiceLoginDialog : Window
{
    public VoiceLoginDialog(string cameraName)
    {
        InitializeComponent();
        MessageText.Text = $"\"{cameraName}\" recusou o usuário e a senha para falar. O login de voz pode ser diferente do "
            + "login do vídeo: use o do aparelho, definido no aplicativo do fabricante, como o iCSee.";
        Loaded += (_, _) => UserBox.Focus();
    }

    /// <summary>Preenchido quando o diálogo fecha com Falar.</summary>
    public CameraCredentials? Credentials { get; private set; }

    private void TalkButton_Click(object sender, RoutedEventArgs e)
    {
        Credentials = new CameraCredentials(UserBox.Text.Trim(), SecretBox.Password);
        DialogResult = true;
    }
}

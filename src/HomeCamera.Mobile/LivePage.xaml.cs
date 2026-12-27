using Android.Widget;
using AndroidX.Core.View;
using HomeCamera.Core;
using HomeCamera.Mobile.Device;

namespace HomeCamera.Mobile;

/// <summary>Uma câmera na tela toda, com as ações dela.</summary>
public partial class LivePage : ContentPage, IScreen
{
    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SoundTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RecordingTimeInterval = TimeSpan.FromMilliseconds(250);

    // Devagar, como um retrovisor elétrico, para dar tempo de acertar a posição. O máximo é 1.
    private const double MoveSpeed = 0.1;

    private readonly CameraList _cameras;
    private readonly CameraItem _item;
    private readonly IDispatcherTimer _recordingTimer;
    private CameraMover? _mover;
    private string? _moveProfile;
    private volatile VideoRecorder? _recorder;
    private volatile SoundPlayer? _player;
    private volatile bool _isTalking;
    private volatile bool _hasHeard;
    private CancellationTokenSource? _talk;
    private TaskCompletionSource<CameraCredentials?>? _voiceLogin;
    private bool _voiceRefused;
    private StreamQuality _quality = StreamQuality.Best;
    private GalleryFile? _lastFile;
    private int _noticeCount;
    private bool _isOnTop;
    private bool _isRunning;
    private bool _isWide;
    private bool _hidesControls;

    public LivePage(CameraList cameras, CameraItem item)
    {
        InitializeComponent();
        _cameras = cameras;
        _item = item;
        _recordingTimer = Dispatcher.CreateTimer();
        _recordingTimer.Interval = RecordingTimeInterval;
        _recordingTimer.Tick += (_, _) => ShowRecordingTime();

        Video.Changed += OnVideoChanged;
        Video.SoundReceived = OnSound;
        Video.ImageReceived = image => _recorder?.OnImage(image);
        Pad.Moved += OnMoved;
        ShowButtons();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _isOnTop = true;
        Title = _item.Name;
        Resume();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _isOnTop = false;
        Pause();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);

        // Com o celular deitado, os botões ficam ao lado para não tomar a altura do vídeo.
        var isWide = width > height;
        if (_isWide == isWide)
            return;

        _isWide = isWide;
        Grid.SetRow(Controls, isWide ? 0 : 1);
        Grid.SetColumn(Controls, isWide ? 1 : 0);
        Bar.WidthRequest = isWide ? 190 : -1;
        ShowControls();
    }

    public void Resume()
    {
        if (!_isOnTop || _isRunning)
            return;

        _isRunning = true;
        ShowControls();
        Video.Open(_item, _quality);
    }

    public void Pause()
    {
        _isRunning = false;
        Pad.Release();
        StopListening();
        StopTalking();
        StopMoving();
        _ = StopRecordingAsync();
        Video.Close();
        DeviceDisplay.Current.KeepScreenOn = false;
        ShowSystemBars(true);
    }

    private void OnVideoChanged()
    {
        if (!_isRunning)
            return;

        // Trocar de qualidade não troca a câmera, mas o endereço dela pode ter mudado.
        if (Video.State == CameraState.Live && Video.Stream?.MoveProfile is { } profile)
        {
            if (_mover is null || _moveProfile != profile)
            {
                StopMoving();
                _moveProfile = profile;
                _mover = new CameraMover(_item.Camera, _item.Credentials, profile, OnMoveFailed);
            }
        }
        else if (Video.State is CameraState.Retrying or CameraState.Failed)
        {
            StopMoving();
        }

        DeviceDisplay.Current.KeepScreenOn = Video.State == CameraState.Live;

        // Com o vídeo fora do ar, o toque precisa chegar ao botão de tentar de novo.
        TouchArea.IsVisible = Video.State == CameraState.Live;
        ShowButtons();
    }

    private void ShowButtons()
    {
        var isLive = Video.State == CameraState.Live;
        var isReady = isLive && Video.VideoSize.Width > 0;
        var isRecording = _recorder is not null;
        var isListening = _player is not null;
        var isBest = _quality == StreamQuality.Best;
        var name = _item.Name;

        PhotoButton.Show(Icons.Photo, "Foto", "Tirar foto de " + name, isReady);

        // Parar, silenciar e desligar o microfone são sempre possíveis, mesmo com a câmera fora do ar.
        RecordButton.Show(isRecording ? Icons.Stop : Icons.Record, isRecording ? "Parar" : "Gravar",
            (isRecording ? "Parar gravação de " : "Gravar vídeo de ") + name, isReady || isRecording, isRecording);
        SoundButton.Show(isListening ? Icons.SoundOn : Icons.SoundOff, isListening ? "Silenciar" : "Ouvir",
            (isListening ? "Silenciar " : "Ouvir ") + name, isLive || isListening);
        TalkButton.Show(_isTalking ? Icons.TalkOn : Icons.TalkOff, _talk is null ? "Falar" : "Parar",
            (_talk is null ? "Falar por " : "Parar de falar por ") + name, isLive || _talk is not null, _isTalking);

        // Travado enquanto conecta. Se a conexão falhar, volta, para dar como retornar à outra qualidade.
        QualityButton.Show(isBest ? Icons.QualityHd : Icons.QualitySd, isBest ? "Máxima" : "Mínima",
            $"Qualidade {(isBest ? "máxima" : "mínima")} de {name}",
            Video.State != CameraState.Connecting && !isRecording && Video.Stream is not { HasOtherQuality: false });

        TalkBadge.IsVisible = _talk is not null;
        TalkBadge.Text = _isTalking ? "Microfone aberto" : "Ligando o microfone...";
        RecordingBadge.IsVisible = isRecording;
        Pad.IsVisible = _mover is not null;
        Pad.IsEnabled = isLive;
    }

    // Chamado em uma thread do VLC.
    private void OnSound(short[] samples, TimeSpan time)
    {
        _hasHeard = true;
        _recorder?.OnSound(samples, time);

        // Enquanto se fala, fica em silêncio: o microfone captaria a câmera e daria microfonia.
        if (!_isTalking)
            _player?.Play(samples);
    }

    private async void PhotoButton_Clicked(object? sender, EventArgs e)
    {
        // Lidos já, porque o vídeo pode cair enquanto a permissão é pedida.
        var (width, height) = Video.VideoSize;
        if (width == 0 || Video.NativeVideo is not { } video || !await AllowSavingAsync())
            return;

        Flash.Opacity = 0.7;
        _ = Flash.FadeToAsync(0, 300);

        try
        {
            _lastFile = await Photo.TakeAsync(video, width, height, _item.Name);
            ShowNotice($"Foto salva na galeria. Toque para abrir");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.Lang.Exception)
        {
            _lastFile = null;
            ShowNotice("Não foi possível salvar a foto. Confira se há espaço livre no celular.");
        }
    }

    private async Task<bool> AllowSavingAsync()
    {
        if (await GalleryFile.RequestPermissionAsync())
            return true;

        ShowMessage("Sem a permissão de armazenamento, o Android não deixa salvar na galeria.");
        return false;
    }

    private async void RecordButton_Clicked(object? sender, EventArgs e)
    {
        if (_recorder is not null)
        {
            RecordButton.IsEnabled = false;
            await StopRecordingAsync();
            return;
        }

        if (!await AllowSavingAsync() || Video.VideoSize is not { Width: > 0 } size)
            return;

        var recorder = new VideoRecorder(_item.Name, size.Width, size.Height);
        recorder.Start();
        _recorder = recorder;
        _recordingTimer.Start();
        ShowRecordingTime();
        ShowButtons();

        // Também termina sozinha, por exemplo quando a memória enche.
        var result = await recorder.Finished;
        _recorder = null;
        _recordingTimer.Stop();
        ShowButtons();
        ShowRecordingResult(result);
    }

    private Task StopRecordingAsync() => _recorder?.StopAsync() ?? Task.CompletedTask;

    private void ShowRecordingTime()
    {
        var time = _recorder?.Duration ?? TimeSpan.Zero;
        RecordingBadge.Text = time == TimeSpan.Zero ? "● Iniciando..." : "● " + FormatTime(time);
    }

    private void ShowRecordingResult(RecordingResult result)
    {
        var saved = $"Vídeo salvo na galeria{(result.HasSound ? "" : " sem som")} ({FormatTime(result.Duration)})";
        var message = result switch
        {
            { File: null } => "Nada foi gravado. " + result.Problem,
            { Problem: not null } => $"A gravação parou. {result.Problem} {saved}",
            _ => saved
        };

        // Sair da tela encerra a gravação, e o aviso precisa aparecer onde o usuário estiver.
        if (_isRunning)
        {
            _lastFile = result.File;
            ShowNotice(message + (result.File is null ? "" : ". Toque para abrir"));
        }
        else
        {
            Toast.MakeText(Android.App.Application.Context, message, ToastLength.Long)?.Show();
        }
    }

    private static string FormatTime(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");

    // Começa sempre mudo: abrir a câmera não pode soltar o som da casa no alto-falante.
    private async void SoundButton_Clicked(object? sender, EventArgs e)
    {
        if (_player is not null)
        {
            StopListening();
            return;
        }

        var player = new SoundPlayer(CameraView.SoundRate);
        _hasHeard = false;
        _player = player;
        ShowButtons();
        await Task.Delay(SoundTimeout);

        if (_player == player && !_hasHeard && Video.State == CameraState.Live)
        {
            StopListening();
            ShowMessage("Esta câmera não envia som, ou usa um formato que o app ainda não abre.");
        }
    }

    private void StopListening()
    {
        var player = _player;
        _player = null;
        player?.Dispose();
        ShowButtons();
    }

    private async void TalkButton_Clicked(object? sender, EventArgs e)
    {
        if (_talk is not null)
        {
            StopTalking();
            return;
        }

        using var talk = new CancellationTokenSource();
        _talk = talk;
        ShowButtons();

        try
        {
            if (await Permissions.RequestAsync<Permissions.Microphone>() == PermissionStatus.Granted)
                await TalkAsync(talk);
            else if (_talk == talk)
                ShowMessage("Sem a permissão do microfone, não dá para falar. Libere em Configurações > Apps > Home Camera.");
        }
        catch (OperationCanceledException) when (talk.IsCancellationRequested)
        {
            // Quem estava falando terminou.
        }
        catch (Exception ex)
        {
            if (_talk == talk)
                ShowMessage(ex is CameraException ? ex.Message : "Não foi possível falar: " + ex.Message);
        }

        // Se já começou outra conversa, o estado é dela.
        if (_talk == talk)
            StopTalking();
    }

    // Só termina com uma exceção, ou quando o pedido de login é cancelado.
    private async Task TalkAsync(CancellationTokenSource talk)
    {
        var id = _item.Camera.Id;
        var credentials = await VoiceLogin.LoadAsync(id) ?? (_voiceRefused ? null : _item.Credentials);

        while (true)
        {
            talk.Token.ThrowIfCancellationRequested();
            var isTyped = credentials is null;
            if (isTyped)
            {
                credentials = await AskVoiceLoginAsync();
                if (credentials is null)
                    return;

                talk.Token.ThrowIfCancellationRequested();
            }

            void Started() => MainThread.BeginInvokeOnMainThread(async () =>
            {
                if (_talk != talk)
                    return;

                _isTalking = true;
                ShowButtons();

                // Só guarda um login que a câmera aceitou.
                if (isTyped)
                    await VoiceLogin.SaveAsync(id, credentials!);
            });

            try
            {
                var (host, login) = (_item.Camera.Address, credentials!);
                await Task.Run(() => Talk.RunAsync(
                    host, login, (heard, stopped) => new Microphone(heard, stopped), Started, talk.Token), talk.Token);
            }
            catch (CameraAuthException)
            {
                // Repetir um login recusado pode bloquear a câmera.
                _voiceRefused = true;
                credentials = null;
            }
        }
    }

    private async Task<CameraCredentials?> AskVoiceLoginAsync()
    {
        VoiceText.Text = $"\"{_item.Name}\" recusou o usuário e a senha para falar. O login de voz pode ser diferente do "
            + "login do vídeo: use o do aparelho, definido no aplicativo do fabricante, como o iCSee.";
        VoicePasswordEntry.Text = "";
        VoicePanel.IsVisible = true;
        _voiceLogin = new TaskCompletionSource<CameraCredentials?>();

        try
        {
            return await _voiceLogin.Task;
        }
        finally
        {
            VoicePanel.IsVisible = false;
        }
    }

    private void VoiceOkButton_Clicked(object? sender, EventArgs e) => _voiceLogin?.TrySetResult(
        new CameraCredentials(VoiceUserEntry.Text?.Trim() ?? "", VoicePasswordEntry.Text ?? ""));

    private void VoiceCancelButton_Clicked(object? sender, EventArgs e) => _voiceLogin?.TrySetResult(null);

    private void StopTalking()
    {
        var talk = _talk;
        _talk = null;
        _isTalking = false;
        _voiceLogin?.TrySetResult(null);
        ShowButtons();
        talk?.Cancel();
    }

    private void QualityButton_Clicked(object? sender, EventArgs e)
    {
        _quality = _quality == StreamQuality.Best ? StreamQuality.Light : StreamQuality.Best;
        Video.ChangeQuality(_quality);
    }

    private void OnMoved(MoveDirection direction)
    {
        var (pan, tilt) = direction switch
        {
            MoveDirection.Left => (-MoveSpeed, 0),
            MoveDirection.Right => (MoveSpeed, 0),
            MoveDirection.Up => (0, MoveSpeed),
            MoveDirection.Down => (0, -MoveSpeed),
            _ => (0.0, 0.0)
        };
        _mover?.Move(pan, tilt);
    }

    private void OnMoveFailed(string message) => MainThread.BeginInvokeOnMainThread(() => ShowMessage(message));

    private void StopMoving()
    {
        Pad.Release();
        _ = _mover?.DisposeAsync().AsTask();
        _mover = null;
    }

    private void ShowMessage(string text)
    {
        _lastFile = null;
        ShowNotice(text);
    }

    private async void ShowNotice(string text)
    {
        var notice = ++_noticeCount;
        NoticeLabel.Text = text;
        NoticeLabel.IsVisible = true;
        await Task.Delay(NoticeTime);

        if (notice == _noticeCount)
            NoticeLabel.IsVisible = false;
    }

    private void Notice_Tapped(object? sender, TappedEventArgs e)
    {
        NoticeLabel.IsVisible = false;
        _lastFile?.Show();
    }

    private void Video_Tapped(object? sender, TappedEventArgs e)
    {
        _hidesControls = !_hidesControls;
        ShowControls();
    }

    // Um toque no vídeo deixa só a imagem, e outro traz os botões de volta.
    private void ShowControls()
    {
        Controls.IsVisible = !_hidesControls;
        NavigationPage.SetHasNavigationBar(this, !_isWide && !_hidesControls);
        ShowSystemBars(!_isWide && !_hidesControls);
    }

    private static void ShowSystemBars(bool show)
    {
        if (Platform.CurrentActivity?.Window is not { } window
            || WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars)
            return;

        bars.SystemBarsBehavior = WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
        if (show)
            bars.Show(WindowInsetsCompat.Type.SystemBars());
        else
            bars.Hide(WindowInsetsCompat.Type.SystemBars());
    }

    private async void ConfigureItem_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new CameraPage(_cameras, _item));
}

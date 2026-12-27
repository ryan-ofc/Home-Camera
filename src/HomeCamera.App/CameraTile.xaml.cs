using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HomeCamera.App.Video;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>Quadro de uma câmera na grade: vídeo, nome, avisos e barra de ações.</summary>
public partial class CameraTile : UserControl, IWatchedCamera
{
    private const int UhdHeight = 2160;
    private const int PhotoQuality = 95;

    // Devagar, como um retrovisor elétrico, para dar tempo de acertar a posição. O máximo é 1.
    private const double MoveSpeed = 0.1;
    private static readonly Duration BarSlideTime = TimeSpan.FromMilliseconds(180);
    private static readonly Duration FlashTime = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RecordingTimeInterval = TimeSpan.FromMilliseconds(250);

    // Separado do login do vídeo, porque em algumas câmeras os dois são diferentes.
    private static readonly CredentialStore VoiceCredentials = new(CredentialStore.VoicePrefix);

    private readonly FrameBuffer _buffer = new();
    private readonly CameraSound _sound;
    private readonly DispatcherTimer _noticeTimer;
    private readonly DispatcherTimer _recordingTimer;
    private CameraCredentials _credentials;
    private ICameraLink? _link;
    private volatile VideoRecorder? _recorder;
    private SoundPlayer? _player;
    private IDisposable? _soundListener;
    private CancellationTokenSource? _talk;
    private volatile bool _isTalking;
    private bool _voiceRefused;
    private CameraMover? _mover;
    private WriteableBitmap? _bitmap;
    private int _drawPending;
    private bool _closed;
    private string? _lastFile;
    private CameraState _state;
    private bool _hasOtherQuality = true;
    private StreamQuality _quality = StreamQuality.Light;
    private StreamQuality _gridQuality = StreamQuality.Light;

    public CameraTile(Camera camera, CameraCredentials credentials)
    {
        InitializeComponent();
        _noticeTimer = new DispatcherTimer { Interval = NoticeTime };
        _noticeTimer.Tick += (_, _) => HideNotice();
        _recordingTimer = new DispatcherTimer { Interval = RecordingTimeInterval };
        _recordingTimer.Tick += (_, _) => ShowRecordingTime();

        _credentials = credentials;
        _sound = new CameraSound(() => (_link as CameraSession)?.StreamUri, () => _credentials,
            AacDecoder.TryOpenAny);
        Camera = camera;
        NameText.Text = camera.Name;
        ShowState(CameraState.Connecting, "Conectando...");
    }

    public Camera Camera { get; private set; }

    public bool IsExpanded { get; private set; }

    public bool IsConnected { get; private set; }

    public string StateMessage { get; private set; } = "";

    /// <summary>O IP anterior, quando o app o corrigiu sozinho.</summary>
    public string? PreviousAddress { get; private set; }

    public event EventHandler? ConnectionChanged;

    /// <summary>Se a câmera disse que é motorizada. Só se sabe depois que o vídeo abre pela primeira vez.</summary>
    public bool CanMove { get; private set; }
    public event EventHandler? ExpandRequested;

    public void Start()
    {
        if (_closed)
            return;

        var link = Camera.ShowInLayout ? CreateSession() : new CameraMonitor(Camera, _credentials);

        link.StateChanged += (state, message) => Dispatcher.BeginInvoke(() =>
        {
            // Ignora avisos atrasados de uma ligação já trocada.
            if (_link == link)
                ShowState(state, message);
        });

        _link = link;
        link.Start();
    }

    private ICameraLink CreateSession()
    {
        var session = new CameraSession(Camera, _credentials, _quality, _buffer);
        session.FrameArrived += () =>
        {
            QueueDraw();
            _recorder?.OnFrameArrived();
        };
        session.Resolved += stream => Dispatcher.BeginInvoke(() =>
        {
            if (_link != session)
                return;

            _hasOtherQuality = stream.HasOtherQuality;
            ShowQuality();

            // Trocar de qualidade não troca a câmera: o movimento em andamento continua.
            if (stream.MoveProfile is not null)
                _mover ??= new CameraMover(Camera, _credentials, stream.MoveProfile, OnMoveFailed);

            ShowMoveButton();
            CanMove = stream.MoveProfile is not null;
        });
        return session;
    }

    /// <summary>Encerra o vídeo de vez, quando a câmera é removida ou o app fecha.</summary>
    public async Task CloseAsync()
    {
        _closed = true;
        StopListening();
        StopTalking();
        await StopMovingAsync();
        await StopRecordingAsync();
        await StopAsync();
    }

    private async Task StopAsync()
    {
        if (_link is not { } link)
            return;

        _link = null;
        await link.DisposeAsync();
    }

    public Task UpdateAsync(Camera camera, CameraCredentials credentials)
    {
        // Pode ser outra câmera agora, e o som continuaria vindo da antiga.
        StopListening();
        StopTalking();
        _voiceRefused = false;
        return ApplyAsync(camera, credentials);
    }

    private async Task ApplyAsync(Camera camera, CameraCredentials credentials)
    {
        Camera = camera;
        PreviousAddress = null;
        _credentials = credentials;
        NameText.Text = camera.Name;
        IsConnected = false;
        _hasOtherQuality = true;
        ShowState(CameraState.Connecting, "Conectando...");
        await StopMovingAsync();
        await RestartAsync();
    }

    /// <summary>A câmera é a mesma, mas o roteador mudou o IP dela.</summary>
    public Task MoveAsync(string host)
    {
        var previous = Camera.Address;
        var update = ApplyAsync(Camera.WithAddress(host), _credentials);
        PreviousAddress = previous;
        return update;
    }

    /// <summary>Troca os lados das setas sem interromper o vídeo.</summary>
    public void SetInversion(bool pan, bool tilt)
    {
        Camera = Camera with { InvertPan = pan, InvertTilt = tilt };
        if (_mover is null)
            return;

        _mover.InvertPan = pan;
        _mover.InvertTilt = tilt;
    }

    public void SetDeviceId(string deviceId) => Camera = Camera with { DeviceId = deviceId };

    /// <summary>Põe ou tira a câmera do layout. Fora dele, o vídeo para e só a conexão é acompanhada.</summary>
    public async Task SetShownAsync(bool shown)
    {
        if (Camera.ShowInLayout == shown)
            return;

        Camera = Camera with { ShowInLayout = shown };
        StopListening();
        StopTalking();
        await StopMovingAsync();
        await StopRecordingAsync();
        _quality = StreamQuality.Light;
        ShowQuality();
        await RestartAsync();
    }

    public async Task SetExpandedAsync(bool expanded)
    {
        if (IsExpanded == expanded)
            return;

        IsExpanded = expanded;

        // Ampliada, ela começa na melhor qualidade. De volta à grade, vale a que estava escolhida lá.
        if (expanded)
            _gridQuality = _quality;

        // Trocar de qualidade cortaria a gravação.
        if (_recorder is not null)
            return;

        await ChangeQualityAsync(expanded ? StreamQuality.Best : _gridQuality);
    }

    private async Task ChangeQualityAsync(StreamQuality quality)
    {
        if (_quality == quality)
            return;

        _quality = quality;

        if (_hasOtherQuality)
        {
            ShowState(CameraState.Connecting, "Conectando...");
            await RestartAsync();
        }
        else
        {
            ShowQuality();
        }
    }

    private void ShowQuality()
    {
        var isBest = _quality == StreamQuality.Best;
        var icon = !isBest ? "QualitySdIcon" : _bitmap?.PixelHeight >= UhdHeight ? "QualityUhdIcon" : "QualityHdIcon";
        var size = _bitmap is null || _state != CameraState.Live ? "" : $" ({_bitmap.PixelWidth}×{_bitmap.PixelHeight})";
        var name = "Qualidade " + (isBest ? "máxima" : "mínima");

        QualityIcon.Data = (Geometry)FindResource(icon);

        // Travado enquanto conecta. Se a conexão falhar, volta, para dar como retornar à outra qualidade.
        QualityButton.IsEnabled = _hasOtherQuality && _state != CameraState.Connecting && _recorder is null;
        QualityButton.ToolTip = this switch
        {
            { _hasOtherQuality: false } => $"Esta câmera só oferece uma qualidade{size}",
            { _recorder: not null } => "Pare a gravação para trocar a qualidade",
            { _state: CameraState.Connecting } => "Aguarde o vídeo abrir",
            _ => $"{name}{size}. Clique para a {(isBest ? "mínima" : "máxima")}"
        };
        AutomationProperties.SetName(QualityButton, $"{name} de {Camera.Name}");
    }

    /// <summary>Reinicia o aparelho. O vídeo cai e volta sozinho quando a câmera responder de novo.</summary>
    public async Task RebootAsync()
    {
        using var onvif = new OnvifClient(Camera.Host, Camera.OnvifPort, _credentials);
        await onvif.RebootAsync();
    }

    private async Task RestartAsync()
    {
        await StopAsync();

        // Outra troca pode ter iniciado uma ligação enquanto esta esperava.
        if (_link is null)
            Start();
    }

    // Se a tela estiver ocupada, os quadros se juntam e só o mais novo é desenhado.
    private void QueueDraw()
    {
        if (Interlocked.Exchange(ref _drawPending, 1) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, Draw);
    }

    private void Draw()
    {
        Volatile.Write(ref _drawPending, 0);

        var bitmap = _buffer.Draw(_bitmap);
        if (bitmap == _bitmap)
            return;

        // A resolução mudou.
        VideoImage.Source = _bitmap = bitmap;
        ShowQuality();
    }

    private void ShowState(CameraState state, string message)
    {
        // "Conectando" mantém o que se sabia: trocar de qualidade não deve parecer uma queda.
        if (state != CameraState.Connecting)
            IsConnected = state == CameraState.Live;

        _state = state;
        ShowQuality();
        ShowPhotoButton();
        ShowSoundButton();
        ShowTalkButton();
        ShowMoveButton();
        ShowRecording();

        StateMessage = message;
        ConnectionChanged?.Invoke(this, EventArgs.Empty);

        MessageText.Text = message;
        MessagePanel.Visibility = state is CameraState.Retrying or CameraState.Failed
            ? Visibility.Visible
            : Visibility.Collapsed;
        Spinner.Visibility = state == CameraState.Connecting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Video_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            ExpandRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Tile_MouseEnter(object sender, MouseEventArgs e) => SlideBar();

    private void Tile_MouseLeave(object sender, MouseEventArgs e)
    {
        // O clique deixa o foco no botão, e isso seguraria a barra aberta depois que o mouse sai.
        if (Bar.IsKeyboardFocusWithin)
            Window.GetWindow(this)?.Focus();

        SlideBar();
    }

    private void Bar_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e) => SlideBar();

    // Também aparece para quem navega com o Tab.
    private void SlideBar()
    {
        var isShown = IsMouseOver || Bar.IsKeyboardFocusWithin;
        BarSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(isShown ? 0 : Bar.Height, BarSlideTime)
        {
            EasingFunction = new CubicEase()
        });
    }

    // A foto é a imagem que está na tela, para sair no instante do clique: em SD, sai em SD; em HD, em HD.
    private async void PhotoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
            return;

        // Cópia do quadro deste instante: o vídeo continua desenhando no original.
        var photo = new WriteableBitmap(_bitmap);
        photo.Freeze();
        var (name, time) = (Camera.Name, DateTime.Now);
        Flash.BeginAnimation(OpacityProperty, new DoubleAnimation(0.7, 0, FlashTime));

        try
        {
            _lastFile = await Task.Run(() => SavePhoto(photo, name, time));
            ShowNotice($"Foto salva ({photo.PixelWidth}×{photo.PixelHeight}). Clique para abrir a pasta");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _lastFile = null;
            ShowNotice("Não foi possível salvar a foto. Confira se há espaço livre no disco.");
        }
    }

    private void ShowPhotoButton()
    {
        // Fora do ar, a imagem na tela é antiga, e a foto sairia com a hora errada.
        PhotoButton.IsEnabled = _state == CameraState.Live;
        PhotoButton.ToolTip = PhotoButton.IsEnabled ? "Tirar foto na qualidade do vídeo" : "Aguarde o vídeo abrir";
        AutomationProperties.SetName(PhotoButton, "Tirar foto de " + Camera.Name);
    }

    private static string SavePhoto(BitmapSource photo, string cameraName, DateTime time)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = PhotoQuality };
        encoder.Frames.Add(BitmapFrame.Create(photo));

        using var file = MediaFile.Create(MediaFile.DefaultFolders, cameraName, time, ".jpg");
        encoder.Save(file);
        return file.Name;
    }

    // Começa sempre mudo: abrir o app não pode soltar o som da casa no alto-falante.
    private void SoundButton_Click(object sender, RoutedEventArgs e)
    {
        if (_player is not null)
        {
            StopListening();
            return;
        }

        SoundPlayer? player = null;
        void Fail(string message) => Dispatcher.BeginInvoke(() =>
        {
            // Ignora avisos atrasados de quem já parou de ouvir.
            if (_player != player)
                return;

            StopListening();
            _lastFile = null;
            ShowNotice(message);
        });

        player = new SoundPlayer(() => Fail("O Windows não encontrou uma saída de som."));
        _player = player;

        // Enquanto se fala, fica em silêncio: o microfone captaria a câmera e daria microfonia.
        _soundListener = _sound.Listen(
            (samples, rate) =>
            {
                if (!_isTalking)
                    player.Play(samples, rate);
            },
            () => Fail("Esta câmera não envia som, ou usa um formato que o app ainda não abre."));
        ShowSoundButton();
    }

    private void StopListening()
    {
        _soundListener?.Dispose();
        _player?.Dispose();
        (_soundListener, _player) = (null, null);
        ShowSoundButton();
    }

    private void ShowSoundButton()
    {
        var isListening = _player is not null;

        // Silenciar é sempre possível, mesmo com a câmera fora do ar.
        SoundButton.IsEnabled = isListening || _state == CameraState.Live;
        SoundIcon.Data = (Geometry)FindResource(isListening ? "SoundOnIcon" : "SoundOffIcon");
        SoundButton.ToolTip = isListening ? "Silenciar"
            : SoundButton.IsEnabled ? "Ouvir a câmera"
            : "Aguarde o vídeo abrir";
        AutomationProperties.SetName(SoundButton, (isListening ? "Silenciar " : "Ouvir ") + Camera.Name);
    }

    private async void TalkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_talk is not null)
        {
            StopTalking();
            return;
        }

        using var talk = new CancellationTokenSource();
        _talk = talk;
        ShowTalkButton();

        try
        {
            await TalkAsync(talk);
        }
        catch (OperationCanceledException) when (talk.IsCancellationRequested)
        {
            // Quem estava falando terminou.
        }
        catch (Exception ex)
        {
            if (_talk == talk)
            {
                _lastFile = null;
                ShowNotice(ex is CameraException ? ex.Message : "Não foi possível falar: " + ex.Message);
            }
        }

        // Se já começou outra conversa, o estado é dela.
        if (_talk == talk)
            StopTalking();
    }

    // Só termina com uma exceção, ou quando o pedido de login é cancelado.
    private async Task TalkAsync(CancellationTokenSource talk)
    {
        var id = Camera.Id;
        var credentials = VoiceCredentials.Load(id) ?? (_voiceRefused ? null : _credentials);

        while (true)
        {
            var isTyped = credentials is null;
            if (isTyped)
            {
                var dialog = new VoiceLoginDialog(Camera.Name) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() != true)
                    return;

                credentials = dialog.Credentials;
                talk.Token.ThrowIfCancellationRequested();
            }

            void Started() => Dispatcher.BeginInvoke(() =>
            {
                if (_talk != talk)
                    return;

                _isTalking = true;
                ShowTalkButton();

                // Só guarda um login que a câmera aceitou.
                if (isTyped)
                    SaveVoiceLogin(id, credentials!);
            });

            try
            {
                var (host, login) = (Camera.Address, credentials!);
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

    private void SaveVoiceLogin(Guid id, CameraCredentials credentials)
    {
        try
        {
            VoiceCredentials.Save(id, credentials);
        }
        catch (Win32Exception)
        {
            ShowNotice("O Windows não guardou o login de voz. Ele será pedido de novo na próxima vez.");
        }
    }

    private void StopTalking()
    {
        var talk = _talk;
        _talk = null;
        _isTalking = false;
        ShowTalkButton();
        talk?.Cancel();
    }

    private void ShowTalkButton()
    {
        var isOpen = _talk is not null;

        // Desligar o microfone é sempre possível, mesmo com a câmera fora do ar.
        TalkButton.IsEnabled = isOpen || _state == CameraState.Live;

        // Com X até a câmera aceitar: antes disso o microfone ainda está desligado.
        TalkIcon.Data = (Geometry)FindResource(_isTalking ? "TalkOnIcon" : "TalkOffIcon");
        TalkButton.ToolTip = isOpen ? "Parar de falar"
            : TalkButton.IsEnabled ? "Falar pela câmera"
            : "Aguarde o vídeo abrir";
        AutomationProperties.SetName(TalkButton, (isOpen ? "Parar de falar por " : "Falar por ") + Camera.Name);

        TalkText.Text = _isTalking ? "Microfone aberto" : "Ligando o microfone...";
        TalkBadge.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MoveButton_Moved(MoveDirection direction)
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

    private void OnMoveFailed(string message) => Dispatcher.BeginInvoke(() =>
    {
        _lastFile = null;
        ShowNotice(message);
    });

    private async Task StopMovingAsync()
    {
        var mover = _mover;
        _mover = null;
        ShowMoveButton();

        if (mover is not null)
            await mover.DisposeAsync();
    }

    private void ShowMoveButton()
    {
        MoveButton.Visibility = _mover is null ? Visibility.Collapsed : Visibility.Visible;
        MoveButton.IsEnabled = _state == CameraState.Live;
        MoveButton.ToolTip = MoveButton.IsEnabled ? "Virar a câmera: segure a seta do lado desejado" : "Aguarde o vídeo abrir";
        AutomationProperties.SetName(MoveButton, "Virar " + Camera.Name);
        AutomationProperties.SetHelpText(MoveButton, "Segure uma das setas do teclado para virar");
    }

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder is not null)
        {
            RecordButton.IsEnabled = false;
            await StopRecordingAsync();
            return;
        }

        var recorder = new VideoRecorder(_buffer, Camera.Name, _sound);
        _recorder = recorder;
        recorder.Start();
        _recordingTimer.Start();
        ShowRecording();
        ShowQuality();

        // Também termina sozinha, por exemplo quando o disco enche.
        var result = await recorder.Finished;
        _recorder = null;
        _recordingTimer.Stop();
        ShowRecording();
        ShowQuality();
        ShowRecordingResult(result);
    }

    /// <summary>Encerra a gravação, se houver uma, e espera o arquivo ficar pronto.</summary>
    public Task StopRecordingAsync() => _recorder?.StopAsync() ?? Task.CompletedTask;

    private void ShowRecording()
    {
        var isRecording = _recorder is not null;

        // Parar é sempre possível, mesmo com a câmera fora do ar.
        RecordButton.IsEnabled = isRecording || _state == CameraState.Live;
        RecordButton.Foreground = isRecording ? Brushes.Red : Brushes.White;
        RecordButtonIcon.Data = (Geometry)FindResource(isRecording ? "StopIcon" : "RecordIcon");
        RecordButton.ToolTip = isRecording ? "Parar e salvar a gravação"
            : RecordButton.IsEnabled ? "Gravar vídeo na qualidade da tela"
            : "Aguarde o vídeo abrir";
        AutomationProperties.SetName(RecordButton, (isRecording ? "Parar gravação de " : "Gravar vídeo de ") + Camera.Name);

        RecordingBadge.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
        ShowRecordingTime();
    }

    private void ShowRecordingTime() => RecordingTime.Text = FormatTime(_recorder?.Duration ?? TimeSpan.Zero);

    private void ShowRecordingResult(RecordingResult result)
    {
        _lastFile = result.Path;

        var saved = $"Vídeo salvo{(result.HasSound ? "" : " sem som")} ({FormatTime(result.Duration)}). Clique para abrir a pasta";
        ShowNotice(result switch
        {
            { Path: null } => "Nada foi gravado. " + result.Problem,
            { Problem: not null } => $"A gravação parou. {result.Problem} {saved}",
            _ => saved
        });
    }

    private static string FormatTime(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        Notice.Visibility = Visibility.Collapsed;
    }

    private void Notice_Click(object sender, RoutedEventArgs e)
    {
        HideNotice();
        if (_lastFile is null)
            return;

        try
        {
            Process.Start("explorer.exe", $"/select,\"{_lastFile}\"").Dispose();
        }
        catch (Win32Exception)
        {
            // Sem o Explorer, o arquivo continua salvo.
        }
    }

    private async void QualityButton_Click(object sender, RoutedEventArgs e) =>
        await ChangeQualityAsync(_quality == StreamQuality.Best ? StreamQuality.Light : StreamQuality.Best);
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using HomeCamera.Core;
using LibVLCSharp.MAUI;
using LibVLCSharp.Shared;

namespace HomeCamera.Mobile;

/// <summary>O vídeo ao vivo de uma câmera. Reconecta sozinho quando ele cai.</summary>
public sealed class CameraView : Grid
{
    /// <summary>Amostras de som por segundo, em um canal.</summary>
    public const int SoundRate = 16000;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    // Pela rede, a câmera pode sumir sem avisar. Sem imagem nova por este tempo, conecta de novo.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(12);

    // Menos que isto trava no Wi-Fi, e mais aumenta o atraso, que atrapalha ao virar a câmera.
    private const int BufferMilliseconds = 300;

    private static Task<LibVLC>? _library;

    private readonly ActivityIndicator _spinner = new() { Color = Colors.White };
    private readonly Label _message = new() { TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Button _retryButton = new() { Text = "Tentar de novo", HorizontalOptions = LayoutOptions.Center };
    private readonly VerticalStackLayout _statePanel;
    private VideoView? _video;
    private CameraItem? _item;
    private CancellationTokenSource? _running;
    private StreamQuality _quality;

    public CameraView()
    {
        BackgroundColor = Colors.Black;
        _retryButton.Clicked += (_, _) => Restart(retryFailed: true);
        _statePanel = new VerticalStackLayout
        {
            Padding = 16,
            Spacing = 10,
            VerticalOptions = LayoutOptions.Center,
            Children = { _spinner, _message, _retryButton }
        };
        Add(_statePanel);
    }

    /// <summary>O estado ou a qualidade do vídeo mudou.</summary>
    public event Action? Changed;

    public CameraState State { get; private set; }

    /// <summary>Se mostra o botão de tentar de novo depois de um erro que não passa sozinho.</summary>
    public bool CanRetry { get; init; } = true;

    /// <summary>O vídeo que está aberto, ou null se ainda não se sabe.</summary>
    public ResolvedStream? Stream { get; private set; }

    public StreamQuality Quality => _quality;

    /// <summary>Largura e altura do vídeo, ou zero enquanto não se sabe.</summary>
    public (int Width, int Height) VideoSize { get; private set; }

    /// <summary>
    /// Recebe o som e a hora em que a câmera o enviou, no relógio do <see cref="Stopwatch"/>, em uma thread do VLC. Sem
    /// ninguém ouvindo, ele é descartado.
    /// </summary>
    public Action<short[], TimeSpan>? SoundReceived { get; set; }

    /// <summary>Recebe as imagens como a câmera as enviou, em outra thread.</summary>
    public Action<RelayedFrame>? ImageReceived { get; set; }

    public Android.Views.View? NativeVideo => _video?.Handler?.PlatformView as Android.Views.View;

    public void Open(CameraItem item, StreamQuality quality)
    {
        Close();
        _item = item;
        _quality = quality;
        item.Replaced += OnReplaced;
        Start(retryFailed: false);
    }

    public void Close()
    {
        Stop();
        if (_item is not null)
            _item.Replaced -= OnReplaced;

        _item = null;
    }

    public void ChangeQuality(StreamQuality quality)
    {
        _quality = quality;
        if (Stream is { HasOtherQuality: false })
            Changed?.Invoke();
        else
            Restart(retryFailed: false);
    }

    private void OnReplaced() => Restart(retryFailed: true);

    private void Restart(bool retryFailed)
    {
        Stop();
        Start(retryFailed);
    }

    private void Start(bool retryFailed)
    {
        if (_item is not { } item)
            return;

        // Repetir a senha errada pode bloquear a conta na câmera, então só a pedido.
        if (item.State == CameraState.Failed && !retryFailed)
        {
            ShowState(item, CameraState.Failed, item.Message);
            return;
        }

        _running = new CancellationTokenSource();
        item.Connection = RunAsync(item, item.Connection, _running.Token);
    }

    private void Stop()
    {
        _running?.Cancel();
        _running = null;
        VideoSize = default;
    }

    private async Task RunAsync(CameraItem item, Task previous, CancellationToken ct)
    {
        try
        {
            ShowState(item, CameraState.Connecting, "Conectando...");
            await previous;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var problem = await WatchAsync(item, ct);
                ct.ThrowIfCancellationRequested();
                ShowState(item, CameraState.Retrying, problem);
                await Task.Delay(RetryDelay, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Saiu da tela, ou o vídeo vai abrir de outro jeito.
        }
        catch (CameraAuthException ex)
        {
            ShowState(item, CameraState.Failed, ex.Message);
        }
        catch (Exception ex)
        {
            ShowState(item, CameraState.Failed, "Algo deu errado: " + ex.Message);
        }
    }

    /// <summary>Mostra o vídeo até ele cair e devolve o motivo.</summary>
    private async Task<string> WatchAsync(CameraItem item, CancellationToken ct)
    {
        try
        {
            Stream = await StreamResolver.ResolveAsync(item.Camera, item.Credentials, _quality, ct);
            item.CanMove = Stream.MoveProfile is not null;
            await PlayAsync(item, Stream.Uri, ct);
            return "O vídeo parou.";
        }
        catch (CameraException ex) when (ex is not CameraAuthException)
        {
            return ex.Message;
        }
    }

    private static Task<LibVLC> LoadLibraryAsync()
    {
        if (_library is null or { IsFaulted: true })
        {
            // Só na thread da tela: nas outras, o Android não acha as bibliotecas que vêm dentro do app.
            LibVLCSharp.Shared.Core.Initialize();

            // Sem o decodificador de som do Android, a thread do som não se liga ao Java. Veja PlayAsync.
            _library = Task.Run(() => new LibVLC("--no-osd", "--no-mediacodec-audio"));
        }

        return _library;
    }

    private async Task PlayAsync(CameraItem item, Uri uri, CancellationToken ct)
    {
        var library = await LoadLibraryAsync();
        ct.ThrowIfCancellationRequested();

        var player = new MediaPlayer(library) { EnableHardwareDecoding = true };
        var video = new VideoView { MediaPlayer = player };

        // O som sempre é recebido, mesmo sem ninguém ouvindo. Com "--no-audio", o VLC encerra só a trilha de som, e as
        // câmeras da Xiongmai entendem isso como o fim de tudo e derrubam o vídeo.
        player.SetAudioFormat("S16N", SoundRate, 1);
        var clock = new SoundClock();
        player.SetAudioCallbacks((_, samples, count, time) => OnSound(clock, samples, (int)count, time, ct), null, null, null, null);

        using var relay = new RtspRelay(uri, image =>
        {
            if (!ct.IsCancellationRequested)
                ImageReceived?.Invoke(image);
        });

        try
        {
            // Um componente novo a cada vez, já com o player: ele só informa o tamanho da tela ao VLC quando é
            // desenhado depois disso. Sem o tamanho, o vídeo não se ajusta ao quadro.
            _video = video;
            Insert(0, video);

            // O login vai à parte para não ficar na URL, que o VLC mostra nos registros dele.
            using var media = new Media(library, relay.Address, ":rtsp-tcp", ":network-caching=" + BufferMilliseconds,
                ":rtsp-user=" + item.Credentials.Username, ":rtsp-pwd=" + item.Credentials.Password);
            player.Play(media);

            // Os eventos do VLC não servem aqui: eles chegam em threads que ele ligou ao Java. Quando uma delas termina,
            // o .NET desfaz essa ligação antes do VLC, que a usa mais uma vez e fecha o app inteiro.
            var (images, lastImage) = (0, Environment.TickCount64);
            while (player.State is not (VLCState.Ended or VLCState.Error)
                   && Environment.TickCount64 - lastImage < StallTimeout.TotalMilliseconds)
            {
                // As exibidas não servem, porque contam também a mesma imagem redesenhada. E a hora fica em zero ao vivo.
                var decoded = media.Statistics.DecodedVideo;
                if (decoded != images)
                    (images, lastImage) = (decoded, Environment.TickCount64);

                if (State != CameraState.Live && player.VoutCount > 0)
                    ShowState(item, CameraState.Live, "Conectada");

                UpdateSize(player);
                await Task.Delay(CheckInterval, ct);
            }
        }
        finally
        {
            video.MediaPlayer = null;
            Remove(video);

            // Parar espera a rede, e na thread da tela congelaria o app.
            await Task.Run(() =>
            {
                player.Stop();
                player.Dispose();
            }, CancellationToken.None);
        }
    }

    /// <param name="time">Quando o som deve tocar, em microssegundos.</param>
    private void OnSound(SoundClock clock, IntPtr data, int count, long time, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || count <= 0)
            return;

        // Mesmo sem ninguém ouvindo, para a hora já estar certa quando uma gravação começar.
        var sent = clock.Place(TimeSpan.FromMicroseconds(time), Stopwatch.GetElapsedTime(0),
            TimeSpan.FromSeconds((double)count / SoundRate));
        if (SoundReceived is not { } received)
            return;

        var samples = new short[count];
        Marshal.Copy(data, samples, 0, count);
        received(samples, sent);
    }

    // O VLC só sabe o tamanho um pouco depois de mostrar a imagem, e às vezes ainda o corrige.
    private void UpdateSize(MediaPlayer player)
    {
        uint width = 0, height = 0;
        player.Size(0, ref width, ref height);
        var size = ((int)width, (int)height);
        if (State != CameraState.Live || size == VideoSize)
            return;

        VideoSize = size;
        Changed?.Invoke();
    }

    private void ShowState(CameraItem item, CameraState state, string message)
    {
        State = state;
        if (state != CameraState.Live)
            VideoSize = default;

        _statePanel.IsVisible = state != CameraState.Live;
        _message.Text = state == CameraState.Retrying ? message + "\nTentando de novo..." : message;
        _spinner.IsVisible = _spinner.IsRunning = state is CameraState.Connecting or CameraState.Retrying;
        _retryButton.IsVisible = CanRetry && state == CameraState.Failed;
        item.Report(state, message);
        Changed?.Invoke();
    }
}

using System.Net;
using System.Net.Sockets;
using HomeCamera.Core;

namespace HomeCamera.Mobile;

/// <summary>Procura câmeras na rede e mostra o que achou.</summary>
public partial class FinderPage : ContentPage, IScreen
{
    private readonly CameraList _cameras;
    private readonly List<FoundCamera> _found = [];
    private CancellationTokenSource? _search;
    private bool _hasOpened;

    public FinderPage(CameraList cameras)
    {
        InitializeComponent();
        _cameras = cameras;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ShowRows();
        if (_hasOpened)
            return;

        // Só na primeira vez: ao voltar do cadastro, a lista continua como estava.
        _hasOpened = true;
        var network = _cameras.Finder.FindLocalAddress() is { } address ? NetworkRange.Around(address.ToString()) : null;
        NetworkEntry.Text = network?.ToString() ?? "";

        if (network is null)
            StatusLabel.Text = "Não achei a rede do celular. Ligue o Wi-Fi de casa ou digite a rede, por exemplo 192.168.0.x.";
        else
            _ = SearchAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Pause();
    }

    public void Resume()
    {
    }

    public void Pause() => _search?.Cancel();

    private async Task SearchAsync()
    {
        if (NetworkRange.Parse(NetworkEntry.Text ?? "") is not { } network)
        {
            StatusLabel.Text = "Digite uma rede local, por exemplo 192.168.0.x.";
            return;
        }

        using var search = _search = new CancellationTokenSource();
        _found.Clear();
        ShowRows();
        SearchButton.Text = "Parar";
        Spinner.IsVisible = Spinner.IsRunning = true;

        try
        {
            StatusLabel.Text = "Procurando câmeras...";
            var finder = _cameras.Finder;
            var isLocal = finder.FindLocalAddress() is { } local && network.Contains(local);
            var answers = await Task.Run(() => finder.AskAsync([network], isLocal, search.Token));
            Add(answers.Where(c => network.Contains(IPAddress.Parse(c.Host))));

            StatusLabel.Text = "Conferindo os outros aparelhos da rede...";
            var known = _found.Select(c => c.Host).ToList();
            Add(await Task.Run(() => finder.SweepAsync(network, known, search.Token)));

            StatusLabel.Text = _found.Count switch
            {
                0 => $"Nenhuma câmera em {network}. Confira se ela está ligada e nesta rede.",
                1 => "1 câmera encontrada.",
                var count => $"{count} câmeras encontradas."
            };
        }
        catch (OperationCanceledException)
        {
            StatusLabel.Text = "Busca interrompida.";
        }
        catch (SocketException ex)
        {
            StatusLabel.Text = "Não foi possível procurar: " + ex.Message;
        }
        finally
        {
            _search = null;
            SearchButton.Text = "Procurar";
            Spinner.IsVisible = Spinner.IsRunning = false;
        }
    }

    private void Add(IEnumerable<FoundCamera> cameras)
    {
        var added = cameras.OrderBy(c => c.Host, StringComparer.Ordinal).ToList();
        _found.AddRange(added);

        // Antes de desenhar, para os IPs que mudaram já estarem corrigidos.
        _cameras.Move(added);
        ShowRows();
    }

    private void ShowRows() =>
        BindableLayout.SetItemsSource(Rows, _found.Select(_cameras.Describe).OrderByDescending(r => r.CanAdd).ToList());

    private void SearchButton_Clicked(object? sender, EventArgs e)
    {
        if (_search is { } running)
            running.Cancel();
        else
            _ = SearchAsync();
    }

    private async void AddButton_Clicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new CameraPage(_cameras, ((FinderRow)((BindableObject)sender!).BindingContext).Found));
}

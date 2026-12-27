using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>Linha do resultado da busca.</summary>
/// <param name="SavedName">Nome da câmera já salva, ou null se ela for nova.</param>
public sealed record FinderRow(FoundCamera Found, string? SavedName, bool AddressChanged)
{
    public bool CanAdd => SavedName is null;

    public string Title => SavedName ?? "Câmera nova";

    public string Details => Found.Host + (this switch
    {
        { AddressChanged: true } => " · IP atualizado",
        { SavedName: not null } => " · já salva",
        { Found.OnvifPort: null } => " · só vídeo RTSP",
        _ => ""
    });

    public string AddLabel => "Adicionar " + Found.Host;

    public override string ToString() => $"{Title}, {Details}";
}

/// <summary>Quadro que procura câmeras na rede e mostra o que achou.</summary>
public partial class FinderPanel : UserControl
{
    private readonly CameraFinder _finder = new();
    private readonly List<FoundCamera> _found = [];
    private CancellationTokenSource? _search;

    public FinderPanel() => InitializeComponent();

    /// <summary>Achou câmeras. Vem antes de a lista ser desenhada, para os IPs que mudaram já estarem corrigidos.</summary>
    public event Action<IReadOnlyList<FoundCamera>>? Found;

    public event Action<FoundCamera>? AddRequested;

    /// <summary>Monta a linha de uma câmera achada, comparando com as salvas.</summary>
    public Func<FoundCamera, FinderRow>? DescribeCamera { get; set; }

    /// <summary>Abre o quadro e já começa a procurar.</summary>
    public void Open(NetworkRange? network)
    {
        Visibility = Visibility.Visible;
        NetworkBox.Text = network?.ToString() ?? "";

        if (network is null)
            StatusText.Text = "Não achei a rede deste PC. Digite-a acima, por exemplo 192.168.0.x.";
        else
            _ = SearchAsync();
    }

    public void Close()
    {
        _search?.Cancel();
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Redesenha a lista depois de uma mudança nas câmeras salvas.</summary>
    public void Refresh() =>
        ResultList.ItemsSource = _found.Select(DescribeCamera!).OrderByDescending(r => r.CanAdd).ToList();

    private async Task SearchAsync()
    {
        if (NetworkRange.Parse(NetworkBox.Text) is not { } network)
        {
            StatusText.Text = "Digite uma rede local, por exemplo 192.168.0.x.";
            return;
        }

        using var search = _search = new CancellationTokenSource();
        _found.Clear();
        Refresh();
        SearchButton.Content = "Parar";
        Progress.Visibility = Visibility.Visible;

        try
        {
            StatusText.Text = "Procurando câmeras...";
            var isLocal = NetworkRange.FindLocalAddress() is { } local && network.Contains(local);
            var answers = await _finder.AskAsync([network], isLocal, search.Token);
            Show(answers.Where(c => network.Contains(IPAddress.Parse(c.Host))));

            StatusText.Text = "Conferindo os outros aparelhos da rede...";
            Show(await _finder.SweepAsync(network, _found.Select(c => c.Host), search.Token));

            StatusText.Text = _found.Count switch
            {
                0 => $"Nenhuma câmera em {network}. Confira se ela está ligada e nesta rede.",
                1 => "1 câmera encontrada.",
                var count => $"{count} câmeras encontradas."
            };
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Busca interrompida.";
        }
        catch (SocketException ex)
        {
            StatusText.Text = "Não foi possível procurar: " + ex.Message;
        }
        finally
        {
            _search = null;
            SearchButton.Content = "Procurar";
            Progress.Visibility = Visibility.Collapsed;
        }
    }

    private void Show(IEnumerable<FoundCamera> cameras)
    {
        var added = cameras.OrderBy(c => c.Host, StringComparer.Ordinal).ToList();
        if (added.Count == 0)
            return;

        _found.AddRange(added);
        Found?.Invoke(added);
        Refresh();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => ToggleSearch();

    private void NetworkBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _search is null)
            ToggleSearch();
    }

    private void ToggleSearch()
    {
        if (_search is { } running)
            running.Cancel();
        else
            _ = SearchAsync();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) =>
        AddRequested?.Invoke(((FinderRow)((FrameworkElement)sender).DataContext).Found);
}

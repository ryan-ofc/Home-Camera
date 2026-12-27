using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HomeCamera.Core;

namespace HomeCamera.App;

/// <summary>Lista lateral com todas as câmeras salvas, seu estado e a pesquisa.</summary>
public partial class DevicePanel : UserControl
{
    private readonly ObservableCollection<DeviceItem> _items = [];

    public DevicePanel()
    {
        InitializeComponent();
        DeviceList.ItemsSource = _items;
    }

    public event Action<DeviceItem>? RebootRequested;
    public event Action<DeviceItem>? ToggleRequested;
    public event Action<DeviceItem>? RemoveRequested;
    public event Action<DeviceItem>? ConfigureRequested;

    public void OpenFinder() => FinderButton.IsChecked = true;

    public void Add(CameraTile tile)
    {
        var item = new DeviceItem(tile);
        item.Opened += CloseOthers;
        _items.Add(item);
        ApplyFilter();
    }

    public void Remove(CameraTile tile)
    {
        _items.Remove(_items.First(i => i.Tile == tile));
        ApplyFilter();
    }

    /// <summary>Atualiza os estados depois de uma mudança no layout.</summary>
    public void Refresh()
    {
        foreach (var item in _items)
            item.Refresh();
    }

    /// <summary>Refaz a pesquisa. Necessário quando um nome ou IP muda.</summary>
    public void ApplyFilter()
    {
        // Esconde as linhas em vez de filtrar a coleção: refazer a lista tira os botões dos leitores de tela.
        foreach (var item in _items)
            item.ApplySearch(SearchBox.Text);

        NoResultsText.Text = _items.Count == 0 ? "Nenhuma câmera salva." : "Nenhuma câmera encontrada.";
        NoResultsText.Visibility = _items.All(i => !i.IsMatch) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FinderButton_Checked(object sender, RoutedEventArgs e) => Finder.Open(ChooseNetwork());

    private void FinderButton_Unchecked(object sender, RoutedEventArgs e) => Finder.Close();

    // A rede das câmeras salvas vem antes da deste PC: numa viagem, por VPN, é a de casa que interessa.
    private NetworkRange? ChooseNetwork() =>
        _items.Select(i => NetworkRange.Around(i.Address)).FirstOrDefault(n => n is not null)
        ?? NetworkRange.Around(NetworkRange.FindLocalAddress()?.ToString() ?? "");

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    private void CloseOthers(DeviceItem opened)
    {
        foreach (var item in _items.Where(i => i != opened))
            item.IsOpen = false;
    }

    // Os cliques na engrenagem não chegam aqui: o próprio botão os consome.
    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            ToggleRequested?.Invoke(ItemOf(sender));
    }

    private void RebootButton_Click(object sender, RoutedEventArgs e) => RebootRequested?.Invoke(ItemOf(sender));

    private void ToggleButton_Click(object sender, RoutedEventArgs e) => ToggleRequested?.Invoke(ItemOf(sender));

    private void RemoveButton_Click(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(ItemOf(sender));

    private void ConfigureButton_Click(object sender, RoutedEventArgs e) => ConfigureRequested?.Invoke(ItemOf(sender));

    private static DeviceItem ItemOf(object sender) => (DeviceItem)((FrameworkElement)sender).DataContext;
}

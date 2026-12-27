namespace HomeCamera.Core;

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

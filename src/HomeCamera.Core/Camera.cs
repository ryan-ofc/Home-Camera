using System.Globalization;
using System.Text.Json.Serialization;

namespace HomeCamera.Core;

/// <summary>
/// Dados de uma câmera cadastrada. A senha nunca entra aqui: ela fica no Gerenciador de Credenciais do Windows.
/// </summary>
/// <param name="RtspUrl">Opcional. Quando preenchida, o ONVIF é ignorado e esta URL é usada direto.</param>
/// <param name="ShowInLayout">Se a câmera aparece na grade. Fora dela, continua salva e na lista de dispositivos.</param>
/// <param name="DeviceId">Identificação do aparelho, usada para reconhecê-lo quando o IP muda. Null se desconhecida.</param>
/// <param name="InvertPan">Troca esquerda e direita, para as câmeras que giram ao contrário e que o app não reconhece sozinho.</param>
/// <param name="InvertTilt">Troca cima e baixo, por exemplo para uma câmera instalada de cabeça para baixo.</param>
public sealed record Camera(
    Guid Id,
    string Name,
    string Host,
    int OnvifPort = Camera.DefaultOnvifPort,
    string Username = "",
    string? RtspUrl = null,
    bool ShowInLayout = true,
    string? DeviceId = null,
    bool InvertPan = false,
    bool InvertTilt = false)
{
    public const int DefaultOnvifPort = 8899;

    /// <summary>IP ou nome de rede da câmera, venha ele do cadastro ou da URL RTSP.</summary>
    [JsonIgnore]
    public string Address => RtspUrl is null ? Host : new Uri(RtspUrl).Host;

    /// <summary>A mesma câmera em outro endereço.</summary>
    public Camera WithAddress(string host) => RtspUrl is null
        ? this with { Host = host }
        : this with { RtspUrl = new UriBuilder(RtspUrl) { Host = host }.Uri.OriginalString };

    /// <summary>Pesquisa por parte do nome ou do IP, sem diferenciar maiúsculas nem acentos.</summary>
    public bool Matches(string search)
    {
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var text = search.Trim();
        var compare = CultureInfo.InvariantCulture.CompareInfo;

        return compare.IndexOf(Name, text, options) >= 0 || compare.IndexOf(Address, text, options) >= 0;
    }

    /// <summary>Devolve a mensagem do primeiro problema encontrado, ou null se os dados são válidos.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "Informe um nome para a câmera.";

        if (RtspUrl is not null)
            return ValidateRtspUrl(RtspUrl);

        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown)
            return "Informe o IP da câmera, por exemplo 192.168.0.10.";

        if (OnvifPort is < 1 or > 65535)
            return "A porta ONVIF deve ser um número entre 1 e 65535.";

        return null;
    }

    private static string? ValidateRtspUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "rtsp" || uri.Host.Length == 0)
            return "A URL deve começar com rtsp://, por exemplo rtsp://192.168.0.10:554/stream1.";

        // A URL é gravada em texto puro no cameras.json, então a senha não pode estar nela.
        return uri.UserInfo.Length > 0
            ? "Tire o usuário e a senha da URL e use os campos próprios."
            : null;
    }
}

public sealed record CameraCredentials(string Username, string Password);

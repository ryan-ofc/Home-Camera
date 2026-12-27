using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace HomeCamera.Core;

/// <summary>Falha ao falar com a câmera. A mensagem é feita para ser mostrada ao usuário.</summary>
public class CameraException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A câmera recusou o usuário ou a senha. Repetir não adianta e pode bloquear a conta.</summary>
public sealed class CameraAuthException() : CameraException("A câmera recusou o usuário ou a senha.");

/// <summary>Um perfil de vídeo da câmera. A resolução é 0 quando a câmera não informa.</summary>
/// <param name="MoveProfile">O perfil a usar nos comandos de movimento, ou null se a câmera não se move.</param>
public sealed record CameraStream(Uri Uri, int Width, int Height, string? MoveProfile = null);

/// <summary>
/// Cliente ONVIF mínimo: descobre as URLs RTSP da câmera, move e reinicia.
/// Autentica com WS-Security UsernameToken (PasswordDigest).
/// </summary>
public sealed class OnvifClient : IDisposable
{
    private static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Device = "http://www.onvif.org/ver10/device/wsdl";
    private static readonly XNamespace Media = "http://www.onvif.org/ver10/media/wsdl";
    private static readonly XNamespace Ptz = "http://www.onvif.org/ver20/ptz/wsdl";
    private static readonly XNamespace Schema = "http://www.onvif.org/ver10/schema";
    private static readonly XNamespace Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private static readonly XNamespace Wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";

    private const string PasswordDigestType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest";
    private const string NonceEncoding = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary";

    private readonly HttpClient _http;
    private readonly Uri _deviceEndpoint;
    private readonly CameraCredentials _credentials;
    private TimeSpan _clockOffset;
    private Uri? _moveEndpoint;
    private bool _pansBackwards;

    public OnvifClient(string host, int port, CameraCredentials credentials, HttpMessageHandler? handler = null)
    {
        _deviceEndpoint = new UriBuilder("http", host, port, "/onvif/device_service").Uri;
        _credentials = credentials;
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<IReadOnlyList<CameraStream>> GetStreamsAsync(CancellationToken ct = default)
    {
        _clockOffset = await GetClockOffsetAsync(ct);
        var mediaEndpoint = await GetEndpointAsync("Media", ct);

        var profiles = await SendAsync(mediaEndpoint, new XElement(Media + "GetProfiles"), authenticate: true, ct);
        var streams = new List<CameraStream>();

        foreach (var profile in Named(profiles, "Profiles"))
        {
            if ((string?)profile.Attribute("token") is not { } token)
                continue;

            var response = await SendAsync(mediaEndpoint,
                new XElement(Media + "GetStreamUri",
                    new XElement(Media + "StreamSetup",
                        new XElement(Schema + "Stream", "RTP-Unicast"),
                        new XElement(Schema + "Transport",
                            new XElement(Schema + "Protocol", "RTSP"))),
                    new XElement(Media + "ProfileToken", token)),
                authenticate: true, ct);

            if (Uri.TryCreate(Named(response, "Uri").FirstOrDefault()?.Value.Trim(), UriKind.Absolute, out var uri))
            {
                var resolution = Named(profile, "VideoEncoderConfiguration").Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Resolution");
                var canMove = Named(profile, "PTZConfiguration").Any();
                streams.Add(new CameraStream(
                    uri, ReadInt(resolution, "Width"), ReadInt(resolution, "Height"), canMove ? token : null));
            }
        }

        return streams;
    }

    /// <summary>Descobre o que os comandos de movimento precisam. Deve ser chamado antes deles.</summary>
    public async Task PrepareMoveAsync(CancellationToken ct = default)
    {
        _clockOffset = await GetClockOffsetAsync(ct);
        _moveEndpoint = await GetEndpointAsync("PTZ", ct);
        _pansBackwards = PansBackwards(await GetModelAsync(ct));
    }

    // As câmeras da Xiongmai (modelos "XM...") viram para a esquerda quando recebem direita, e não avisam disso.
    private static bool PansBackwards(string model) => model.StartsWith("XM", StringComparison.OrdinalIgnoreCase);

    private async Task<string> GetModelAsync(CancellationToken ct)
    {
        try
        {
            var response = await SendAsync(
                _deviceEndpoint, new XElement(Device + "GetDeviceInformation"), authenticate: true, ct);
            return Named(response, "Model").FirstOrDefault()?.Value.Trim() ?? "";
        }
        catch (Exception ex) when (IsUnsupported(ex))
        {
            return "";
        }
    }

    /// <summary>Começa a girar. A câmera só para com <see cref="StopAsync"/> ou depois de um tempo definido por ela.</summary>
    /// <param name="pan">De -1 (esquerda) a 1 (direita).</param>
    /// <param name="tilt">De -1 (baixo) a 1 (cima).</param>
    public Task MoveAsync(string profile, double pan, double tilt, CancellationToken ct = default) =>
        SendMoveAsync(
            new XElement(Ptz + "ContinuousMove",
                new XElement(Ptz + "ProfileToken", profile),
                new XElement(Ptz + "Velocity",
                    new XElement(Schema + "PanTilt", new XAttribute("x", _pansBackwards ? 0 - pan : pan), new XAttribute("y", tilt)))),
            ct);

    public Task StopAsync(string profile, CancellationToken ct = default) =>
        SendMoveAsync(
            new XElement(Ptz + "Stop",
                new XElement(Ptz + "ProfileToken", profile),
                new XElement(Ptz + "PanTilt", true),
                new XElement(Ptz + "Zoom", true)),
            ct);

    private async Task SendMoveAsync(XElement operation, CancellationToken ct)
    {
        try
        {
            await SendAsync(_moveEndpoint ?? _deviceEndpoint, operation, authenticate: true, ct);
        }
        catch (CameraException ex) when (IsUnsupported(ex))
        {
            throw new CameraException(
                "A câmera recusou o movimento. Ela pode não ser motorizada, ou o usuário pode não ter permissão.");
        }
    }

    /// <summary>Se quem atende neste endereço fala ONVIF. Usa a única operação que não pede login.</summary>
    public async Task<bool> IsOnvifAsync(CancellationToken ct = default)
    {
        try
        {
            await SendAsync(_deviceEndpoint, new XElement(Device + "GetSystemDateAndTime"), authenticate: false, ct);
            return true;
        }
        catch (CameraException)
        {
            return false;
        }
    }

    /// <summary>Reinicia o aparelho. A câmera sai do ar e costuma voltar em um ou dois minutos.</summary>
    public async Task RebootAsync(CancellationToken ct = default)
    {
        // Também confirma que a câmera está no ar antes do comando.
        _clockOffset = await GetClockOffsetAsync(ct);

        try
        {
            await SendAsync(_deviceEndpoint, new XElement(Device + "SystemReboot"), authenticate: true, ct);
        }
        catch (CameraException ex) when (IsUnsupported(ex))
        {
            throw new CameraException(
                "A câmera recusou o comando. O usuário pode não ter permissão, ou ela não permite reiniciar pela rede.");
        }
        catch (CameraException)
        {
            // Muitas câmeras reiniciam na hora e derrubam a conexão antes de responder.
        }
    }

    // O login ONVIF leva a hora, e muitas câmeras recusam se o relógio delas estiver diferente do PC.
    private async Task<TimeSpan> GetClockOffsetAsync(CancellationToken ct)
    {
        try
        {
            var response = await SendAsync(
                _deviceEndpoint, new XElement(Device + "GetSystemDateAndTime"), authenticate: false, ct);

            if (Named(response, "UTCDateTime").FirstOrDefault() is not { } utc)
                return TimeSpan.Zero;

            var cameraTime = new DateTime(
                ReadInt(utc, "Year"), ReadInt(utc, "Month"), ReadInt(utc, "Day"),
                ReadInt(utc, "Hour"), ReadInt(utc, "Minute"), ReadInt(utc, "Second"), DateTimeKind.Utc);

            return cameraTime - DateTime.UtcNow;
        }
        catch (Exception ex) when (IsUnsupported(ex) || ex is ArgumentOutOfRangeException)
        {
            return TimeSpan.Zero;
        }
    }

    // Algumas câmeras atendem cada serviço em outro caminho. As que não informam usam o mesmo endereço.
    private async Task<Uri> GetEndpointAsync(string service, CancellationToken ct)
    {
        try
        {
            var response = await SendAsync(_deviceEndpoint,
                new XElement(Device + "GetCapabilities", new XElement(Device + "Category", service)),
                authenticate: true, ct);

            var address = Named(response, service).Elements().FirstOrDefault(e => e.Name.LocalName == "XAddr")?.Value;
            if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri))
                return _deviceEndpoint;

            // A senha só vai para o endereço que o usuário cadastrou, não para o que a câmera disser.
            return new UriBuilder(_deviceEndpoint) { Path = uri.AbsolutePath }.Uri;
        }
        catch (Exception ex) when (IsUnsupported(ex))
        {
            return _deviceEndpoint;
        }
    }

    // A câmera respondeu, mas não aceitou essa operação. Falha de rede não entra aqui.
    private static bool IsUnsupported(Exception ex) => ex is CameraException { InnerException: null };

    private async Task<XElement> SendAsync(Uri endpoint, XElement operation, bool authenticate, CancellationToken ct)
    {
        var name = operation.Name.LocalName;
        var envelope = new XElement(Soap + "Envelope",
            authenticate ? new XElement(Soap + "Header", BuildSecurity()) : null,
            new XElement(Soap + "Body", operation));

        try
        {
            using var content = new StringContent(
                envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/soap+xml");
            using var response = await _http.PostAsync(endpoint, content, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (response.StatusCode == HttpStatusCode.Unauthorized || IsAuthFault(body))
                throw new CameraAuthException();

            var result = response.IsSuccessStatusCode
                ? Named(XElement.Parse(body.Trim()), name + "Response").FirstOrDefault()
                : null;

            return result ?? throw new CameraException($"A câmera não aceitou a operação ONVIF {name}.");
        }
        catch (XmlException)
        {
            throw new CameraException("A resposta não é ONVIF. Confira a porta.");
        }
        catch (HttpRequestException ex)
        {
            throw new CameraException($"Sem resposta de {endpoint.Host}:{endpoint.Port}. Confira o IP, a porta e a rede.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new CameraException($"{endpoint.Host}:{endpoint.Port} demorou demais para responder.", ex);
        }
    }

    private static bool IsAuthFault(string body) =>
        body.Contains("Fault", StringComparison.Ordinal)
        && (body.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase)
            || body.Contains("not authorized", StringComparison.OrdinalIgnoreCase)
            || body.Contains("FailedAuthentication", StringComparison.OrdinalIgnoreCase));

    private XElement BuildSecurity()
    {
        var nonce = RandomNumberGenerator.GetBytes(16);
        var created = (DateTime.UtcNow + _clockOffset).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var digest = SHA1.HashData(
            [.. nonce, .. Encoding.UTF8.GetBytes(created), .. Encoding.UTF8.GetBytes(_credentials.Password)]);

        return new XElement(Wsse + "Security",
            new XAttribute(Soap + "mustUnderstand", "1"),
            new XElement(Wsse + "UsernameToken",
                new XElement(Wsse + "Username", _credentials.Username),
                new XElement(Wsse + "Password", new XAttribute("Type", PasswordDigestType), Convert.ToBase64String(digest)),
                new XElement(Wsse + "Nonce", new XAttribute("EncodingType", NonceEncoding), Convert.ToBase64String(nonce)),
                new XElement(Wsu + "Created", created)));
    }

    // Os prefixos e namespaces variam entre fabricantes, então a busca é só pelo nome local.
    private static IEnumerable<XElement> Named(XElement root, string name) =>
        root.DescendantsAndSelf().Where(e => e.Name.LocalName == name);

    private static int ReadInt(XElement? parent, string name) =>
        int.TryParse(parent is null ? null : Named(parent, name).FirstOrDefault()?.Value, out var value) ? value : 0;

    public void Dispose() => _http.Dispose();
}

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace HomeCamera.Core;

/// <summary>Uma câmera achada na rede.</summary>
/// <param name="OnvifPort">Null quando ela só respondeu na porta de vídeo RTSP.</param>
/// <param name="DeviceId">Identificação do aparelho, que não muda com o IP. Null quando ele não informa.</param>
public sealed record FoundCamera(string Host, int? OnvifPort, string? DeviceId);

/// <summary>Procura câmeras na rede. Nunca envia usuário nem senha.</summary>
/// <param name="findLocalAddress">Diz o endereço deste aparelho. Sem ele, vale <see cref="NetworkRange.FindLocalAddress"/>.</param>
public sealed class CameraFinder(
    int discoveryPort = 3702, IReadOnlyList<int>? onvifPorts = null, int rtspPort = 554,
    TimeSpan? answerTimeout = null, Func<IPAddress?>? findLocalAddress = null)
{
    private const int ParallelHosts = 64;
    private static readonly IPAddress DiscoveryGroup = IPAddress.Parse("239.255.255.250");
    private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan OnvifTimeout = TimeSpan.FromSeconds(4);

    private readonly TimeSpan _answerTimeout = answerTimeout ?? TimeSpan.FromSeconds(4);
    private readonly IReadOnlyList<int> _onvifPorts = onvifPorts ?? [Camera.DefaultOnvifPort, 80, 8000, 8080, 2020];

    /// <summary>O endereço deste aparelho na rede, ou null sem rede.</summary>
    public IPAddress? FindLocalAddress() => (findLocalAddress ?? NetworkRange.FindLocalAddress)();

    /// <summary>
    /// Faz a pergunta padrão do ONVIF (WS-Discovery) a cada IP das redes, o que também funciona por VPN, e, se
    /// <paramref name="askLocalNetwork"/>, a todos os aparelhos da rede deste PC de uma vez.
    /// </summary>
    public async Task<IReadOnlyList<FoundCamera>> AskAsync(
        IEnumerable<NetworkRange> ranges, bool askLocalNetwork, CancellationToken ct = default)
    {
        var targets = ranges.SelectMany(r => r.Hosts).Distinct().ToList();
        return await AskAsync(targets, askLocalNetwork ? FindLocalAddress() : null, stopAtFirst: false, ct);
    }

    /// <summary>Pergunta a identificação da câmera que está em um endereço, ou null se ela não informar.</summary>
    public async Task<string?> IdentifyAsync(string host, CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(host, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            return null;

        var found = await AskAsync([address], localAddress: null, stopAtFirst: true, ct);
        return found.FirstOrDefault(c => c.Host == host)?.DeviceId;
    }

    /// <summary>Bate nas portas usadas por câmeras em cada IP, para achar as que não respondem à pergunta do ONVIF.</summary>
    /// <param name="skip">Endereços já conhecidos.</param>
    public async Task<IReadOnlyList<FoundCamera>> SweepAsync(
        NetworkRange range, IEnumerable<string> skip, CancellationToken ct = default)
    {
        var known = skip.ToHashSet();
        var found = new ConcurrentBag<FoundCamera>();

        await Parallel.ForEachAsync(
            range.Hosts.Where(h => !known.Contains(h.ToString())),
            new ParallelOptions { MaxDegreeOfParallelism = ParallelHosts, CancellationToken = ct },
            async (host, token) =>
            {
                if (await CheckPortsAsync(host, token) is { } camera)
                    found.Add(camera);
            });

        return [.. found];
    }

    private async Task<IReadOnlyList<FoundCamera>> AskAsync(
        IReadOnlyList<IPAddress> targets, IPAddress? localAddress, bool stopAtFirst, CancellationToken ct)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var listening = CancellationTokenSource.CreateLinkedTokenSource(ct);
        listening.CancelAfter(_answerTimeout);

        var answers = ListenAsync(socket, stopAtFirst, listening);
        var question = BuildQuestion();

        try
        {
            // UDP perde pacotes, principalmente no Wi-Fi, então a pergunta vai duas vezes.
            for (var round = 0; round < 2; round++)
            {
                if (localAddress is not null)
                {
                    socket.Client.SetSocketOption(
                        SocketOptionLevel.IP, SocketOptionName.MulticastInterface, localAddress.GetAddressBytes());
                    await SendAsync(socket, question, DiscoveryGroup, listening.Token);
                }

                foreach (var target in targets)
                    await SendAsync(socket, question, target, listening.Token);

                await Task.Delay(RepeatDelay, listening.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A resposta esperada já chegou, ou o tempo acabou.
        }

        var found = await answers;
        ct.ThrowIfCancellationRequested();
        return found;
    }

    private async Task SendAsync(UdpClient socket, byte[] question, IPAddress target, CancellationToken ct)
    {
        try
        {
            await socket.SendAsync(question, new IPEndPoint(target, discoveryPort), ct);
        }
        catch (SocketException)
        {
            // Sem caminho até este IP. Os outros ainda podem responder.
        }
    }

    private static async Task<IReadOnlyList<FoundCamera>> ListenAsync(
        UdpClient socket, bool stopAtFirst, CancellationTokenSource listening)
    {
        var found = new Dictionary<string, FoundCamera>();

        while (true)
        {
            try
            {
                var answer = await socket.ReceiveAsync(listening.Token);
                if (ReadAnswer(answer.Buffer, answer.RemoteEndPoint.Address) is not { } camera)
                    continue;

                found.TryAdd(camera.Host, camera);
                if (stopAtFirst)
                    await listening.CancelAsync();
            }
            catch (OperationCanceledException)
            {
                return [.. found.Values];
            }
            catch (SocketException)
            {
                // O Windows avisa aqui quando um IP recusa a pergunta. Não é um problema do nosso lado.
            }
        }
    }

    private static byte[] BuildQuestion() => Encoding.UTF8.GetBytes(
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl"><e:Header><w:MessageID>uuid:{Guid.NewGuid()}</w:MessageID><w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To><w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header><e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body></e:Envelope>
        """);

    private static FoundCamera? ReadAnswer(byte[] data, IPAddress sender)
    {
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(data));
            root = XElement.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        string Read(string name) => root.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

        var addresses = Split(Read("XAddrs"))
            .Select(a => Uri.TryCreate(a, UriKind.Absolute, out var uri) ? uri : null)
            .Where(u => u?.Scheme == Uri.UriSchemeHttp)
            .ToList();

        // Vale o IP de onde a resposta veio, não o que ela diz: é para ele que a senha irá depois.
        var host = sender.ToString();
        var endpoint = addresses.Find(u => u!.Host == host) ?? addresses.FirstOrDefault();

        return endpoint is null
            ? null
            : new FoundCamera(host, endpoint.Port, ReadDeviceId(Split(Read("Scopes")), root));
    }

    // O MAC é preferido porque há câmeras que sorteiam o outro identificador a cada vez que ligam.
    private static string? ReadDeviceId(string[] scopes, XElement root)
    {
        const string macMark = "/mac/";

        if (Array.Find(scopes, s => s.Contains(macMark, StringComparison.OrdinalIgnoreCase)) is { } scope)
        {
            var mac = scope[(scope.LastIndexOf(macMark, StringComparison.OrdinalIgnoreCase) + macMark.Length)..];
            var digits = string.Concat(Uri.UnescapeDataString(mac).Where(char.IsAsciiHexDigit)).ToLowerInvariant();
            if (digits.Length == 12)
                return "mac:" + digits;
        }

        var id = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "EndpointReference")?.Value.Trim();
        return string.IsNullOrEmpty(id) ? null : id.ToLowerInvariant();
    }

    private static string[] Split(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private async Task<FoundCamera?> CheckPortsAsync(IPAddress host, CancellationToken ct)
    {
        var onvif = _onvifPorts.Select(p => (Port: p, IsOpen: IsOpenAsync(host, p, ct))).ToList();
        var rtsp = IsOpenAsync(host, rtspPort, ct);

        foreach (var (port, isOpen) in onvif)
        {
            if (await isOpen && await IsOnvifAsync(host, port, ct))
                return new FoundCamera(host.ToString(), port, DeviceId: null);
        }

        return await rtsp ? new FoundCamera(host.ToString(), OnvifPort: null, DeviceId: null) : null;
    }

    private static async Task<bool> IsOpenAsync(IPAddress host, int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);

        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(host, port, timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<bool> IsOnvifAsync(IPAddress host, int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OnvifTimeout);

        try
        {
            using var onvif = new OnvifClient(host.ToString(), port, new CameraCredentials("", ""));
            return await onvif.IsOnvifAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

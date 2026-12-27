using System.Collections.Concurrent;
using System.Net;
using System.Xml.Linq;

namespace HomeCamera.Tests;

/// <summary>Responde por operação. As que não têm resposta definida voltam com erro, como em câmeras simples.</summary>
internal sealed class FakeCamera : HttpMessageHandler
{
    private const string Profiles =
        """
        <m:GetProfilesResponse>
          <m:Profiles token="main"><t:VideoEncoderConfiguration><t:Resolution><t:Width>1920</t:Width><t:Height>1080</t:Height></t:Resolution></t:VideoEncoderConfiguration></m:Profiles>
          <m:Profiles token="sub" />
        </m:GetProfilesResponse>
        """;

    private readonly Dictionary<string, string> _responses = new() { ["GetProfiles"] = Profiles };

    public Dictionary<string, (Uri Uri, XElement Body)> Requests { get; } = [];

    /// <summary>As operações, na ordem em que chegaram.</summary>
    public ConcurrentQueue<string> Operations { get; } = [];

    /// <summary>Quantas vezes derrubar a conexão antes de aceitar <see cref="DropsOn"/>.</summary>
    public int Drops { get; set; } = int.MaxValue;

    public bool Offline { get; init; }

    public string? DropsOn { get; init; }

    public string this[string operation]
    {
        set => _responses[operation] = value;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
        var operation = body.Elements().Last().Elements().Single();
        var name = operation.Name.LocalName;
        Requests[name] = (request.RequestUri!, body);
        Operations.Enqueue(name);

        if (Offline || (name == DropsOn && Drops-- > 0))
            throw new HttpRequestException("recusada");

        var response = name == "GetStreamUri"
            ? $"<m:GetStreamUriResponse><t:Uri>rtsp://camera/{operation.Elements().Last().Value}</t:Uri></m:GetStreamUriResponse>"
            : _responses.GetValueOrDefault(name);

        return new HttpResponseMessage(response is null ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
        {
            Content = new StringContent(
                $"""<s:Envelope xmlns:s="s" xmlns:m="m" xmlns:d="d" xmlns:t="t"><s:Body>{response}</s:Body></s:Envelope>""")
        };
    }
}

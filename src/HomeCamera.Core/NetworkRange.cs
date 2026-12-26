using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HomeCamera.Core;

/// <summary>Faixa de IPs de uma rede doméstica, como 192.168.0.x.</summary>
public sealed record NetworkRange
{
    private const int MinPrefix = 22;
    private const int HomePrefix = 24;

    private readonly uint _network;
    private readonly int _prefix;

    private NetworkRange(uint address, int prefix)
    {
        _prefix = prefix;
        _network = address & (uint.MaxValue << (32 - prefix));
    }

    /// <summary>Lê "192.168.0.x" ou "192.168.0.0/24". Devolve null se não for uma rede local de até 1024 IPs.</summary>
    public static NetworkRange? Parse(string text)
    {
        text = text.Trim();
        var prefix = HomePrefix;

        if (text.EndsWith(".x", StringComparison.OrdinalIgnoreCase))
            text = text[..^1] + "0";
        else if (text.Split('/') is [var address, var bits] && int.TryParse(bits, out prefix))
            text = address;
        else
            return null;

        // O TryParse aceita formas curtas, como "10.1", que quase sempre são erro de digitação.
        return prefix is >= MinPrefix and <= 32 && text.Count(c => c == '.') == 3
            && IPAddress.TryParse(text, out var ip) && IsLocal(ip)
                ? new NetworkRange(ToNumber(ip), prefix)
                : null;
    }

    /// <summary>A rede de 254 IPs em volta de um endereço, ou null se ele não for um IP de rede local.</summary>
    public static NetworkRange? Around(string host) =>
        IPAddress.TryParse(host, out var ip) && IsLocal(ip) ? new NetworkRange(ToNumber(ip), HomePrefix) : null;

    /// <summary>
    /// O endereço deste PC no roteador, ou null sem rede. Redes de VPN e de máquinas virtuais ficam de fora:
    /// não têm roteador ou usam IPs que não são de rede doméstica.
    /// </summary>
    public static IPAddress? FindLocalAddress() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => n.GetIPProperties())
            .Where(p => p.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(IsLocal);

    public IEnumerable<IPAddress> Hosts
    {
        get
        {
            var size = 1u << (32 - _prefix);

            // O primeiro e o último IP são da própria rede, não de um aparelho.
            var (first, last) = size > 2 ? (1u, size - 2) : (0u, size - 1);
            for (var i = first; i <= last; i++)
                yield return ToAddress(_network + i);
        }
    }

    public bool Contains(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork
        && new NetworkRange(ToNumber(address), _prefix)._network == _network;

    public override string ToString() =>
        _prefix == HomePrefix ? ToAddress(_network).ToString()[..^1] + "x" : $"{ToAddress(_network)}/{_prefix}";

    // Só redes locais: procurar em IPs da internet seria bater na porta de desconhecidos.
    private static bool IsLocal(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() switch
        {
            [10 or 127, ..] => true,
            [172, >= 16 and <= 31, ..] => true,
            [192, 168, ..] => true,
            _ => false
        };

    private static uint ToNumber(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());

    private static IPAddress ToAddress(uint number)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, number);
        return new IPAddress(bytes);
    }
}

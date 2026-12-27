using System.Net;
using System.Net.Sockets;
using Android.Content;
using Android.Net;

namespace HomeCamera.Mobile.Device;

/// <summary>A rede em que o celular está.</summary>
public static class LocalNetwork
{
    /// <summary>
    /// O endereço do celular no Wi-Fi ou no cabo, ou null fora deles: a rede da operadora não tem câmeras.
    /// </summary>
    public static IPAddress? FindAddress()
    {
        if (Android.App.Application.Context.GetSystemService(Context.ConnectivityService) is not ConnectivityManager manager)
            return null;

        // Com uma VPN ligada, a rede ativa é a dela, e o Wi-Fi continua na lista.
#pragma warning disable CA1422 // A alternativa só avisa das mudanças, e aqui basta o estado de agora.
        var networks = manager.GetAllNetworks();
#pragma warning restore CA1422

        return networks
            .Where(n => manager.GetNetworkCapabilities(n) is { } network
                && !network.HasTransport(TransportType.Vpn)
                && (network.HasTransport(TransportType.Wifi) || network.HasTransport(TransportType.Ethernet)))
            .SelectMany(n => manager.GetLinkProperties(n)?.LinkAddresses ?? [])
            .Select(a => IPAddress.TryParse(a.Address?.HostAddress, out var ip) ? ip : null)
            .FirstOrDefault(ip => ip?.AddressFamily == AddressFamily.InterNetwork);
    }
}

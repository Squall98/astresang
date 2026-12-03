using System.Net;
using System.Net.Sockets;

namespace Astresang.Server.Comptes.Briques;

/// <summary>N'expose jamais une adresse complète dans l'historique ou les alertes [S1.15].</summary>
public static class IpMasquee
{
    public static string Masquer(string ip) => IPAddress.TryParse(ip, out var adresse) ? Masquer(adresse) : "IP inconnue";
    public static string Masquer(IPAddress adresse)
    {
        if (adresse is null) return "IP inconnue";
        if (adresse.IsIPv4MappedToIPv6) adresse = adresse.MapToIPv4();
        if (IPAddress.IsLoopback(adresse)) return "IP inconnue";
        byte[] octets = adresse.GetAddressBytes();
        if (adresse.AddressFamily == AddressFamily.InterNetwork) return $"{octets[0]}.{octets[1]}.x.x";
        if (adresse.AddressFamily != AddressFamily.InterNetworkV6) return "IP inconnue";
        return $"{(octets[0] << 8 | octets[1]):x}:{(octets[2] << 8 | octets[3]):x}:{(octets[4] << 8 | octets[5]):x}:x:x:x:x:x";
    }
}

namespace Astresang.Server.Securite.ListesIp;

public sealed record CreditSource(string Nom, string Licence, string Texte, string Lien);
/// <summary>Crédits à reprendre dans toute interface qui utilise les résultats.</summary>
public static class Credits
{
    public static IReadOnlyList<CreditSource> Sources { get; } = Array.AsReadOnly(new[]
    {
        new CreditSource("DB-IP City Lite et ASN Lite","CC BY 4.0","IP Geolocation by DB-IP","https://db-ip.com"),
        new CreditSource("X4BNet lists_vpn","MIT","Copyright (c) 2024 X4B (Mathew Heard)","https://github.com/X4BNet/lists_vpn"),
        new CreditSource("bad-asn-list","MIT","Copyright (c) 2025 Brian Hamachek","https://github.com/brianhama/bad-asn-list")
    });
}

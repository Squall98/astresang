using System.Text.Json;
namespace Astresang.Server.Securite.ListesIp;

/// <summary>Valeurs locales ; un fichier illisible conserve les défauts et signale l'erreur dans Etat.</summary>
public sealed record ReglagesListesIp
{
    /// <summary>
    /// Zéro sortie (D1b-145, règle du responsable du 23/11/2026) : faux par défaut, les listes sont des fichiers locaux
    /// posés à la main dans <c>bases\listes-ip\</c>. Même à vrai, chaque source doit aussi être dans
    /// <c>datos\reseau\sorties.json</c>, sinon la garde des sorties la refuse.
    /// </summary>
    public bool TelechargementAutomatique { get; init; }
    public int JoursEntreMisesAJour { get; init; } = 7;
    public bool ServiceEnLigneActif { get; init; }
    public string ServiceEnLigneNom { get; init; } = "";
    public int DelaiServiceMs { get; init; } = 1500;
    public string AdresseVille { get; init; } = "https://download.db-ip.com/free/dbip-city-lite-{AAAA-MM}.mmdb.gz";
    public string AdresseAsn { get; init; } = "https://download.db-ip.com/free/dbip-asn-lite-{AAAA-MM}.mmdb.gz";
    public string AdresseVpnIpv4 { get; init; } = "https://raw.githubusercontent.com/X4BNet/lists_vpn/main/output/vpn/ipv4.txt";
    public string AdresseVpnIpv6 { get; init; } = "https://raw.githubusercontent.com/X4BNet/lists_vpn/main/output/vpn/ipv6.txt";
    public string AdresseHebergeursIpv4 { get; init; } = "https://raw.githubusercontent.com/X4BNet/lists_vpn/main/output/datacenter/ipv4.txt";
    public string AdresseHebergeursIpv6 { get; init; } = "https://raw.githubusercontent.com/X4BNet/lists_vpn/main/output/datacenter/ipv6.txt";
    public string AdresseAsnHebergeurs { get; init; } = "https://raw.githubusercontent.com/brianhama/bad-asn-list/master/bad-asn-list.csv";
    public int MinimumVpnIpv4 { get; init; } = 1000;
    public int MinimumVpnIpv6 { get; init; } = 100;
    public int MinimumHebergeursIpv4 { get; init; } = 10000;
    public int MinimumHebergeursIpv6 { get; init; } = 1000;
    public int MinimumAsnHebergeurs { get; init; } = 100;

    internal static ReglagesListesIp Lire(string dossier, out string? erreur)
    {
        erreur = null;
        string fichier = Path.Combine(dossier,"reglages-listes-ip.json");
        if (!File.Exists(fichier)) return new();
        try
        {
            var r = JsonSerializer.Deserialize<ReglagesListesIp>(File.ReadAllText(fichier), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("Réglages vides.");
            if (r.JoursEntreMisesAJour < 1 || r.JoursEntreMisesAJour > 3650 || r.DelaiServiceMs < 1 || r.MinimumVpnIpv4 < 1 || r.MinimumVpnIpv6 < 1 || r.MinimumHebergeursIpv4 < 1 || r.MinimumHebergeursIpv6 < 1 || r.MinimumAsnHebergeurs < 1)
                throw new InvalidDataException("Intervalle, délai ou seuil invalide.");
            return r;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException)
        { erreur = e.Message; return new(); }
    }
}

namespace Astresang.Server.Securite.ListesIp;

/// <summary>Résultat détaché des lecteurs : il reste utilisable après un rechargement.</summary>
public sealed record InfosIp
{
    public string Ip { get; init; } = "";
    public bool Privee { get; init; }
    public bool Vpn { get; init; }
    public bool Hebergeur { get; init; }
    public string? CodePays { get; init; }
    public string? Pays { get; init; }
    public string? Region { get; init; }
    public string? Ville { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public long? Asn { get; init; }
    public string? Operateur { get; init; }
    public IReadOnlyList<string> Raisons { get; init; } = Array.Empty<string>();
}

public sealed record EtatSource(string Nom, bool Chargee, int NombrePlages, DateTime? DateFichierUtc, string? Erreur, int LignesInvalides = 0);
public sealed record EtatListes(IReadOnlyList<EtatSource> Sources);

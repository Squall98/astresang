using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Expeditions;

internal sealed class CatalogueExpeditions
{
    internal const string Fichier = "world/expeditions.json";
    private static readonly Lazy<CatalogueExpeditions> Config = new(Charger);

    internal static CatalogueExpeditions Actuel => Config.Value;

    public int Homer { get; init; }
    public long CarteCommune { get; init; } = 239611914;
    public int Orientation { get; init; }
    public long MessageAccueil { get; init; }
    public long DemanderOffres { get; init; }
    public long MessageOffres { get; init; }
    public long DemanderExplications { get; init; }
    public Explication[] Explications { get; init; } = [];
    public long Quitter { get; init; }
    public bool HomerDansLesSalles { get; init; }
    public bool ConsommerEnQuittant { get; init; }
    public int[] ContratsDesactives { get; init; } = [];
    public string TexteHorsFile { get; init; } = "";
    public string TexteNiveau { get; init; } = "";
    /// <summary>D1b-208 (suggestion n° 6) : pourquoi Homer refuse, par raison (clé). Vide : rien au chat.</summary>
    public Dictionary<string, string> TextesRefus { get; init; } = new();

    /// <summary>Le texte d'un refus ; la clé « reponse » sert de repli, sinon rien (null).</summary>
    internal string? Refus(string raison)
        => TextesRefus.TryGetValue(raison, out var texte) && !string.IsNullOrWhiteSpace(texte) ? texte
           : TextesRefus.TryGetValue("reponse", out var repli) && !string.IsNullOrWhiteSpace(repli) ? repli : null;
    public LieuHomer[] Halls { get; init; } = [];
    public Expedition[] Expeditions { get; init; } = [];

    private Dictionary<long, LieuHomer> _halls = new();
    private Dictionary<int, Expedition> _donjons = new();
    private Dictionary<long, Expedition> _salles = new();

    internal LieuHomer? Hall(long carte) => _halls.GetValueOrDefault(carte);
    internal Expedition? Donjon(int id) => _donjons.GetValueOrDefault(id);
    internal Expedition? DeLaSalle(long carte) => _salles.GetValueOrDefault(carte);
    internal bool Offre(Expedition expedition) => !ContratsDesactives.Contains(expedition.Contrat);

    internal IEnumerable<LieuHomer> PosesHomer()
        => HomerDansLesSalles ? Halls.Concat(Expeditions.SelectMany(e => e.Salles)) : Halls;

    private static CatalogueExpeditions Charger()
    {
        try { return Lire(Paths.ContentFile(Fichier)); }
        catch (Exception ex)
        {
            Console.WriteLine($"[Expéditions] {Fichier} : {ex.Message}");
            return new CatalogueExpeditions();
        }
    }

    internal static CatalogueExpeditions Lire(string fichier)
    {
        using var flux = File.OpenRead(fichier);
        var catalogue = JsonSerializer.Deserialize<CatalogueExpeditions>(flux,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (catalogue == null || catalogue.Homer <= 0 || catalogue.CarteCommune <= 0
            || catalogue.Orientation is < 0 or > 7 || catalogue.Halls.Length == 0
            || catalogue.Expeditions.Length == 0 || catalogue.Explications.Length == 0)
            throw new InvalidDataException("Catalogue incomplet.");

        catalogue._halls = catalogue.Halls.ToDictionary(h => h.Carte);
        catalogue._donjons = catalogue.Expeditions.ToDictionary(e => e.Donjon);
        catalogue._salles = catalogue.Expeditions.SelectMany(e => e.Salles.Select(s => (s.Carte, Expedition: e)))
            .ToDictionary(s => s.Carte, s => s.Expedition);

        var lieux = catalogue.Halls.Concat(catalogue.Expeditions.SelectMany(e => e.Salles));
        if (lieux.Any(lieu => lieu.Carte <= 0 || lieu.Carte == catalogue.CarteCommune
            || lieu.Arrivee is < 0 or >= 560 || lieu.CaseHomer is < 0 or >= 560 || lieu.Arrivee == lieu.CaseHomer)
            || catalogue._halls.Keys.Any(catalogue._salles.ContainsKey)
            || catalogue.Expeditions.Any(e => e.Donjon <= 0 || e.Contrat <= 0 || e.Salles.Length == 0
                || string.IsNullOrWhiteSpace(e.ParametreRetour))
            || catalogue.Expeditions.Select(e => e.Contrat).Distinct().Count() != catalogue.Expeditions.Length)
            throw new InvalidDataException("Contrat, carte ou case invalide.");

        VerifierIds(catalogue.Explications.Select(p => p.Message)
            .Concat(catalogue.Expeditions.SelectMany(e => new[] { e.Confirmation, e.MessageRetour }))
            .Concat([catalogue.MessageAccueil, catalogue.MessageOffres]));
        VerifierIds(catalogue.Explications.Select(p => p.Reponse)
            .Concat(catalogue.Expeditions.SelectMany(e => new[] { e.Selection, e.Commencer, e.Autre, e.Reprendre, e.Retourner }))
            .Concat([catalogue.DemanderOffres, catalogue.DemanderExplications, catalogue.Quitter]));
        return catalogue;
    }

    private static void VerifierIds(IEnumerable<long> ids)
    {
        var vus = new HashSet<long>();
        if (ids.Any(id => id <= 0 || !vus.Add(id)))
            throw new InvalidDataException("Message ou réponse absent ou répété.");
    }

    public sealed record LieuHomer(long Carte, int Arrivee, int CaseHomer);
    public sealed record Explication(long Message, long Reponse);
    public sealed record Expedition(int Donjon, int Contrat, long Selection, long Confirmation, long Commencer,
        long Autre, long Reprendre, long MessageRetour, long Retourner, string ParametreRetour, LieuHomer[] Salles);
}

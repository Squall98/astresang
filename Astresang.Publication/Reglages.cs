using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astresang.Publication
{
    /// <summary>Les réglages de <c>publication.json</c> (à côté de l'outil). Chaque valeur a son repli ici.</summary>
    public sealed record ReglagesPublication
    {
        public List<string> Paquets { get; init; } = new() { "client", "hd", "4k", "chargeur", "mod", "launcher", "serveur" };
        public List<string> Adresses { get; init; } = new();
        /// <summary>Lot L01 : le serveur de jeu à porter dans la liste signée ; vide : celui déjà publié reste.</summary>
        public ReglagesRelais Relais { get; init; } = new();
        public ReglagesCoffre Coffre { get; init; } = new();
        public ReglagesAnonymat Anonymat { get; init; } = new();
        public ReglagesSignature Signature { get; init; } = new();
        public ReglagesManifeste Manifeste { get; init; } = new();
        public ReglagesServir Servir { get; init; } = new();

        public const string NomFichier = "publication.json";

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>Le fichier donné, sinon celui d'à côté de l'outil, sinon les replis.</summary>
        public static ReglagesPublication Charger(string? chemin = null)
        {
            chemin ??= Path.Combine(AppContext.BaseDirectory, NomFichier);
            if (!File.Exists(chemin)) return new ReglagesPublication();
            return JsonSerializer.Deserialize<ReglagesPublication>(File.ReadAllBytes(chemin), Options) ?? new ReglagesPublication();
        }

        public Astresang.Manifeste.OptionsManifeste OptionsManifeste() => new()
        {
            ToleranceFutur = TimeSpan.FromMinutes(Manifeste.ToleranceFuturMinutes),
            LongueurMaxChemin = Manifeste.LongueurMaxChemin,
        };
    }

    public sealed record ReglagesCoffre
    {
        /// <summary>Le nom de l'entrée du coffre (<c>astresang/&lt;nom&gt;</c>) qui porte les noms interdits.</summary>
        public string SecretNoms { get; init; } = "anonymat-noms";
    }

    public sealed record ReglagesRelais
    {
        public string Adresse { get; init; } = "";
        public List<string> Empreintes { get; init; } = new();
    }

    public sealed record ReglagesAnonymat
    {
        /// <summary>Les chemins interdits sont ceux des crochets du dépôt, cherchés en remontant depuis l'outil.</summary>
        public string ReglagesAChercher { get; init; } = "outils/anonymat/reglages.json";
        public bool AjouterNomUtilisateur { get; init; } = true;
        public bool AjouterDossierUtilisateur { get; init; } = true;
        public int LongueurMinNom { get; init; } = 3;
        public List<string> ExtensionsRefusees { get; init; } = new() { ".pdb", ".kdbx", ".pfx", ".p12", ".pem", ".key" };
        public List<string> ExtensionsPe { get; init; } = new() { ".dll", ".exe" };
        public List<string> ExtensionsPng { get; init; } = new() { ".png" };
        public List<string> ExtensionsJpeg { get; init; } = new() { ".jpg", ".jpeg" };
        public string NomPdbNeutre { get; init; } = "astresang.pdb";
        public bool RefuserPdbEmbarque { get; init; } = true;
        public int TailleMorceauOctets { get; init; } = 8 << 20;
        /// <summary>DL-11 : paquets de tiers publiés octet pour octet (contrôlés, jamais retouchés).</summary>
        public List<string> PaquetsIntacts { get; init; } = new() { "client", "hd", "4k", "chargeur" };
    }

    public sealed record ReglagesSignature
    {
        public int IterationsPbkdf2 { get; init; } = 600_000;
        public int MotDePasseMin { get; init; } = 16;
    }

    public sealed record ReglagesManifeste
    {
        public double ToleranceFuturMinutes { get; init; } = 10;
        public int LongueurMaxChemin { get; init; } = 240;
    }

    public sealed record ReglagesServir
    {
        public int Port { get; init; } = 18400;
    }

    /// <summary>
    /// Les phrases de l'outil (<c>textes-publication.json</c>). Une clé absente garde la phrase de repli
    /// donnée par le code, pour que l'outil parle toujours.
    /// </summary>
    public sealed class Textes
    {
        private readonly Dictionary<string, string> _phrases;
        public const string NomFichier = "textes-publication.json";

        public Textes(Dictionary<string, string>? phrases = null) => _phrases = phrases ?? new();

        public static Textes Charger(string? chemin = null)
        {
            chemin ??= Path.Combine(AppContext.BaseDirectory, NomFichier);
            if (!File.Exists(chemin)) return new Textes();
            var lu = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(chemin));
            return new Textes(lu);
        }

        public string this[string cle, string repli] => _phrases.TryGetValue(cle, out string? p) ? p : repli;

        public string F(string cle, string repli, params object[] valeurs) => string.Format(this[cle, repli], valeurs);
    }

    /// <summary>Un refus de l'outil, avec son motif stable (la phrase vient de <see cref="Textes"/>).</summary>
    public sealed class PublicationException : Exception
    {
        public string Motif { get; }
        public string Detail { get; }
        public PublicationException(string motif, string detail = "") : base(detail.Length == 0 ? motif : motif + " : " + detail)
        {
            Motif = motif;
            Detail = detail;
        }
    }
}

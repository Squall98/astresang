using System.Text.Json;
using System.Text.Json.Serialization;
using Astresang.Manifeste;

namespace Astresang.Publication
{
    /// <summary>Une exemption : ce fichier-là (son empreinte SHA-256 avant nettoyage), ces motifs-là, et pourquoi.</summary>
    public sealed record Exemption
    {
        public string Empreinte { get; init; } = "";
        /// <summary>Le chemin dans le paquet, pour mémoire (l'empreinte seule fait foi).</summary>
        public string Chemin { get; init; } = "";
        /// <summary><c>pdb-embarque</c>, <c>nom</c>, <c>chemin</c>, <c>nom:2</c> (ce numéro seulement) ou <c>*</c>.</summary>
        public List<string> Motifs { get; init; } = new();
        public string Raison { get; init; } = "";
    }

    /// <summary>
    /// Astresang (étape DL-11) : les fichiers <b>de tiers</b> (client de référence d'Ankama, MelonLoader) qu'on ne modifie
    /// pas et où le nettoyage voit pourtant une « trace » : un prénom courant dans les textes du jeu, le chemin de
    /// compilation des auteurs de MelonLoader dans un <c>.pdb</c> embarqué. Une exemption ne vaut que pour un fichier
    /// précis (son empreinte) et des motifs précis ; elle est relue et validée par le responsable du projet. Sans fichier
    /// d'exemptions donné à l'outil (<c>--exemptions</c>), rien n'est exempté (voie sûre). La trace exemptée reste écrite
    /// au rapport.
    /// </summary>
    public sealed class Exemptions
    {
        public const int FormatActuel = 1;
        private readonly Dictionary<string, Exemption> _parEmpreinte;

        public static readonly Exemptions Aucune = new(Array.Empty<Exemption>());

        public Exemptions(IEnumerable<Exemption> liste)
            => _parEmpreinte = liste.Where(e => Empreinte.EstValide(e.Empreinte)).GroupBy(e => e.Empreinte)
                                    .ToDictionary(g => g.Key, g => g.First() with { Motifs = g.SelectMany(x => x.Motifs).Distinct().ToList() });

        public int Nombre => _parEmpreinte.Count;

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private sealed record Fichier
        {
            public int Format { get; init; } = FormatActuel;
            public string LisezMoi { get; init; } = "";
            public List<Exemption> Exemptions { get; init; } = new();
        }

        public static Exemptions Charger(string? chemin)
        {
            if (chemin == null) return Aucune;
            if (!File.Exists(chemin)) throw new PublicationException("exemptions-absentes", chemin);
            var f = JsonSerializer.Deserialize<Fichier>(File.ReadAllBytes(chemin), Options) ?? new Fichier();
            return new Exemptions(f.Exemptions);
        }

        public static void Ecrire(string chemin, IEnumerable<Exemption> liste, string lisezMoi)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(chemin))!);
            File.WriteAllBytes(chemin, JsonSerializer.SerializeToUtf8Bytes(new Fichier { LisezMoi = lisezMoi, Exemptions = liste.ToList() }, Options));
        }

        /// <summary>Si ce motif (« pdb-embarque », ou le type et le numéro d'une trace) est exempté pour ce fichier.</summary>
        public bool Couvre(string empreinte, string motif, int numero = 0)
        {
            if (!_parEmpreinte.TryGetValue(empreinte, out Exemption? e)) return false;
            foreach (string m in e.Motifs)
                if (m == "*" || m == motif || (numero > 0 && m == motif + ":" + numero)) return true;
            return false;
        }

        /// <summary>Les exemptions qu'il faudrait pour que ce rapport passe : une par fichier (à relire, jamais appliquée seule).</summary>
        public static List<Exemption> Proposer(string racineSource, RapportNettoyage rapport, string raison)
        {
            var parFichier = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            void Ajouter(string f, string m) { if (!parFichier.TryGetValue(f, out var s)) parFichier[f] = s = new(); s.Add(m); }
            foreach (Trace t in rapport.Traces) if (t.Ou != "nom-de-fichier") Ajouter(t.Fichier, t.Type + ":" + t.Numero);
            foreach (string r in rapport.Refuses)
            {
                int i = r.IndexOf(':');
                if (i > 0 && r[..i] == "pdb-embarque") Ajouter(r[(i + 1)..], "pdb-embarque");
            }
            return parFichier.Select(kv => new Exemption
            {
                Chemin = kv.Key,
                Empreinte = Empreinte.DeFichier(Path.Combine(racineSource, kv.Key.Replace('/', Path.DirectorySeparatorChar))),
                Motifs = kv.Value.OrderBy(x => x, StringComparer.Ordinal).ToList(),
                Raison = raison,
            }).OrderBy(e => e.Chemin, StringComparer.Ordinal).ToList();
        }
    }
}

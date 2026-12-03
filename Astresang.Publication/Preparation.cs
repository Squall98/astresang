using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Astresang.Manifeste;

namespace Astresang.Publication
{
    /// <summary>
    /// Astresang (étape DL-11) : la règle d'un paquet joueur dans <c>paquets-joueur.json</c>. <see cref="Source"/> nomme une
    /// des sources données en ligne de commande (<c>--source client=&lt;dossier&gt;</c>) ; <see cref="Inclure"/> et
    /// <see cref="Exclure"/> sont des motifs sur le chemin relatif (« / », <c>**</c> = n'importe quels dossiers, <c>*</c> et
    /// <c>?</c> dans un nom, sans casse) ; <see cref="Ajouter"/> recopie un dossier d'une autre source dans le paquet
    /// (les licences).
    /// </summary>
    public sealed record RegleDePaquet
    {
        public string Source { get; init; } = "client";
        public List<string> Inclure { get; init; } = new() { "**" };
        public List<string> Exclure { get; init; } = new();
        public List<Ajout> Ajouter { get; init; } = new();
        /// <summary>Le paquet doit contenir au moins ces fichiers (sinon : refus, la source n'est pas la bonne).</summary>
        public List<string> Exiger { get; init; } = new();
        /// <summary>Dossier du paquet où poser les fichiers de la source (vide = à la racine ; ex. « Mods »).</summary>
        public string Vers { get; init; } = "";
    }

    public sealed record Ajout
    {
        public string Source { get; init; } = "";
        public string De { get; init; } = "";
        public string Vers { get; init; } = "";
    }

    /// <summary>Les règles des paquets joueur, et ce qui ne doit aller dans aucun paquet.</summary>
    public sealed record ReglesPaquets
    {
        public const string NomFichier = "paquets-joueur.json";

        public Dictionary<string, RegleDePaquet> Paquets { get; init; } = new(StringComparer.Ordinal);
        /// <summary>Exclu de tous les paquets (fichiers du joueur, journaux, symboles).</summary>
        public List<string> ExclureDePartout { get; init; } = new();
        /// <summary>Fichiers de la référence volontairement laissés hors des paquets (comptés, pas signalés).</summary>
        public List<string> HorsPaquets { get; init; } = new();

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        public static ReglesPaquets Charger(string? chemin = null)
        {
            chemin ??= Path.Combine(AppContext.BaseDirectory, NomFichier);
            if (!File.Exists(chemin)) throw new PublicationException("regles-absentes", chemin);
            return JsonSerializer.Deserialize<ReglesPaquets>(File.ReadAllBytes(chemin), Options) ?? new ReglesPaquets();
        }
    }

    /// <summary>Un paquet préparé : ses fichiers, sa taille.</summary>
    public sealed record PaquetPrepare(string Nom, string Dossier, int Fichiers, long Taille);

    /// <summary>Le résultat d'une préparation : les paquets et les fichiers de la référence restés hors de tout paquet.</summary>
    public sealed record ResultatPreparation(IReadOnlyList<PaquetPrepare> Paquets, IReadOnlyList<string> NonClasses, int HorsPaquets);

    /// <summary>
    /// Astresang (étape DL-11) : fabrique, depuis le client de référence, le mod compilé et le launcher publié, un dossier
    /// par paquet joueur (client, hd, 4k, chargeur, mod, launcher), prêts pour <c>publier</c>. Chaque fichier de la
    /// référence va dans un seul paquet ; un fichier dans deux paquets est refusé (deux listes se le disputeraient chez le
    /// joueur), un fichier dans aucun est signalé. La copie est faite par <see cref="File.Copy(string,string)"/> :
    /// sur ReFS (E:), Windows la fait par clonage de blocs, presque sans place disque.
    /// </summary>
    public sealed class Preparation
    {
        private readonly ReglesPaquets _regles;
        private readonly IReadOnlyDictionary<string, string> _sources;

        public Preparation(ReglesPaquets regles, IReadOnlyDictionary<string, string> sources)
        {
            _regles = regles;
            _sources = sources;
        }

        public ResultatPreparation Preparer(string sortie, IEnumerable<string>? seulement = null)
        {
            var voulus = (seulement ?? _regles.Paquets.Keys).ToList();
            foreach (string nom in voulus)
                if (!_regles.Paquets.ContainsKey(nom)) throw new PublicationException("paquet-inconnu", nom);
            if (Directory.Exists(sortie) && Directory.EnumerateFileSystemEntries(sortie).Any())
                throw new PublicationException("sortie-pleine", sortie);

            var partout = _regles.ExclureDePartout.Select(Motif.Compiler).ToList();
            var hors = _regles.HorsPaquets.Select(Motif.Compiler).ToList();

            // 1. Qui va où : chaque fichier de chaque source, une seule fois.
            var placement = new Dictionary<(string Source, string Relatif), string>();
            var vusParSource = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var sourcesUtiles = voulus.Select(n => _regles.Paquets[n].Source).ToHashSet(StringComparer.Ordinal);
            // Tous les paquets qui puisent dans les mêmes sources, pour juger les doublons même sans les préparer.
            foreach (string nom in _regles.Paquets.Keys)
            {
                RegleDePaquet regle = _regles.Paquets[nom];
                if (!sourcesUtiles.Contains(regle.Source)) continue;
                string racine = Source(regle.Source);
                if (!vusParSource.TryGetValue(regle.Source, out var fichiers))
                    vusParSource[regle.Source] = fichiers = Lister(racine);
                var inclure = regle.Inclure.Select(Motif.Compiler).ToList();
                var exclure = regle.Exclure.Select(Motif.Compiler).ToList();
                foreach (string f in fichiers)
                {
                    if (partout.Any(m => m.IsMatch(f))) continue;
                    if (!inclure.Any(m => m.IsMatch(f)) || exclure.Any(m => m.IsMatch(f))) continue;
                    if (placement.TryGetValue((regle.Source, f), out string? deja))
                        throw new PublicationException("fichier-double", $"{f} ({deja}, {nom})");
                    placement[(regle.Source, f)] = nom;
                }
            }

            // 2. Ce qui ne va nulle part (seulement pour les sources préparées).
            var sourcesVoulues = voulus.Select(n => _regles.Paquets[n].Source).ToHashSet(StringComparer.Ordinal);
            var nonClasses = new List<string>();
            int horsPaquets = 0;
            foreach (var (source, fichiers) in vusParSource)
            {
                if (!sourcesVoulues.Contains(source)) continue;
                foreach (string f in fichiers)
                {
                    if (placement.ContainsKey((source, f))) continue;
                    if (partout.Any(m => m.IsMatch(f)) || hors.Any(m => m.IsMatch(f))) { horsPaquets++; continue; }
                    nonClasses.Add(source + ":" + f);
                }
            }

            // 3. Les copies.
            var prepares = new List<PaquetPrepare>();
            foreach (string nom in voulus)
            {
                RegleDePaquet regle = _regles.Paquets[nom];
                string dossier = Path.Combine(sortie, nom);
                Directory.CreateDirectory(dossier);
                string racine = Source(regle.Source);
                int n = 0; long taille = 0;
                foreach (var ((source, relatif), paquet) in placement)
                {
                    if (paquet != nom || source != regle.Source) continue;
                    taille += Copier(Path.Combine(racine, relatif), dossier, (regle.Vers.Length == 0 ? "" : regle.Vers.TrimEnd('/') + "/") + relatif); n++;
                }
                foreach (Ajout a in regle.Ajouter)
                {
                    string de = Path.Combine(Source(a.Source), a.De.Replace('/', Path.DirectorySeparatorChar));
                    if (!Directory.Exists(de)) throw new PublicationException("ajout-absent", a.Source + ":" + a.De);
                    foreach (string f in Lister(de))
                    {
                        string vers = (a.Vers.Length == 0 ? "" : a.Vers.TrimEnd('/') + "/") + f;
                        taille += Copier(Path.Combine(de, f), dossier, vers); n++;
                    }
                }
                foreach (string exige in regle.Exiger)
                    if (!File.Exists(Path.Combine(dossier, exige.Replace('/', Path.DirectorySeparatorChar))))
                        throw new PublicationException("fichier-exige", nom + ":" + exige);
                prepares.Add(new PaquetPrepare(nom, dossier, n, taille));
            }
            return new ResultatPreparation(prepares, nonClasses, horsPaquets);
        }

        private string Source(string nom)
        {
            if (!_sources.TryGetValue(nom, out string? d)) throw new PublicationException("source-absente", nom);
            if (!Directory.Exists(d)) throw new PublicationException("source-absente", nom + " (" + d + ")");
            return Path.GetFullPath(d);
        }

        private static long Copier(string fichier, string dossier, string relatif)
        {
            if (!CheminSur.EstValide(relatif, out string raison)) throw new PublicationException("chemin", raison + ":" + relatif);
            string cible = Path.Combine(dossier, relatif.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(cible)) throw new PublicationException("fichier-double", relatif);
            Directory.CreateDirectory(Path.GetDirectoryName(cible)!);
            File.Copy(fichier, cible);
            File.SetAttributes(cible, FileAttributes.Normal);
            return new FileInfo(cible).Length;
        }

        /// <summary>Les fichiers d'un dossier, en chemins relatifs « / », sans suivre ni lister les liens.</summary>
        internal static List<string> Lister(string racine)
        {
            var l = new List<string>();
            foreach (string f in Directory.EnumerateFiles(racine, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                var info = new FileInfo(f);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new PublicationException("lien", f);
                l.Add(Path.GetRelativePath(racine, f).Replace('\\', '/'));
            }
            l.Sort(StringComparer.Ordinal);
            return l;
        }
    }

    /// <summary>Les motifs de <c>paquets-joueur.json</c> : <c>**</c>, <c>*</c>, <c>?</c>, sans casse, sur un chemin « / ».</summary>
    internal static class Motif
    {
        public static Regex Compiler(string motif)
        {
            var sb = new System.Text.StringBuilder("^");
            string m = motif.Replace('\\', '/');
            for (int i = 0; i < m.Length; i++)
            {
                char c = m[i];
                if (c == '*' && i + 1 < m.Length && m[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < m.Length && m[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }   // « **/ » = zéro ou plusieurs dossiers
                    else sb.Append(".*");
                }
                else if (c == '*') sb.Append("[^/]*");
                else if (c == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(c.ToString()));
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Astresang.Launcher.Rapports
{
    /// <summary>Une session du journal du client (mod AstresangJournal, D1a-37) : son résumé JSON et ses journaux.</summary>
    public sealed class SessionJeu
    {
        public string Nom { get; init; } = "";
        public string CheminResume { get; init; } = "";
        public string CheminLog { get; init; } = "";
        public string? CheminUnity { get; init; }
        public JsonElement Resume { get; init; }

        public DateTime? Debut => Texte("debut") is { Length: > 0 } d && DateTime.TryParse(d, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? t : null;
        public int Processus => Resume.ValueKind == JsonValueKind.Object && Resume.TryGetProperty("processus", out var p) && p.TryGetInt32(out int n) ? n : 0;
        public string Fin => Texte("fin");
        public string VersionClient => SousTexte("versions", "client");
        public string VersionJournal => SousTexte("versions", "journal");
        public string DernierSigneDeVie => Texte("dernier_signe_de_vie");

        /// <summary>La version du mod d'Astresang lue dans la liste des mods (« AstresangFix 1.3.4 »).</summary>
        public string VersionMod(string prefixe = "AstresangFix ")
        {
            if (Resume.ValueKind != JsonValueKind.Object || !Resume.TryGetProperty("mods", out var m) || m.ValueKind != JsonValueKind.Array) return "";
            foreach (var x in m.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString() is { } s && s.StartsWith(prefixe, StringComparison.OrdinalIgnoreCase))
                    return s.Substring(prefixe.Length).Trim();
            return "";
        }

        /// <summary>Vrai si le lancement a atteint cette étape (<c>lancement.&lt;jalon&gt;</c> du résumé).</summary>
        public bool AAtteint(string jalon)
            => Resume.ValueKind == JsonValueKind.Object && Resume.TryGetProperty("lancement", out var l) && l.ValueKind == JsonValueKind.Object
               && l.TryGetProperty(jalon, out var v) && v.ValueKind == JsonValueKind.Number;

        public string Texte(string champ)
            => Resume.ValueKind == JsonValueKind.Object && Resume.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private string SousTexte(string bloc, string champ)
            => Resume.ValueKind == JsonValueKind.Object && Resume.TryGetProperty(bloc, out var b) && b.ValueKind == JsonValueKind.Object
               && b.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    /// <summary>Une erreur du journal (ligne « EXCEPTION », « ERREUR » ou « GEL ») avec sa pile et son bloc de messages.</summary>
    public sealed record ErreurJournal(string Heure, string Niveau, string Categorie, string Texte, IReadOnlyList<string> Pile, IReadOnlyList<string> Messages);

    /// <summary>Ce que le launcher a lu du journal après la fermeture du jeu.</summary>
    public sealed class LectureJournal
    {
        public SessionJeu? Session { get; init; }
        public IReadOnlyList<string> Lignes { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> LignesUnity { get; init; } = Array.Empty<string>();
        public ErreurJournal? DerniereException { get; init; }
        public ErreurJournal? DerniereErreur { get; init; }
        /// <summary>Le dernier gel resté ouvert (pas de « fin du gel » après lui) : le jeu a été fermé figé.</summary>
        public ErreurJournal? GelOuvert { get; init; }
        public string DerniereHeure { get; init; } = "";
    }

    /// <summary>
    /// Lit le journal du client d'une copie du jeu (<c>&lt;jeu&gt;\UserData\Journal\</c>, D1a-37) : la session de ce
    /// lancement (par le numéro du processus, sinon la plus récente commencée depuis le lancement), ses lignes, les
    /// erreurs avec leur pile (« à … ») et leur bloc de messages réseau (« ┌ … │ »), le gel resté ouvert, et la fin du
    /// journal Unity de la copie (<c>unity-AAAAMMJJ-HHMMSS.log</c>, un par session). Lecture seule.
    /// </summary>
    public static class LecteurJournal
    {
        public const string PrefixeSession = "session-";
        public const string PrefixeUnity = "unity-";
        private const string Pile = "    à ";
        private const string BlocDebut = "    ┌";
        private const string BlocLigne = "    │";

        private static readonly Regex Ligne = new(
            @"^(?<h>\d\d:\d\d:\d\d\.\d{3}) \| (?<niv>[A-Z]+) \| (?<cat>[a-z]+) \| (?<txt>.*?)(?: \| carte=(?<carte>\d+))?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Le dossier du journal pour un jeu (<paramref name="cheminJeu"/> = l'exe ou son dossier).</summary>
        public static string Dossier(string cheminJeu, ReglagesRapports r)
        {
            bool estExe = File.Exists(cheminJeu) || (!Directory.Exists(cheminJeu) && Path.HasExtension(cheminJeu));
            string racine = estExe ? Path.GetDirectoryName(cheminJeu) ?? cheminJeu : cheminJeu;
            return Path.Combine(racine, r.DossierJournal);
        }

        /// <summary>
        /// La session de ce lancement : celle du processus <paramref name="pid"/>, sinon la plus récente commencée après
        /// <paramref name="depuis"/> ; null si le jeu n'a rien écrit.
        /// </summary>
        public static SessionJeu? Trouver(string dossier, int pid, DateTime? depuis)
        {
            if (!Directory.Exists(dossier)) return null;
            var sessions = Directory.GetFiles(dossier, PrefixeSession + "*.json")
                .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
                .Take(20)
                .Select(f => Ouvrir(f))
                .Where(s => s != null)
                .Cast<SessionJeu>()
                .ToList();
            if (pid > 0 && sessions.FirstOrDefault(s => s.Processus == pid) is { } meme) return meme;
            return sessions.FirstOrDefault(s => depuis == null || (s.Debut is { } d && d >= depuis.Value));
        }

        /// <summary>La session la plus récente (pour le bouton « Signaler »).</summary>
        public static SessionJeu? Derniere(string dossier) => Trouver(dossier, 0, null);

        public static SessionJeu? Ouvrir(string cheminResume)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(cheminResume));
                string nom = Path.GetFileNameWithoutExtension(cheminResume);
                string dossier = Path.GetDirectoryName(cheminResume) ?? "";
                string unity = Path.Combine(dossier, PrefixeUnity + nom.Substring(PrefixeSession.Length) + ".log");
                return new SessionJeu
                {
                    Nom = nom,
                    CheminResume = cheminResume,
                    CheminLog = Path.Combine(dossier, nom + ".log"),
                    CheminUnity = File.Exists(unity) ? unity : null,
                    Resume = doc.RootElement.Clone(),
                };
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        public static LectureJournal Lire(SessionJeu? s, ReglagesRapports r)
        {
            if (s == null) return new LectureJournal();
            var lignes = Fin(s.CheminLog, r.OctetsMax);
            var unity = s.CheminUnity == null || r.LignesUnity == 0 ? new List<string>() : Fin(s.CheminUnity, r.OctetsMax);
            if (unity.Count > r.LignesUnity) unity = unity.GetRange(unity.Count - r.LignesUnity, r.LignesUnity);

            ErreurJournal? exception = null, erreur = null, gel = null;
            string derniere = "";
            for (int i = 0; i < lignes.Count; i++)
            {
                var m = Ligne.Match(lignes[i]);
                if (!m.Success) continue;
                derniere = m.Groups["h"].Value;
                string niv = m.Groups["niv"].Value, cat = m.Groups["cat"].Value, txt = m.Groups["txt"].Value;
                if (niv is "EXCEPTION" or "ERREUR" or "GEL")
                {
                    var (pile, messages) = Suite(lignes, i + 1);
                    var e = new ErreurJournal(derniere, niv, cat, txt, pile, messages);
                    // « … (x3 depuis 16:24:38) » : la même erreur, recomptée sans sa pile ; on garde celle qui a la pile.
                    if (niv == "EXCEPTION" && pile.Count == 0 && exception is { Pile.Count: > 0 } avant && SansCompte(avant.Texte) == SansCompte(txt))
                        exception = avant with { Heure = derniere };
                    else if (niv == "EXCEPTION") exception = e;
                    else if (niv == "ERREUR") erreur = e;
                    else gel = e;
                }
                else if (cat == "gel" && txt.StartsWith("fin du gel", StringComparison.Ordinal))
                {
                    gel = null;
                }
            }
            return new LectureJournal
            {
                Session = s,
                Lignes = lignes,
                LignesUnity = unity,
                DerniereException = exception,
                DerniereErreur = erreur,
                GelOuvert = gel,
                DerniereHeure = derniere,
            };
        }

        private static readonly Regex Compte = new(@" \(x\d+ depuis \d\d:\d\d:\d\d\)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string SansCompte(string texte) => Compte.Replace(texte ?? "", "");

        /// <summary>La pile (« à … ») et le bloc de messages (« ┌ … │ ») qui suivent une erreur.</summary>
        private static (List<string> Pile, List<string> Messages) Suite(List<string> lignes, int debut)
        {
            var pile = new List<string>();
            var messages = new List<string>();
            for (int j = debut; j < lignes.Count; j++)
            {
                string l = lignes[j];
                if (l.StartsWith(Pile, StringComparison.Ordinal)) pile.Add(l.Substring(Pile.Length).Trim());
                else if (l.StartsWith(BlocDebut, StringComparison.Ordinal) || l.StartsWith(BlocLigne, StringComparison.Ordinal)) messages.Add(l.Trim());
                else break;
            }
            return (pile, messages);
        }

        /// <summary>Les lignes d'un fichier (la fin seulement s'il dépasse <paramref name="octetsMax"/>), même en cours d'écriture.</summary>
        public static List<string> Fin(string chemin, long octetsMax)
        {
            var l = new List<string>();
            try
            {
                if (!File.Exists(chemin)) return l;
                using var f = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                bool coupe = f.Length > octetsMax;
                if (coupe) f.Seek(-octetsMax, SeekOrigin.End);
                using var lecteur = new StreamReader(f, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? ligne;
                bool premiere = true;
                while ((ligne = lecteur.ReadLine()) != null)
                {
                    if (premiere && coupe) { premiere = false; continue; } // ligne entamée par la coupe
                    premiere = false;
                    l.Add(ligne);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return l;
        }
    }
}

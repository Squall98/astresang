using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ModsDuJeu
{
    /// <summary>Une ligne d'une liste : un nom (ou un motif avec * et ?), une empreinte SHA-256 en option, un commentaire.</summary>
    public sealed record EntreeListe(string Nom, string Empreinte, string Commentaire);

    /// <summary>Un fichier vu par le launcher dans le dossier du jeu : son nom et, s'il l'a calculée, son empreinte.</summary>
    public sealed record FichierVu(string Nom, string Empreinte);

    /// <summary>Le verdict sur les mods du dossier : permis, ou les mods hors de la liste.</summary>
    public sealed record VerdictMods(bool Permis, IReadOnlyList<FichierVu> Inconnus);

    /// <summary>
    /// Les deux listes du contrôle du jeu (étape DP-30) : lues dans les réglages, remises en forme, comparées aux
    /// fichiers que le launcher trouve. Le serveur et le launcher (DL-12) jugent de la même façon : nom sans casse,
    /// sans « .dll » pour un mod ; « * » et « ? » pour un fichier interdit ; empreinte exigée seulement si la ligne
    /// en donne une.
    /// </summary>
    public sealed partial class ListesControle
    {
        public const int TopeLignes = 500;

        public IReadOnlyList<EntreeListe> ModsAutorises { get; }
        public IReadOnlyList<EntreeListe> FichiersInterdits { get; }

        /// <summary>
        /// L'empreinte des deux listes (16 caractères) : le launcher garde les listes tant qu'elle ne change pas.
        /// </summary>
        public string Revision { get; }

        public ListesControle(IReadOnlyList<EntreeListe> mods, IReadOnlyList<EntreeListe> interdits)
        {
            ModsAutorises = mods;
            FichiersInterdits = interdits;
            string texte = string.Join("\n", mods.Select(e => "m:" + e.Nom + ":" + e.Empreinte))
                         + "\n" + string.Join("\n", interdits.Select(e => "i:" + e.Nom + ":" + e.Empreinte));
            Revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texte)))[..16];
        }

        /// <summary>Les listes des réglages du serveur.</summary>
        public static ListesControle Actuelles() => Depuis(ReglagesServeur.Valeur(ReglagesMods.ModsAutorises),
                                                           ReglagesServeur.Valeur(ReglagesMods.FichiersInterdits));

        public static ListesControle Depuis(string mods, string interdits)
            => new(Lire(mods, true), Lire(interdits, false));

        [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,100}$")]
        private static partial Regex NomDeMod();

        [GeneratedRegex(@"^[A-Za-z0-9_.\-*? ]{1,120}$")]
        private static partial Regex MotifDeFichier();

        [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
        private static partial Regex Sha256();

        /// <summary>Les lignes valables d'une liste (les autres sont ignorées : le réglage, lui, les refuse).</summary>
        private static List<EntreeListe> Lire(string texte, bool estMod)
        {
            var r = new List<EntreeListe>();
            var vus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string brute in (texte ?? "").Replace("\r", "").Split('\n'))
            {
                var e = Ligne(brute, estMod);
                if (e == null || !vus.Add(e.Nom + ":" + e.Empreinte)) continue;
                r.Add(e);
                if (r.Count >= TopeLignes) break;
            }
            return r;
        }

        /// <summary>Une ligne : « nom », « nom:empreinte », « nom # commentaire ». Null : vide ou invalide.</summary>
        private static EntreeListe? Ligne(string brute, bool estMod)
        {
            string ligne = brute.Trim();
            string commentaire = "";
            int diese = ligne.IndexOf('#');
            if (diese >= 0)
            {
                commentaire = ligne[(diese + 1)..].Trim();
                ligne = ligne[..diese].Trim();
            }
            if (ligne.Length == 0) return null;
            string empreinte = "";
            int deuxPoints = ligne.LastIndexOf(':');
            if (deuxPoints >= 0)
            {
                empreinte = ligne[(deuxPoints + 1)..].Trim();
                ligne = ligne[..deuxPoints].Trim();
                if (!Sha256().IsMatch(empreinte)) return null;
                empreinte = empreinte.ToLowerInvariant();
            }
            if (estMod && ligne.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) ligne = ligne[..^4];
            if (!(estMod ? NomDeMod() : MotifDeFichier()).IsMatch(ligne) || (ligne.Trim('*', '?', '.', ' ').Length == 0 && empreinte.Length == 0)) return null;
            // « * » seul n'a de sens qu'avec une empreinte : ce fichier, quel que soit son nom.
            if (commentaire.Length > 120) commentaire = commentaire[..120];
            return new EntreeListe(ligne, empreinte, commentaire);
        }

        /// <summary>Remet la liste des mods en forme pour le réglage ; null si une ligne ne va pas.</summary>
        public static string? NormaliserMods(string texte) => Normaliser(texte, true);

        /// <summary>Remet la liste des fichiers interdits en forme pour le réglage ; null si une ligne ne va pas.</summary>
        public static string? NormaliserInterdits(string texte) => Normaliser(texte, false);

        private static string? Normaliser(string texte, bool estMod)
        {
            var lignes = new List<string>();
            foreach (string brute in (texte ?? "").Replace("\r", "").Split('\n'))
            {
                string sansComm = brute.Split('#')[0].Trim();
                if (sansComm.Length == 0 && brute.Trim().Length == 0) continue;
                if (sansComm.Length == 0) return null;   // un commentaire seul : on ne saurait pas à quoi il se rapporte
                var e = Ligne(brute, estMod);
                if (e == null) return null;
                lignes.Add(e.Nom + (e.Empreinte.Length > 0 ? ":" + e.Empreinte : "") + (e.Commentaire.Length > 0 ? " # " + e.Commentaire : ""));
            }
            if (lignes.Count > TopeLignes) return null;
            return string.Join("\n", lignes.Distinct(StringComparer.OrdinalIgnoreCase));
        }

        // ─── Juger ──────────────────────────────────────────────────────────────────────────

        /// <summary>Le nom d'un mod tel que la liste l'écrit : le nom du fichier, sans dossier ni « .dll ».</summary>
        public static string NomCourt(string fichier)
        {
            string n = (fichier ?? "").Replace('\\', '/');
            n = n[(n.LastIndexOf('/') + 1)..].Trim();
            return n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
        }

        /// <summary>Ce mod est-il dans la liste (et, si la ligne en donne une, avec cette empreinte) ?</summary>
        public bool ModAutorise(FichierVu mod)
        {
            string nom = NomCourt(mod.Nom);
            return ModsAutorises.Any(e => string.Equals(e.Nom, nom, StringComparison.OrdinalIgnoreCase)
                                          && (e.Empreinte.Length == 0 || string.Equals(e.Empreinte, mod.Empreinte, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Les mods du dossier qui ne sont pas dans la liste : un seul suffit pour refuser le lancement.</summary>
        public VerdictMods Juger(IEnumerable<FichierVu> mods)
        {
            var inconnus = mods.Where(m => !ModAutorise(m)).ToList();
            return new VerdictMods(inconnus.Count == 0, inconnus);
        }

        /// <summary>La ligne de la liste des interdits que ce fichier touche, ou null.</summary>
        public EntreeListe? Interdit(FichierVu fichier)
        {
            string nom = (fichier.Nom ?? "").Replace('\\', '/');
            nom = nom[(nom.LastIndexOf('/') + 1)..].Trim();
            foreach (var e in FichiersInterdits)
            {
                if (e.Empreinte.Length > 0 && string.Equals(e.Empreinte, fichier.Empreinte, StringComparison.OrdinalIgnoreCase)
                    && (e.Nom == "*" || Correspond(e.Nom, nom)))
                    return e;
                if (e.Empreinte.Length == 0 && Correspond(e.Nom, nom)) return e;
            }
            return null;
        }

        /// <summary>« * » = n'importe quelle suite, « ? » = un caractère ; sans casse, le nom entier.</summary>
        public static bool Correspond(string motif, string nom)
        {
            string regex = "^" + Regex.Escape(motif).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return Regex.IsMatch(nom, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Rapports
{
    /// <summary>Comment le jeu a fini, vu par le launcher : plantage ou non, lancement raté ou non (pour le retour arrière).</summary>
    public sealed record VerdictFin(bool Plantage, bool LancementRate, string Fin, string Motif)
    {
        public const string MotifNormale = "normale";
        public const string MotifSansJournal = "sans-journal";
        public const string MotifGel = "gel";
        public const string MotifException = "exception";
        public const string MotifFinAnormale = "fin-anormale";
    }

    /// <summary>
    /// La fiche « Plantage » (étape DL-15, cahier 5.9 et 11.3) : à la fermeture du jeu, le launcher lit le journal du
    /// client de cette copie et juge la fin. <b>Normale</b> (le joueur a fermé) : rien. <b>Anormale</b> (le processus est
    /// mort sans fermeture, le résumé dit « en cours » ou « anormale ») : une fiche part, avec pour type l'exception des
    /// dernières secondes et sa pile (le serveur nomme les fonctions par la carte du client), sinon « Gel » si le jeu
    /// était figé, sinon « FinAnormale ». Sans journal du tout et fermé vite : « SansJournal » (le mod n'a pas démarré).
    /// Le lancement est <b>raté</b> s'il finit mal avant l'étape <c>lancement.jalon_reussite</c> (l'écran de sélection).
    /// </summary>
    public static class FichePlantage
    {
        public const string TypeGel = "Gel";
        public const string TypeFinAnormale = "FinAnormale";
        public const string TypeSansJournal = "SansJournal";

        private static readonly Regex TypeException = new(
            @"(?<type>\b[A-Za-z_][\w.]*(?:Exception|Error))\b(?::\s*(?<msg>.*))?",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static VerdictFin Juger(LectureJournal l, TimeSpan duree, ReglagesRapports r)
        {
            if (l.Session == null)
            {
                bool rate = duree < r.SansJournal;
                return new VerdictFin(rate, rate, "anormale", VerdictFin.MotifSansJournal);
            }
            if (l.Session.Fin == "normale") return new VerdictFin(false, false, "normale", VerdictFin.MotifNormale);

            bool avantJalon = !l.Session.AAtteint(r.JalonReussite);
            if (l.GelOuvert != null) return new VerdictFin(true, avantJalon, "gel", VerdictFin.MotifGel);
            if (Recente(l.DerniereException, l.DerniereHeure, r.FenetreException) != null)
                return new VerdictFin(true, avantJalon, "exception", VerdictFin.MotifException);
            return new VerdictFin(true, avantJalon, "anormale", VerdictFin.MotifFinAnormale);
        }

        /// <summary>L'erreur si elle est arrivée dans la fenêtre <paramref name="fenetre"/> avant la dernière ligne du journal.</summary>
        public static ErreurJournal? Recente(ErreurJournal? e, string derniere, TimeSpan fenetre)
        {
            if (e == null) return null;
            if (!TimeSpan.TryParseExact(e.Heure, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out var h)
                || !TimeSpan.TryParseExact(derniere, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out var d)) return e;
            var ecart = d - h;
            if (ecart < TimeSpan.Zero) ecart += TimeSpan.FromDays(1); // passé minuit
            return ecart <= fenetre ? e : null;
        }

        /// <summary>
        /// Le corps de <c>v1/rapports/plantage</c> (sans le jeton, ajouté à l'envoi) : type, fonctions, message, fin, journal
        /// nettoyé (fin de la session + fin du journal Unity), résumé, versions, durée.
        /// </summary>
        public static Dictionary<string, object?> Corps(LectureJournal l, VerdictFin v, TimeSpan duree, ReglagesRapports r, TextesLanceur t,
                                                         NettoyageRapport n, string versionLauncher, string langue, DateTimeOffset maintenant)
        {
            string type, message = "";
            IReadOnlyList<string> fonctions = Array.Empty<string>();
            switch (v.Motif)
            {
                case VerdictFin.MotifGel:
                    type = TypeGel;
                    message = l.GelOuvert!.Texte;
                    break;
                case VerdictFin.MotifException:
                    var e = l.DerniereException!;
                    var m = TypeException.Match(e.Texte);
                    type = m.Success ? m.Groups["type"].Value : "Exception";
                    message = m.Success && m.Groups["msg"].Success ? LecteurJournal.SansCompte(m.Groups["msg"].Value) : LecteurJournal.SansCompte(e.Texte);
                    fonctions = e.Pile.Where(f => f != "---").Take(r.Fonctions).ToList();
                    break;
                case VerdictFin.MotifSansJournal:
                    type = TypeSansJournal;
                    message = t.T("rapports.journal.sans_journal", Math.Round(duree.TotalSeconds));
                    break;
                default:
                    type = TypeFinAnormale;
                    message = t.T("rapports.journal.fin_anormale", Heure(l.Session?.DernierSigneDeVie) ?? l.DerniereHeure);
                    break;
            }

            var corps = new Dictionary<string, object?>
            {
                ["type"] = type,
                ["fonctions"] = fonctions.Select(n.Nettoyer).ToList(),
                ["message"] = n.Nettoyer(message),
                ["fin"] = v.Fin,
                ["journal"] = Journal(l, r, t, n),
                ["lancementRate"] = v.LancementRate,
                ["dureeS"] = Math.Round(duree.TotalSeconds, 1),
                ["versionLauncher"] = versionLauncher,
                ["langue"] = langue,
                ["heureJeu"] = maintenant.ToString("O", CultureInfo.InvariantCulture),
            };
            if (l.Session != null)
            {
                corps["session"] = l.Session.Nom;
                corps["versionClient"] = l.Session.VersionClient;
                corps["versionMod"] = l.Session.VersionMod();
                corps["resume"] = l.Session.Resume;
            }
            return corps;
        }

        /// <summary>La fin du journal de la session puis la fin du journal Unity, nettoyées ligne par ligne.</summary>
        public static string Journal(LectureJournal l, ReglagesRapports r, TextesLanceur t, NettoyageRapport n)
        {
            var sb = new StringBuilder();
            int debut = Math.Max(0, l.Lignes.Count - r.LignesJournal);
            for (int i = debut; i < l.Lignes.Count; i++) sb.Append(n.Nettoyer(l.Lignes[i])).Append('\n');
            if (l.LignesUnity.Count > 0)
            {
                sb.Append(t.T("rapports.journal.unity", System.IO.Path.GetFileName(l.Session?.CheminUnity ?? ""))).Append('\n');
                foreach (string u in l.LignesUnity) sb.Append(n.Nettoyer(u)).Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        private static string? Heure(string? iso)
            => DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d.ToString("HH:mm:ss", CultureInfo.InvariantCulture) : null;
    }
}

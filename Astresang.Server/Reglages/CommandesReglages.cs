using Astresang.Launcher;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Network;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Les commandes du chat pour les réglages et le redémarrage, en attendant le panel
    /// (« Réglages du serveur » : l'administrateur seul [S5.28]).
    ///
    ///   .reglage                         l'essentiel : profil, changés, en attente de redémarrage
    ///   .reglage liste [module]          les réglages et leur valeur
    ///   .reglage &lt;clé&gt;                    le détail d'un réglage
    ///   .reglage &lt;clé&gt; &lt;valeur&gt;           le changer (« defaut » : valeur de départ)
    ///   .reglage historique [n]          les derniers changements, numérotés
    ///   .reglage annuler &lt;n°&gt;             défaire une ligne de l'historique
    ///   .reglage retour &lt;jj/mm[/aaaa]&gt; &lt;hh:mm&gt;  tout remettre comme à cet instant
    ///   .redemarrage &lt;minutes&gt; [motif]     planifier un redémarrage annoncé
    ///   .redemarrage annuler              l'annuler
    ///
    /// Les réponses sont en français : ce sont des outils du staff, pas des textes du jeu.
    /// </summary>
    public static class CommandesReglages
    {
        private static readonly HashSet<string> Mots = new(StringComparer.OrdinalIgnoreCase)
        {
            ".reglage", ".reglages", ".réglage", ".réglages", ".redemarrage", ".redémarrage", ".reboot",
        };

        /// <summary>Si la commande est une des nôtres.</summary>
        public static bool Connait(string commande) => Mots.Contains(commande);

        /// <summary>Traite la commande ; rend les lignes de réponse (une ligne d'information chacune).</summary>
        public static async Task TraiterAsync(NetworkStream stream, string commande, string reste, string qui)
        {
            var lignes = commande.StartsWith(".re", StringComparison.OrdinalIgnoreCase) && commande.Contains("marrage")
                         || commande.Equals(".reboot", StringComparison.OrdinalIgnoreCase)
                ? await RedemarrageAsync(reste, qui)
                : Reglage(reste, qui, ReglagesServeur.Actuel);
            foreach (string ligne in lignes)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(ligne)));
            }
        }

        // ─── .reglage ───────────────────────────────────────────────────────────────────────

        /// <summary>Le cœur de .reglage, sans réseau (testé tel quel).</summary>
        internal static List<string> Reglage(string reste, string qui, ServiceReglages s)
        {
            var mots = reste.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string premier = mots.Length > 0 ? mots[0] : "";
            string suite = mots.Length > 1 ? mots[1] : "";

            switch (premier.ToLowerInvariant())
            {
                case "":
                    return Resume(s);
                case "liste":
                case "list":
                    return Liste(s, suite);
                case "historique":
                case "histo":
                    return Historique(s, suite);
                case "annuler":
                    if (!long.TryParse(suite.TrimStart('n', '°', '#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                        return new() { "Usage : .reglage annuler <n° de la ligne> (voir .reglage historique)" };
                    return new() { Dit(s.Annuler(id, qui)) };
                case "retour":
                    if (!LireInstant(suite, out DateTime instant))
                        return new() { "Usage : .reglage retour <jj/mm[/aaaa]> <hh:mm> — par exemple .reglage retour 28/10 14:30" };
                    var faits = s.RevenirA(instant.ToUniversalTime(), qui);
                    if (faits.Count == 0) return new() { $"Rien à changer : les réglages sont déjà comme le {instant:dd/MM/yyyy HH:mm}." };
                    return faits.Select(Dit).Prepend($"Retour à l'état du {instant:dd/MM/yyyy HH:mm} :").ToList();
            }

            if (!s.Existe(premier))
                return new() { $"Aucun réglage « {premier} ». .reglage liste pour les voir." };

            if (suite.Length == 0) return Detail(s, s.Definition(premier));

            var resultat = suite.Equals("defaut", StringComparison.OrdinalIgnoreCase)
                           || suite.Equals("défaut", StringComparison.OrdinalIgnoreCase)
                ? s.RemettreParDefaut(premier, qui, "commande .reglage")
                : s.Changer(premier, suite, qui, "commande .reglage");
            return new() { Dit(resultat) };
        }

        private static List<string> Resume(ServiceReglages s)
        {
            var lignes = new List<string>
            {
                $"Profil : {ProfilServeur.Nom(s.Profil)}. {s.Catalogue.Count} réglages, " +
                $"{s.Catalogue.Count(r => s.EstChange(r.Cle))} changés." + (s.Garde ? "" : " (rien n'est gardé : pas de base)"),
            };
            var attente = s.EnAttenteDeRedemarrage();
            if (attente.Count > 0)
                lignes.Add("En attente d'un redémarrage : " + string.Join(", ", attente.Select(r => r.Cle)) + ".");
            var dangereux = s.Dangereux();
            if (dangereux.Count > 0)
                lignes.Add("Dangereux en production : " + string.Join(", ", dangereux.Select(d => $"{d.Reglage.Cle} = {d.Valeur}")) + ".");
            lignes.Add("Commandes : .reglage liste [module] | <clé> [valeur|defaut] | historique | annuler <n°> | retour <jj/mm> <hh:mm>");
            return lignes;
        }

        private static List<string> Liste(ServiceReglages s, string module)
        {
            var choisis = s.Catalogue
                .Where(r => module.Length == 0 || r.Module.StartsWith(module, StringComparison.OrdinalIgnoreCase)
                            || r.Cle.StartsWith(module, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Module, StringComparer.Ordinal).ThenBy(r => r.Cle, StringComparer.Ordinal)
                .ToList();
            if (choisis.Count == 0) return new() { $"Aucun réglage dans « {module} »." };
            return choisis.Select(r => Ligne(s, r)).ToList();
        }

        private static string Ligne(ServiceReglages s, Reglage r)
        {
            string valeur = s.ValeurEnregistree(r.Cle);
            var marques = new List<string>();
            if (s.EstChange(r.Cle)) marques.Add($"départ : {r.Defaut}");
            if (s.Valeur(r.Cle) != valeur) marques.Add($"au redémarrage (en ce moment : {s.Valeur(r.Cle)})");
            if (r.EstDangereux(valeur)) marques.Add("dangereux en production");
            if (!r.Branche) marques.Add("pas encore branché");
            return $"{r.Cle} = {valeur}" + (marques.Count > 0 ? "  [" + string.Join(" ; ", marques) + "]" : "");
        }

        private static List<string> Detail(ServiceReglages s, Reglage r)
        {
            var lignes = new List<string>
            {
                Ligne(s, r),
                $"{r.Libelle} (module {r.Module}, " +
                (r.PriseEffet == PriseEffet.Immediate ? "tout de suite" : "au redémarrage") + ")",
            };
            if (r.Type == TypeReglage.Choix) lignes.Add("Valeurs : " + string.Join(", ", r.Choix));
            if (r.Type == TypeReglage.Entier && (r.Min != long.MinValue || r.Max != long.MaxValue))
                lignes.Add($"De {r.Min.ToString(CultureInfo.InvariantCulture)} à {r.Max.ToString(CultureInfo.InvariantCulture)}.");
            if (!string.IsNullOrEmpty(r.PourquoiDangereux)) lignes.Add("Dangereux en production quand " + r.PourquoiDangereux + ".");
            foreach (var h in s.Historique(3, r.Cle)) lignes.Add(LigneHisto(h));
            return lignes;
        }

        private static List<string> Historique(ServiceReglages s, string combien)
        {
            int n = int.TryParse(combien, out int v) ? Math.Clamp(v, 1, 50) : 10;
            var lignes = s.Historique(n);
            if (lignes.Count == 0) return new() { "L'historique est vide." };
            return lignes.Select(LigneHisto).ToList();
        }

        internal static string LigneHisto(LigneHistorique h)
            => $"n°{h.Id} · {h.QuandUtc.ToLocalTime():dd/MM HH:mm} · {h.Cle} : {h.Avant ?? "(départ)"} -> {h.Apres ?? "(départ)"}" +
               $" · {h.Qui}" + (h.Motif.Length > 0 ? $" · {h.Motif}" : "");

        // « -> » et pas une flèche : la police du chat du jeu n'a pas le caractère « → » (vu en jeu).
        private static string Dit(ResultatChangement r)
        {
            if (!r.Ok) return $"Refusé{(r.Cle.Length > 0 ? $" ({r.Cle})" : "")} : {r.Erreur}.";
            if (r.IdHistorique == 0) return $"{r.Cle} : rien ne change.";
            return $"{r.Cle} : {r.Avant ?? "(départ)"} -> {r.Apres ?? "(départ)"} (ligne n°{r.IdHistorique})" +
                   (r.AuRedemarrage ? ", pris en compte au prochain redémarrage (.redemarrage <minutes>)." : ", appliqué.");
        }

        /// <summary>« 28/10 14:30 », « 28/10/2026 14:30 », heure de ce PC.</summary>
        internal static bool LireInstant(string texte, out DateTime instant)
        {
            string[] formats = { "d/M H:mm", "d/M/yyyy H:mm", "d/M/yy H:mm", "d/M H'h'mm", "d/M/yyyy H'h'mm" };
            if (DateTime.TryParseExact((texte ?? "").Trim(), formats, CultureInfo.InvariantCulture,
                                       DateTimeStyles.AssumeLocal, out instant))
            {
                instant = DateTime.SpecifyKind(instant, DateTimeKind.Local);
                return true;
            }
            return false;
        }

        // ─── .redemarrage ───────────────────────────────────────────────────────────────────

        private static async Task<List<string>> RedemarrageAsync(string reste, string qui)
        {
            var p = PlanificateurRedemarrage.Serveur;
            if (p == null) return new() { "Le redémarrage planifié n'est pas branché sur ce serveur." };

            var mots = reste.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string premier = mots.Length > 0 ? mots[0] : "";

            if (premier.Length == 0)
            {
                var attente = ReglagesServeur.Actuel.EnAttenteDeRedemarrage();
                return new()
                {
                    p.Reste is TimeSpan r
                        ? $"Redémarrage prévu dans {TextesReglages.Duree("fr", r)}, demandé par {p.Qui}" + (p.Motif.Length > 0 ? $" ({p.Motif})." : ".")
                        : "Aucun redémarrage prévu.",
                    attente.Count > 0 ? "Réglages qui l'attendent : " + string.Join(", ", attente.Select(a => a.Cle)) + "." : "Aucun réglage n'attend de redémarrage.",
                    "Usage : .redemarrage <minutes> [motif] | .redemarrage annuler",
                };
            }

            if (premier.Equals("annuler", StringComparison.OrdinalIgnoreCase) || premier.Equals("stop", StringComparison.OrdinalIgnoreCase))
                return new() { await p.AnnulerAsync(qui) ? "Redémarrage annulé, et annoncé." : "Aucun redémarrage à annuler." };

            if (!double.TryParse(premier.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes)
                || minutes < 0 || minutes > 24 * 60)
                return new() { "Usage : .redemarrage <minutes, de 0 à 1440> [motif] — par exemple .redemarrage 60 mise à jour" };

            string motif = mots.Length > 1 ? mots[1] : "";
            var dans = TimeSpan.FromMinutes(minutes);
            return new()
            {
                await p.PlanifierAsync(dans, qui, motif)
                    ? $"Redémarrage planifié dans {TextesReglages.Duree("fr", dans)}, annoncé aux joueurs."
                    : "Le redémarrage est déjà en cours.",
            };
        }
    }

    /// <summary>Dire une ligne à tous les personnages en jeu, chacun dans sa langue.</summary>
    public static class AnnonceJoueurs
    {
        public static async Task<int> ATousAsync(Func<string, string> texteSelonLangue)
        {
            int dits = 0;
            foreach (var session in SessionRegistry.InWorld())
            {
                try
                {
                    string texte = texteSelonLangue(session.State.Language);
                    await session.SendAsync(ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte)));
                    dits++;
                }
                catch (Exception ex)
                {
                    Program.LogDebug($"[Annonce] Pas pu dire à {session.Id} : {ex.Message}");
                }
            }
            return dits;
        }
    }
}

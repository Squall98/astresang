using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>Ce que donne la fin de saison (lu des réglages par le service ; fixé dans les tests).</summary>
    internal sealed record ParametresRecompense(int Objet, int ParPalier, bool Ornement, int DureeJours);

    /// <summary>
    /// Les saisons du Kolizéum et leurs récompenses (étape D1b-279). Sans réseau ni session : testé tel quel.
    /// </summary>
    /// <remarks>
    /// <b>Quelle saison.</b> Celle du calendrier du client (11 saisons, la dernière, 71, continue après sa fin :
    /// D1b-278). Une saison <b>close</b> (table <c>ArenaSeasons</c>) laisse la place à la suivante : quand la
    /// saison du calendrier est close, la saison du serveur est la plus haute close + 1, qui commence à la
    /// clôture et dure <c>ligues.duree_saison_jours</c> jours (supposé : le client ne connaît pas de saison
    /// après la 71 ; ce numéro ne voyage pas, le lty ne porte que la date de fin).
    ///
    /// <b>Quand une saison se clôt.</b> Par le staff (<c>.finsaison</c>, la « fin de saison forcée ») ; d'elle-même
    /// quand le calendrier du client passe à une autre saison (les saisons jouées laissées derrière) ; et une
    /// saison du serveur (après la 71) quand sa date de fin est passée. La dernière saison du client ne se clôt
    /// pas d'elle-même (sa fin est passée depuis le 06/10/2026 : la clore au démarrage surprendrait).
    ///
    /// <b>Ce que la clôture donne</b> (supposé, le client 3.6 n'a pas de table de récompenses d'arène) : à chaque
    /// personnage qui a joué la saison, selon la ligue de sa meilleure cote (tous modes) : des Kolizetons
    /// (objet 12736) au sac, <c>ParPalier</c> × le palier de la ligue (Bronze 1, Argent 2 … Légende), et
    /// l'ornement que le client attache à cette ligue. Une récompense par personnage et par saison (clé de
    /// la table <c>ArenaSeasonRewards</c>) : deux clôtures ne paient jamais deux fois.
    /// </remarks>
    internal static class SaisonsLigues
    {
        /// <summary>Le palier d'une ligue : 1 pour Bronze, 2 pour Argent… dans l'ordre des ornements du client.</summary>
        internal static int Palier(DonneesLigues donnees, DonneesLigues.Ligue ligue)
        {
            var ornements = donnees.Ligues.OrderBy(l => l.Min).Select(l => l.Ornement).Distinct().ToList();
            int i = ornements.IndexOf(ligue.Ornement);
            return i < 0 ? 1 : i + 1;
        }

        /// <summary>La saison du serveur à cette date (voir la remarque de la classe).</summary>
        internal static DonneesLigues.Saison? Effective(DonneesLigues donnees, IReadOnlyDictionary<int, long> closes,
                                                       DateTime maintenant, int dureeJours, int imposee = 0)
        {
            if (imposee > 0)
                return donnees.Saisons.FirstOrDefault(s => s.Id == imposee) ?? Synthese(imposee, closes, maintenant, dureeJours);
            var calendrier = donnees.SaisonA(maintenant);
            if (calendrier == null) return null;
            if (!closes.ContainsKey(calendrier.Id)) return calendrier;
            int suivante = Math.Max(calendrier.Id, closes.Keys.Max()) + 1;
            return Synthese(suivante, closes, maintenant, dureeJours);
        }

        private static DonneesLigues.Saison Synthese(int id, IReadOnlyDictionary<int, long> closes, DateTime maintenant, int dureeJours)
        {
            var debut = closes.TryGetValue(id - 1, out long q)
                ? DateTimeOffset.FromUnixTimeSeconds(q).UtcDateTime
                : maintenant;
            return new DonneesLigues.Saison(id, $"Saison {id}", debut, debut.AddDays(Math.Max(1, dureeJours)), 0);
        }

        /// <summary>Si la saison vient du client (sinon, c'est une saison du serveur).</summary>
        internal static bool DuClient(DonneesLigues donnees, int saison) => donnees.Saisons.Any(s => s.Id == saison);

        /// <summary>
        /// Les saisons à clore d'elles-mêmes à cette date : les saisons jouées qui ne sont plus la saison
        /// courante, et la saison courante du serveur si sa fin est passée.
        /// </summary>
        internal static List<int> AClore(DonneesLigues donnees, IReadOnlyDictionary<int, long> closes, IEnumerable<int> jouees,
                                         DonneesLigues.Saison? courante, DateTime maintenant)
        {
            var liste = new List<int>();
            foreach (int s in jouees)
            {
                if (closes.ContainsKey(s)) continue;
                if (courante != null && s == courante.Id)
                {
                    if (!DuClient(donnees, s) && maintenant >= courante.Fin) liste.Add(s);
                    continue;
                }
                if (courante != null && s < courante.Id) liste.Add(s);
            }
            return liste;
        }

        /// <summary>
        /// Clôt une saison : la marque close et écrit la récompense de chacun (à remettre). Rend les récompenses
        /// écrites ; vide si la saison l'était déjà.
        /// </summary>
        internal static List<MagasinLigues.RecompenseSaison> Clore(SqliteConnection connexion, DonneesLigues donnees, int saison,
            ParametresRecompense p, long maintenant, bool forcee)
        {
            MagasinLigues.Initialiser(connexion);
            var ecrites = new List<MagasinLigues.RecompenseSaison>();
            using var tx = connexion.BeginTransaction();
            if (!MagasinLigues.Clore(connexion, saison, maintenant, forcee, tx))
            {
                tx.Rollback();
                return ecrites;
            }
            foreach (var (personnage, meilleure) in MagasinLigues.MeilleuresDeLaSaison(connexion, saison, tx))
            {
                var ligue = donnees.LigueApres(null, meilleure);
                var r = new MagasinLigues.RecompenseSaison(personnage, saison, ligue.Id, p.Objet,
                    Math.Max(0, p.ParPalier) * Palier(donnees, ligue), p.Ornement ? ligue.Ornement : 0, 0);
                MagasinLigues.EcrireRecompense(connexion, r, tx);
                ecrites.Add(r);
            }
            tx.Commit();
            return ecrites;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Network;
using Astresang.World.Fights;

namespace Astresang.Server.Journaux.Combats
{
    /// <summary>
    /// Les commandes du staff pour les journaux de combat, en attendant le panel (cahier 5.4 :
    /// « garder ce combat » [S9.20]).
    ///
    ///   .garder                          le combat en cours (sinon le dernier) de son personnage
    ///   .garder &lt;n°&gt; [motif]              un combat par son numéro
    ///   .garder retirer &lt;n°&gt; [motif]      lui rendre sa durée normale
    ///   .combats                         les 10 derniers combats du serveur
    ///   .combats moi                     les 10 derniers de son personnage
    ///   .combats &lt;n°&gt;                    le résumé d'un combat
    ///   .combats purge                   lancer la purge maintenant (administrateur)
    ///
    /// Les réponses sont en français : ce sont des outils du staff, pas des textes du jeu.
    /// </summary>
    public static class CommandesCombats
    {
        private static readonly HashSet<string> Mots = new(StringComparer.OrdinalIgnoreCase)
        {
            ".garder", ".combats", ".combat",
        };

        public static bool Connait(string commande) => Mots.Contains(commande);

        public static async Task TraiterAsync(NetworkStream stream, string commande, string reste, long personnage, string qui)
        {
            List<string> lignes;
            var magasin = JournalCombats.Magasin;
            if (magasin == null)
            {
                lignes = new List<string> { "Les journaux de combat sont coupés (module.journalcombats.actif)." };
            }
            else
            {
                JournalCombats.Ecrivain?.Vider(TimeSpan.FromSeconds(10));
                lignes = commande.Equals(".garder", StringComparison.OrdinalIgnoreCase)
                    ? Garder(reste, personnage, qui, magasin, JournalCombats.CombatEnCoursDe)
                    : Combats(reste, personnage, magasin);
            }

            foreach (string ligne in lignes)
            {
                await Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                    ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(ligne)));
            }
        }

        // ─── .garder ────────────────────────────────────────────────────────────

        /// <summary>Le cœur de .garder, sans réseau (testé tel quel).</summary>
        internal static List<string> Garder(string reste, long personnage, string qui, MagasinCombats m,
                                            Func<long, long> combatEnCoursDe)
        {
            var mots = (reste ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).ToList();
            bool retirer = mots.Count > 0 && mots[0].Equals("retirer", StringComparison.OrdinalIgnoreCase);
            if (retirer) mots = (mots.Count > 1 ? mots[1] : "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).ToList();

            long numero;
            string motif;
            if (mots.Count > 0 && long.TryParse(mots[0].TrimStart('#', 'n', '°'), out numero))
            {
                motif = mots.Count > 1 ? mots[1] : "";
            }
            else if (retirer)
            {
                return new List<string> { "Écrire : .garder retirer <n°> [motif]" };
            }
            else
            {
                motif = string.Join(" ", mots);
                numero = combatEnCoursDe(personnage);
                if (numero == 0) numero = m.Derniers(personnage, 1).FirstOrDefault()?.Id ?? 0;
                if (numero == 0)
                    return new List<string> { "Aucun combat de ce personnage dans le journal. Écrire : .garder <n°> [motif]" };
            }

            var resultat = m.Garder(numero, !retirer, qui, motif);
            return resultat switch
            {
                ResultatGarde.Introuvable => new List<string> { $"Combat n°{numero} introuvable (ni dans la base, ni dans les archives)." },
                ResultatGarde.DejaGarde => new List<string> { $"Combat n°{numero} : déjà gardé." },
                ResultatGarde.PasGarde => new List<string> { $"Combat n°{numero} : il n'était pas gardé." },
                ResultatGarde.Retire => new List<string> { $"Combat n°{numero} : garde retirée, il suivra les durées normales." },
                _ => new List<string> { $"Combat n°{numero} gardé sans limite de durée." + (motif.Length > 0 ? $" Motif : {motif}" : "") },
            };
        }

        // ─── .combats ───────────────────────────────────────────────────────────

        internal static List<string> Combats(string reste, long personnage, MagasinCombats m)
        {
            string premier = Premier(reste);
            if (premier.Equals("purge", StringComparison.OrdinalIgnoreCase))
            {
                var b = m.Purger(ReglagesCombats.Actuelles());
                return new List<string>
                {
                    $"Purge : {b.Supprimes} effacé(s), {b.Archives} archivé(s), {b.ArchivesExpirees} archive(s) expirée(s), " +
                    $"{b.FichiersSupprimes} fichier(s) d'archive vidé(s) ; {b.Gardes} gardé(s) sans limite.",
                };
            }

            if (long.TryParse(premier.TrimStart('#', 'n', '°'), out long numero))
            {
                var r = m.Lire(numero);
                if (r == null) return new List<string> { $"Combat n°{numero} introuvable." };
                var lignes = new List<string> { Ligne(r) };
                lignes.Add($"   {r.Evenements} ligne(s) de journal" + (r.Archive != null ? $", rangé dans l'archive {r.Archive}" : "") +
                           $". Personnages : {(r.Personnages.Length > 0 ? r.Personnages : "aucun")}.");
                if (r.Garde) lignes.Add($"   Gardé par {r.GardePar}" + (r.GardeMotif != null ? $" : {r.GardeMotif}" : "") + ".");
                lignes.Add($"   En entier : outils\\lire_combat.py {numero}");
                return lignes;
            }

            bool moi = premier.Equals("moi", StringComparison.OrdinalIgnoreCase);
            var derniers = m.Derniers(moi ? personnage : 0, 10);
            if (derniers.Count == 0) return new List<string> { "Aucun combat dans le journal." };
            return derniers.Select(Ligne).ToList();
        }

        internal static string Ligne(ResumeCombat r)
        {
            string quand = r.Debut.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
            string genre = r.Genre switch
            {
                "defi" => "défi",
                "kolizeum" => "Kolizéum",
                "entrainement" => "entraînement",
                "arene_ames" => FightRules.AreneDAmes.Nombre,
                _ => "contre monstres",
            };
            string fin = r.Gagnant switch
            {
                "bleu" => "gagné par les bleus",
                "rouge" => "gagné par les rouges",
                JournalCombats.Annule => "annulé par le staff",
                _ => r.Fin == null ? "pas fini" : "fini",
            };
            return $"n°{r.Id} · {quand} · {genre} · {r.Rondes} ronde(s) · {fin}" + (r.Garde ? " · gardé" : "");
        }

        private static string Premier(string reste)
            => (reste ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    }
}

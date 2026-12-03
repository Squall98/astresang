using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les récompenses de la semaine des missions de guilde (étape D1b-282).
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>Guildatons</b> (objet 32441 du client, « Guildaton ») : une mission faite donne ses jetons (colonne <c>token</c>
    /// du client : 5 à 120 selon le grade) à chaque membre qui l'a fait avancer ou s'y est inscrit, s'il est dans la guilde
    /// depuis au moins 24 h ; plafond personnel de 250 par semaine. Ils se réclament la semaine d'après (bouton de la fenêtre
    /// des récompenses, <c>jfy</c>, ou <c>.missions recompenses</c>) et arrivent au sac.</item>
    /// <item><b>Reconnaissances de guilde</b> (objet 32442) : la somme des reconnaissances des jalons atteints dans la semaine
    /// (10 puis 1, 1, 1 au palier 1) est versée dans le coffre de la guilde, onglet 1, à la remise du mardi.</item>
    /// </list>
    /// Table des récompenses de jalon du client (<c>GuildMissionMilestoneRewards</c>) vide en 3.6.10.11 : rien d'autre n'est
    /// donné. Objets et nombres « supposés », tous réglables.
    /// </remarks>
    public static class RecompensesMissionsGuilde
    {
        public const int Guildaton = 32441, Reconnaissance = 32442;

        /// <summary>L'arrivée d'objets au sac (base, client) ; les tests la remplacent.</summary>
        internal static Func<long, IReadOnlyDictionary<int, int>, Task<bool>> AuSac { get; set; } = AuSacDuJoueurAsync;

        /// <summary>Depuis quand ce personnage est dans sa guilde (ms Unix ; 0 inconnu) ; les tests le remplacent.</summary>
        internal static Func<long, long> EntreDansLaGuilde { get; set; } = p => GuildStore.MemberOf(p)?.JoinedUtcMs ?? 0;

        // ─── Guildatons d'une mission faite ──────────────────────────────────────

        /// <summary>Les guildatons d'une mission faite, à ses participants (plafond de la semaine). Rend qui a reçu combien.</summary>
        internal static IReadOnlyDictionary<long, int> DonnerJetons(long guilde, string semaine, DonneesMissionsGuilde.Mission m)
        {
            var regles = ServiceMissionsGuilde.Regles();
            var recus = new Dictionary<long, int>();
            if (m.Jetons <= 0) return recus;
            long seuil = new DateTimeOffset(ServiceMissionsGuilde.Maintenant).ToUnixTimeMilliseconds() - regles.HeuresAvantGains * 3_600_000L;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var t = c.BeginTransaction();
                foreach (long p in MagasinMissionsGuilde.Participants(c, guilde, semaine, m.Id, t))
                {
                    if (GuildStore.MemberOf(p)?.GuildId != guilde) continue;
                    long depuis = EntreDansLaGuilde(p);
                    if (regles.HeuresAvantGains > 0 && depuis > seuil) { Console.WriteLine($"[Missions] Personnage {p} : dans la guilde depuis moins de {regles.HeuresAvantGains} h, pas de guildatons."); continue; }
                    if (!MagasinMissionsGuilde.MarquerPaye(c, guilde, semaine, m.Id, p, t)) continue;   // déjà payé pour cette mission
                    int plus = MagasinMissionsGuilde.AjouterJetons(c, guilde, semaine, p, m.Jetons, regles.PlafondGuildatons, t);
                    if (plus > 0) recus[p] = plus;
                }
                t.Commit();
            }
            foreach (var (p, n) in recus)
                Console.WriteLine($"[Missions] Guilde {guilde} : +{n} guildaton(s) pour le personnage {p} (mission {m.Id} « {m.Nom} »), à réclamer la semaine prochaine.");
            return recus;
        }

        /// <summary>Les guildatons de ce personnage cette semaine (activité personnelle de la jauge).</summary>
        public static int JetonsDeLaSemaine(long guilde, string semaine, long personnage)
        {
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                return MagasinMissionsGuilde.Jetons(c, guilde, semaine, personnage);
            }
        }

        // ─── Le versement du mardi ───────────────────────────────────────────────

        /// <summary>Ce qu'une semaine a versé.</summary>
        public sealed record Versement(long Guilde, string Semaine, long Reconnaissances, int Onglet);

        /// <summary>
        /// Verse les récompenses d'une semaine finie (une seule fois) : les reconnaissances de ses jalons dans le coffre de la
        /// guilde. Null si elle l'était déjà ou si c'est coupé.
        /// </summary>
        public static Versement? VerserSemaine(long guilde, string semaine)
        {
            var regles = ServiceMissionsGuilde.Regles();
            if (!regles.RecompensesAuCoffre) return null;
            int onglet = Math.Max(1, regles.OngletCoffre);
            string connexion = GuildStore.ConnectionStringOverride ?? DatabaseManager.WorldConnectionString;
            CoffreGuilde.StockCoffreGuilde.Creer(connexion);   // les tables du coffre (D1b-17), si la base est neuve
            long uid = NouvelUid();
            long reco;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                using var t = c.BeginTransaction();
                reco = MagasinMissionsGuilde.ReconnaissancesDeLaSemaine(c, guilde, semaine, t);
                if (!MagasinMissionsGuilde.NoterVersement(c, guilde, semaine, reco, onglet, ServiceMissionsGuilde.Maintenant, t)) return null;
                if (reco > 0)
                    MagasinMissionsGuilde.VerserAuCoffre(c, guilde, onglet, regles.ObjetReconnaissance, (int)Math.Min(int.MaxValue, reco),
                                                         "Missions de guilde", uid, ServiceMissionsGuilde.Maintenant, t);
                t.Commit();
            }
            Console.WriteLine($"[Missions] Guilde {guilde} : récompenses de la semaine du {semaine} versées : {reco} reconnaissance(s) " +
                              $"(objet {regles.ObjetReconnaissance}) au coffre, onglet {onglet}.");
            return new Versement(guilde, semaine, reco, onglet);
        }

        /// <summary>Le donneur d'uid (les tests le remplacent : pas de base d'objets).</summary>
        internal static Func<long> NouvelUid { get; set; } = DatabaseManager.NextItemUid;

        // ─── Réclamer ses guildatons ─────────────────────────────────────────────

        /// <summary>Les guildatons des semaines finies, pas encore remis à ce personnage.</summary>
        public static int ARemettre(long personnage)
        {
            string cle = SemaineMissions.Cle(ServiceMissionsGuilde.Maintenant, ServiceMissionsGuilde.Regles().MardiHeure);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                return MagasinMissionsGuilde.JetonsARemettre(c, personnage, cle).Sum(x => x.Jetons);
            }
        }

        /// <summary>
        /// Remet au sac les guildatons des semaines finies (bouton <c>jfy</c> ou <c>.missions recompenses</c>). Rend le nombre
        /// remis (0 : rien à réclamer).
        /// </summary>
        public static async Task<int> ReclamerAsync(long personnage)
        {
            var regles = ServiceMissionsGuilde.Regles();
            string cle = SemaineMissions.Cle(ServiceMissionsGuilde.Maintenant, regles.MardiHeure);
            List<(long Guilde, string Semaine, int Jetons)> dus;
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                dus = MagasinMissionsGuilde.JetonsARemettre(c, personnage, cle);
                if (dus.Count == 0) return 0;
                using var t = c.BeginTransaction();
                foreach (var d in dus) MagasinMissionsGuilde.MarquerRemis(c, d.Guilde, d.Semaine, personnage, t);
                t.Commit();
            }
            int total = dus.Sum(x => x.Jetons);
            bool ok;
            try { ok = await AuSac(personnage, new Dictionary<int, int> { [regles.ObjetGuildaton] = total }); }
            catch (Exception e) { Console.WriteLine($"[Missions] Guildatons du personnage {personnage} : {e.Message}"); ok = false; }
            if (!ok)
            {
                // Rien n'est perdu : on rend la ligne « à remettre ».
                lock (MagasinMissionsGuilde.Verrou)
                {
                    using var c = MagasinMissionsGuilde.Ouvrir();
                    foreach (var d in dus)
                    {
                        var cmd = c.CreateCommand();
                        cmd.CommandText = "UPDATE GuildeMissionsMembres SET Remis = 0 WHERE Guilde = $g AND Semaine = $s AND Personnage = $p;";
                        cmd.Parameters.AddWithValue("$g", d.Guilde);
                        cmd.Parameters.AddWithValue("$s", d.Semaine);
                        cmd.Parameters.AddWithValue("$p", personnage);
                        cmd.ExecuteNonQuery();
                    }
                }
                return 0;
            }
            Succes.ServiceSucces.Signaler(Astresang.World.Achievements.AchievementCounters.GuildTokens, personnage);   // D1b-297 : succès NT
            Console.WriteLine($"[Missions] Personnage {personnage} : {total} guildaton(s) (objet {regles.ObjetGuildaton}) remis au sac " +
                              $"(semaine(s) {string.Join(", ", dus.Select(x => x.Semaine))}).");
            return total;
        }

        /// <summary>Au sac du joueur : en base, et au client s'il est connecté (comme un butin de percepteur).</summary>
        private static async Task<bool> AuSacDuJoueurAsync(long personnage, IReadOnlyDictionary<int, int> objets)
        {
            var arrives = DatabaseManager.AddItemsToInventory(personnage, objets.ToDictionary(x => x.Key, x => x.Value));
            var s = SessionRegistry.FindByCharacter(personnage);
            if (s == null) return true;
            if (SessionContext.State.CharacterId == personnage) GameState.SetInventory(DatabaseManager.LoadInventory(personnage));
            foreach (var message in Objets.PilesAffichees.Suivre(arrives)) await s.SendAsync(message);
            return true;
        }
    }
}

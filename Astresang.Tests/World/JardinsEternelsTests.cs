using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.RaidsGuilde;
using Astresang.Server.Ajouts.Succes;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.World.Achievements;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Le raid de guilde des Jardins éternels (étape D1b-307) : gardiens et boss posés, barème,
    /// ordre, PV partagés, fin ; et le chemin des succès 9044 et 9045.
    /// </summary>
    public class JardinsEternelsTests
    {
        private static JardinsEternels.Reglage Reglage()
            => JardinsEternels.Lire(Astresang.Launcher.Paths.ContentFile(JardinsEternels.Fichier));

        private static RaidInstance Raid(int raidId = Raids.EternalGardens)
            => new RaidInstance(1, raidId, 10, 7001, DateTimeOffset.UtcNow, TimeSpan.FromHours(2));

        [Fact]
        public void Le_fichier_pose_les_six_monstres_des_succes_9044_et_9045()
        {
            var r = Reglage();
            Assert.True(r.Actif);
            Assert.Equal(new[] { 8316, 8317, 8318, 8319 }, r.Gardiens.Select(g => g.Monstre).OrderBy(x => x));
            Assert.Equal(new[] { 8278, 8279 }, r.Boss.Select(b => b.Monstre).OrderBy(x => x));
            Assert.Equal(50000 - 4 * 2000, r.Toutes.Sum(e => e.Points) + r.CouloirPoints);   // énigmes non codées

            // Les monstres sont ceux que demandent les objectifs « Ef » des deux succès du client.
            string chemin = Path.Combine(Astresang.Launcher.Paths.Root, "datos", "achievements_3.6.10.10.json");
            if (!File.Exists(chemin)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var objectifs = doc.RootElement.GetProperty("objectives");
            List<int> Ef(int succes) => doc.RootElement.GetProperty("achievements").GetProperty(succes.ToString())
                .GetProperty("objectives").EnumerateArray()
                .Select(o => objectifs.GetProperty(o.GetInt32().ToString()).GetProperty("criterion").GetString()!)
                .Where(c => c.StartsWith("(Ef>")).Select(c => int.Parse(c.Substring(4, c.IndexOf(',') - 4)))
                .OrderBy(x => x).ToList();
            Assert.Equal(r.Boss.Select(b => b.Monstre).OrderBy(x => x), Ef(9044));
            Assert.Equal(r.Gardiens.Select(g => g.Monstre).OrderBy(x => x), Ef(9045));
        }

        [Fact]
        public void Les_cartes_sont_celles_du_sanctuaire_et_on_entre_par_l_entree()
        {
            var jardins = Raids.Of(Raids.EternalGardens);
            Assert.Equal(238296325, GuildRaidManager.EntryMapOf(jardins));
            if (!File.Exists(Astresang.Launcher.Paths.WorldDb)) return;

            Assert.Equal(1130, DatabaseManager.SubAreaOfMap(GuildRaidManager.EntryMapOf(jardins)));
            var r = Reglage();
            foreach (var e in r.Toutes)
                Assert.Equal(e.SousZone, DatabaseManager.SubAreaOfMap(e.Carte));
            foreach (long c in r.CartesCouloir)
                Assert.Equal(Raids.EternalGardens, Raids.BySubArea(DatabaseManager.SubAreaOfMap(c))?.Id);
        }

        [Fact]
        public void Poser_ce_qui_manque_pose_chacun_une_seule_fois()
        {
            var r = Reglage();
            var poses = new HashSet<(long, int)>();
            int n = JardinsEternels.PoserCeQuiManque(r, (c, m) => poses.Contains((c, m)),
                (c, membres) => poses.Add((c, membres[0].Monstre)));
            Assert.Equal(6, n);
            Assert.Equal(0, JardinsEternels.PoserCeQuiManque(r, (c, m) => poses.Contains((c, m)), (c, m) => true));
            Assert.Equal(0, JardinsEternels.PoserCeQuiManque(r with { Actif = false }, (c, m) => false, (c, m) => true));
        }

        [Fact]
        public void Un_raid_complet_dans_l_ordre_fait_42000_points_et_finit()
        {
            var r = Reglage();
            var raid = Raid();
            foreach (var g in r.Gardiens)
            {
                var i = JardinsEternels.ApresCombat(r, raid, g.Carte, new[] { g.Monstre }, true, 4);
                Assert.Equal(5000, i.Points);
                Assert.False(i.Fini);
            }
            // Le même gardien battu une deuxième fois ne rapporte plus rien.
            Assert.Equal(0, JardinsEternels.ApresCombat(r, raid, r.Gardiens[0].Carte, new[] { r.Gardiens[0].Monstre }, true, 4).Points);

            long couloir = r.CartesCouloir[0];
            for (int k = 1; k < r.CouloirVictoires; k++)
                Assert.Equal(0, JardinsEternels.ApresCombat(r, raid, couloir, new[] { 8285, 8286 }, true, 4).Points);
            Assert.Equal(2000, JardinsEternels.ApresCombat(r, raid, couloir, new[] { 8287 }, true, 4).Points);

            var reine = JardinsEternels.ApresCombat(r, raid, r.Boss[0].Carte, new[] { r.Boss[0].Monstre }, true, 8);
            Assert.Equal(10000, reine.Points);
            Assert.False(reine.Fini);
            var princesse = JardinsEternels.ApresCombat(r, raid, r.Boss[1].Carte, new[] { r.Boss[1].Monstre }, true, 8);
            Assert.True(princesse.Fini);
            Assert.Equal(42000, raid.Score);
        }

        [Fact]
        public void Avec_l_ordre_impose_un_boss_trop_tot_ne_compte_pas()
        {
            var r = Reglage();
            var raid = Raid();
            var i = JardinsEternels.ApresCombat(r, raid, r.Boss[0].Carte, new[] { r.Boss[0].Monstre }, true, 4);
            Assert.Equal(0, i.Points);
            Assert.Equal(0, JardinsEternels.ApresCombat(r, raid, r.CartesCouloir[0], new[] { 8285 }, true, 4).Points);
            Assert.Equal(0, raid.Get(JardinsEternels.CouloirCompte));

            // Ordre libre : le boss compte tout de suite.
            var libre = Raid();
            Assert.Equal(10000, JardinsEternels.ApresCombat(r with { OrdreImpose = false }, libre, r.Boss[0].Carte,
                new[] { r.Boss[0].Monstre }, true, 4).Points);
        }

        [Fact]
        public void Les_pv_partages_a_zero_remettent_le_score_a_zero_et_finissent()
        {
            var r = Reglage();
            var raid = Raid();
            JardinsEternels.ApresCombat(r, raid, r.Gardiens[0].Carte, new[] { r.Gardiens[0].Monstre }, true, 4);
            Assert.Equal(5000, raid.Score);

            for (int k = 0; k < 4; k++)
                Assert.False(JardinsEternels.ApresCombat(r, raid, r.Gardiens[1].Carte, new[] { r.Gardiens[1].Monstre }, false, 4).Fini);
            Assert.Equal(4, JardinsEternels.PvRestants(r, raid));
            var fin = JardinsEternels.ApresCombat(r, raid, r.Gardiens[1].Carte, new[] { r.Gardiens[1].Monstre }, false, 4);
            Assert.True(fin.Fini);
            Assert.True(fin.Echec);
            Assert.Equal(0, raid.Score);
        }

        [Fact]
        public void Hors_des_jardins_rien_ne_bouge()
        {
            var r = Reglage();
            var sima = Raid(Raids.Gigalodon);
            var i = JardinsEternels.ApresCombat(r, sima, r.Gardiens[0].Carte, new[] { r.Gardiens[0].Monstre }, true, 4);
            Assert.Equal(0, i.Points);
            Assert.Equal(0, sima.Score);
            Assert.Equal(0, JardinsEternels.ApresCombat(r, null!, 0, new[] { 8278 }, true, 4).Points);
        }

        /// <summary>Une victoire avec un défi réussi contre la Reine donne le « Ef 8278 » que lit le succès 9044.</summary>
        [Fact]
        public void Une_victoire_avec_defi_compte_pour_les_succes()
        {
            var ajouts = ComptageCombat.Compter(new VictoireSucces(new[] { 8278, 8316 }, new[] { 1 }, false, 1800, 200, 0, 0));
            Assert.Equal(1, ajouts[(AchievementCounters.ChallengeAgainst, 8278)]);
            Assert.Equal(1, ajouts[(AchievementCounters.ChallengeAgainst, 8316)]);
        }
    }
}

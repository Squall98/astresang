using System.IO;
using System.Linq;
using Astresang.Server.Journaux.Combats;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-309 : les règles de boss que le joueur du banc respecte (datos/banc-monstres.json). S'écarter de ce
    /// qui tue en mourant ou au contact (Dremoan et ses Germes, Chazino), ne tuer qu'au contact du boss, ne frapper le
    /// boss que s'il porte l'état demandé.
    /// </summary>
    public class BancReglesDesBossTests
    {
        private static Fighter Monstre(long id, int monstre, int cell) => new()
        {
            Id = id, TeamId = 1, CellId = cell, MonsterId = monstre, MaxHP = 1000, CurrentHP = 1000,
            IsMonster = true,
        };

        private static Fighter Joueur(int cell) => new() { Id = 10, TeamId = 0, CellId = cell, MaxHP = 1000, CurrentHP = 1000 };

        private static int ADistance(int depuis, int distance)
            => Enumerable.Range(0, MapGeometry.MaxCells).First(c => MapGeometry.Distance(depuis, c) == distance);

        [Fact]
        public void Les_regles_se_lisent_et_comptent()
        {
            var plans = BancRejeu.LireManoeuvres(
                "{ \"2908\": { \"geste\": \"regles\", \"eloigner\": [2908, 2971], \"distance\": 4 }," +
                "  \"2911\": { \"geste\": \"regles\", \"etatJoueur\": 241 }," +
                "  \"226\": { \"geste\": \"epargner\", \"epargner\": [2815] } }");
            Assert.Equal(new[] { 2908, 2971 }, plans[2908].Eloigner);
            Assert.Equal(4, plans[2908].Distance);
            Assert.True(BancRejeu.AdesRegles(plans[2908]));
            // Un état donné au joueur seul ne change pas son tour.
            Assert.Equal(241, plans[2911].EtatJoueur);
            Assert.False(BancRejeu.AdesRegles(plans[2911]));
            Assert.False(BancRejeu.AdesRegles(plans[226]));
        }

        [Fact]
        public void Le_fichier_du_banc_se_lit()
        {
            string fichier = Path.Combine(TrouverLaRacine(), "datos", "banc-monstres.json");
            var plans = BancRejeu.LireManoeuvres(File.ReadAllText(fichier));
            Assert.True(BancRejeu.AdesRegles(plans[2908]));
            Assert.True(BancRejeu.AdesRegles(plans[4362]));
            Assert.Equal(6158, plans[8037].EtatJoueur);
        }

        [Fact]
        public void Pres_de_ce_qui_explose_la_case_n_est_pas_sure_et_le_monstre_ne_se_frappe_pas()
        {
            var plan = BancRejeu.LireManoeuvres("{ \"2908\": { \"geste\": \"regles\", \"eloigner\": [2971], \"distance\": 4 } }")[2908];
            var germe = Monstre(-2, 2971, 300);
            var autre = Monstre(-3, 2858, ADistance(300, 1));
            Assert.False(BancRejeu.CaseSure(plan, ADistance(300, 3), new[] { germe, autre }));
            Assert.True(BancRejeu.CaseSure(plan, ADistance(300, 4), new[] { germe, autre }));

            Assert.False(BancRejeu.PeutFrapper(plan, germe, Joueur(ADistance(300, 2)), null));
            Assert.True(BancRejeu.PeutFrapper(plan, germe, Joueur(ADistance(300, 4)), null));
            // Ce qui n'est pas à éloigner se frappe de près.
            Assert.True(BancRejeu.PeutFrapper(plan, autre, Joueur(ADistance(300, 2)), null));
        }

        [Fact]
        public void L_invocation_ne_se_tue_que_collee_au_boss()
        {
            var plan = BancRejeu.LireManoeuvres("{ \"4266\": { \"geste\": \"regles\", \"tuerPres\": [4267] } }")[4266];
            var boss = Monstre(-1, 4266, 300);
            var colle = Monstre(-2, 4267, MapGeometry.GetNeighbors(300).First());
            var loin = Monstre(-3, 4267, ADistance(300, 3));
            Assert.True(BancRejeu.PeutFrapper(plan, colle, Joueur(100), boss));
            Assert.False(BancRejeu.PeutFrapper(plan, loin, Joueur(100), boss));
        }

        [Fact]
        public void Le_boss_ne_se_frappe_que_sous_l_etat_demande()
        {
            var plan = BancRejeu.LireManoeuvres("{ \"5100\": { \"geste\": \"regles\", \"sortsAvant\": [9348], \"etatBoss\": 571 } }")[5100];
            var boss = Monstre(-1, 5100, 300);
            Assert.False(BancRejeu.PeutFrapper(plan, boss, Joueur(100), boss));
            boss.Buffs.PonerEstado(571);
            Assert.True(BancRejeu.PeutFrapper(plan, boss, Joueur(100), boss));
        }

        private static string TrouverLaRacine()
        {
            var dossier = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (dossier != null && !File.Exists(Path.Combine(dossier.FullName, "datos", "banc-monstres.json")))
                dossier = dossier.Parent;
            return dossier?.FullName ?? throw new DirectoryNotFoundException("datos/banc-monstres.json");
        }
    }
}

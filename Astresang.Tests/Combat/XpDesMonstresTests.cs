using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Ajouts.CombatsGroupe;
using Astresang.Server.Handlers;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;
using G = Astresang.Server.Ajouts.Combat.XpDesMonstres.Grade;
using A = Astresang.Server.Ajouts.Combat.XpDesMonstres.Ancien;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-261e (DV.193) : l'XP d'un grade que le client 3.6 met à 0. Incarnam : les monstres célestes de
    /// la sous-zone 536 (carte 241439749) ne donnaient aucune XP.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class XpDesMonstresTests : IDisposable
    {
        private const int JaleCeleste = 2781, PiouCeleste = 2785, BebeJaleCeleste = 8017;
        private const int ChaferNovice = 4046, Bouftou = 101, BouleSoufree = 2692;

        public XpDesMonstresTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly),
                                                          null, Profil.Developpement));
            XpDesMonstres.Remplacer(null);
            MobSpawnManager.EnsureMonsterData();
        }

        public void Dispose()
        {
            ReglagesServeur.Remplacer(null);
            XpDesMonstres.Remplacer(null);
        }

        private static Astresang.World.Fights.Fighter Monstre(int id, int grade)
        {
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (id, grade) });
            Assert.NotNull(groupe);
            return FightHandler.BuildMonsterFighter(groupe!.Members[0], -1, 300);
        }

        [Fact]
        public void Un_combat_gagne_a_Incarnam_donne_de_l_xp()
        {
            // Le premier groupe de la carte 241439749 (sous-zone 536), tel que la base le pose.
            var groupe = MobSpawnManager.ComposeOffMap(new[]
            {
                (JaleCeleste, 1), (BebeJaleCeleste, 3), (BebeJaleCeleste, 2), (JaleCeleste, 4),
                (PiouCeleste, 3), (BebeJaleCeleste, 2), (PiouCeleste, 0),
            })!;
            var monstres = groupe.Members.Select(m => FightHandler.BuildMonsterFighter(m, -1, 300)).ToList();

            Assert.All(monstres, m => Assert.True(m.XpReward > 0, $"{m.MonsterId} : {m.XpReward}"));
            long xp = monstres.Sum(m => CombatsGroupe.XpDeBase(m.XpReward, 1.0));
            Assert.Equal(20 * 2 + 15 * 2 + 18 * 3, xp);
        }

        [Fact]
        public void Les_celestes_prennent_l_xp_du_2_69_ou_la_mediane_de_leur_race()
        {
            Assert.Equal(new XpDesMonstres.Remplacement(1, 20, "2.69"), XpDesMonstres.Prevu(JaleCeleste, 0));
            Assert.Equal(new XpDesMonstres.Remplacement(1, 15, "2.69"), XpDesMonstres.Prevu(PiouCeleste, 0));
            // 8017 n'existe pas dans le 2.69 : la médiane de sa race (138) au niveau 1, entre 15 et 20.
            Assert.Equal(new XpDesMonstres.Remplacement(1, 18, "race"), XpDesMonstres.Prevu(BebeJaleCeleste, 0));
        }

        [Theory]
        [InlineData(ChaferNovice, 0, 110)]
        [InlineData(Bouftou, 0, 3168)]
        public void Un_monstre_qui_a_deja_une_xp_garde_la_sienne(int id, int grade, int xp)
        {
            Assert.Equal(xp, DatabaseManager.GetMonsterGradeStats(id, grade)!.GradeXp);
            Assert.Equal(xp, Monstre(id, grade).XpReward);
            Assert.Null(XpDesMonstres.Prevu(id, grade));
        }

        [Fact]
        public void Reglage_coupe_le_client_fait_foi()
        {
            ReglagesServeur.Actuel.Changer(XpDesMonstres.Cle, "false", "test");
            Assert.Equal(0, Monstre(JaleCeleste, 0).XpReward);
            ReglagesServeur.Actuel.Changer(XpDesMonstres.Cle, "true", "test");
            Assert.Equal(20, Monstre(JaleCeleste, 0).XpReward);
        }

        [Fact]
        public void Au_dela_du_niveau_maximum_le_zero_reste()
        {
            // La Boule soufrée (niveau 180) avait 41 400 XP dans le 2.69 ; au départ (20) elle reste à 0.
            Assert.Equal(41400, XpDesMonstres.Prevu(BouleSoufree, 0)!.Xp);
            Assert.Equal(0, Monstre(BouleSoufree, 0).XpReward);
            ReglagesServeur.Actuel.Changer(XpDesMonstres.CleNiveauMax, "200", "test");
            Assert.Equal(41400, Monstre(BouleSoufree, 0).XpReward);
        }

        [Fact]
        public void Le_calcul_suit_l_ordre_2_69_race_niveau_sans_boss_ni_essai()
        {
            var grades = new List<G>
            {
                new(1, 0, 5, 100, 7, false, false), new(2, 0, 5, 140, 7, false, false), new(3, 0, 5, 300, 9, false, false),
                new(10, 0, 5, 0, 7, false, false),   // même race : médiane de 100 et 140
                new(11, 0, 5, 0, 8, false, false),   // race sans XP : médiane du niveau (100, 140, 300)
                new(12, 0, 5, 0, 8, false, true),    // de quête, race sans XP : rien
                new(13, 0, 5, 0, 7, true, false),    // boss : rien
                new(14, 0, 5, 0, -1, false, false),  // sans race (essai) : rien
                new(15, 0, 5, 0, 9, false, true),    // dans le 2.69 : la sienne
                new(16, 0, 6, 0, 7, false, false),   // dans le 2.69 mais à un autre niveau : rien (niveau 6 sans XP)
            };
            var anciens = new[] { new A(15, 0, 5, 42), new A(16, 0, 4, 99) };

            var t = XpDesMonstres.Construire(grades, anciens);

            Assert.Equal(new XpDesMonstres.Remplacement(5, 120, "race"), t[(10, 0)]);
            Assert.Equal(new XpDesMonstres.Remplacement(5, 140, "niveau"), t[(11, 0)]);
            Assert.Equal(new XpDesMonstres.Remplacement(5, 42, "2.69"), t[(15, 0)]);
            Assert.False(t.ContainsKey((12, 0)));
            Assert.False(t.ContainsKey((13, 0)));
            Assert.False(t.ContainsKey((14, 0)));
            Assert.False(t.ContainsKey((16, 0)));
            Assert.False(t.ContainsKey((1, 0)));
        }

        [Fact]
        public void La_mediane_arrondit_au_dessus_entre_deux()
        {
            Assert.Equal(18, XpDesMonstres.Mediane(new[] { 20, 15 }));
            Assert.Equal(70, XpDesMonstres.Mediane(new[] { 200, 70, 50 }));
            Assert.Equal(0, XpDesMonstres.Mediane(Array.Empty<int>()));
        }
    }
}

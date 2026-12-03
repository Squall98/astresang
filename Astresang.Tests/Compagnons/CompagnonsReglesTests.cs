using System.Linq;
using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Xunit;
using C = Astresang.Server.Ajouts.Compagnons.Compagnons;

namespace Astresang.Tests.Compagnons
{
    /// <summary>Étape D1b-290 : interdits, mort avec le maître, entrée en cours de placement, récompenses.</summary>
    [Collection("Percepteurs")]   // mêmes états partagés que CompagnonsTests
    public sealed class CompagnonsReglesTests
    {
        private const long Maitre = 77;
        private const long Autre = 78;
        private const int Arpagone = 1;

        private static FightInstance Combat(long id, FightRules? regles = null)
        {
            var f = new FightInstance(id, 1000) { Reglas = regles ?? FightRules.ContraMonstruos };
            f.AddPlayer(new Fighter { Id = Maitre, Name = "Maitre", Level = 150, Initiative = 500, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CellId = 100 });
            f.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = 31, Initiative = 10, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CellId = 300 });
            return f;
        }

        [Fact]
        public void Les_compagnons_ne_vont_qu_aux_combats_contre_les_monstres()
        {
            Assert.Null(C.RaisonDuRefus(FightRules.ContraMonstruos, 1000));
            Assert.Null(C.RaisonDuRefus(FightRules.AreneDAmes, 1000));
            Assert.Null(C.RaisonDuRefus(FightRules.Entrenamiento, 1000));
            Assert.Equal("Kolizéum", C.RaisonDuRefus(FightRules.Koliseo, 1000));
            Assert.Equal("attaque de percepteur", C.RaisonDuRefus(FightRules.Percepteur, 1000));
            Assert.StartsWith("combat entre joueurs", C.RaisonDuRefus(FightRules.Desafio, 1000));
        }

        [Fact]
        public void Une_carte_interdite_refuse_le_compagnon()
        {
            C.CartesInterditesPourTests = carte => carte == 1000;
            try
            {
                Assert.Contains("interdite", C.RaisonDuRefus(FightRules.ContraMonstruos, 1000));
                Assert.Null(C.RaisonDuRefus(FightRules.ContraMonstruos, 1001));
                var f = Combat(29001);
                Assert.Empty(C.FaireEntrer(f, _ => Arpagone, c => f.AddPlayer(c)));
                Assert.Single(f.Azul);
            }
            finally { C.CartesInterditesPourTests = null; }
        }

        [Fact]
        public void Au_Kolizeum_le_compagnon_est_refuse_et_note()
        {
            var f = Combat(29002, FightRules.Koliseo);
            f.AddOpponent(new Fighter { Id = Autre, Name = "Autre", Level = 150, MaxHP = 50, CurrentHP = 50, CellId = 310 });
            int avant = C.Refuses;
            Assert.Empty(C.FaireEntrer(f, _ => Arpagone, c => f.AddPlayer(c)));
            Assert.Equal(2, C.RefuserDansLeCombat(f, _ => Arpagone));
            Assert.True(C.Refuses >= avant + 3);
            Assert.DoesNotContain(f.Todos, x => x.EsCompagnon);
            Assert.Equal(0, C.RefuserDansLeCombat(Combat(29003), _ => Arpagone));
        }

        [Fact]
        public void Le_compagnon_d_un_joueur_qui_rejoint_le_placement_entre_avec_lui()
        {
            var f = Combat(29004);
            C.FaireEntrer(f, _ => 0, c => f.AddPlayer(c));
            var nouveau = new Fighter { Id = Autre, Name = "Autre", Level = 60, MaxHP = 50, CurrentHP = 50, CellId = 101 };
            f.AddPlayer(nouveau);
            var c = C.FaireEntrerUn(f, nouveau, id => id == Autre ? Arpagone : 0, x => f.AddPlayer(x));
            Assert.NotNull(c);
            Assert.Equal(Autre, c!.MaitreCompagnon);
            Assert.Equal(60, c.Level);
            Assert.Equal(0, c.TeamId);
            Assert.Null(C.FaireEntrerUn(f, nouveau, _ => Arpagone, x => f.AddPlayer(x)));   // un seul
            var rouge = new Fighter { Id = 79, Name = "Rouge", MaxHP = 5, CurrentHP = 5 };
            f.AddOpponent(rouge);
            Assert.Null(C.FaireEntrerUn(f, rouge, _ => Arpagone, x => f.AddPlayer(x)));     // camp rouge : non
        }

        [Fact]
        public void Le_compagnon_tombe_avec_son_maitre_seulement()
        {
            var f = Combat(29005);
            var c = Assert.Single(C.FaireEntrer(f, _ => Arpagone, x => f.AddPlayer(x)));
            var maitre = f.Azul.First(x => x.Id == Maitre);
            Assert.True(C.TombeAvec(c, maitre));
            Assert.False(C.TombeAvec(c, f.Rojo[0]));
            Assert.False(C.TombeAvec(maitre, c));
            // Sans son maître, le camp bleu n'a plus que lui : il tombe avec, et le combat se termine.
            maitre.CurrentHP = 0;
            c.CurrentHP = 0;
            Assert.False(f.SigueVivo(FightInstance.Azules));
        }

        [Fact]
        public void Le_compagnon_ne_prend_aucune_part_de_l_experience()
        {
            var seul = Combat(29006);
            double sansCompagnon = FightHandler.ParteDeXp(seul, Maitre);
            C.FaireEntrer(seul, _ => Arpagone, x => seul.AddPlayer(x));
            Assert.Equal(sansCompagnon, FightHandler.ParteDeXp(seul, Maitre));
            Assert.Equal(1.0, FightHandler.ParteDeXp(seul, Maitre));

            var deux = Combat(29007);
            deux.AddPlayer(new Fighter { Id = Autre, Name = "Autre", Level = 50, MaxHP = 50, CurrentHP = 50, CellId = 101 });
            double aDeux = FightHandler.ParteDeXp(deux, Maitre);
            C.FaireEntrer(deux, _ => Arpagone, x => deux.AddPlayer(x));
            Assert.Equal(aDeux, FightHandler.ParteDeXp(deux, Maitre));
        }
    }
}

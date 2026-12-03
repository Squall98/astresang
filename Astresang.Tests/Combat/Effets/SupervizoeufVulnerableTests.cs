using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1a-67 : le Supervizœuf (8052) arme au départ, par son sort de comportement 31078 et un
    /// 1160, le sort 31079 dont la seule ligne, « EON6279 » de durée 0, le rend vulnérable au 4e Zœuf.
    /// Une ligne d'un sous-sort de comportement ne durait qu'une ronde : passé la ronde 2, le boss
    /// gardait ses quatre états « Zœuf'd » et restait invulnérable (banc du donjon 163).
    /// </summary>
    public class SupervizoeufVulnerableTests
    {
        private const int Conduite = 31078, Crochet = 31079;

        private static Fighter Boss() => new()
        {
            Id = -1, TeamId = 1, CellId = 300, MaxHP = 13000, CurrentHP = 13000, Level = 170,
            IsMonster = true, MonsterId = 8052,
        };

        private static Outcome Armee(Fighter sobre, Fighter lanceur, int hechizo) => new()
        {
            Sobre = sobre, Caster = lanceur, FilaArmada = true, EnganchePendiente = true,
            HechizoOrigen = hechizo, NivelOrigen = 1,
            Efecto = SpellEffects.De(Crochet, 1).Single(),
        };

        [Fact]
        public void La_base_arme_bien_le_crochet_EON6279_de_duree_zero()
        {
            var ligne = SpellEffects.De(Crochet, 1).Single();
            Assert.Equal(1160, ligne.EffectId);
            Assert.Equal(0, ligne.Duration);
            Assert.Contains("EON6279", ligne.Disparadores());
        }

        [Fact]
        public void Le_sous_sort_de_la_conduite_arme_sur_le_monstre_reste_tout_le_combat()
        {
            var boss = Boss();
            FightHandler.EngancharLoPendiente(new List<Outcome> { Armee(boss, boss, Crochet) },
                                              Conduite, 1, boss.Id, 1, conducta: true);
            var crochet = boss.Buffs.ActiveSpells.Single(a => a.Hechizo == Crochet);
            Assert.Equal(-1, crochet.CaducaEnRonda);
            Assert.True(crochet.Vivo(40));
        }

        [Fact]
        public void Hors_conduite_le_meme_crochet_ne_dure_qu_une_ronde_comme_avant()
        {
            var boss = Boss();
            FightHandler.EngancharLoPendiente(new List<Outcome> { Armee(boss, boss, Crochet) },
                                              Conduite, 1, boss.Id, 1, conducta: false);
            var crochet = boss.Buffs.ActiveSpells.Single(a => a.Hechizo == Crochet);
            Assert.Equal(2, crochet.CaducaEnRonda);
        }

        [Fact]
        public void Un_sous_sort_de_la_conduite_arme_sur_un_autre_garde_sa_duree()
        {
            var boss = Boss();
            var joueur = new Fighter { Id = 10, TeamId = 0, CellId = 330, MaxHP = 1000, CurrentHP = 1000, Level = 200 };
            FightHandler.EngancharLoPendiente(new List<Outcome> { Armee(joueur, boss, Crochet) },
                                              Conduite, 1, boss.Id, 1, conducta: true);
            Assert.Equal(2, joueur.Buffs.ActiveSpells.Single(a => a.Hechizo == Crochet).CaducaEnRonda);
        }
    }
}

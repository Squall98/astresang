using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The remaining boss effects, part 2 (D1a-25): the spell modifiers 284 to 291 (Kanigroula), the
    /// illusions scattered (1024, Chafer Rōnin), the double (1189), following the caster (2184), the
    /// behaviour written down (2188), the mark with nothing to apply (2192, Supervizœuf), and the life
    /// a 1048 with a duration only lends (Pinsecte).
    /// </summary>
    public class BossEffectsPartie2Tests
    {
        private const int Sort = 7001;

        private static Fighter Combattant(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = hp, Level = 100,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, MonsterId = team == 1 ? 3238 : 0,
        };

        private static (FightInstance Fight, Fighter Boss, Fighter Joueur) Combat()
        {
            var fight = new FightInstance(1, 1);
            var boss = Combattant(-1, 1, 300);
            var joueur = Combattant(10, 0, 302);
            fight.AddOpponent(boss);
            fight.AddPlayer(joueur);
            return (fight, boss, joueur);
        }

        private static Outcome[] Resoudre(FightInstance fight, Fighter lanceur, Fighter cible, SpellEffect ligne, int? case_ = null)
            => EffectEngine.ResolveEffects(fight, lanceur, Sort, 1, cible, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { ligne }, aimedCell: case_ ?? cible.CellId).ToArray();

        private static SpellEffect Modificateur(int effet, int surLeSort, int valeur) => new()
        {
            EffectId = effet, DiceNum = surLeSort, Value = valeur, Duration = 1, TargetMask = "a", Triggers = "I",
        };

        [Theory]
        [InlineData(EffectSupport.IllusionsAround)]
        [InlineData(EffectSupport.CasterDouble)]
        [InlineData(EffectSupport.FollowsCaster)]
        [InlineData(EffectSupport.ChangesBehaviour)]
        [InlineData(EffectSupport.MonsterMark)]
        [InlineData(284)]
        [InlineData(285)]
        [InlineData(286)]
        [InlineData(287)]
        [InlineData(288)]
        [InlineData(289)]
        [InlineData(290)]
        [InlineData(291)]
        public void Ils_sont_dans_la_liste_du_moteur(int effet)
            => Assert.Equal(EffectSupportKind.Direct, EffectSupport.Classify(effet, 0, 0));

        [Fact]
        public void Les_modificateurs_de_Motivation_changent_les_limites_du_sort_vise()
        {
            var (fight, boss, _) = Combat();
            foreach (var (effet, valeur) in new[] { (285, 1), (286, 1), (287, 20), (289, 1), (288, 1), (290, 1), (291, 1) })
                Assert.Single(Resoudre(fight, boss, boss, Modificateur(effet, 4072, valeur)));

            var dessus = new FightHandler.ModificadoresDelHechizo(boss, 4072, fight.RoundNumber);
            Assert.Equal(2, dessus.Coste(3));
            Assert.Equal(1, dessus.Relance);
            Assert.Equal(20, dessus.Critico);
            Assert.True(dessus.SinVista);
            Assert.True(dessus.SinLinea);
            Assert.Equal(3, dessus.PorTurno(2));
            Assert.Equal(2, dessus.PorObjetivo(1));

            var autre = new FightHandler.ModificadoresDelHechizo(boss, 4073, fight.RoundNumber);
            Assert.Equal(3, autre.Coste(3));
            Assert.Equal(0, autre.Relance);
            Assert.False(autre.SinVista);
        }

        [Fact]
        public void Sans_limite_reste_sans_limite_et_un_sort_payant_coute_au_moins_un_PA()
        {
            var (fight, boss, _) = Combat();
            Resoudre(fight, boss, boss, Modificateur(285, Sort, 9));
            Resoudre(fight, boss, boss, Modificateur(290, Sort, 1));
            Resoudre(fight, boss, boss, Modificateur(291, Sort, 1));

            var dessus = new FightHandler.ModificadoresDelHechizo(boss, Sort, fight.RoundNumber);
            Assert.Equal(1, dessus.Coste(3));
            Assert.Equal(0, dessus.Coste(0));
            Assert.Equal(0, dessus.PorTurno(0));
            Assert.Equal(0, dessus.PorObjetivo(0));
        }

        [Fact]
        public void Le_modificateur_tombe_avec_sa_ligne()
        {
            var (fight, boss, _) = Combat();
            Resoudre(fight, boss, boss, Modificateur(285, Sort, 1));
            int plusTard = fight.RoundNumber + 2;
            Assert.Equal(1, boss.Buffs.DelHechizo(Sort, SpellAspect.CostePa, fight.RoundNumber));
            boss.Buffs.Barrer(plusTard);
            Assert.Equal(0, boss.Buffs.DelHechizo(Sort, SpellAspect.CostePa, plusTard));
        }

        [Fact]
        public void Le_1048_avec_une_duree_laisse_une_ligne_qui_sait_rendre()
        {
            var (fight, boss, joueur) = Combat();
            var sortie = Resoudre(fight, boss, joueur, new SpellEffect
            {
                EffectId = 1048, DiceNum = 50, Duration = 1, TargetMask = "A", Triggers = "I",
            }).Single();

            Assert.Equal(500, sortie.VidaQueSeVa);
            Assert.NotNull(sortie.Buff);
            Assert.Equal(1048, sortie.Buff.EffectId);
            Assert.Equal(0, sortie.Buff.Caracteristica);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void Le_1048_sans_duree_ne_rend_rien(int duree)
        {
            var (fight, boss, joueur) = Combat();
            var sortie = Resoudre(fight, boss, joueur, new SpellEffect
            {
                EffectId = 1048, DiceNum = 50, Duration = duree, TargetMask = "A", Triggers = "I",
            }).Single();

            Assert.Equal(500, sortie.VidaQueSeVa);
            Assert.Null(sortie.Buff);
        }

        [Fact]
        public void Bunshin_saute_sur_la_case_visee_et_laisse_ses_copies_tout_pres()
        {
            var (fight, boss, joueur) = Combat();
            int visee = Astresang.World.Maps.MapGeometry.PointToCell(
                Astresang.World.Maps.MapGeometry.CellToPoint(boss.CellId).X + 2,
                Astresang.World.Maps.MapGeometry.CellToPoint(boss.CellId).Y);
            var sortie = Resoudre(fight, boss, boss, new SpellEffect
            {
                EffectId = EffectSupport.IllusionsAround, DiceNum = 4, TargetMask = "a,A", Triggers = "I", Forma = 'P',
            }, visee).Single();

            Assert.Equal(visee, boss.CellId);
            Assert.Equal(4, sortie.Ilusiones.Count);
            Assert.Equal(4, boss.Ilusiones.Count);
            foreach (var copie in sortie.Ilusiones)
            {
                Assert.True(copie.EsIlusion);
                Assert.False(copie.JuegaTurno);
                Assert.Equal(3238, copie.MonsterId);
                Assert.Equal(boss.CurrentHP, copie.CurrentHP);
                Assert.InRange(Astresang.World.Maps.MapGeometry.Distance(copie.CellId, visee), 1, 3);
            }
            Assert.Equal(4, sortie.Ilusiones.Select(c => c.CellId).Distinct().Count());
        }

        [Fact]
        public void Le_double_demande_le_modele_du_lanceur()
        {
            var (fight, boss, _) = Combat();
            var sortie = Resoudre(fight, boss, boss, new SpellEffect
            {
                EffectId = EffectSupport.CasterDouble, TargetMask = "a,A", Triggers = "I", Forma = 'P',
            }, 303).Single();

            Assert.True(sortie.EsDoble);
            Assert.Equal(3238, sortie.Invoca);
            Assert.Equal(303, sortie.CasillaDeLaInvocacion);
        }

        [Fact]
        public void Un_joueur_n_a_pas_de_double()
        {
            var (fight, _, joueur) = Combat();
            Assert.Empty(Resoudre(fight, joueur, joueur, new SpellEffect
            {
                EffectId = EffectSupport.CasterDouble, TargetMask = "a,A", Triggers = "I", Forma = 'P',
            }, 303));
        }

        [Fact]
        public void Le_bebe_marche_jusqu_au_lanceur()
        {
            var (fight, boss, _) = Combat();
            var (x, y) = Astresang.World.Maps.MapGeometry.CellToPoint(boss.CellId);
            var bebe = Combattant(-3, 1, Astresang.World.Maps.MapGeometry.PointToCell(x + 4, y));
            fight.AddOpponent(bebe);

            var sortie = Resoudre(fight, boss, bebe, new SpellEffect
            {
                EffectId = EffectSupport.FollowsCaster, DiceSide = 10, TargetMask = "a", Triggers = "I", Forma = 'P',
            }).Single();

            Assert.True(sortie.Sigue);
            Assert.Equal(1, Astresang.World.Maps.MapGeometry.Distance(bebe.CellId, boss.CellId));
            Assert.Equal(bebe.CellId, sortie.CasillaHasta);
        }

        [Fact]
        public void Le_bebe_ne_depasse_pas_le_nombre_de_pas()
        {
            var (fight, boss, _) = Combat();
            var (x, y) = Astresang.World.Maps.MapGeometry.CellToPoint(boss.CellId);
            var bebe = Combattant(-3, 1, Astresang.World.Maps.MapGeometry.PointToCell(x + 6, y));
            fight.AddOpponent(bebe);

            var chemin = EffectEngine.CaminoHaciaElLanzador(fight, bebe, boss, 2);
            Assert.Equal(3, chemin.Count);
            Assert.Equal(4, Astresang.World.Maps.MapGeometry.Distance(chemin[^1], boss.CellId));
        }

        [Fact]
        public void Deja_colle_il_ne_bouge_pas()
        {
            var (fight, boss, _) = Combat();
            var (x, y) = Astresang.World.Maps.MapGeometry.CellToPoint(boss.CellId);
            var bebe = Combattant(-3, 1, Astresang.World.Maps.MapGeometry.PointToCell(x + 1, y));
            fight.AddOpponent(bebe);

            Assert.Empty(Resoudre(fight, boss, bebe, new SpellEffect
            {
                EffectId = EffectSupport.FollowsCaster, DiceSide = 10, TargetMask = "a", Triggers = "I", Forma = 'P',
            }));
        }

        [Theory]
        [InlineData(2845, 500)]
        [InlineData(2844, 1500)]
        public void Le_pourcentage_de_vitalite_d_un_sort_de_monstre_bouge_le_maximum(int effet, int attendu)
        {
            var (fight, boss, _) = Combat();
            Resoudre(fight, boss, boss, new SpellEffect
            {
                EffectId = effet, DiceNum = 50, Duration = -1, TargetMask = "a", Triggers = "I",
            });
            Assert.Equal(attendu, boss.MaxHP);
        }

        [Fact]
        public void Une_seule_saison_par_combat_et_jamais_la_quatrieme()
        {
            var (fight, boss, _) = Combat();
            foreach (int etat in new[] { 6245, 6246, 6247, 6422 })
                Resoudre(fight, boss, boss, new SpellEffect
                {
                    EffectId = EffectSupport.AddState, Value = etat, Duration = -1, TargetMask = "a", Triggers = "I",
                });

            Assert.Single(EffectEngine.SaisonesDeOsavora, boss.Buffs.TieneEstado);
            Assert.True(boss.Buffs.TieneEstado(fight.SaisonDeOsavora));
            Assert.False(boss.Buffs.TieneEstado(6422));
        }

        [Fact]
        public void Le_2188_est_note_et_le_2192_ne_fait_rien()
        {
            var (fight, boss, _) = Combat();
            Assert.Empty(Resoudre(fight, boss, boss, new SpellEffect
            {
                EffectId = EffectSupport.ChangesBehaviour, DiceNum = 4, TargetMask = "a", Triggers = "I",
            }));
            Assert.Equal(4, boss.Comportamiento);

            Assert.Empty(Resoudre(fight, boss, boss, new SpellEffect
            {
                EffectId = EffectSupport.MonsterMark, DiceNum = 101, DiceSide = 100, TargetMask = "a", Triggers = "I",
            }));
        }
    }
}

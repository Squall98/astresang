using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.IA
{
    /// <summary>
    /// Reprise de l'IA des monstres (D1a-59) : le bonus de vie qui tombe, par n'importe quel chemin,
    /// et comme sur l'officiel ; ce que lisent D, DG et DT ; le passage de ronde annoncé quand les
    /// derniers de l'ordre sont morts.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class RepriseIaTests
    {
        private static Fighter Combattant(long id, int equipe, int casilla, int vie = 1000) => new()
        {
            Id = id, TeamId = equipe, CellId = casilla, MaxHP = vie, CurrentHP = vie, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = equipe == 1,
        };

        private static (FightInstance Fight, Fighter Boss, Fighter Player) Combat()
        {
            var fight = new FightInstance(1, 1);
            var boss = Combattant(-1, 1, 300);
            var player = Combattant(10, 0, 301);
            fight.AddOpponent(boss); fight.AddPlayer(player);
            return (fight, boss, player);
        }

        /// <summary>« +1000 vitalité » posé par <paramref name="quien"/> sur <paramref name="sobre"/>, comme le moteur le pose.</summary>
        private static Buff BonusDeVie(FightInstance fight, Fighter sobre, long quien, int cuanto = 1000, int desembrujable = 1)
        {
            VidaDeLosEmbrujos.Poner(sobre, cuanto);
            return sobre.Buffs.Poner(new Buff
            {
                EffectId = EffectSupport.VitalityFlatBonus, Caracteristica = VidaDeLosEmbrujos.Vitalidad, Cuanto = cuanto,
                Quien = quien, Dispellable = desembrujable, CaducaEnRonda = 9, EmpiezaEnRonda = 0, HechizoOrigen = 542,
            }, fight.SiguienteEmbrujo);
        }

        // ─── Le bonus de vie ────────────────────────────────────────────────────

        /// <summary>Comme l'officiel : la vie du moment monte avec le maximum, et redescend à la chute.</summary>
        [Fact]
        public void Un_bonus_de_vie_pose_puis_tombe_rend_la_vie_d_avant()
        {
            var (fight, boss, _) = Combat();
            boss.CurrentHP = 600;
            var fila = BonusDeVie(fight, boss, boss.Id);
            Assert.Equal(2000, boss.MaxHP);
            Assert.Equal(1600, boss.CurrentHP);

            Assert.True(VidaDeLosEmbrujos.Devolver(boss, fila));
            Assert.Equal(1000, boss.MaxHP);
            Assert.Equal(600, boss.CurrentHP);
        }

        /// <summary>La chute retire la vie du bonus, mais ne tue pas : il reste au moins 1 PV.</summary>
        [Fact]
        public void Un_bonus_de_vie_qui_tombe_ne_tue_pas()
        {
            var (fight, boss, _) = Combat();
            var fila = BonusDeVie(fight, boss, boss.Id);
            boss.CurrentHP = 300;

            VidaDeLosEmbrujos.Devolver(boss, fila);

            Assert.Equal(1000, boss.MaxHP);
            Assert.Equal(1, boss.CurrentHP);
        }

        /// <summary>
        /// Celui qui a posé le bonus meurt : le bonus part avec lui, et la vie avec. Avant, seul le
        /// balayage de fin de tour rendait le maximum : il restait gonflé tout le combat.
        /// </summary>
        [Fact]
        public async Task Le_bonus_de_vie_d_un_monstre_mort_quitte_ses_allies()
        {
            var (fight, boss, player) = Combat();
            var pretresse = Combattant(-2, 1, 330, vie: 50);
            fight.AddOpponent(pretresse);
            BonusDeVie(fight, boss, pretresse.Id);
            Assert.Equal(2000, boss.MaxHP);

            await FightHandler.UnGolpeAsync(null, fight, player, 1,
                new SpellEffect { EffectId = 99, EffectUid = 1, DiceNum = 500, TargetMask = "A", Triggers = "I" },
                2, pretresse, 500, 0, false);

            Assert.False(pretresse.IsAlive);
            Assert.DoesNotContain(boss.Buffs.Puestos, b => b.EffectId == EffectSupport.VitalityFlatBonus);
            Assert.Equal(1000, boss.MaxHP);
            Assert.Equal(1000, boss.CurrentHP);
        }

        /// <summary>Un désenvoûtement qui ôte le bonus ôte aussi la vie qu'il donnait.</summary>
        [Fact]
        public async Task Un_bonus_de_vie_desenvoute_rend_le_maximum()
        {
            var (fight, boss, player) = Combat();
            BonusDeVie(fight, player, player.Id);
            player.CurrentHP = 1800;

            await FightHandler.AplicarEfectosAsync(null, fight, boss, 31407, 1, player, EffectEngine.AlLanzar,
                player.CellId, tirada: new[] { new SpellEffect { EffectId = EffectEngine.Desembrujar, EffectUid = 2, TargetMask = "A", Triggers = "I" } });

            Assert.Equal(1000, player.MaxHP);
            Assert.Equal(800, player.CurrentHP);
        }

        /// <summary>Ce qui ne touche pas la vitalité ne bouge pas la vie.</summary>
        [Fact]
        public void Une_autre_ligne_ne_touche_pas_la_vie()
        {
            var (fight, boss, _) = Combat();
            var force = boss.Buffs.Poner(new Buff { EffectId = 118, Caracteristica = 10, Cuanto = 100, CaducaEnRonda = 9 }, fight.SiguienteEmbrujo);

            Assert.False(VidaDeLosEmbrujos.Devolver(boss, force));
            Assert.Equal(1000, boss.MaxHP);
        }

        // ─── D, DG, DT ──────────────────────────────────────────────────────────

        /// <summary>Les déclencheurs qui partent sur un combat, lus sur le bus.</summary>
        private sealed class Saltos : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<(long Quien, string Cual)> Todos { get; } = new();
            public Saltos(FightInstance fight) { _fight = fight; FightEvents.Salta += Anotar; }
            private void Anotar(FightInstance fight, Fighter quien, string cual) { if (fight == _fight) Todos.Add((quien.Id, cual)); }
            public void Dispose() => FightEvents.Salta -= Anotar;
        }

        private static SpellEffect Feu(int de) => new() { EffectId = 99, EffectUid = 1, DiceNum = de, TargetMask = "A", Triggers = "I" };

        [Theory]
        [InlineData(DamageSource.Direct, null, false, "D")]
        [InlineData(DamageSource.Reaction, null, false, "D")]
        [InlineData(DamageSource.Poison, "DTB", false, "")]
        [InlineData(DamageSource.Glyph, null, false, "DG")]
        [InlineData(DamageSource.Glyph, null, true, "DT")]
        public void D_est_le_coup_d_un_sort_DG_un_glyphe_DT_un_piege(DamageSource origine, string deTurno, bool piege, string attendus)
        {
            var lus = DisparadoresDelGolpe.AlRecibir(origine, deTurno, piege, dLeeTodo: false);
            Assert.Equal(attendus.Split(',', System.StringSplitOptions.RemoveEmptyEntries), lus);
        }

        [Fact]
        public void Le_reglage_rend_l_ancienne_lecture_de_D()
        {
            Assert.Equal(new[] { "D" }, DisparadoresDelGolpe.AlRecibir(DamageSource.Poison, "DTE", false, dLeeTodo: true));
            Assert.Equal(new[] { "D", "DG" }, DisparadoresDelGolpe.AlRecibir(DamageSource.Glyph, null, false, dLeeTodo: true));

            ReglagesServeur.Remplacer(null);
            Assert.False(DisparadoresDelGolpe.DLeeTodo);
        }

        /// <summary>Le coup d'un poison déclenche DTB, plus D (« D|DTB|DTE » dans les données le dit).</summary>
        [Fact]
        public async Task Un_poison_ne_declenche_plus_D()
        {
            var (fight, boss, player) = Combat();
            using var saltos = new Saltos(fight);

            await FightHandler.ConElOrigenAsync(fight, "TB", () =>
                FightHandler.UnGolpeAsync(null, fight, boss, 1, Feu(30), 2, player, 30, 0, false));

            Assert.Contains((player.Id, "DTB"), saltos.Todos);
            Assert.DoesNotContain((player.Id, EffectEngine.AlRecibirDano), saltos.Todos);
        }

        [Fact]
        public async Task Un_coup_de_glyphe_declenche_DG_et_de_piege_DT()
        {
            var (fight, boss, player) = Combat();
            using var saltos = new Saltos(fight);

            fight.CurrentDamageSource = DamageSource.Glyph;
            await FightHandler.UnGolpeAsync(null, fight, boss, 1, Feu(30), 2, player, 30, 0, false);
            DisparadoresDelGolpe.MarcarTrampa(fight, true);
            await FightHandler.UnGolpeAsync(null, fight, boss, 1, Feu(30), 2, player, 30, 0, false);
            DisparadoresDelGolpe.MarcarTrampa(fight, false);
            fight.CurrentDamageSource = DamageSource.Direct;

            Assert.Contains((player.Id, "DG"), saltos.Todos);
            Assert.Contains((player.Id, "DT"), saltos.Todos);
            Assert.DoesNotContain((player.Id, EffectEngine.AlRecibirDano), saltos.Todos);
        }

        [Fact]
        public async Task Le_coup_d_un_sort_declenche_toujours_D()
        {
            var (fight, boss, player) = Combat();
            using var saltos = new Saltos(fight);

            await FightHandler.UnGolpeAsync(null, fight, boss, 1, Feu(30), 2, player, 30, 0, false);

            Assert.Contains((player.Id, EffectEngine.AlRecibirDano), saltos.Todos);
            Assert.DoesNotContain(saltos.Todos, s => s.Cual is "DG" or "DT");
        }

        // ─── L'annonce des rondes (D1a-29b) ─────────────────────────────────────

        /// <summary>
        /// Les derniers de l'ordre morts, le tour passe quand même à la ronde suivante : c'est ce
        /// changement de ronde que <c>PassTurnAsync</c> annonce (jxz, « Empieza la ronda N »), et non
        /// plus le seul « c'était le dernier de la liste ».
        /// </summary>
        [Fact]
        public void La_ronde_passe_quand_les_derniers_de_l_ordre_sont_morts()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 301);
            var m1 = Combattant(-1, 1, 300);
            var m2 = Combattant(-2, 1, 330);
            fight.AddPlayer(joueur); fight.AddOpponent(m1); fight.AddOpponent(m2);
            fight.UpdateTurnOrder();
            Assert.Equal(1, fight.RoundNumber);

            var dernier = fight.TurnOrder[^1];
            Assert.NotEqual(joueur, dernier);
            dernier.CurrentHP = 0;

            int avantDernier = fight.TurnOrder.Count - 2;
            while (fight.CurrentTurnIndex != avantDernier) fight.NextTurn();
            int ronde = fight.RoundNumber;

            var suivant = fight.NextTurn();

            Assert.NotNull(suivant);
            Assert.Equal(ronde + 1, fight.RoundNumber);
            Assert.True(fight.StartsNewRound);
            Assert.True(fight.TurnAwaitingConfirmation);
        }
    }
}

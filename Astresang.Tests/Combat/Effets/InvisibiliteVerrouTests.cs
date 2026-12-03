using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-233o : l'invisibilité (150) des combats, verrouillée. L'IA ne connaît un invisible que par
    /// la case où il a été vu : elle ne le suit pas (ni pour frapper, ni pour se placer, ni pour compter une
    /// zone sur sa vraie case) et préfère un visible. Et les clients sont prévenus quand il devient
    /// invisible ou visible de nouveau, une fois par changement, monstre comme joueur.
    /// </summary>
    public class InvisibiliteVerrouTests
    {
        private const int Centre = 300;

        private static int CellAt(int from, int distance, int skip = 0)
        {
            foreach (int cell in Enumerable.Range(0, 560))
                if (MapGeometry.Distance(from, cell) == distance && skip-- <= 0) return cell;
            return -1;
        }

        private static Fighter Fighter(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, IsMonster = team == 1,
        };

        private static void GoInvisible(FightInstance fight, Fighter who)
            => EffectEngine.ResolveEffects(fight, who, 1, 1, who, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectSupport.Visibility, TargetMask = "c", Duration = 3, Triggers = "I" } },
                aimedCell: who.CellId);

        [Fact]
        public void It_does_not_walk_after_an_invisible_who_moved_away()
        {
            var fight = new FightInstance(1, 1);
            var monster = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 6));
            fight.AddOpponent(monster); fight.AddPlayer(sram);
            GoInvisible(fight, sram);
            sram.CellId = CellAt(Centre, 2);

            var spells = new[] { new MonsterTactics.Spell { Id = 1, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 1, Damage = 100 } };
            var place = MonsterTactics.Reposition(new MonsterTactics.Board { Fighters = new[] { monster, sram } }, monster, spells);
            Assert.Equal(new[] { Centre }, place);
        }

        [Fact]
        public void A_zone_on_the_visible_one_does_not_count_the_hidden_invisible_next_to_him()
        {
            var fight = new FightInstance(1, 1);
            var monster = Fighter(-1, 1, Centre);
            var iop = Fighter(11, 0, CellAt(Centre, 3));
            var sram = Fighter(10, 0, CellAt(Centre, 6));
            fight.AddOpponent(monster); fight.AddPlayer(iop); fight.AddPlayer(sram);
            GoInvisible(fight, sram);
            // He walks next to the Iop: a circle of 1 on the Iop would catch him, the monster does not know it.
            sram.CellId = MapGeometry.GetNeighbors(iop.CellId).First(c => c != monster.CellId && MapGeometry.Distance(Centre, c) > 1);

            var zone = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 6, Damage = 100, Zone = 1 };
            var board = new MonsterTactics.Board { Fighters = new[] { monster, iop, sram } };
            var action = MonsterTactics.Next(board, monster, new[] { zone });
            Assert.Same(iop, action!.Target);

            var single = MonsterTactics.Next(new MonsterTactics.Board { Fighters = new[] { monster, iop } }, monster, new[] { zone });
            Assert.Equal(single!.Score, action.Score, 6);
        }

        [Fact]
        public void A_visible_enemy_comes_before_an_invisible_one_even_where_he_was_seen()
        {
            var fight = new FightInstance(1, 1);
            var monster = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            var iop = Fighter(11, 0, CellAt(Centre, 1, skip: 2));
            fight.AddOpponent(monster); fight.AddPlayer(sram); fight.AddPlayer(iop);
            GoInvisible(fight, sram);
            iop.CurrentHP = 1000; sram.CurrentHP = 10;   // the weak one would draw the blow if he were seen

            var hit = new MonsterTactics.Spell { Id = 1, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 1, Damage = 100 };
            var action = MonsterTactics.Next(new MonsterTactics.Board { Fighters = new[] { monster, sram, iop } }, monster, new[] { hit });
            Assert.Same(iop, action!.Target);
        }

        [Fact]
        public void A_monster_goes_invisible_too_and_is_seen_where_it_did()
        {
            var fight = new FightInstance(1, 1);
            var voracle = Fighter(-1, 1, Centre);
            var iop = Fighter(11, 0, CellAt(Centre, 1));
            fight.AddOpponent(voracle); fight.AddPlayer(iop);
            GoInvisible(fight, voracle);

            Assert.True(voracle.Buffs.Invisible);
            Assert.Equal(Centre, voracle.CasillaVista);
        }

        [Fact]
        public void The_clients_are_told_once_when_he_goes_invisible_and_once_when_he_is_seen_again()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(boss); fight.AddPlayer(sram);

            Assert.Empty(FightHandler.VisibilidadPorAnunciar(fight));
            GoInvisible(fight, sram);
            var ido = Assert.Single(FightHandler.VisibilidadPorAnunciar(fight));
            Assert.Same(sram, ido.Quien);
            Assert.True(ido.Invisible);
            Assert.Empty(FightHandler.VisibilidadPorAnunciar(fight));

            // 202 on him: seen again.
            EffectEngine.ResolveEffects(fight, boss, 1, 1, sram, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.DesvelaLosInvisibles, TargetMask = "A", Triggers = "I" } },
                aimedCell: sram.CellId);
            var vuelto = Assert.Single(FightHandler.VisibilidadPorAnunciar(fight));
            Assert.False(vuelto.Invisible);
        }

        [Fact]
        public void An_invisibility_that_runs_out_shows_him_again()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(boss); fight.AddPlayer(sram);
            GoInvisible(fight, sram);
            FightHandler.VisibilidadPorAnunciar(fight);

            sram.Buffs.Barrer(fight.RoundNumber + 10, _ => true);

            Assert.False(sram.Buffs.Invisible);
            var vuelto = Assert.Single(FightHandler.VisibilidadPorAnunciar(fight));
            Assert.False(vuelto.Invisible);
        }

        // ── 1061 : partagé avant de tomber (verrou D1b-233o) ────────────────────────────

        [Theory]
        [InlineData(300, 400, 100, 800)]    // allait tuer : 200 chacun, le porteur reste debout
        [InlineData(1000, 300, 850, 850)]   // non mortel (la Déchireuse) : 150 chacun, aucun soin rendu
        public async System.Threading.Tasks.Task A_shared_blow_is_split_before_it_lands_and_nothing_comes_back(
            int vieDuPorteur, int coup, int porteurApres, int autreApres)
        {
            var fight = new FightInstance(1, 1);
            var hit = Fighter(-1, 1, 300);
            var second = Fighter(-2, 1, 320);
            var player = Fighter(10, 0, 301);
            fight.AddOpponent(hit); fight.AddOpponent(second); fight.AddPlayer(player);
            foreach (var m in new[] { hit, second })
                m.Buffs.ArmarFilas(2981, 1, -1, hit.Id, fight.RoundNumber, new[] { 0 });
            hit.CurrentHP = vieDuPorteur;

            await FightHandler.UnGolpeAsync(null, fight, player, 161,
                new SpellEffect { EffectId = 99, EffectUid = 1, DiceNum = coup, TargetMask = "A", Triggers = "I" },
                2, hit, coup, 0, false);

            Assert.True(hit.IsAlive);
            Assert.Equal(porteurApres, hit.CurrentHP);
            Assert.Equal(autreApres, second.CurrentHP);
            Assert.Equal(0, fight.GolpeYaRepartido);
        }
    }
}

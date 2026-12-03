using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Boss effects taken up again (D1a-66): invisibility (150) the monsters really cannot see
    /// past, and a 1061 share that also splits the blow that would kill its bearer.
    /// </summary>
    public class InvisibiliteEtPartageTests
    {
        private const int Centre = 300;
        private const int ShareSpell = 2981;

        private static int CellAt(int from, int distance, int skip = 0)
        {
            foreach (int cell in Enumerable.Range(0, 560))
                if (MapGeometry.Distance(from, cell) == distance && skip-- <= 0) return cell;
            return -1;
        }

        private static Fighter Fighter(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, IsMonster = team == 1,
        };

        private static void GoInvisible(FightInstance fight, Fighter who)
            => EffectEngine.ResolveEffects(fight, who, 1, 1, who, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectSupport.Visibility, TargetMask = "c", Duration = 3, Triggers = "I" } },
                aimedCell: who.CellId);

        private static MonsterTactics.Spell Hit()
            => new MonsterTactics.Spell { Id = 1, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 1, Damage = 100 };

        // ── Invisibility ──────────────────────────────────────────────────

        [Fact]
        public void Going_invisible_leaves_the_cell_he_was_seen_on()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(boss); fight.AddPlayer(sram);

            Assert.Equal(-1, sram.CasillaVista);
            GoInvisible(fight, sram);

            Assert.True(sram.Buffs.Invisible);
            Assert.Equal(sram.CellId, sram.CasillaVista);
        }

        [Fact]
        public void An_invisible_caster_is_seen_where_he_casts_from()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(boss); fight.AddPlayer(sram);
            GoInvisible(fight, sram);
            int seenAt = sram.CasillaVista;

            sram.CellId = CellAt(Centre, 2);
            Assert.NotEqual(seenAt, sram.CellId);
            EffectEngine.ResolveEffects(fight, sram, 1, 1, boss, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = 99, EffectUid = 1, DiceNum = 1, TargetMask = "A", Triggers = "I" } },
                aimedCell: boss.CellId);

            Assert.Equal(sram.CellId, sram.CasillaVista);
        }

        [Fact]
        public void A_monster_does_not_go_for_an_invisible_enemy_who_moved_away()
        {
            var fight = new FightInstance(1, 1);
            var monster = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(monster); fight.AddPlayer(sram);
            GoInvisible(fight, sram);
            sram.CellId = CellAt(Centre, 1, skip: 1);

            Assert.False(MonsterTactics.Seen(sram));
            Assert.Null(MonsterTactics.Next(new MonsterTactics.Board { Fighters = new[] { monster, sram } }, monster, new[] { Hit() }));
        }

        [Fact]
        public void A_monster_still_hits_an_invisible_enemy_standing_where_he_was_seen()
        {
            var fight = new FightInstance(1, 1);
            var monster = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(monster); fight.AddPlayer(sram);
            GoInvisible(fight, sram);

            Assert.True(MonsterTactics.Seen(sram));
            var action = MonsterTactics.Next(new MonsterTactics.Board { Fighters = new[] { monster, sram } }, monster, new[] { Hit() });
            Assert.Same(sram, action!.Target);
        }

        [Fact]
        public void Between_a_hidden_invisible_and_a_visible_one_it_goes_for_the_visible()
        {
            var fight = new FightInstance(1, 1);
            var monster = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            var iop = Fighter(11, 0, CellAt(Centre, 1, skip: 2));
            fight.AddOpponent(monster); fight.AddPlayer(sram); fight.AddPlayer(iop);
            GoInvisible(fight, sram);
            sram.CellId = CellAt(Centre, 1, skip: 1);

            var action = MonsterTactics.Next(new MonsterTactics.Board { Fighters = new[] { monster, sram, iop } }, monster, new[] { Hit() });
            Assert.Same(iop, action!.Target);
        }

        [Fact]
        public void Revealed_by_a_202_he_is_seen_wherever_he_stands()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, Centre);
            var sram = Fighter(10, 0, CellAt(Centre, 1));
            fight.AddOpponent(boss); fight.AddPlayer(sram);
            GoInvisible(fight, sram);
            sram.CellId = CellAt(Centre, 1, skip: 1);
            Assert.False(MonsterTactics.Seen(sram));

            EffectEngine.ResolveEffects(fight, boss, 1, 1, sram, EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { new SpellEffect { EffectId = EffectEngine.DesvelaLosInvisibles, TargetMask = "A", Triggers = "I" } },
                aimedCell: sram.CellId);

            Assert.True(MonsterTactics.Seen(sram));
        }

        // ── 1061 on the blow that would kill ──────────────────────────────

        private static (FightInstance Fight, Fighter Hit, Fighter Second, Fighter Player) Sharers(int hitHp)
        {
            var fight = new FightInstance(1, 1);
            var hit = Fighter(-1, 1, 300, 1000);
            var second = Fighter(-2, 1, 320, 1000);
            var player = Fighter(10, 0, 301, 1000);
            fight.AddOpponent(hit); fight.AddOpponent(second); fight.AddPlayer(player);
            foreach (var m in new[] { hit, second })
                m.Buffs.ArmarFilas(ShareSpell, 1, -1, hit.Id, fight.RoundNumber, new[] { 0 });
            hit.CurrentHP = hitHp;
            return (fight, hit, second, player);
        }

        private static SpellEffect Fire(int dice) => new() { EffectId = 99, EffectUid = 1, DiceNum = dice, TargetMask = "A", Triggers = "I" };

        [Fact]
        public void The_real_spell_2981_shares_under_D()
        {
            var (fight, hit, second, _) = Sharers(1000);
            var reparten = EffectEngine.RepartenElGolpe(fight, hit, fight.RoundNumber);
            Assert.Equal(new[] { hit, second }, reparten);
        }

        [Fact]
        public void Alone_with_the_share_nobody_shares_the_blow()
        {
            var (fight, hit, second, _) = Sharers(1000);
            second.CurrentHP = 0;
            Assert.Empty(EffectEngine.RepartenElGolpe(fight, hit, fight.RoundNumber));
        }

        [Fact]
        public async Task A_blow_that_would_kill_the_bearer_is_split_before_it_lands()
        {
            var (fight, hit, second, player) = Sharers(hitHp: 300);

            await FightHandler.UnGolpeAsync(null, fight, player, 161, Fire(400), 2, hit, 400, 0, false);

            // 400 split in two: 200 each; the bearer had 300 and stays up with 100.
            Assert.True(hit.IsAlive);
            Assert.Equal(100, hit.CurrentHP);
            Assert.Equal(800, second.CurrentHP);
            Assert.Equal(0, fight.GolpeYaRepartido);
        }

        [Fact]
        public async Task A_blow_too_big_even_shared_still_kills_and_the_others_take_their_part()
        {
            var (fight, hit, second, player) = Sharers(hitHp: 100);

            await FightHandler.UnGolpeAsync(null, fight, player, 161, Fire(600), 2, hit, 600, 0, false);

            Assert.False(hit.IsAlive);
            Assert.Equal(700, second.CurrentHP);
        }

        [Fact]
        public async Task A_blow_that_does_not_kill_is_split_before_it_lands_too()
        {
            var (fight, hit, second, player) = Sharers(hitHp: 1000);

            await FightHandler.UnGolpeAsync(null, fight, player, 161, Fire(300), 2, hit, 300, 0, false);

            // D1a-69: split before as well (it was left to the D, which handed the bearer back all
            // but his share as a heal): 150 each.
            Assert.Equal(850, second.CurrentHP);
            Assert.Equal(850, hit.CurrentHP);
        }

        [Fact]
        public void A_D_after_a_blow_already_shared_does_not_split_it_again()
        {
            var (fight, hit, second, _) = Sharers(hitHp: 100);
            fight.GolpeYaRepartido = hit.Id;
            fight.DanoDelDisparo = 200;

            var outcomes = EffectEngine.ResolveEffects(fight, hit, ShareSpell, 1, hit, EffectEngine.AlRecibirDano,
                fight.RoundNumber, new[] { new SpellEffect { EffectId = EffectEngine.ReparteElDano, TargetMask = "a", Triggers = "D" } },
                aimedCell: hit.CellId, soloAlObjetivo: true);

            Assert.Empty(outcomes);
        }
    }
}

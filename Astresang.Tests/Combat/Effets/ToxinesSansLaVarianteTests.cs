using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// The bot's KO on Toxinas (case effets-006, fights 30 and 50 of D1a-57), settled (D1a-65).
    /// </summary>
    /// <remarks>
    /// Toxinas (12933) is the VARIANT of Arsenico (12907): one pair, the Sram carries one half.
    /// The bot's Sram had chosen nothing, so it carried Arsenico, was never sent the initial spell
    /// 28738 and never got its mark (state 2763 / 2764); the cast of 12933 still went through, the
    /// poison was laid and stayed silent, as the official rows say it must without the mark. Replayed
    /// with the mark put back in the fight's photo, both fights deal the poison at the monster's turn
    /// end in round 2. The server is right; the bot's gesture is not (it never chose the variant).
    /// D1a-58's test had the Sram play first; here the monster plays first, as in the bot's fights.
    /// </remarks>
    [Collection("Réglages du serveur")]
    public class ToxinesSansLaVarianteTests
    {
        private const int Sram = 4;
        private const int Arsenico = 12907;        // the base of the pair
        private const int Toxinas = 12933;         // its variant
        private const int ToxinasInicial = 28738;
        private const int ToxinasVeneno = 28739;
        private const int MarcaGrado2 = 2764;

        [Fact]
        public void Toxinas_is_the_variant_of_arsenico()
        {
            var pareja = SpellTable.PairOf(Toxinas);

            Assert.NotNull(pareja);
            Assert.Equal(Arsenico, pareja!.Base);
            Assert.Equal(Toxinas, pareja.Variant);
        }

        /// <summary>A Sram with no choice on record carries Arsenico, so no initial spell of Toxinas.</summary>
        [Fact]
        public void A_sram_who_never_chose_toxinas_carries_arsenico_and_no_mark()
        {
            var conocidos = SpellTable.KnownFor(Sram, 200, new Dictionary<int, int>())
                .Select(k => (k.SpellId, k.Grade)).ToList();

            Assert.Contains(conocidos, k => k.SpellId == Arsenico);
            Assert.DoesNotContain(conocidos, k => k.SpellId == Toxinas);
            Assert.DoesNotContain(ClassPassives.ForFight(Sram, conocidos), p => p.Spell == ToxinasInicial);
        }

        /// <summary>Once he has chosen it, Toxinas comes at grade 2 and brings its initial spell at grade 2.</summary>
        [Fact]
        public void A_sram_who_chose_toxinas_carries_its_initial_spell()
        {
            var pareja = SpellTable.PairOf(Toxinas)!;
            var conocidos = SpellTable.KnownFor(Sram, 200, new Dictionary<int, int> { [pareja.Id] = Toxinas })
                .Select(k => (k.SpellId, k.Grade)).ToList();

            Assert.Contains((Toxinas, 2), conocidos);
            Assert.Contains((ToxinasInicial, 2), ClassPassives.ForFight(Sram, conocidos));
        }

        // ─── The bot's order: the monster plays first ──────────────────────────

        private static Fighter Luchador(long id, int team, int cell, int initiative) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 5000, CurrentHP = 5000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Initiative = initiative,
        };

        private static void Lanzar(FightInstance fight, Fighter caster, int spell, int grade, Fighter target)
        {
            var outcomes = EffectEngine.Resolver(fight, caster, spell, grade, target, EffectEngine.AlLanzar,
                                                 fight.RoundNumber, celdaApuntada: target.CellId);
            FightHandler.EngancharLoPendiente(outcomes, spell, grade, caster.Id, fight.RoundNumber);
        }

        private static void Siguiente(FightInstance fight)
        {
            var quien = fight.NextTurn();
            var leToca = typeof(FightHandler).GetMethod("LeTocaCaer", BindingFlags.NonPublic | BindingFlags.Static);
            foreach (var f in fight.Todos)
                f.Buffs.Barrer(fight.RoundNumber, b => (bool)leToca!.Invoke(null, new object[] { fight, quien, b })!);
        }

        private static Task Disparar(FightInstance fight, Fighter bearer, string trigger)
            => (Task)typeof(FightHandler)
                .GetMethod("EngancheAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[] { (NetworkStream)null!, fight, bearer, trigger })!;

        /// <summary>
        /// Fights 30 and 50: the monster plays first, the Sram casts Toxinas in round 1, the poison
        /// goes off at the monster's turn end from round 2 -- with the mark; without it, never.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Monster_first_toxinas_goes_off_at_its_turn_end_only_with_the_mark(bool marcado)
        {
            var fight = new FightInstance(1, 1);
            var sram = Luchador(10, 0, 301, 1);
            var monstruo = Luchador(-1, 1, 300, 1000);
            fight.AddPlayer(sram);
            fight.AddOpponent(monstruo);
            fight.StartFight();
            Assert.Same(monstruo, fight.CurrentFighter);
            if (marcado) Lanzar(fight, sram, ToxinasInicial, 2, sram);
            Assert.Equal(marcado, sram.Buffs.TieneEstado(MarcaGrado2));

            Siguiente(fight);
            Assert.Same(sram, fight.CurrentFighter);
            int rondaDelLanzar = fight.RoundNumber;
            Lanzar(fight, sram, Toxinas, 2, monstruo);
            Assert.Contains(monstruo.Buffs.ActiveSpells, e => e.Hechizo == ToxinasVeneno);

            var tiros = new List<bool>();
            for (int i = 0; i < 2; i++)
            {
                Siguiente(fight);
                Assert.Same(monstruo, fight.CurrentFighter);
                Assert.True(fight.RoundNumber > rondaDelLanzar);
                int antes = monstruo.CurrentHP;
                await Disparar(fight, monstruo, EffectEngine.AlAcabarElTurno);
                tiros.Add(monstruo.CurrentHP < antes);
                Siguiente(fight);
            }

            Assert.Equal(marcado ? new[] { true, true } : new[] { false, false }, tiros);
        }
    }
}

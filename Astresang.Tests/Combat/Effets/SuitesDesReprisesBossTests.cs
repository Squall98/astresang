using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// D1a-69, what the boss reprises left: DCAC is the weapon's blow (the client's text of
    /// Torpeza de Arma), a 1061 that does not kill is shared before it lands (no heal handed back),
    /// and a summon gets its grade's characteristics and its bonus grown with its summoner's level.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class SuitesDesReprisesBossTests
    {
        private static Fighter Fighter(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static int CellAt(int from, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(from, c) == distance);

        private static async Task ConReglages(System.Func<Task> cuerpo, params (string Cle, string Valeur)[] cambios)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            foreach (var (cle, valeur) in cambios) s.Changer(cle, valeur, "test");
            ReglagesServeur.Remplacer(s);
            try { await cuerpo(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        private sealed class Saltos : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<(long Quien, string Cual)> Todos { get; } = new();
            public Saltos(FightInstance fight) { _fight = fight; FightEvents.Salta += Anotar; }
            private void Anotar(FightInstance fight, Fighter quien, string cual)
            {
                if (fight == _fight) Todos.Add((quien.Id, cual));
            }
            public void Dispose() => FightEvents.Salta -= Anotar;
        }

        private static SpellEffect Golpe(int efecto) => new() { EffectId = efecto, EffectUid = 1, DiceNum = 30, TargetMask = "A", Triggers = "I" };

        /// <summary>A boss, a player in contact with him, and a player three cells away.</summary>
        private static (FightInstance Fight, Fighter Boss, Fighter Cerca, Fighter Lejos) Fight()
        {
            var fight = new FightInstance(1, 1);
            var boss = Fighter(-1, 1, 300);
            var cerca = Fighter(10, 0, CellAt(300, 1));
            var lejos = Fighter(11, 0, CellAt(300, 3));
            fight.AddOpponent(boss); fight.AddPlayer(cerca); fight.AddPlayer(lejos);
            return (fight, boss, cerca, lejos);
        }

        // ── DCAC: the weapon's blow ─────────────────────────────────────────────────────────

        [Fact]
        public async Task A_weapons_blow_from_afar_fires_DCAC_and_a_spell_in_contact_does_not()
        {
            var (fight, boss, cerca, lejos) = Fight();
            using var saltos = new Saltos(fight);

            // A bow: the weapon (spell 0), three cells away.
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, lejos, 0, Golpe(99), 2, boss, 30, 0, false));
            Assert.Contains((boss.Id, EffectEngine.DanoCuerpoACuerpo), saltos.Todos);
            Assert.Contains((lejos.Id, EffectEngine.CausaDanoDeArma), saltos.Todos);

            // A spell from next door: melee (DM), no weapon.
            saltos.Todos.Clear();
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, cerca, 1, Golpe(99), 2, boss, 30, 0, false));
            Assert.Contains((cerca.Id, EffectEngine.CausaDanoDeCerca), saltos.Todos);
            Assert.DoesNotContain((boss.Id, EffectEngine.DanoCuerpoACuerpo), saltos.Todos);
            Assert.DoesNotContain((cerca.Id, EffectEngine.CausaDanoDeArma), saltos.Todos);
        }

        [Fact]
        public async Task Switched_off_DCAC_is_any_blow_from_next_door_again()
        {
            var (fight, boss, cerca, lejos) = Fight();
            using var saltos = new Saltos(fight);
            await ConReglages(async () =>
            {
                await FightHandler.UnGolpeAsync(null, fight, cerca, 1, Golpe(99), 2, boss, 30, 0, false);
                await FightHandler.UnGolpeAsync(null, fight, lejos, 0, Golpe(99), 2, boss, 30, 0, false);
            }, (ReglagesDcac.DcacArme, "false"));
            Assert.Single(saltos.Todos, s => s == (boss.Id, EffectEngine.DanoCuerpoACuerpo));
            Assert.DoesNotContain(saltos.Todos, s => s.Cual == EffectEngine.CausaDanoDeArma);
        }

        [Fact]
        public async Task A_cut_under_DCAC_reads_the_weapons_blows_only()
        {
            var (fight, boss, cerca, _) = Fight();
            // "-20 damage taken under DCAC" (265), as Piel de Acero and Cuerpo de Dolomita hold it.
            boss.Buffs.Poner(new Buff { EffectId = Buffs.DanoRecibidoMenos, Cuanto = 20, Disparador = "DCAC", CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                             fight.SiguienteEmbrujo);
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, cerca, 1, Golpe(99), 2, boss, 100, 0, false));
            int conHechizo = 1000 - boss.CurrentHP;
            boss.CurrentHP = 1000;
            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, cerca, 0, Golpe(99), 2, boss, 100, 0, false));
            int conArma = 1000 - boss.CurrentHP;
            Assert.Equal(conHechizo - 20, conArma);
        }

        // ── 1061: a blow that does not kill ─────────────────────────────────────────────────

        private const int ShareSpell = 2981;

        [Fact]
        public async Task A_blow_that_does_not_kill_is_shared_before_and_gives_back_no_heal()
        {
            var fight = new FightInstance(1, 1);
            var hit = Fighter(-1, 1, 300);
            var second = Fighter(-2, 1, 320);
            var player = Fighter(10, 0, 301);
            fight.AddOpponent(hit); fight.AddOpponent(second); fight.AddPlayer(player);
            foreach (var m in new[] { hit, second })
                m.Buffs.ArmarFilas(ShareSpell, 1, -1, hit.Id, fight.RoundNumber, new[] { 0 });
            using var saltos = new Saltos(fight);

            await ConReglages(() => FightHandler.UnGolpeAsync(null, fight, player, 161, Golpe(99), 2, hit, 300, 0, false));

            // 300 in two: 150 each, and nothing handed back to the bearer as a heal.
            Assert.Equal(850, hit.CurrentHP);
            Assert.Equal(850, second.CurrentHP);
            Assert.DoesNotContain((hit.Id, EffectEngine.AlSerCurado), saltos.Todos);
            Assert.Equal(0, fight.GolpeYaRepartido);
        }

        // ── Summons: grade and bonus ────────────────────────────────────────────────────────

        private static Summon Receta() => new()
        {
            Fuerza = 10, Inteligencia = 20, Suerte = 30, Agilidad = 40, Sabiduria = 50,
            Bonus = new Dictionary<string, int>
            {
                ["strength"] = 100, ["agility"] = 20, ["wisdom"] = 40,
                ["bonusFireDamage"] = 10, ["tackleBlock"] = 20, ["tackleEvade"] = 10,
            },
        };

        [Theory]
        [InlineData(200, 1050)]   // the life's scale: (200 + 10) / 20 = 10.5
        [InlineData(1, 55)]
        public void A_bonus_grows_with_the_summoners_level_as_the_life_does(int nivel, int esperado)
        {
            Assert.Equal(esperado, Summons.BonusDelInvocado(100, nivel));
            Assert.Equal(Summons.VidaDelInvocado(100, nivel), Summons.BonusDelInvocado(100, nivel));
        }

        [Fact]
        public void A_summon_gets_its_grade_and_its_grown_bonus()
        {
            var invocado = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(invocado, Receta(), 200, conBonus: true);

            Assert.Equal(10 + 1050, invocado.Strength);
            Assert.Equal(20, invocado.Intelligence);
            Assert.Equal(40 + 210, invocado.Agility);
            Assert.Equal(105, invocado.FireDamage);
            Assert.Equal(0, invocado.EarthDamage);
            // Wisdom 50 + 420: a tenth of it dodges and removes.
            Assert.Equal(47, invocado.Otra(EffectEngine.EsquivaPA));
            Assert.Equal(47, invocado.Otra(EffectEngine.RetiraPM));
        }

        [Fact]
        public void Without_the_bonus_a_summon_keeps_its_grade_alone()
        {
            var invocado = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(invocado, Receta(), 200, conBonus: false);
            Assert.Equal(10, invocado.Strength);
            Assert.Equal(40, invocado.Agility);
            Assert.Equal(0, invocado.FireDamage);
            Assert.Equal(5, invocado.Otra(EffectEngine.EsquivaPA));
        }

        [Fact]
        public void The_tackle_bonus_goes_on_top_of_the_agilitys_tenth_only_with_the_tackle_on()
        {
            var invocado = new Fighter { Id = -5, IsMonster = true };
            Summons.SumarElPlacaje(invocado, Receta(), 200, conBonus: true);
            Assert.False(invocado.Otras.ContainsKey(Placaje.Bloqueo));   // tackle off: nothing written

            invocado.Otras[Placaje.Bloqueo] = 25;
            invocado.Otras[Placaje.Huida] = 25;
            Summons.SumarElPlacaje(invocado, Receta(), 200, conBonus: true);
            Assert.Equal(25 + 210, invocado.Otra(Placaje.Bloqueo));
            Assert.Equal(25 + 105, invocado.Otra(Placaje.Huida));
        }

        [Fact]
        public void The_Marionetita_reads_its_bonus_and_its_resistances()
        {
            // Template 3522, every grade: 50 of each characteristic, damage, dodge and resistance.
            var receta = Summons.De(3522, 5);
            Assert.NotNull(receta);
            Assert.Equal(140, receta.Fuerza);
            Assert.Equal(50, receta.Bonus["strength"]);
            Assert.Equal(50, receta.Bonus["bonusAirDamage"]);
            Assert.Equal(50, receta.Bonus["tackleEvade"]);
            Assert.Equal(50, receta.Bonus["airResistance"]);   // D1b-131: a percent of the summoner's
        }
    }
}

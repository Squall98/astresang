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

namespace Astresang.Tests.Combat.Regles
{
    /// <summary>
    /// D1b-131, lot J07: the rules read in the client 3.6.10.11 (the tackle's share and the path's
    /// preview, the summons' bonus as a percent of the summoner's characteristics).
    /// </summary>
    [Collection("Réglages du serveur")]
    public class ReglesDeCombatLotJ07Tests
    {
        private const int Depart = 300;

        private static Fighter Combattant(long id, int equipe, int cellule) => new()
        {
            Id = id, TeamId = equipe, CellId = cellule, MaxHP = 1000, CurrentHP = 1000, Level = 200,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = equipe == 1,
        };

        private static async Task AvecReglages(System.Func<Task> corps, params (string Cle, string Valeur)[] changements)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            s.Changer("combat.tacle", "true", "test");
            foreach (var (cle, valeur) in changements) s.Changer(cle, valeur, "test");
            ReglagesServeur.Remplacer(s);
            try { await corps(); }
            finally { ReglagesServeur.Remplacer(null); }
        }

        private sealed class Marches : System.IDisposable
        {
            private readonly FightInstance _fight;
            public List<int[]> Toutes { get; } = new();
            public Marches(FightInstance fight) { _fight = fight; FightEvents.Camina += Noter; }
            private void Noter(FightInstance fight, Fighter qui, IReadOnlyList<int> chemin)
            {
                if (fight == _fight) Toutes.Add(chemin.ToArray());
            }
            public void Dispose() => FightEvents.Camina -= Noter;
        }

        /// <summary>A straight path of five steps and, for each step asked, a cell that touches that one alone.</summary>
        private static (List<int> Chemin, Dictionary<int, int> AuContactDe) Terrain()
        {
            var (x, y) = MapGeometry.CellToPoint(Depart);
            foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (-1, 0), (0, -1) })
            {
                var chemin = new List<int>();
                var contact = new Dictionary<int, int>();
                for (int i = 0; i < 6; i++)
                {
                    int ici = MapGeometry.PointToCell(x + i * dx, y + i * dy);
                    int aCote = MapGeometry.PointToCell(x + i * dx - dy, y + i * dy + dx);   // square to the path
                    if (!MapGeometry.IsValid(ici) || !MapGeometry.IsValid(aCote)) break;
                    chemin.Add(ici);
                    contact[i] = aCote;
                }
                if (chemin.Count == 6) return (chemin, contact);
            }
            throw new System.InvalidOperationException("no straight path around the cell");
        }

        private static (FightInstance Fight, Fighter Joueur, List<int> Chemin) Couloir(int tacle, params int[] auxPas)
        {
            var (chemin, contact) = Terrain();
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, chemin[0]);
            fight.AddPlayer(joueur);
            long id = -1;
            foreach (int pas in auxPas)
            {
                var ennemi = Combattant(id--, 1, contact[pas]);
                ennemi.Otras[Placaje.Bloqueo] = tacle;
                fight.AddOpponent(ennemi);
            }
            joueur.Otras[Placaje.Huida] = 10;
            return (fight, joueur, chemin);
        }

        // ── The share, as fjc.bfpz computes it ──────────────────────────────────────────────

        [Theory]
        [InlineData(10, 70, 6, 6)]   // 5.5 in single precision: the client says 6
        [InlineData(10, 69, 6, 5)]
        [InlineData(0, 0, 7, 4)]
        [InlineData(62, 107, 5, 4)]
        [InlineData(-30, 0, 6, 3)]   // a dodge under 0 counts for 0
        [InlineData(10, -30, 6, 0)]  // a tackle under 0 too
        public void The_loss_is_the_clients(int fuite, int tacle, int pm, int perdus)
        {
            Assert.Equal(perdus, Placaje.Calcular(0, pm, fuite, new[] { tacle }).PM);
        }

        [Fact]
        public void A_share_of_one_or_more_is_left_out_of_the_product()
        {
            double fort = Placaje.Conservado(20, new[] { 100 });
            Assert.Equal(fort, Placaje.Conservado(20, new[] { 9, 100, 0 }));
        }

        // ── The path, as fiw.bfoa previews it ───────────────────────────────────────────────

        [Fact]
        public async Task A_path_goes_on_past_a_tackler_once_it_is_paid()
        {
            // 10 of dodge against 10 of tackle: half. Two steps, then 4 MP left: 2 lost, 2 to walk.
            var (fight, joueur, chemin) = Couloir(10, 2);
            var demande = chemin.GetRange(0, 5);
            using var marches = new Marches(fight);
            List<int> dernier = null!;
            await AvecReglages(async () => dernier = await FightHandler.PasarElPlacajeAsync(null, fight, joueur, demande));

            Assert.Equal(chemin[2], joueur.CellId);
            Assert.Equal(5, joueur.CurrentAP);
            Assert.Equal(2, joueur.CurrentMP);
            Assert.Equal(chemin.GetRange(2, 3), dernier);
            Assert.Equal(chemin.GetRange(0, 3), Assert.Single(marches.Toutes));
            Assert.True(fight.TackledThisTurn);
        }

        [Fact]
        public async Task Every_cell_left_next_to_an_enemy_is_paid_out_of_what_is_left()
        {
            // Leaving 0: 3 of 6 MP, 5 of 10 AP. Leaving 1, with 2 MP and 5 AP: 1 MP and 3 AP.
            var (fight, joueur, chemin) = Couloir(10, 0, 1);
            var demande = chemin.GetRange(0, 3);
            List<int> dernier = null!;
            await AvecReglages(async () => dernier = await FightHandler.PasarElPlacajeAsync(null, fight, joueur, demande));

            Assert.Equal(2, joueur.CurrentAP);
            Assert.Equal(1, joueur.CurrentMP);
            Assert.Equal(chemin.GetRange(1, 2), dernier);
        }

        [Fact]
        public async Task A_total_tackle_on_the_way_stops_him_on_that_cell()
        {
            var (fight, joueur, chemin) = Couloir(200, 2);
            using var marches = new Marches(fight);
            await AvecReglages(async () => Assert.Empty(await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));

            Assert.Equal(chemin[2], joueur.CellId);
            Assert.Equal(0, joueur.CurrentMP);
            // The walk made, then the gesture that went nowhere, for the replay bench.
            Assert.Equal(2, marches.Toutes.Count);
            Assert.Equal(chemin.GetRange(2, 4), marches.Toutes[1]);
        }

        [Fact]
        public async Task A_second_tackle_that_takes_all_is_noted_as_a_walk_the_bench_can_give_back()
        {
            // Relecture D1b-131: 6 MP, 10 of dodge. 10 of tackle on leaving 0: 3 lost, 3 left; one
            // step; 200 on leaving 1: the 2 left. The bench gives each noted walk back as a new
            // request, which must ask for no more steps than he had there, or WalkAsync refuses it.
            var (fight, joueur, chemin) = Couloir(10, 0, 1);
            fight.Rojo.Single(f => f.Id == -2).Otras[Placaje.Bloqueo] = 200;
            var demande = chemin.GetRange(0, 5);
            using var marches = new Marches(fight);
            await AvecReglages(async () => Assert.Empty(await FightHandler.PasarElPlacajeAsync(null, fight, joueur, demande)));

            Assert.Equal(chemin[1], joueur.CellId);
            Assert.Equal(0, joueur.CurrentMP);
            Assert.Equal(2, marches.Toutes.Count);
            Assert.Equal(chemin.GetRange(0, 2), marches.Toutes[0]);
            Assert.Equal(chemin.GetRange(1, 3), marches.Toutes[1]);   // 2 steps for his 2 MP, not 3
        }

        [Fact]
        public async Task Somebody_put_on_the_way_by_a_stretch_stops_the_walk()
        {
            var (fight, joueur, chemin) = Couloir(10, 2);
            var allie = Combattant(11, 0, 0);
            fight.AddPlayer(allie);
            using var marches = new Marches(fight);
            void Poser(FightInstance f, Fighter qui, IReadOnlyList<int> c)
            {
                if (f == fight && qui == joueur) allie.CellId = chemin[4];
            }
            FightEvents.Camina += Poser;
            try
            {
                await AvecReglages(async () => Assert.Empty(await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin.GetRange(0, 5))));
            }
            finally { FightEvents.Camina -= Poser; }

            Assert.Equal(chemin[2], joueur.CellId);
            Assert.Equal(4, joueur.CurrentMP);   // the stretch walked, the tackle there not paid
            Assert.Single(marches.Toutes);       // no second gesture: nothing more was paid
        }

        [Fact]
        public void A_players_summon_keeps_the_wisdom_it_was_given()
        {
            var bombe = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(bombe, Summons.De(3112, 5), Invocateur(), 1, conBonus: true);
            Assert.Equal(260, bombe.Otra(12));
            Assert.Equal(26, bombe.Otra(EffectEngine.EsquivaPA));
        }

        [Fact]
        public async Task The_cell_he_ends_on_costs_nothing()
        {
            var (fight, joueur, chemin) = Couloir(200, 2);
            var demande = chemin.GetRange(0, 3);
            await AvecReglages(async () => Assert.Equal(demande, await FightHandler.PasarElPlacajeAsync(null, fight, joueur, demande)));

            Assert.Equal(6, joueur.CurrentMP);
            Assert.Equal(10, joueur.CurrentAP);
        }

        [Fact]
        public async Task Out_of_MP_on_a_cell_that_tackles_the_walk_ends_there_unpaid()
        {
            var (fight, joueur, chemin) = Couloir(200, 2);
            joueur.CurrentMP = 2;
            await AvecReglages(async () =>
                Assert.Equal(chemin.GetRange(0, 3), await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));

            Assert.Equal(10, joueur.CurrentAP);
            Assert.Equal(chemin[0], joueur.CellId);
        }

        [Fact]
        public async Task The_setting_off_stops_at_the_first_cell_that_tackles()
        {
            var (fight, joueur, chemin) = Couloir(10, 2);
            await AvecReglages(async () =>
                Assert.Equal(chemin.GetRange(0, 3), await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)),
                (ReglagesTacle.CheminContinue, "false"));

            Assert.Equal(6, joueur.CurrentMP);
        }

        [Fact]
        public async Task An_invisible_walks_through()
        {
            var (fight, joueur, chemin) = Couloir(200, 2);
            joueur.Buffs.Poner(new Buff { EffectId = EffectSupport.Visibility, CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                               fight.SiguienteEmbrujo);
            await AvecReglages(async () => Assert.Equal(chemin, await FightHandler.PasarElPlacajeAsync(null, fight, joueur, chemin)));
            Assert.Equal(6, joueur.CurrentMP);
        }

        // ── The summons, as hak.bncg builds them ────────────────────────────────────────────

        private static Fighter Invocateur()
        {
            var f = Combattant(10, 0, Depart);
            f.Strength = 900; f.Intelligence = 300; f.Chance = 200; f.Agility = 400;
            f.EarthDamage = 120; f.FireDamage = 30; f.WaterDamage = 20; f.AirDamage = 10;
            f.EarthResPct = 31; f.FireResPct = -15; f.WaterResPct = 8; f.AirResPct = 50; f.NeutralResPct = 22;
            f.Otras[12] = 260; f.Otras[Placaje.Huida] = 75; f.Otras[Placaje.Bloqueo] = 91;
            return f;
        }

        [Fact]
        public void A_bomb_takes_the_damage_of_its_Rogue_and_not_a_thousand_and_fifty()
        {
            var bombe = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(bombe, Summons.De(3112, 5), Invocateur(), 1, conBonus: true);

            Assert.Equal(900, bombe.Strength);
            Assert.Equal(400, bombe.Agility);
            Assert.Equal(120, bombe.EarthDamage);
            Assert.Equal(30, bombe.FireDamage);
            Assert.Equal(20, bombe.WaterDamage);
            Assert.Equal(10, bombe.AirDamage);
            Assert.Equal(26, bombe.Otra(EffectEngine.EsquivaPA));
        }

        [Fact]
        public void The_Marionetita_takes_half_of_its_summoners_resistances()
        {
            var pupille = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(pupille, Summons.De(3522, 5), Invocateur(), 1, conBonus: true);

            Assert.Equal(15, pupille.EarthResPct);
            Assert.Equal(-7, pupille.FireResPct);   // cut towards zero, as the client's cast
            Assert.Equal(4, pupille.WaterResPct);
            Assert.Equal(25, pupille.AirResPct);
            Assert.Equal(11, pupille.NeutralResPct);
            Assert.Equal(450, pupille.Strength);    // in the place of the grade's 140
            Assert.Equal(60, pupille.EarthDamage);
        }

        [Fact]
        public void The_summoners_buffs_of_the_moment_count()
        {
            var invocateur = Invocateur();
            invocateur.Buffs.Poner(new Buff { EffectId = 210, Caracteristica = 33, Cuanto = 10, CaducaEnRonda = -1, EmpiezaEnRonda = 0 },
                                   () => 1);
            var pupille = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(pupille, Summons.De(3522, 5), invocateur, 1, conBonus: true);
            Assert.Equal(20, pupille.EarthResPct);
        }

        [Fact]
        public void The_dodge_is_the_summoners_share_in_the_place_of_the_agilitys_tenth()
        {
            var pupille = new Fighter { Id = -5, IsMonster = true };
            pupille.Otras[Placaje.Huida] = 20; pupille.Otras[Placaje.Bloqueo] = 20;
            Summons.SumarElPlacaje(pupille, Summons.De(3522, 5), Invocateur(), 1, conBonus: true);

            Assert.Equal(37, pupille.Otra(Placaje.Huida));
            Assert.Equal(20, pupille.Otra(Placaje.Bloqueo));   // no bonus: its own
        }

        [Fact]
        public void Off_a_summon_keeps_its_grade()
        {
            var pupille = new Fighter { Id = -5, IsMonster = true };
            Summons.Caracterizar(pupille, Summons.De(3522, 5), Invocateur(), 1, conBonus: false);

            Assert.Equal(140, pupille.Strength);
            Assert.Equal(0, pupille.EarthDamage);
            Assert.Equal(0, pupille.EarthResPct);
        }

        [Theory]
        [InlineData(1, 55)]
        [InlineData(165, 875)]
        [InlineData(200, 1050)]
        public void The_lifes_measured_scale_is_a_percent_of_the_summoners_own_life_points(int niveau, int vie)
        {
            int pointsDeVie = 5 * niveau + 50;
            Assert.Equal(vie, Summons.ParteDelInvocador(100, pointsDeVie));
            Assert.Equal(Summons.VidaDelInvocado(60, niveau), Summons.ParteDelInvocador(60, pointsDeVie));
        }
    }
}

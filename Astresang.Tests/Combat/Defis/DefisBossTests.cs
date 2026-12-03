using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Defis
{
    /// <summary>
    /// Les défis à script de boss (critère <c>Ma=</c>) branchés par D1a-63 : un test par règle de
    /// <c>datos/defis_boss.json</c>, chacun sur un vrai défi de la table, qui rate et qui tient.
    /// </summary>
    [Collection("Défis")]
    public sealed class DefisBossTests : IDisposable
    {
        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public DefisBossTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
            Challenges.Initialize();
        }

        public void Dispose()
        {
            _stream.Dispose();
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
        }

        // ─── Le terrain : tout se place autour de la case 300, en coordonnées ─────────

        private static readonly (int X, int Y) Centre = MapGeometry.CellToPoint(300);

        /// <summary>La case à (dx, dy) de la case 300.</summary>
        private static int Case(int dx, int dy) => MapGeometry.PointToCell(Centre.X + dx, Centre.Y + dy);

        private static Fighter Combattant(long id, int team, int cell, int monstre = 0, long invocateur = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100, Name = "f" + id,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Invocador = invocateur, MonsterId = monstre,
        };

        /// <summary>Un combat avec le joueur (10) en 300, les ennemis donnés, et le défi.</summary>
        private static (FightInstance Fight, Fighter Joueur) Combat(int defi, params Fighter[] ennemis)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            fight.AddPlayer(joueur);
            foreach (var e in ennemis) fight.AddOpponent(e);
            fight.ChallengesFixed.Add((defi, 0, 0));
            return (fight, joueur);
        }

        private static void Ronde(FightInstance fight, int ronde)
            => typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, ronde);

        private static bool Rate(FightInstance fight, int defi) => fight.ChallengesBroken.Contains(defi);

        private static void Tue(Fighter f) => f.TakeDamage(f.CurrentHP);

        private Task Coup(FightInstance f, Fighter qui, Fighter par, int element = 1, DamageSource d = DamageSource.Direct)
            => W.DamagedAsync(_stream, f, qui, 10, par, element, d);

        // ─── Le fichier ──────────────────────────────────────────────────────────────

        [Fact]
        public void Les_318_defis_du_fichier_sont_surveilles_et_suivent_le_script_de_boss()
        {
            var ids = new HashSet<int>();
            string chemin = Astresang.Launcher.Paths.Resolve(W.FicheroJefes);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (var r in doc.RootElement.GetProperty("reglas").EnumerateArray())
                foreach (var id in r.GetProperty("retos").EnumerateArray()) ids.Add(id.GetInt32());

            Assert.Equal(318, ids.Count);   // 190 de D1a-63 + 21 de D1b-53 (signaux du moteur) + 61 de D1b-59 (propres à un boss) + 46 de D1b-124 (scripts du client)
            Assert.All(ids, id =>
            {
                Assert.Equal(W.GuionDeJefe, W.Regla(id));
                // D1b-124 : six critères traduits à la main, les autres sont des scripts.
                if (id is 225 or 296 or 355 or 395 or 488 or 1030) Assert.NotEmpty(Challenges.Get(id)!.Completion);
                else Assert.StartsWith("Ma=", Challenges.Get(id)!.Completion);
            });
            Assert.Equal(123, ids.Count(id => Challenges.Get(id)!.Name == "Solo"));
        }

        [Fact]
        public void Une_condition_inconnue_ne_se_remplit_jamais()
        {
            var (fight, joueur) = Combat(1037, Combattant(-1, 1, Case(1, 0)));
            Assert.False(W.Cumple(fight, joueur, "n_existe_pas", null, new W.ParteJefe()));
            Assert.True(W.Cumple(fight, joueur, "linea_contrario", null, new W.ParteJefe()));
        }

        [Fact]
        public void Les_defis_Solo_ne_s_imposent_qu_a_un_seul_personnage()
        {
            Assert.Contains(Challenges.Imposed(new[] { 4051 }, Array.Empty<int>(), personajes: 1), r => r.Id == 1921);
            Assert.DoesNotContain(Challenges.Imposed(new[] { 4051 }, Array.Empty<int>(), personajes: 2), r => r.Id == 1921);
            Assert.Contains(Challenges.Imposed(new[] { 4051 }, Array.Empty<int>()), r => r.Id == 1921);   // sans compte : comme avant
        }

        // ─── Fin du combat ───────────────────────────────────────────────────────────

        [Fact]
        public async Task Solo_rate_a_deux_personnages()
        {
            var (fight, _) = Combat(1921, Combattant(-1, 1, 200, 4051));
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.DoesNotContain(1921, fight.RetosFallidos!);

            (fight, _) = Combat(1921, Combattant(-1, 1, 200, 4051));
            fight.AddPlayer(Combattant(11, 0, 301));
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.Contains(1921, fight.RetosFallidos!);
        }

        [Fact]
        public async Task Gagner_avant_le_tour_6()
        {
            var (fight, _) = Combat(526, Combattant(-1, 1, 200));
            Ronde(fight, 5);
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.DoesNotContain(526, fight.RetosFallidos!);

            (fight, _) = Combat(526, Combattant(-1, 1, 200));
            Ronde(fight, 6);
            await W.FightEndedAsync(_stream, fight, won: true);
            Assert.Contains(526, fight.RetosFallidos!);
        }

        // ─── Les morts ───────────────────────────────────────────────────────────────

        [Fact]
        public async Task Personne_ne_tombe_avant_le_tour_6()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(525, a);
            Ronde(fight, 5);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.True(Rate(fight, 525));

            a = Combattant(-1, 1, 200);
            (fight, joueur) = Combat(525, a);
            Ronde(fight, 6);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.False(Rate(fight, 525));

            // 528 : un allié qui tombe compte aussi ; pour 525, non.
            (fight, joueur) = Combat(528, Combattant(-1, 1, 200));
            var ami = Combattant(11, 0, 301); fight.AddPlayer(ami);
            Tue(ami); await W.DiedAsync(_stream, fight, ami, fight.Rojo.First());
            Assert.True(Rate(fight, 528));
        }

        [Fact]
        public async Task Le_boss_tombe_le_dernier()
        {
            var boss = Combattant(-1, 1, 200, 3652);
            var (fight, joueur) = Combat(1017, boss, Combattant(-2, 1, 210));
            Tue(boss); await W.DiedAsync(_stream, fight, boss, joueur);
            Assert.True(Rate(fight, 1017));

            boss = Combattant(-1, 1, 200, 3652);
            var autre = Combattant(-2, 1, 210);
            (fight, joueur) = Combat(1017, boss, autre);
            Tue(autre); await W.DiedAsync(_stream, fight, autre, joueur);
            Tue(boss); await W.DiedAsync(_stream, fight, boss, joueur);
            Assert.False(Rate(fight, 1017));
        }

        [Fact]
        public async Task Invocations_ennemies_ni_touchees_ni_achevees_invocations_alliees_gardees()
        {
            var invoc = Combattant(-5, 1, 220, invocateur: -1);
            var (fight, joueur) = Combat(982, Combattant(-1, 1, 200, 797), invoc);
            await Coup(fight, fight.Rojo.First(), joueur);
            Assert.False(Rate(fight, 982));
            await Coup(fight, invoc, joueur);
            Assert.True(Rate(fight, 982));

            invoc = Combattant(-5, 1, 220, invocateur: -1);
            (fight, joueur) = Combat(1100, Combattant(-1, 1, 200, 3293), invoc);
            Tue(invoc); await W.DiedAsync(_stream, fight, invoc, joueur);
            Assert.True(Rate(fight, 1100));

            (fight, joueur) = Combat(1067, Combattant(-1, 1, 200, 4803));
            var monInvoc = Combattant(50, 0, 301, invocateur: 10); fight.AddPlayer(monInvoc);
            Tue(monInvoc); await W.DiedAsync(_stream, fight, monInvoc, fight.Rojo.First());
            Assert.True(Rate(fight, 1067));
        }

        [Fact]
        public async Task Pas_de_coup_aux_ennemis_tant_qu_une_invocation_ennemie_est_debout()
        {
            var invoc = Combattant(-5, 1, 220, invocateur: -1);
            var boss = Combattant(-1, 1, 200, 669);
            var (fight, joueur) = Combat(1003, boss, invoc);
            await Coup(fight, invoc, joueur);
            Assert.False(Rate(fight, 1003));
            await Coup(fight, boss, joueur);
            Assert.True(Rate(fight, 1003));
        }

        [Fact]
        public async Task Achever_quand_le_coffre_est_sous_la_moitie_et_le_coffre_en_dernier()
        {
            var coffre = Combattant(-1, 1, 200, 252);
            var autre = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(988, coffre, autre);
            Tue(autre); await W.DiedAsync(_stream, fight, autre, joueur);
            Assert.True(Rate(fight, 988));

            coffre = Combattant(-1, 1, 200, 252); autre = Combattant(-2, 1, 210);
            (fight, joueur) = Combat(988, coffre, autre);
            coffre.TakeDamage(600);
            Tue(autre); await W.DiedAsync(_stream, fight, autre, joueur);
            Tue(coffre); await W.DiedAsync(_stream, fight, coffre, joueur);
            Assert.False(Rate(fight, 988));
        }

        [Fact]
        public async Task Les_quatre_elements_avant_de_tomber()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(484, a);
            foreach (int e in new[] { 1, 2, 3 }) await Coup(fight, a, joueur, e);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.True(Rate(fight, 484));

            a = Combattant(-1, 1, 200);
            (fight, joueur) = Combat(484, a);
            foreach (int e in new[] { 1, 2, 3, 4 }) await Coup(fight, a, joueur, e);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.False(Rate(fight, 484));
        }

        [Fact]
        public async Task Chaque_ennemi_joue_un_tour_sans_marcher_avant_de_tomber()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(1026, a);
            W.TurnStarted(fight, a);
            int depart = a.CellId; a.CellId = MapGeometry.GetNeighbors(200).First();
            W.AlCaminar(fight, a, new[] { depart, a.CellId });
            await W.TurnEndedAsync(_stream, fight, a);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.True(Rate(fight, 1026));

            a = Combattant(-1, 1, 200);
            (fight, joueur) = Combat(1026, a);
            W.TurnStarted(fight, a);
            await W.TurnEndedAsync(_stream, fight, a);
            Tue(a); await W.DiedAsync(_stream, fight, a, joueur);
            Assert.False(Rate(fight, 1026));
        }

        // ─── Les dégâts et les soins ─────────────────────────────────────────────────

        [Fact]
        public async Task Pas_de_soin_aux_ennemis_ni_aux_allies_selon_le_defi()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(980, a, Combattant(-2, 1, 210));
            await W.HealedAsync(_stream, fight, joueur, joueur);
            Assert.False(Rate(fight, 980));
            await W.HealedAsync(_stream, fight, fight.Rojo.Last(), a);
            Assert.True(Rate(fight, 980));

            (fight, joueur) = Combat(1063, Combattant(-1, 1, 200));
            await W.HealedAsync(_stream, fight, joueur, joueur);
            Assert.True(Rate(fight, 1063));
        }

        [Fact]
        public async Task Degats_de_poussee_interdits()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(990, a);
            await Coup(fight, a, joueur);
            Assert.False(Rate(fight, 990));
            await Coup(fight, a, joueur, -1, DamageSource.Collision);
            Assert.True(Rate(fight, 990));

            a = Combattant(-1, 1, 200);
            (fight, joueur) = Combat(1008, a);
            await Coup(fight, joueur, a, -1, DamageSource.Collision);
            Assert.True(Rate(fight, 1008));
        }

        [Fact]
        public async Task Corps_a_corps_ou_distance_interdits()
        {
            var colle = Combattant(-1, 1, Case(1, 0));
            var loin = Combattant(-2, 1, Case(4, 0));
            var (fight, joueur) = Combat(1073, colle, loin);
            await Coup(fight, loin, joueur);
            Assert.False(Rate(fight, 1073));
            await Coup(fight, colle, joueur);
            Assert.True(Rate(fight, 1073));

            colle = Combattant(-1, 1, Case(1, 0)); loin = Combattant(-2, 1, Case(4, 0));
            (fight, joueur) = Combat(485, colle, loin);
            await Coup(fight, colle, joueur);
            await Coup(fight, loin, joueur, 1, DamageSource.Poison);   // un poison n'est pas un coup à distance
            Assert.False(Rate(fight, 485));
            await Coup(fight, loin, joueur);
            Assert.True(Rate(fight, 485));

            // 1007 : seul le Mantícoro (4621) ne doit pas prendre de coup à distance.
            var mant = Combattant(-1, 1, Case(4, 0), 4621); loin = Combattant(-2, 1, Case(0, 4));
            (fight, joueur) = Combat(1007, mant, loin);
            await Coup(fight, loin, joueur);
            Assert.False(Rate(fight, 1007));
            await Coup(fight, mant, joueur);
            Assert.True(Rate(fight, 1007));
        }

        [Fact]
        public async Task Frapper_depuis_la_bonne_place()
        {
            // 984 : en ligne avec la cible.
            var enLigne = Combattant(-1, 1, Case(3, 0));
            var enBiais = Combattant(-2, 1, Case(2, 1));
            var (fight, joueur) = Combat(984, enLigne, enBiais);
            await Coup(fight, enLigne, joueur);
            Assert.False(Rate(fight, 984));
            await Coup(fight, enBiais, joueur);
            Assert.True(Rate(fight, 984));

            // 1010 : aucun ennemi à 3 cases ou moins de celui qui frappe.
            var proche = Combattant(-1, 1, Case(2, 0));
            var loin = Combattant(-2, 1, Case(6, 0));
            (fight, joueur) = Combat(1010, loin);
            await Coup(fight, loin, joueur);
            Assert.False(Rate(fight, 1010));
            fight.AddOpponent(proche);
            await Coup(fight, loin, joueur);
            Assert.True(Rate(fight, 1010));
        }

        [Fact]
        public async Task Le_rat_noir_ne_prend_rien_tant_que_les_autres_sont_debout()
        {
            var rat = Combattant(-1, 1, 200, 939);
            var autre = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(1022, rat, autre);
            await Coup(fight, autre, joueur);
            Assert.False(Rate(fight, 1022));
            await Coup(fight, rat, joueur);
            Assert.True(Rate(fight, 1022));
        }

        [Fact]
        public async Task Les_ennemis_ne_se_frappent_pas_entre_eux()
        {
            var a = Combattant(-1, 1, 200);
            var b = Combattant(-2, 1, 210);
            var (fight, joueur) = Combat(1029, a, b);
            await Coup(fight, a, a);
            await Coup(fight, joueur, a);
            Assert.False(Rate(fight, 1029));
            await Coup(fight, b, a);
            Assert.True(Rate(fight, 1029));
        }

        [Fact]
        public async Task Une_seule_attaque_par_tour_sur_le_meme_ennemi()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(1051, a);
            W.TurnStarted(fight, joueur);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            W.TurnStarted(fight, joueur);
            await W.CastAsync(_stream, fight, joueur, 100, a, 1);
            Assert.False(Rate(fight, 1051));
            await W.CastAsync(_stream, fight, joueur, 101, a, 1);
            Assert.True(Rate(fight, 1051));

            // 1015 : trois par tour, pas quatre.
            a = Combattant(-1, 1, 200);
            (fight, joueur) = Combat(1015, a);
            W.TurnStarted(fight, joueur);
            for (int i = 0; i < 3; i++) await W.CastAsync(_stream, fight, joueur, 100 + i, a, 1);
            Assert.False(Rate(fight, 1015));
            await W.CastAsync(_stream, fight, joueur, 200, a, 1);
            Assert.True(Rate(fight, 1015));
        }

        // ─── Les débuts et fins de tour ──────────────────────────────────────────────

        [Fact]
        public async Task Finir_son_tour_en_ligne_avec_un_ennemi()
        {
            var a = Combattant(-1, 1, Case(3, 0));
            var (fight, joueur) = Combat(1037, a);
            W.TurnStarted(fight, joueur);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, 1037));
            a.CellId = Case(2, 2);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, 1037));

            // 985 : ni en ligne avec un ennemi, ni avec un allié.
            a = Combattant(-1, 1, Case(2, 2));
            (fight, joueur) = Combat(985, a);
            var ami = Combattant(11, 0, Case(3, 1)); fight.AddPlayer(ami);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, 985));
            ami.CellId = Case(0, 3);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, 985));
        }

        [Fact]
        public async Task Commencer_ou_finir_en_ligne_suffit_pour_1074()
        {
            var a = Combattant(-1, 1, Case(3, 0));
            var (fight, joueur) = Combat(1074, a);
            W.TurnStarted(fight, joueur);             // commence en ligne
            joueur.CellId = Case(1, 1);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, 1074));

            W.TurnStarted(fight, joueur);             // ni au début, ni à la fin
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, 1074));
        }

        [Fact]
        public async Task Distance_entre_allies_et_case_de_depart()
        {
            var (fight, joueur) = Combat(1053, Combattant(-1, 1, 200));
            var ami = Combattant(11, 0, Case(5, 0)); fight.AddPlayer(ami);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, 1053));
            ami.CellId = Case(4, 0);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, 1053));

            (fight, joueur) = Combat(1033, Combattant(-1, 1, 200));
            await W.FightStartedAsync(_stream, fight);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, 1033));
            joueur.CellId = Case(1, 0);
            await W.TurnEndedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, 1033));
        }

        [Fact]
        public async Task Debut_de_tour_des_ennemis()
        {
            // 986 : à partir du tour 2, l'ennemi commence collé à quelqu'un.
            var a = Combattant(-1, 1, Case(4, 4));
            var (fight, _) = Combat(986, a);
            await W.EnemyTurnStartedAsync(_stream, fight, a);
            Assert.False(Rate(fight, 986));                // tour 1 : rien
            Ronde(fight, 2);
            await W.EnemyTurnStartedAsync(_stream, fight, a);
            Assert.True(Rate(fight, 986));

            // 512 : les tamburáis (2469) jamais à 6 cases ou moins d'un allié ; les autres monstres, si.
            var tamb = Combattant(-1, 1, Case(3, 0), 2469);
            var autre = Combattant(-2, 1, Case(1, 0));
            (fight, _) = Combat(512, tamb, autre);
            Ronde(fight, 2);
            await W.EnemyTurnStartedAsync(_stream, fight, autre);
            Assert.False(Rate(fight, 512));
            await W.EnemyTurnStartedAsync(_stream, fight, tamb);
            Assert.True(Rate(fight, 512));
        }

        [Fact]
        public async Task Bozu_504_ne_juge_qu_a_partir_de_la_ronde_2()
        {
            // D1b-124 (QUESTIONS 4) : le script 17347 → 17348 pose son contrôle avec un délai de 1.
            var bozu = Combattant(-1, 1, Case(3, 0), 2477);
            var (fight, _) = Combat(504, bozu);
            await W.EnemyTurnStartedAsync(_stream, fight, bozu);
            Assert.False(Rate(fight, 504));
            Ronde(fight, 2);
            await W.EnemyTurnStartedAsync(_stream, fight, bozu);
            Assert.True(Rate(fight, 504));
        }

        [Fact]
        public async Task Chaque_ennemi_prend_un_coup_entre_ses_tours()
        {
            var a = Combattant(-1, 1, 200);
            var (fight, joueur) = Combat(1021, a);
            await W.EnemyTurnStartedAsync(_stream, fight, a);
            await Coup(fight, a, joueur);
            await W.EnemyTurnStartedAsync(_stream, fight, a);
            Assert.False(Rate(fight, 1021));
            await W.EnemyTurnStartedAsync(_stream, fight, a);
            Assert.True(Rate(fight, 1021));
        }

        [Fact]
        public async Task Pas_d_illusion_debout_au_tour_du_Chafer_Ronin()
        {
            var ronin = Combattant(-1, 1, 200, 3238);
            var (fight, _) = Combat(983, ronin);
            await W.EnemyTurnStartedAsync(_stream, fight, ronin);
            Assert.False(Rate(fight, 983));
            var copie = Combattant(-9, 1, 210); copie.EsIlusion = true; fight.AddOpponent(copie);
            await W.EnemyTurnStartedAsync(_stream, fight, ronin);
            Assert.True(Rate(fight, 983));
        }

        [Fact]
        public async Task Debut_de_tour_colle_au_Coralador_a_partir_du_tour_2()
        {
            var cora = Combattant(-1, 1, Case(1, 0), 1027);
            var (fight, joueur) = Combat(989, cora);
            Ronde(fight, 2);
            await W.AllyTurnStartedAsync(_stream, fight, joueur);
            Assert.False(Rate(fight, 989));
            cora.CellId = Case(3, 0);
            await W.AllyTurnStartedAsync(_stream, fight, joueur);
            Assert.True(Rate(fight, 989));
        }
    }
}

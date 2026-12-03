using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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
    /// Étape D1b-59 : les défis propres à un boss (monstres, sorts, états d'un boss nommés dans
    /// <c>datos/defis_boss.json</c>), un test par défi, chacun qui tient puis qui rate.
    /// </summary>
    [Collection("Défis")]
    public sealed class DefisPropresTests : IDisposable
    {
        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public DefisPropresTests()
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

        // ─── Le terrain et les gestes ────────────────────────────────────────────────

        private static readonly (int X, int Y) Centre = MapGeometry.CellToPoint(300);

        /// <summary>La case à (dx, dy) de la case 300.</summary>
        private static int Case(int dx, int dy) => MapGeometry.PointToCell(Centre.X + dx, Centre.Y + dy);

        private static long _prochain = -100;

        private static Fighter Monstre(int monstre, int cell = -1, long invocateur = 0) => new()
        {
            Id = --_prochain, TeamId = 1, CellId = cell < 0 ? Case(5, 5) : cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            Name = "m" + monstre, MaxMP = 3, CurrentMP = 3, IsMonster = true, Invocador = invocateur, MonsterId = monstre,
        };

        private static Fighter Joueur(long id, int cell) => new()
        {
            Id = id, TeamId = 0, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100, Name = "j" + id, MaxMP = 6, CurrentMP = 6,
        };

        private static (FightInstance Fight, Fighter Joueur) Combat(int defi, params Fighter[] ennemis)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Joueur(10, 300);
            fight.AddPlayer(joueur);
            foreach (var e in ennemis) fight.AddOpponent(e);
            fight.ChallengesFixed.Add((defi, 0, 0));
            return (fight, joueur);
        }

        private static void Ronde(FightInstance fight, int ronde)
            => typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, ronde);

        /// <summary>Raté : en fin de combat, le serveur range aussi les réussis dans ChallengesBroken (pour l'envoi) ;
        /// les ratés sont alors dans RetosFallidos.</summary>
        private static bool Rate(FightInstance fight, int defi)
            => (fight.ChallengesJudged ? fight.RetosFallidos : fight.ChallengesBroken)?.Contains(defi) == true;

        private async Task Tour(FightInstance f, Fighter qui)
        {
            W.TurnStarted(f, qui);
            await W.EnemyTurnStartedAsync(_stream, f, qui);
            await W.AllyTurnStartedAsync(_stream, f, qui);
        }

        private Task FinTour(FightInstance f, Fighter qui) => W.TurnEndedAsync(_stream, f, qui);

        private Task Coup(FightInstance f, Fighter qui, Fighter par, int element = 1, DamageSource d = DamageSource.Direct)
            => W.DamagedAsync(_stream, f, qui, 10, par, element, d);

        /// <summary>Le bus dit qu'un coup (avec son sort) est parti ; puis le surveillant le voit.</summary>
        private async Task CoupDeSort(FightInstance f, Fighter qui, Fighter par, int sort, int element = 1)
        {
            W.PropiosAlPerderVida(f, new PerdidaDeVida(qui.Id, par.Id, 10, element, sort, 96, DamageSource.Direct));
            await Coup(f, qui, par, element);
        }

        private async Task Mort(FightInstance f, Fighter qui, Fighter? par)
        {
            qui.TakeDamage(qui.CurrentHP);
            await W.DiedAsync(_stream, f, qui, par);
        }

        private static void Lance(FightInstance f, Fighter qui, int sort, Fighter? cible = null, string origine = "")
            => W.PropiosAlLanzar(f, qui, new Lanzamiento(sort, 1, cible?.CellId ?? 0, cible?.Id ?? 0, false, 3, origine));

        private static void Etat(FightInstance f, Fighter qui, int etat, Fighter par)
            => W.PropiosAlSaltarPor(f, qui, "EON" + etat, par);

        private Task Fin(FightInstance f) => W.FightEndedAsync(_stream, f, won: true);

        private static readonly int[] Kuapas = { 6229, 6230, 6231, 6203 };

        // ─── Le fichier ──────────────────────────────────────────────────────────────

        [Fact]
        public void Les_61_defis_propres_sont_dans_le_fichier_et_surveilles()
        {
            int[] propres =
            {
                451, 452, 453, 457, 458, 459, 460, 461, 467, 468, 469, 470, 471, 472, 478, 480, 483, 497, 498, 499, 500,
                502, 506, 511, 514, 515, 534, 977, 978, 981, 987, 991, 1002, 1012, 1014, 1018, 1019, 1020, 1024, 1025,
                1028, 1031, 1036, 1041, 1043, 1044, 1047, 1048, 1052, 1057, 1069, 1077, 1078, 1090, 1091, 1092, 1097,
                1278, 1279, 1280, 1406,
            };
            Assert.Equal(61, propres.Length);
            Assert.All(propres, id => Assert.Equal(W.GuionDeJefe, W.Regla(id)));
        }

        // ─── Kuapas et pepinobuses ───────────────────────────────────────────────────

        [Fact]
        public async Task Kuapas_par_les_pepinobuses_451()
        {
            var kuapa = Monstre(6229); var kuapa2 = Monstre(6230); var pepino = Monstre(6233);
            var (fight, joueur) = Combat(451, kuapa, kuapa2, pepino);
            await Mort(fight, kuapa, pepino);
            Assert.False(Rate(fight, 451));
            await Mort(fight, kuapa2, joueur);
            Assert.True(Rate(fight, 451));
        }

        [Fact]
        public async Task Un_kuapa_doit_en_achever_un_autre_452()
        {
            var a = Monstre(6229); var b = Monstre(6230);
            var (fight, joueur) = Combat(452, a, b);
            await Mort(fight, a, joueur);
            await Fin(fight);
            Assert.True(Rate(fight, 452));

            var c = Monstre(6229); var d = Monstre(6230);
            (fight, _) = Combat(452, c, d);
            await Mort(fight, c, d);
            await Fin(fight);
            Assert.False(Rate(fight, 452));
        }

        [Fact]
        public async Task Pepinobus_jamais_acheve_par_un_allie_453()
        {
            var p1 = Monstre(6233); var p2 = Monstre(6234); var kuapa = Monstre(6229);
            var (fight, joueur) = Combat(453, p1, p2, kuapa);
            await Mort(fight, p1, kuapa);
            Assert.False(Rate(fight, 453));
            await Mort(fight, p2, joueur);
            Assert.True(Rate(fight, 453));
        }

        [Theory]
        [InlineData(457, 6203)]   // kuanuto
        [InlineData(458, 6229)]   // kukumi
        [InlineData(459, 6230)]   // kuakai
        [InlineData(460, 6231)]   // kuapatán
        public async Task Les_kuapas_acheves_par_le_bon_457_458_459_460(int defi, int tueur)
        {
            int autre = Kuapas.First(k => k != tueur);
            var bourreau = Monstre(tueur); var v1 = Monstre(autre); var v2 = Monstre(autre);
            var (fight, joueur) = Combat(defi, bourreau, v1, v2);
            await Mort(fight, v1, bourreau);
            Assert.False(Rate(fight, defi));
            await Mort(fight, v2, joueur);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Deux_kuapas_d_une_seule_explosion_461()
        {
            var a = Monstre(6229); var b = Monstre(6230); var pepino = Monstre(6233); var pepino2 = Monstre(6234);
            var (fight, _) = Combat(461, a, b, pepino, pepino2);
            await Mort(fight, a, pepino);
            await Mort(fight, b, pepino2);   // deux explosions différentes
            await Fin(fight);
            Assert.True(Rate(fight, 461));

            var c = Monstre(6229); var d = Monstre(6230); var p = Monstre(6233);
            (fight, _) = Combat(461, c, d, p);
            await Mort(fight, c, p);
            await Mort(fight, d, p);
            await Fin(fight);
            Assert.False(Rate(fight, 461));
        }

        [Fact]
        public async Task Pepinobus_sans_degats_1036()
        {
            var nagate = Monstre(6256); var pepino = Monstre(6233);
            var (fight, joueur) = Combat(1036, nagate, pepino);
            await Coup(fight, nagate, joueur);
            Assert.False(Rate(fight, 1036));
            await Coup(fight, pepino, nagate);   // même de la main d'un monstre
            Assert.True(Rate(fight, 1036));
        }

        // ─── Disciples (souffles du Wukin et du Wukang) ──────────────────────────────

        [Theory]
        [InlineData(467, 1860, 1861)]
        [InlineData(468, 1861, 1860)]
        public async Task Les_disciples_d_un_souffle_d_abord_467_468(int defi, int premier, int autre)
        {
            var a = Monstre(6212); a.Buffs.PonerEstado(premier);
            var b = Monstre(6213); b.Buffs.PonerEstado(autre);
            var (fight, joueur) = Combat(defi, a, b);
            await Mort(fight, a, joueur);
            Assert.False(Rate(fight, defi));

            var c = Monstre(6212); c.Buffs.PonerEstado(premier);
            var d = Monstre(6213); d.Buffs.PonerEstado(autre);
            (fight, joueur) = Combat(defi, c, d);
            await Mort(fight, d, joueur);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Kurookin_acheve_invisible_469()
        {
            var k1 = Monstre(6215); k1.Buffs.PonerEstado(1870);
            var k2 = Monstre(6215);
            var (fight, joueur) = Combat(469, k1, k2);
            await Mort(fight, k1, joueur);
            Assert.False(Rate(fight, 469));
            await Mort(fight, k2, joueur);
            Assert.True(Rate(fight, 469));
        }

        [Fact]
        public async Task Aucun_piege_Stratus_ne_se_declenche_470()
        {
            var ino = Monstre(6214);
            var (fight, joueur) = Combat(470, ino);
            Lance(fight, ino, 16648);   // pose le piège : rien
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 470));
            Lance(fight, ino, 16649, joueur, "piege");   // il saute
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 470));
        }

        [Fact]
        public async Task Pas_de_degats_sous_Armure_de_vent_471()
        {
            var a = Monstre(6213); var b = Monstre(6213); b.Buffs.PonerEstado(1959);
            var (fight, joueur) = Combat(471, a, b);
            await Coup(fight, a, joueur);
            Assert.False(Rate(fight, 471));
            await Coup(fight, b, joueur);
            Assert.True(Rate(fight, 471));
        }

        [Fact]
        public async Task Kang_fu_acheve_sous_Rinku_472()
        {
            var kinfu = Monstre(6212); kinfu.Buffs.PonerEstado(1860);
            var kangfu = Monstre(6213); kangfu.Buffs.PonerEstado(1861); kangfu.Buffs.PonerEstado(1869);
            var kangfu2 = Monstre(6213); kangfu2.Buffs.PonerEstado(1861);
            var (fight, joueur) = Combat(472, kinfu, kangfu, kangfu2);
            await Mort(fight, kinfu, joueur);   // pas de la règle
            await Mort(fight, kangfu, joueur);   // sous Rinku
            Assert.False(Rate(fight, 472));
            await Mort(fight, kangfu2, joueur);
            Assert.True(Rate(fight, 472));
        }

        [Fact]
        public async Task Souffle_du_Wukin_acheve_sous_Air_contraire_478()
        {
            var a = Monstre(6212); a.Buffs.PonerEstado(1860); a.Buffs.PonerEstado(1965);
            var b = Monstre(6212); b.Buffs.PonerEstado(1860);
            var (fight, joueur) = Combat(478, a, b);
            await Mort(fight, a, joueur);
            Assert.False(Rate(fight, 478));
            await Mort(fight, b, joueur);
            Assert.True(Rate(fight, 478));
        }

        [Fact]
        public async Task Vent_contraire_corps_a_corps_ou_distance_selon_le_souffle_1041()
        {
            var wukin = Monstre(6213, Case(1, 0)); wukin.Buffs.PonerEstado(1860);
            var wukang = Monstre(6213, Case(4, 0)); wukang.Buffs.PonerEstado(1861);
            var (fight, joueur) = Combat(1041, Monstre(6212), wukin, wukang);
            await Coup(fight, wukin, joueur);    // au contact : bien
            await Coup(fight, wukang, joueur);   // à distance : bien
            Assert.False(Rate(fight, 1041));
            wukin.CellId = Case(3, 0);
            await Coup(fight, wukin, joueur);    // le Wukin pris à distance
            Assert.True(Rate(fight, 1041));
        }

        // ─── Tanukis, bulbes ─────────────────────────────────────────────────────────

        [Fact]
        public async Task Deux_tanukis_dans_le_meme_tour_480()
        {
            var a = Monstre(6219); var b = Monstre(6220); var c = Monstre(6221); var d = Monstre(6222);
            var (fight, joueur) = Combat(480, a, b);
            await Tour(fight, joueur);
            await Mort(fight, a, joueur);
            await Mort(fight, b, joueur);
            await Fin(fight);
            Assert.False(Rate(fight, 480));

            (fight, joueur) = Combat(480, c, d);
            await Tour(fight, joueur);
            await Mort(fight, c, joueur);
            Ronde(fight, 2);
            await Tour(fight, joueur);
            await Mort(fight, d, joueur);
            await Fin(fight);
            Assert.True(Rate(fight, 480));
        }

        [Fact]
        public async Task Memoire_elementale_483()
        {
            var bulbe = Monstre(6322);
            var (fight, joueur) = Combat(483, bulbe);
            W.PropiosAlPerderVida(fight, new PerdidaDeVida(joueur.Id, bulbe.Id, 10, 2, 0, 98, DamageSource.Direct));   // feu reçu
            await Tour(fight, joueur);
            await Coup(fight, bulbe, joueur, element: 2);   // feu : permis
            Assert.False(Rate(fight, 483));
            await Coup(fight, bulbe, joueur, element: 3);   // eau : jamais reçu
            Assert.True(Rate(fight, 483));
        }

        // ─── Majaros, kopias, kaonashi, tsukinoichi, jiangshi, kabushido ─────────────

        [Fact]
        public async Task Majaro_sans_degats_avec_ses_deux_pupilles_497()
        {
            var majaro = Monstre(6389);
            var (fight, joueur) = Combat(497, majaro);
            majaro.Buffs.PonerEstado(2024);
            await Coup(fight, majaro, joueur);
            Assert.False(Rate(fight, 497));
            majaro.Buffs.PonerEstado(2025);
            await Coup(fight, majaro, joueur);
            Assert.True(Rate(fight, 497));
        }

        [Fact]
        public async Task Majaros_acheves_sans_pupilles_498()
        {
            var m1 = Monstre(6389); var m2 = Monstre(6389); m2.Buffs.PonerEstado(2024);
            var (fight, joueur) = Combat(498, m1, m2);
            await Mort(fight, m1, joueur);
            Assert.False(Rate(fight, 498));
            await Mort(fight, m2, joueur);
            Assert.True(Rate(fight, 498));
        }

        [Fact]
        public async Task Kopias_achevees_par_la_Lanterne_499()
        {
            var bakazako = Monstre(6390);
            var k1 = Monstre(6396, invocateur: bakazako.Id); var k2 = Monstre(6396, invocateur: bakazako.Id);
            var (fight, joueur) = Combat(499, bakazako, k1, k2);
            W.PropiosAlPerderVida(fight, new PerdidaDeVida(k1.Id, joueur.Id, 10, 1, 17295, 96, DamageSource.Glyph));
            await Mort(fight, k1, joueur);
            Assert.False(Rate(fight, 499));
            await CoupDeSort(fight, k2, joueur, 161);
            await Mort(fight, k2, joueur);
            Assert.True(Rate(fight, 499));
        }

        [Fact]
        public async Task Un_bakazako_invoque_huit_kopias_500()
        {
            var bakazako = Monstre(6390);
            var (fight, joueur) = Combat(500, bakazako);
            for (int i = 0; i < 7; i++) fight.AddOpponent(Monstre(6396, invocateur: bakazako.Id));
            await Tour(fight, bakazako);
            await Fin(fight);
            Assert.True(Rate(fight, 500));

            var autre = Monstre(6390);
            (fight, _) = Combat(500, autre);
            for (int i = 0; i < 8; i++) fight.AddOpponent(Monstre(6396, invocateur: autre.Id));
            await Tour(fight, autre);
            await Fin(fight);
            Assert.False(Rate(fight, 500));
        }

        [Fact]
        public async Task Kaokurimono_acheve_avant_le_tour_de_son_invocateur_502()
        {
            var kaonashi = Monstre(6391);
            var (fight, joueur) = Combat(502, kaonashi);
            var kao = Monstre(6401, invocateur: kaonashi.Id);
            fight.AddOpponent(kao);
            await Mort(fight, kao, joueur);
            await Tour(fight, kaonashi);
            Assert.False(Rate(fight, 502));
            fight.AddOpponent(Monstre(6401, invocateur: kaonashi.Id));
            await Tour(fight, kaonashi);
            Assert.True(Rate(fight, 502));
        }

        [Theory]
        [InlineData(506)]
        [InlineData(1057)]
        public async Task Aucun_allie_ne_lance_la_Lanterne_506_1057(int defi)
        {
            var (fight, joueur) = Combat(defi, Monstre(6394));
            Lance(fight, joueur, 161);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, defi));
            Lance(fight, joueur, 17295);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Tsukinoichi_achevee_sous_Demi_lune_511()
        {
            var t1 = Monstre(6383); t1.Buffs.PonerEstado(2084); var t2 = Monstre(6383);
            var (fight, joueur) = Combat(511, t1, t2);
            await Mort(fight, t1, joueur);
            Assert.False(Rate(fight, 511));
            await Mort(fight, t2, joueur);
            Assert.True(Rate(fight, 511));
        }

        [Fact]
        public async Task Jiangshi_attaque_a_distance_entre_ses_tours_514()
        {
            var jiang = Monstre(6386, Case(4, 0));
            var (fight, joueur) = Combat(514, jiang);
            await Tour(fight, jiang);                 // ronde 1 : il joue
            Ronde(fight, 2);
            await Coup(fight, jiang, joueur);         // à 4 cases
            await Tour(fight, jiang);
            Assert.False(Rate(fight, 514));
            jiang.CellId = Case(1, 0);
            await Coup(fight, jiang, joueur);         // au contact seulement
            await Tour(fight, jiang);
            Assert.True(Rate(fight, 514));
        }

        [Fact]
        public async Task Kabushido_lance_Shishi_Sonson_a_chaque_tour_515()
        {
            var kabu = Monstre(6387);
            var (fight, _) = Combat(515, kabu);
            await Tour(fight, kabu);
            Lance(fight, kabu, 17437);
            await FinTour(fight, kabu);
            Assert.False(Rate(fight, 515));
            await Tour(fight, kabu);
            Lance(fight, kabu, 17435);
            await FinTour(fight, kabu);
            Assert.True(Rate(fight, 515));
        }

        [Fact]
        public async Task Seul_le_Shogun_subit_la_Lanterne_1052()
        {
            var shogun = Monstre(6388); var tsuki = Monstre(6383);
            var (fight, joueur) = Combat(1052, shogun, tsuki);
            await CoupDeSort(fight, shogun, joueur, 17295);
            Assert.False(Rate(fight, 1052));
            await CoupDeSort(fight, tsuki, joueur, 17295);
            Assert.True(Rate(fight, 1052));
        }

        // ─── Kabaal ──────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Aucun_bras_demoniaque_invoque_534()
        {
            var bel = Monstre(6651);
            var (fight, joueur) = Combat(534, bel);
            await Tour(fight, bel);
            Assert.False(Rate(fight, 534));
            fight.AddOpponent(Monstre(6655, invocateur: bel.Id));
            await FinTour(fight, bel);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 534));
        }

        // ─── Défis de boss de donjon ─────────────────────────────────────────────────

        [Fact]
        public async Task Chadalid_ne_finit_pas_au_contact_et_ses_chadaribs_intacts_977()
        {
            var chadalid = Monstre(4051, Case(3, 0));
            var (fight, joueur) = Combat(977, chadalid);
            await FinTour(fight, chadalid);
            Assert.False(Rate(fight, 977));
            chadalid.CellId = Case(1, 0);
            await FinTour(fight, chadalid);
            Assert.True(Rate(fight, 977));

            var chadalid2 = Monstre(4051, Case(3, 0));
            var chadarib = Monstre(4052, Case(5, 0), invocateur: chadalid2.Id);
            (fight, joueur) = Combat(977, chadalid2, chadarib);
            await Coup(fight, chadarib, joueur);
            Assert.True(Rate(fight, 977));
        }

        [Fact]
        public async Task Invocations_du_Tournesol_achevees_avant_leur_deuxieme_tour_978()
        {
            var tournesol = Monstre(799);
            var rose = Monstre(78, invocateur: tournesol.Id);
            var (fight, _) = Combat(978, tournesol, rose);
            await Tour(fight, rose);
            Assert.False(Rate(fight, 978));
            await Tour(fight, rose);
            Assert.True(Rate(fight, 978));
        }

        [Fact]
        public async Task Aucun_ashi_magari_ne_tombe_981()
        {
            var boss = Monstre(2975); var ashi = Monstre(2976, invocateur: boss.Id);
            var (fight, joueur) = Combat(981, boss, ashi);
            await Coup(fight, ashi, joueur);
            Assert.False(Rate(fight, 981));
            await Mort(fight, ashi, boss);   // même tué par les siens
            Assert.True(Rate(fight, 981));
        }

        [Fact]
        public async Task Seuls_les_insoignables_achevent_987()
        {
            var a = Monstre(792); var b = Monstre(792);
            var (fight, joueur) = Combat(987, a, b);
            joueur.Buffs.PonerEstado(76);
            await Mort(fight, a, joueur);
            Assert.False(Rate(fight, 987));
            joueur.Buffs.QuitarEstado(76);
            await Mort(fight, b, joueur);
            Assert.True(Rate(fight, 987));
        }

        [Fact]
        public async Task Shin_Larva_frappee_seulement_sous_Enfoncement_991()
        {
            var shin = Monstre(457); var larve = Monstre(412);
            var (fight, joueur) = Combat(991, shin, larve);
            await Coup(fight, larve, joueur);   // pas la Shin Larva
            joueur.Buffs.PonerEstado(4256);
            await Coup(fight, shin, joueur);
            Assert.False(Rate(fight, 991));
            joueur.Buffs.QuitarEstado(4256);
            await Coup(fight, shin, joueur);
            Assert.True(Rate(fight, 991));
        }

        [Fact]
        public async Task Avec_la_Cawotte_seul_le_Wey_Wabbit_prend_des_degats_1002()
        {
            var wabbit = Monstre(180); var garde = Monstre(181);
            var (fight, joueur) = Combat(1002, wabbit, garde);
            await Coup(fight, garde, joueur);   // pas de Cawotte : permis
            fight.AddOpponent(Monstre(3458, invocateur: wabbit.Id));
            await Coup(fight, wabbit, joueur);
            Assert.False(Rate(fight, 1002));
            await Coup(fight, garde, joueur);
            Assert.True(Rate(fight, 1002));
        }

        [Fact]
        public async Task Oeuf_de_Tregenaire_acheve_avant_le_tour_de_Lasoberane_1012()
        {
            var boss = Monstre(3996);
            var (fight, _) = Combat(1012, boss);
            await Tour(fight, boss);
            fight.AddOpponent(Monstre(3997, invocateur: boss.Id));
            Assert.False(Rate(fight, 1012));
            await Tour(fight, boss);
            Assert.True(Rate(fight, 1012));
        }

        [Fact]
        public async Task Aucun_allie_transforme_par_le_Trankitronko_1014()
        {
            var boss = Monstre(670);
            var (fight, joueur) = Combat(1014, boss);
            Lance(fight, boss, 605, boss);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1014));
            Lance(fight, boss, 607, joueur);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1014));
        }

        [Fact]
        public async Task Les_totems_de_Darkli_Moon_ne_perdent_pas_de_vie_1018()
        {
            var moon = Monstre(226); var totem = Monstre(2815, invocateur: -1);
            var (fight, joueur) = Combat(1018, moon, totem);
            await Coup(fight, moon, joueur);
            Assert.False(Rate(fight, 1018));
            await Coup(fight, totem, joueur);
            Assert.True(Rate(fight, 1018));
        }

        [Fact]
        public async Task Marionnettes_dans_l_ordre_d_invocation_1019()
        {
            var maitre = Monstre(3476);
            var (fight, joueur) = Combat(1019, maitre);
            var blanche = Monstre(3477, invocateur: maitre.Id); fight.AddOpponent(blanche);
            await FinTour(fight, maitre);
            var bleue = Monstre(3478, invocateur: maitre.Id); fight.AddOpponent(bleue);
            var rouge = Monstre(3479, invocateur: maitre.Id); fight.AddOpponent(rouge);
            await FinTour(fight, maitre);
            await Mort(fight, blanche, joueur);
            Assert.False(Rate(fight, 1019));
            await Mort(fight, rouge, joueur);   // la bleue est d'avant
            Assert.True(Rate(fight, 1019));
        }

        [Fact]
        public async Task Pas_plus_de_deux_Rasboul_mineurs_au_tour_de_Silf_1020()
        {
            var silf = Monstre(1071);
            var (fight, _) = Combat(1020, silf, Monstre(1084), Monstre(1084));
            await Tour(fight, silf);
            Assert.False(Rate(fight, 1020));
            fight.AddOpponent(Monstre(1084));
            await Tour(fight, silf);
            Assert.True(Rate(fight, 1020));
        }

        [Fact]
        public async Task Une_seule_explosion_de_bourgeon_par_allie_1024()
        {
            var kod = Monstre(6326); var b1 = Monstre(6328, invocateur: kod.Id); var b2 = Monstre(6328, invocateur: kod.Id);
            var (fight, joueur) = Combat(1024, kod, b1, b2);
            await CoupDeSort(fight, joueur, b1, 16951);
            await CoupDeSort(fight, joueur, b1, 16951);   // le même bourgeon : une seule explosion
            Assert.False(Rate(fight, 1024));
            await CoupDeSort(fight, joueur, b2, 16951);
            Assert.True(Rate(fight, 1024));
        }

        [Fact]
        public async Task Une_pupuce_ne_change_d_etat_qu_une_fois_par_tour_1025()
        {
            // D1b-124 : la mutation des Tipoune, Tipoude et Tipoutre part sur un coup au corps à corps (DM).
            var pou = Monstre(4278); var pupuce = Monstre(4279, invocateur: pou.Id);
            var (fight, joueur) = Combat(1025, pou, pupuce);
            Assert.NotEmpty(W.Watched);   // abonné au bus
            void Mute()
            {
                FightEvents.AvisarLanza(fight, joueur, new Lanzamiento(141, 1, pupuce.CellId, pupuce.Id, false, 3));
                FightEvents.AvisarSalta(fight, pupuce, EffectEngine.CuandoMePeganDeCerca);
            }
            Mute();
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1025));
            await FinTour(fight, pupuce);   // le tour global suivant
            Ronde(fight, 2);
            Mute();
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1025));
            Mute();
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1025));
        }

        [Fact]
        public async Task Minotoror_intouche_tant_qu_un_tofu_est_la_1028()
        {
            var mino = Monstre(121);
            var (fight, joueur) = Combat(1028, mino);
            await Coup(fight, mino, joueur);   // pas de tofu
            Assert.False(Rate(fight, 1028));
            fight.AddOpponent(Monstre(120, invocateur: mino.Id));
            await Coup(fight, mino, joueur);
            Assert.True(Rate(fight, 1028));
        }

        [Fact]
        public async Task Coquilles_achevees_avant_leur_troisieme_tour_et_sans_exploser_sur_un_allie_1031()
        {
            var coco = Monstre(854); var coquille = Monstre(5815, invocateur: coco.Id);
            var (fight, joueur) = Combat(1031, coco, coquille);
            await Tour(fight, coquille);
            await Tour(fight, coquille);
            Assert.False(Rate(fight, 1031));
            await Tour(fight, coquille);
            Assert.True(Rate(fight, 1031));

            var coco2 = Monstre(854); var coq2 = Monstre(5818, invocateur: coco2.Id);
            (fight, joueur) = Combat(1031, coco2, coq2);
            await CoupDeSort(fight, joueur, coq2, 265);
            Assert.True(Rate(fight, 1031));
        }

        [Fact]
        public async Task Personne_ne_subit_Kawabunga_1043()
        {
            var sfinter = Monstre(943); var tortue = Monstre(944, invocateur: sfinter.Id);
            var (fight, joueur) = Combat(1043, sfinter, tortue);
            await CoupDeSort(fight, joueur, tortue, 1016);
            Assert.False(Rate(fight, 1043));
            await CoupDeSort(fight, joueur, tortue, 1019);
            Assert.True(Rate(fight, 1043));
        }

        [Fact]
        public async Task Aucun_degat_d_un_Hamrack_1044()
        {
            var ben = Monstre(2877); var hamrack = Monstre(2955, invocateur: ben.Id);
            var (fight, joueur) = Combat(1044, ben, hamrack);
            await CoupDeSort(fight, joueur, ben, 2298);
            Assert.False(Rate(fight, 1044));
            await CoupDeSort(fight, joueur, hamrack, 682);
            Assert.True(Rate(fight, 1044));
        }

        [Fact]
        public async Task Ennemis_frappes_sous_un_glyphe_du_disciple_1047()
        {
            var kimbo = Monstre(1045);
            var (fight, joueur) = Combat(1047, kimbo);
            kimbo.Buffs.PonerEstado(29);
            await Coup(fight, kimbo, joueur);
            Assert.False(Rate(fight, 1047));
            kimbo.Buffs.QuitarEstado(29);
            await Coup(fight, kimbo, joueur);
            Assert.True(Rate(fight, 1047));
        }

        [Fact]
        public async Task Personne_ne_subit_Destins_1048()
        {
            var minotot = Monstre(827);
            var (fight, joueur) = Combat(1048, minotot);
            Lance(fight, minotot, 813, joueur);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1048));
            Lance(fight, minotot, 812, joueur);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1048));
        }

        [Fact]
        public async Task Zombi_acheve_loin_de_tout_le_monde_1069()
        {
            var sylargh = Monstre(3409, Case(10, 0));
            var z1 = Monstre(3410, Case(-6, 3)); z1.Buffs.PonerEstado(74);
            var z2 = Monstre(3410, Case(3, 0)); z2.Buffs.PonerEstado(74);
            var (fight, joueur) = Combat(1069, sylargh, z1, z2);
            await Mort(fight, z1, joueur);   // à plus de 5 cases de tous
            Assert.False(Rate(fight, 1069));
            await Mort(fight, z2, joueur);   // à 3 cases du joueur
            Assert.True(Rate(fight, 1069));
        }

        [Fact]
        public async Task Malamibe_achevee_avant_son_tour_1077()
        {
            var proto = Monstre(3828); var mala = Monstre(3822);
            var (fight, _) = Combat(1077, proto, mala);
            await Tour(fight, proto);
            Assert.False(Rate(fight, 1077));
            await Tour(fight, mala);
            Assert.True(Rate(fight, 1077));
        }

        [Fact]
        public async Task Tous_les_ennemis_dans_la_meme_ronde_1078()
        {
            var vortex = Monstre(3835); var autre = Monstre(3836);
            var (fight, joueur) = Combat(1078, vortex, autre);
            Ronde(fight, 3);
            await Mort(fight, autre, joueur);
            fight.KilledOnRound[autre.Id] = 3;
            Ronde(fight, 4);
            await Mort(fight, vortex, joueur);
            fight.KilledOnRound[vortex.Id] = 4;
            await Fin(fight);
            Assert.True(Rate(fight, 1078));
        }

        [Fact]
        public async Task Seuls_les_allies_sans_maladie_frappent_1090()
        {
            var corruption = Monstre(6026);
            var (fight, joueur) = Combat(1090, corruption);
            await Coup(fight, corruption, joueur);
            Assert.False(Rate(fight, 1090));
            joueur.Buffs.PonerEstado(1600);   // Brutalyte 1
            await Coup(fight, corruption, joueur);
            Assert.True(Rate(fight, 1090));
        }

        [Theory]
        [InlineData(1091, 5955, 5979)]
        [InlineData(1097, 6792, 6793)]
        public async Task Les_allies_n_achevent_pas_les_invocations_nommees_1091_1097(int defi, int boss, int invocation)
        {
            var chef = Monstre(boss); var a = Monstre(invocation, invocateur: chef.Id); var b = Monstre(invocation, invocateur: chef.Id);
            var (fight, joueur) = Combat(defi, chef, a, b);
            await Mort(fight, a, chef);
            Assert.False(Rate(fight, defi));
            await Mort(fight, b, joueur);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Misere_d_abord_1092()
        {
            var misere = Monstre(5990); var autre = Monstre(5991);
            var (fight, joueur) = Combat(1092, misere, autre);
            await Mort(fight, autre, joueur);
            Assert.True(Rate(fight, 1092));

            var m2 = Monstre(5990); var a2 = Monstre(5991);
            (fight, joueur) = Combat(1092, m2, a2);
            await Mort(fight, m2, joueur);
            await Mort(fight, a2, joueur);
            Assert.False(Rate(fight, 1092));
        }

        [Fact]
        public async Task Pas_plus_d_un_Kipik_a_la_fin_du_tour_du_Pikabeto_1278()
        {
            var pika = Monstre(1179);
            var (fight, _) = Combat(1278, pika, Monstre(849, invocateur: pika.Id));
            await FinTour(fight, pika);
            Assert.False(Rate(fight, 1278));
            fight.AddOpponent(Monstre(849, invocateur: pika.Id));
            await FinTour(fight, pika);
            Assert.True(Rate(fight, 1278));
        }

        [Fact]
        public async Task Papa_Nowel_separe_ne_prend_plus_de_degats_1279()
        {
            var papa = Monstre(872);
            var (fight, joueur) = Combat(1279, papa);
            await Coup(fight, papa, joueur);   // avant Séparé : permis
            Etat(fight, papa, 17, papa);
            Assert.False(Rate(fight, 1279));
            await Coup(fight, papa, joueur);
            Assert.True(Rate(fight, 1279));

            var papa2 = Monstre(872);
            (fight, joueur) = Combat(1279, papa2);
            await Mort(fight, papa2, joueur);   // achevé avant d'être Séparé
            Assert.True(Rate(fight, 1279));
        }

        [Fact]
        public async Task Une_marionnette_avant_Papa_Nowel_1280()
        {
            var papa = Monstre(1194); var mario = Monstre(1190, invocateur: papa.Id);
            var (fight, joueur) = Combat(1280, papa, mario);
            await Mort(fight, mario, joueur);
            await Mort(fight, papa, joueur);
            Assert.False(Rate(fight, 1280));

            var papa2 = Monstre(1194);
            (fight, joueur) = Combat(1280, papa2, Monstre(1190, invocateur: papa2.Id));
            await Mort(fight, papa2, joueur);
            Assert.True(Rate(fight, 1280));
        }

        [Fact]
        public async Task Aucun_eclat_Kao_quand_un_ennemi_tombe_1406()
        {
            var pretresse = Monstre(5666); var garde = Monstre(5665); var garde2 = Monstre(5665);
            var (fight, joueur) = Combat(1406, pretresse, garde, garde2);
            await Mort(fight, garde, joueur);
            Assert.False(Rate(fight, 1406));
            fight.AddOpponent(Monstre(5667, invocateur: pretresse.Id));
            await Mort(fight, garde2, joueur);
            Assert.True(Rate(fight, 1406));
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Defis
{
    /// <summary>
    /// Étape D1b-124 (lot J06) : les défis dont le script est dans les données du client (effets 2876 et
    /// 2877), chacun qui tient puis qui rate. Les signaux passent par le vrai bus du combat
    /// (<see cref="FightEvents"/>), et la dernière partie joue les vrais sorts de world.db dans le moteur.
    /// </summary>
    [Collection("Défis")]
    public sealed class DefisScriptsTests : IDisposable
    {
        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public DefisScriptsTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
            Challenges.Initialize();
            Assert.NotEmpty(W.Watched);   // le surveillant est abonné au bus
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

        private static int Case(int dx, int dy) => MapGeometry.PointToCell(Centre.X + dx, Centre.Y + dy);

        private static long _prochain = -100;

        private static Fighter Monstre(int monstre, int cell = -1, long invocateur = 0) => new()
        {
            Id = --_prochain, TeamId = 1, CellId = cell < 0 ? Case(3, 0) : cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            Name = "m" + monstre, MaxMP = 3, CurrentMP = 3, MaxAP = 10, CurrentAP = 10, IsMonster = true, Invocador = invocateur,
            MonsterId = monstre,
        };

        private static Fighter Joueur(long id, int cell) => new()
        {
            Id = id, TeamId = 0, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100, Name = "j" + id,
            MaxMP = 6, CurrentMP = 6, MaxAP = 12, CurrentAP = 12,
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

        private static Fighter Allie(FightInstance fight, long id = 11, int cell = -1)
        {
            var allie = Joueur(id, cell < 0 ? Case(0, 2) : cell);
            fight.AddPlayer(allie);
            return allie;
        }

        private static void Ronde(FightInstance fight, int ronde)
            => typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, ronde);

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

        private async Task Mort(FightInstance f, Fighter qui, Fighter? par)
        {
            qui.TakeDamage(qui.CurrentHP);
            await W.DiedAsync(_stream, f, qui, par);
        }

        private Task Debut(FightInstance f) => W.FightStartedAsync(_stream, f);

        private Task Fin(FightInstance f) => W.FightEndedAsync(_stream, f, won: true);

        private static void Entre(FightInstance f, Fighter qui, int etat, Fighter par)
        {
            qui.Buffs.PonerEstado(etat);
            FightEvents.AvisarSaltaPor(f, qui, EffectEngine.AlPonerseElEstado(etat), par);
        }

        /// <summary>Un état qui tombe avec son envoûtement : seul le bus des déclencheurs le dit.</summary>
        private static void Perd(FightInstance f, Fighter qui, int etat)
        {
            qui.Buffs.QuitarEstado(etat);
            FightEvents.AvisarSalta(f, qui, EffectEngine.AlQuitarseElEstado(etat));
        }

        private static void Lance(FightInstance f, Fighter qui, int sort)
            => FightEvents.AvisarLanza(f, qui, new Lanzamiento(sort, 1, qui.CellId, 0, false, 3));

        private static void Glyphe(FightInstance f, Fighter dueno, int sort, params int[] cases)
            => f.Poner(new Glifo(dueno.Id, cases, sort, 1, 0, 0, "", Disparo.AlEmpezarElTurno));

        private static void EstFrappe(FightInstance f, Fighter qui, Fighter par, string declencheur)
        {
            f.TriggeringAttacker = par;
            FightEvents.AvisarSalta(f, qui, declencheur);
            f.TriggeringAttacker = null;
        }

        // ─── Le fichier ──────────────────────────────────────────────────────────────

        private static readonly int[] Nouveaux =
        {
            225, 296, 355, 395, 473, 474, 475, 476, 477, 479, 482, 487, 488, 501, 503, 505, 507, 522, 523, 524, 529, 537,
            992, 1004, 1006, 1027, 1030, 1034, 1040, 1042, 1046, 1068, 1076, 1079, 1082, 1086, 1087, 1088, 1089, 1093,
            1094, 1095, 1096, 1098, 1405, 2090,
        };

        [Fact]
        public void Les_46_defis_des_scripts_officiels_sont_surveilles()
        {
            Assert.Equal(46, Nouveaux.Length);
            Assert.All(Nouveaux, id => Assert.Equal(W.GuionDeJefe, W.Regla(id)));
            Assert.All(Nouveaux, id => Assert.True(W.SabeVigilar(id)));
        }

        [Fact]
        public void Chaque_regle_de_ces_defis_dit_sa_source()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Astresang.Launcher.Paths.Resolve(W.FicheroJefes)));
            foreach (var r in doc.RootElement.GetProperty("reglas").EnumerateArray())
            {
                if (!r.GetProperty("retos").EnumerateArray().Any(x => Nouveaux.Contains(x.GetInt32()))) continue;
                Assert.True(r.TryGetProperty("fuente", out var source) && source.GetString()!.StartsWith("Client 3.6.10.11"),
                            "règle sans source : " + r.GetRawText());
            }
        }

        [Theory]
        [InlineData(2086)]   // état 6311 : aucun lanceur dans les données du client
        [InlineData(489)]    // BV=0 : le modèle, sans monstre
        [InlineData(492)]
        [InlineData(872)]    // compagnons
        [InlineData(957)]
        [InlineData(1277)]
        public void Sans_source_ou_sans_monstre_rien_n_est_surveille(int defi)
        {
            Assert.False(W.SabeVigilar(defi));
            Assert.Equal(0, Challenges.BonusOf(defi).Xp);
        }

        // ─── Les critères qui n'étaient pas traduits ─────────────────────────────────

        [Theory]
        [InlineData(225, 2968)]
        [InlineData(296, 3534)]
        [InlineData(395, 5110)]
        public async Task Que_des_sorts_pendant_son_tour(int defi, int boss)
        {
            var chef = Monstre(boss);
            var (fight, joueur) = Combat(defi, chef);
            await Tour(fight, joueur);
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(chef.Id, joueur.Id, 10, 1, 141, 97, DamageSource.Direct));
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(chef.Id, joueur.Id, 10, 1, 0, 0, DamageSource.Collision));
            await Coup(fight, chef, joueur);
            Assert.False(Rate(fight, defi));
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(chef.Id, joueur.Id, 10, 1, 0, 97, DamageSource.Direct));
            await Coup(fight, chef, joueur);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Un_soin_d_arme_fait_rater_Mystique_225()
        {
            var (fight, joueur) = Combat(225, Monstre(2968));
            await Tour(fight, joueur);
            Lance(fight, joueur, 141);
            await W.HealedAsync(_stream, fight, joueur, joueur);
            Assert.False(Rate(fight, 225));
            Lance(fight, joueur, 0);
            await W.HealedAsync(_stream, fight, joueur, joueur);
            Assert.True(Rate(fight, 225));
        }

        [Fact]
        public async Task L_un_des_deux_Ush_en_premier_355()
        {
            var rouge = Monstre(4264); var noir = Monstre(4265); var autre = Monstre(4266);
            var (fight, joueur) = Combat(355, rouge, noir, autre);
            await Mort(fight, noir, joueur);
            await Mort(fight, autre, joueur);
            Assert.False(Rate(fight, 355));

            var r2 = Monstre(4264); var a2 = Monstre(4266);
            (fight, joueur) = Combat(355, r2, a2);
            await Mort(fight, a2, joueur);
            Assert.True(Rate(fight, 355));
        }

        [Theory]
        [InlineData(3, false)]
        [InlineData(1, true)]
        [InlineData(7, true)]
        public async Task Distance_de_securite_488(int distance, bool rate)
        {
            var (fight, joueur) = Combat(488, Monstre(6251, Case(distance, 0)));
            await FinTour(fight, joueur);
            Assert.Equal(rate, Rate(fight, 488));
        }

        [Fact]
        public async Task Toutes_les_attaques_sur_le_Blop_Royal_1030()
        {
            var royal = Monstre(1188); var blop = Monstre(1185);
            var (fight, joueur) = Combat(1030, royal, blop);
            await Coup(fight, royal, joueur);
            Assert.False(Rate(fight, 1030));
            await Coup(fight, blop, joueur);
            Assert.True(Rate(fight, 1030));

            var r2 = Monstre(1188); var b2 = Monstre(1185);
            (fight, joueur) = Combat(1030, r2, b2);
            await Mort(fight, r2, joueur);
            await Coup(fight, b2, joueur);
            Assert.False(Rate(fight, 1030));
        }

        // ─── Pandala ─────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Aucun_Tanuki_ne_commence_dans_le_geoglyphe_d_un_autre_473()
        {
            var shini = Monstre(6219, Case(3, 0)); var pake = Monstre(6220, Case(5, 0));
            var (fight, _) = Combat(473, shini, pake);
            Glyphe(fight, shini, 17032, shini.CellId);
            await Tour(fight, shini);
            Assert.False(Rate(fight, 473));
            Glyphe(fight, shini, 17032, pake.CellId);
            await Tour(fight, pake);
            Assert.True(Rate(fight, 473));
        }

        [Theory]
        [InlineData(10, false)]
        [InlineData(9, true)]
        public async Task Dix_jarres_achevees_par_les_allies_474(int jarres, bool rate)
        {
            var lolo = Monstre(6223);
            var (fight, joueur) = Combat(474, lolo);
            for (int i = 0; i < jarres; i++)
            {
                var jarre = Monstre(6225, invocateur: lolo.Id);
                fight.AddOpponent(jarre);
                await Mort(fight, jarre, joueur);
            }
            await Mort(fight, lolo, joueur);
            await Fin(fight);
            Assert.Equal(rate, Rate(fight, 474));
        }

        [Theory]
        [InlineData(true, 1, false)]
        [InlineData(false, 1, true)]
        [InlineData(true, 2, true)]
        public async Task Finir_en_theiere_a_cote_du_Parashukoui_475(bool theiere, int distance, bool rate)
        {
            var para = Monstre(6222, Case(distance, 0));
            var (fight, joueur) = Combat(475, para);
            if (theiere) joueur.Buffs.PonerEstado(3458);
            await FinTour(fight, joueur);
            await Fin(fight);
            Assert.Equal(rate, Rate(fight, 475));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Commencer_au_centre_d_un_jardin_de_pierres_476(bool auCentre, bool rate)
        {
            var pake = Monstre(6220);
            var (fight, joueur) = Combat(476, pake);
            Glyphe(fight, pake, 17054, auCentre ? joueur.CellId : Case(0, 4));
            await Tour(fight, joueur);
            await Fin(fight);
            Assert.Equal(rate, Rate(fight, 476));
        }

        [Fact]
        public async Task Percusseins_chaque_tour_des_le_tour_2_477()
        {
            var teto = Monstre(6221);
            var (fight, joueur) = Combat(477, teto);
            await Tour(fight, joueur);
            Assert.False(Rate(fight, 477));
            Ronde(fight, 2);
            joueur.Buffs.PonerEstado(1976);
            await Tour(fight, joueur);
            Assert.False(Rate(fight, 477));
            joueur.Buffs.QuitarEstado(1976);
            await Tour(fight, joueur);
            Assert.True(Rate(fight, 477));

            var t2 = Monstre(6221); var autre = Monstre(6219);
            (fight, joueur) = Combat(477, t2, autre);
            await Mort(fight, t2, joueur);
            Ronde(fight, 2);
            await Tour(fight, joueur);
            Assert.False(Rate(fight, 477));   // plus de Tétonuki
        }

        [Fact]
        public async Task La_Shinibaru_blessee_avant_de_rejouer_479()
        {
            var shini = Monstre(6219);
            var (fight, joueur) = Combat(479, shini);
            Lance(fight, shini, 16690);
            await Coup(fight, shini, joueur);
            await Tour(fight, shini);
            Assert.False(Rate(fight, 479));
            Lance(fight, shini, 16690);
            await Tour(fight, shini);
            Assert.True(Rate(fight, 479));
        }

        [Fact]
        public async Task Les_Bulbuissons_tombent_par_Bulbronce_482()
        {
            var a = Monstre(6321); var b = Monstre(6321); var c = Monstre(6321);
            var (fight, joueur) = Combat(482, a, b, c);
            a.Buffs.PonerEstado(1988);
            await Mort(fight, a, joueur);
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(b.Id, a.Id, 1000, 1, 16927, 1223, DamageSource.Splash));
            await Mort(fight, b, a);
            Assert.False(Rate(fight, 482));
            await Mort(fight, c, joueur);
            Assert.True(Rate(fight, 482));
        }

        [Fact]
        public async Task Finir_dans_un_glyphe_de_Firefoux_des_le_tour_2_487()
        {
            var foux = Monstre(6251);
            var (fight, joueur) = Combat(487, foux);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 487));
            Ronde(fight, 2);
            joueur.Buffs.PonerEstado(1896);
            await FinTour(fight, joueur);
            joueur.Buffs.QuitarEstado(1896);
            Glyphe(fight, foux, 16640, joueur.CellId);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 487));
            joueur.CellId = Case(0, 3);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 487));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Survivre_a_Noroi_501(bool survit, bool rate)
        {
            var kao = Monstre(6391);
            var (fight, joueur) = Combat(501, kao);
            var allie = Allie(fight);
            Entre(fight, allie, 2067, kao);
            if (!survit) await Mort(fight, allie, kao);
            await FinTour(fight, kao);
            await Fin(fight);
            Assert.Equal(rate, Rate(fight, 501));
        }

        [Fact]
        public async Task Tsume_bozu_a_taille_maximale_503()
        {
            var grand = Monstre(6392); var petit = Monstre(6392);
            var (fight, joueur) = Combat(503, grand, petit);
            grand.Buffs.PonerEstado(2042);
            await Mort(fight, grand, joueur);
            Assert.False(Rate(fight, 503));
            await Mort(fight, petit, joueur);
            Assert.True(Rate(fight, 503));
        }

        [Fact]
        public async Task L_Onigori_tourne_a_chaque_tour_505()
        {
            var oni = Monstre(6393);
            var (fight, joueur) = Combat(505, oni);
            await Tour(fight, oni);   // son premier tour : personne n'a encore pu
            Assert.False(Rate(fight, 505));
            Ronde(fight, 2);
            Entre(fight, oni, 2020, joueur);
            await Tour(fight, oni);
            Assert.False(Rate(fight, 505));
            Ronde(fight, 3);
            await Tour(fight, oni);
            Assert.True(Rate(fight, 505));
        }

        [Fact]
        public async Task Finir_dans_la_Lanterne_507()
        {
            var (fight, joueur) = Combat(507, Monstre(6392));
            joueur.Buffs.PonerEstado(2020);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 507));
            joueur.Buffs.QuitarEstado(2020);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 507));
        }

        [Theory]
        [InlineData(522, 6473, 6474)]
        [InlineData(529, 6467, 6468)]
        public async Task Tous_en_Lotus_avant_son_tour(int defi, int un, int deux)
        {
            var a = Monstre(un); var b = Monstre(deux);
            var (fight, joueur) = Combat(defi, a, b);
            Entre(fight, a, 2114, joueur);
            Entre(fight, b, 2114, joueur);
            await Tour(fight, a);
            Assert.False(Rate(fight, defi));

            var c = Monstre(un); var d = Monstre(deux);
            (fight, joueur) = Combat(defi, c, d);
            Entre(fight, c, 2114, joueur);
            await Tour(fight, c);
            Assert.True(Rate(fight, defi));
        }

        [Theory]
        [InlineData(6467, 2114)]
        [InlineData(6473, 2114)]
        [InlineData(6472, 56)]
        public async Task Regenere_entierement_avant_de_tomber_523(int monstre, int lotus)
        {
            var sain = Monstre(monstre); var blesse = Monstre(monstre);
            var (fight, joueur) = Combat(523, sain, blesse);
            Entre(fight, sain, lotus, joueur);
            Perd(fight, sain, lotus);
            await Mort(fight, sain, joueur);
            Assert.False(Rate(fight, 523));
            blesse.CurrentHP = 400;
            Entre(fight, blesse, lotus, joueur);
            Perd(fight, blesse, lotus);
            await Mort(fight, blesse, joueur);
            Assert.True(Rate(fight, 523));
        }

        [Fact]
        public async Task Personne_ne_se_regenere_524()
        {
            var a = Monstre(6467); var b = Monstre(6468);
            var (fight, joueur) = Combat(524, a, b);
            Entre(fight, a, 2114, joueur);
            await Mort(fight, a, joueur);
            Perd(fight, a, 2114);   // tombé dans son Lotus : pas une régénération
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 524));
            Entre(fight, b, 2114, joueur);
            Perd(fight, b, 2114);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 524));
        }

        [Theory]
        [InlineData(6655, 2374, false)]
        [InlineData(6689, 2373, false)]
        [InlineData(6655, 0, true)]
        public async Task Prendre_le_controle_d_un_bras_537(int bras, int etat, bool rate)
        {
            var b = Monstre(bras);
            var (fight, joueur) = Combat(537, Monstre(6650), b);
            if (etat != 0) Entre(fight, b, etat, joueur);
            await Fin(fight);
            Assert.Equal(rate, Rate(fight, 537));
        }

        // ─── Les boss ────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Deux_faiblesses_au_plus_au_debut_du_tour_992()
        {
            var boss = Monstre(7197); var neutre = Monstre(7195); var terre = Monstre(7194); var feu = Monstre(7196);
            var (fight, joueur) = Combat(992, boss, neutre, terre, feu);
            await Coup(fight, joueur, neutre);
            await Coup(fight, joueur, terre);
            await Coup(fight, joueur, terre);
            await Tour(fight, joueur);
            Assert.False(Rate(fight, 992));
            await Coup(fight, joueur, neutre);
            await Coup(fight, joueur, terre);
            await Coup(fight, joueur, feu);
            await Tour(fight, joueur);
            Assert.True(Rate(fight, 992));

            var b2 = Monstre(7197);
            (fight, joueur) = Combat(992, b2);
            await Coup(fight, joueur, b2);   // le Rakoopeur porte les cinq
            await Tour(fight, joueur);
            Assert.True(Rate(fight, 992));
        }

        [Fact]
        public async Task Chacun_a_bu_au_tonneau_1004()
        {
            var gourlo = Monstre(1051); var pirate = Monstre(1052);
            var (fight, joueur) = Combat(1004, gourlo, pirate);
            Entre(fight, gourlo, 4308, joueur);
            await Mort(fight, gourlo, joueur);
            Assert.False(Rate(fight, 1004));
            await Mort(fight, pirate, joueur);
            Assert.True(Rate(fight, 1004));
        }

        [Fact]
        public async Task Acheves_une_fois_l_Intrepide_atteint_1006()
        {
            var boss = Monstre(5823); var oeuf = Monstre(76, invocateur: boss.Id);
            var (fight, joueur) = Combat(1006, boss, oeuf);
            Entre(fight, oeuf, 1362, boss);
            await Mort(fight, boss, joueur);
            Assert.False(Rate(fight, 1006));

            var b2 = Monstre(5823);
            (fight, joueur) = Combat(1006, b2);
            await Mort(fight, b2, joueur);
            Assert.True(Rate(fight, 1006));
        }

        [Fact]
        public async Task Les_poupees_dans_l_ordre_designe_1027()
        {
            var skeunk = Monstre(780); var poupees = new[] { Monstre(673), Monstre(675), Monstre(677) };
            var (fight, joueur) = Combat(1027, new[] { skeunk }.Concat(poupees).ToArray());
            await Debut(fight);
            var premiere = poupees.Single(p => p.Id == fight.ChallengeTargets[1027]);
            await Mort(fight, premiere, joueur);
            Assert.False(Rate(fight, 1027));
            long deuxieme = fight.ChallengeTargets[1027];
            Assert.NotEqual(premiere.Id, deuxieme);
            await Mort(fight, poupees.Single(p => p.Id != premiere.Id && p.Id != deuxieme), joueur);
            Assert.True(Rate(fight, 1027));
        }

        [Fact]
        public async Task Skeunk_intouche_tant_qu_il_reste_une_poupee_1027()
        {
            var skeunk = Monstre(780); var poupee = Monstre(681);
            var (fight, joueur) = Combat(1027, skeunk, poupee);
            await Debut(fight);
            await Mort(fight, poupee, joueur);
            await Coup(fight, skeunk, joueur);
            Assert.False(Rate(fight, 1027));

            var s2 = Monstre(780); var p2 = Monstre(681);
            (fight, joueur) = Combat(1027, s2, p2);
            await Coup(fight, s2, joueur);
            Assert.True(Rate(fight, 1027));
        }

        [Fact]
        public async Task Guerillero_ne_blesse_aucun_allie_1034()
        {
            var piko = Monstre(4609);
            var (fight, joueur) = Combat(1034, piko);
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(joueur.Id, piko.Id, 10, 1, 7200, 98, DamageSource.Direct));
            await Coup(fight, joueur, piko);
            Assert.False(Rate(fight, 1034));
            FightEvents.AvisarPierdeVida(fight, new PerdidaDeVida(joueur.Id, piko.Id, 10, 1, 7203, 97, DamageSource.Poison));
            await Coup(fight, joueur, piko);
            Assert.True(Rate(fight, 1034));
        }

        [Fact]
        public async Task Seul_le_designe_du_Mansot_est_soigne_1040()
        {
            var mansot = Monstre(2848);
            var (fight, joueur) = Combat(1040, mansot);
            var allie = Allie(fight);
            await Tour(fight, mansot);
            long designe = fight.ChallengeTargets[1040];
            var lui = designe == joueur.Id ? joueur : allie;
            var autre = designe == joueur.Id ? allie : joueur;
            await W.HealedAsync(_stream, fight, autre, lui);
            Assert.False(Rate(fight, 1040));
            await W.HealedAsync(_stream, fight, lui, autre);
            Assert.True(Rate(fight, 1040));

            var m2 = Monstre(2848); var sbire = Monstre(2849);
            (fight, joueur) = Combat(1040, m2, sbire);
            await Mort(fight, m2, joueur);
            await W.HealedAsync(_stream, fight, joueur, joueur);
            Assert.False(Rate(fight, 1040));   // sa mort valide le défi
        }

        [Fact]
        public async Task Aucun_feu_ne_se_rallume_1042()
        {
            var feu = Monstre(6248);
            var (fight, joueur) = Combat(1042, Monstre(6249), feu);
            Entre(fight, feu, 1882, joueur);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1042));
            Perd(fight, feu, 1882);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1042));
        }

        [Theory]
        [InlineData(2726, "DF", false)]
        [InlineData(2727, "DW", false)]
        [InlineData(2728, "DA", false)]
        [InlineData(2729, "DE", false)]
        [InlineData(2726, "DE", true)]
        public async Task Frapper_Hell_Mina_de_l_element_impose_meme_invulnerable_1046(int rage, string coup, bool rate)
        {
            var mina = Monstre(107);
            mina.Buffs.PonerEstado(56);
            var (fight, joueur) = Combat(1046, mina);
            Entre(fight, joueur, rage, mina);
            await Tour(fight, joueur);
            EstFrappe(fight, mina, joueur, coup);
            await FinTour(fight, joueur);
            Assert.Equal(rate, Rate(fight, 1046));
        }

        [Fact]
        public async Task Apres_sa_phase_Hell_Mina_n_impose_plus_rien_1046()
        {
            var mina = Monstre(107);
            var (fight, joueur) = Combat(1046, mina);
            Entre(fight, joueur, 2726, mina);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1046));   // plus invulnérable : le défi est acquis
        }

        [Fact]
        public async Task Aucun_ennemi_en_Nimpatience_V_1068()
        {
            var boss = Monstre(7219);
            var (fight, joueur) = Combat(1068, boss);
            Entre(fight, boss, 3540, boss);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1068));
            Entre(fight, boss, 3541, boss);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1068));
        }

        [Fact]
        public async Task Pas_de_soin_des_Bonbombes_bleues_1076()
        {
            var bombe = Monstre(3725);
            var (fight, joueur) = Combat(1076, Monstre(3726), bombe);
            await W.HealedAsync(_stream, fight, bombe, joueur);
            Assert.False(Rate(fight, 1076));
            bombe.Buffs.PonerEstado(198);
            await W.HealedAsync(_stream, fight, bombe, joueur);
            Assert.True(Rate(fight, 1076));
        }

        [Theory]
        [InlineData(381, 214, false)]   // départ II → un 2
        [InlineData(381, 215, true)]    // … un 3
        [InlineData(326, 369, false)]   // départ IV → un 4
        [InlineData(326, 398, true)]
        [InlineData(438, 398, false)]   // départ V → un 5
        [InlineData(438, 133, true)]
        public async Task Finir_sur_le_numero_de_sa_case_de_depart_1079(int depart, int arrivee, bool rate)
        {
            var (fight, joueur) = Combat(1079, Monstre(4263));
            joueur.CellId = depart;
            await Debut(fight);
            joueur.CellId = arrivee;
            await FinTour(fight, joueur);
            Assert.Equal(rate, Rate(fight, 1079));
        }

        [Fact]
        public async Task Le_Grokillage_n_est_blesse_que_par_son_lie_1082()
        {
            var boss = Monstre(4444); var coquillage = Monstre(4447, invocateur: boss.Id);
            var (fight, joueur) = Combat(1082, boss, coquillage);
            var allie = Allie(fight);
            coquillage.Buffs.PonerEstado(395);
            joueur.Buffs.PonerEstado(395);
            await Coup(fight, coquillage, joueur);
            Assert.False(Rate(fight, 1082));
            await Coup(fight, coquillage, allie);
            Assert.True(Rate(fight, 1082));
        }

        [Theory]
        [InlineData(1086, 5110)]
        [InlineData(1087, 5100)]
        public async Task Pas_de_Necronyx_avant_sa_mort(int defi, int boss)
        {
            var chef = Monstre(boss); var sbire = Monstre(5101);
            var (fight, joueur) = Combat(defi, chef, sbire);
            Entre(fight, chef, 571, joueur);   // lui a le droit
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, defi));
            await Mort(fight, chef, joueur);
            chef.CurrentHP = 500;              // relevé : il est mort une fois, c'est acquis
            Entre(fight, sbire, 571, joueur);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, defi));

            var c2 = Monstre(boss); var s2 = Monstre(5101);
            (fight, joueur) = Combat(defi, c2, s2);
            Entre(fight, s2, 571, joueur);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, defi));
        }

        [Fact]
        public async Task Acheves_en_Nimpatience_III_1088()
        {
            var dazak = Monstre(5319); var sbire = Monstre(5314);
            var (fight, joueur) = Combat(1088, dazak, sbire);
            sbire.Buffs.PonerEstado(695);
            await Mort(fight, sbire, joueur);
            Assert.False(Rate(fight, 1088));
            await Mort(fight, dazak, joueur);
            Assert.True(Rate(fight, 1088));
        }

        [Theory]
        [InlineData(1199, false)]
        [InlineData(1203, false)]
        [InlineData(1201, true)]
        public async Task Acheves_en_nouvelle_ou_pleine_lune_1089(int phase, bool rate)
        {
            var tork = Monstre(5806);
            var (fight, joueur) = Combat(1089, tork);
            tork.Buffs.PonerEstado(phase);
            await Mort(fight, tork, joueur);
            Assert.Equal(rate, Rate(fight, 1089));
        }

        [Fact]
        public async Task La_Lunorbe_n_accelere_jamais_le_cycle_1089()
        {
            var tork = Monstre(5806); var orbe = Monstre(5812, invocateur: tork.Id);
            var (fight, joueur) = Combat(1089, tork, orbe);
            await Coup(fight, orbe, tork);
            Assert.False(Rate(fight, 1089));
            await Coup(fight, orbe, joueur);
            Assert.True(Rate(fight, 1089));
        }

        [Fact]
        public async Task Aucune_arme_de_Guerre_achevee_deplacee_ni_portee_1093()
        {
            var guerre = Monstre(6014); var epee = Monstre(6010, invocateur: guerre.Id);
            var (fight, joueur) = Combat(1093, guerre, epee);
            FightEvents.AvisarSaltaPor(fight, epee, EffectEngine.AlSerTeletransportado, guerre);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1093));
            await Mort(fight, epee, joueur);
            Assert.True(Rate(fight, 1093));

            var g2 = Monstre(6014); var e2 = Monstre(6011, invocateur: g2.Id);
            (fight, joueur) = Combat(1093, g2, e2);
            FightEvents.AvisarSaltaPor(fight, e2, EffectEngine.AlSerEmpujado, joueur);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1093));

            var g3 = Monstre(6014); var e3 = Monstre(6012, invocateur: g3.Id);
            (fight, joueur) = Combat(1093, g3, e3);
            Entre(fight, e3, 8, joueur);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1093));
        }

        [Theory]
        [InlineData(1094, 6472, 6496)]
        [InlineData(1095, 6478, 6490)]
        public async Task L_invocation_achevee_par_un_allie_avant_la_fin_du_Lotus(int defi, int souverain, int invocation)
        {
            var chef = Monstre(souverain); var inv = Monstre(invocation, invocateur: chef.Id);
            var (fight, joueur) = Combat(defi, chef, inv);
            await Tour(fight, joueur);
            await Mort(fight, inv, joueur);
            await FinTour(fight, joueur);
            await Fin(fight);
            Assert.False(Rate(fight, defi));

            var c2 = Monstre(souverain); var i2 = Monstre(invocation, invocateur: c2.Id);
            (fight, joueur) = Combat(defi, c2, i2);
            await Tour(fight, joueur);
            i2.CurrentHP = 0;                  // la fin du Lotus la retire : le surveillant n'est pas appelé
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, defi));

            var c3 = Monstre(souverain); var i3 = Monstre(invocation, invocateur: c3.Id);
            (fight, joueur) = Combat(defi, c3, i3);
            await Mort(fight, i3, c3);
            Assert.True(Rate(fight, defi));
        }

        [Theory]
        [InlineData(6655, false)]
        [InlineData(6689, false)]
        [InlineData(0, true)]
        public async Task Acheves_seulement_par_les_bras_1096(int auteur, bool rate)
        {
            var kabahal = Monstre(6654);
            var (fight, joueur) = Combat(1096, kabahal);
            await Mort(fight, kabahal, auteur == 0 ? joueur : Monstre(auteur));
            Assert.Equal(rate, Rate(fight, 1096));
        }

        [Fact]
        public async Task Le_designe_de_Belladone_reste_en_vue_1098()
        {
            const long carte = 999_124;
            var bella = Monstre(7210, Case(4, 0));
            var fight = new FightInstance(1, carte);
            var joueur = Joueur(10, 300);
            fight.AddPlayer(joueur);
            fight.AddOpponent(bella);
            fight.ChallengesFixed.Add((1098, 0, 0));
            await FinTour(fight, bella);
            Assert.Equal(joueur.Id, fight.ChallengeTargets[1098]);
            await Tour(fight, bella);
            Assert.False(Rate(fight, 1098));

            await FinTour(fight, bella);
            MapManager.LosBlockingCells[fight.MapId] = new HashSet<int> { Case(1, 0), Case(2, 0), Case(3, 0) };
            try
            {
                await Tour(fight, bella);
                Assert.True(Rate(fight, 1098));
            }
            finally
            {
                MapManager.LosBlockingCells.Remove(fight.MapId);
            }
        }

        [Fact]
        public async Task Le_designe_de_Belladone_ne_meurt_pas_1098()
        {
            var bella = Monstre(7210);
            var (fight, joueur) = Combat(1098, bella);
            await FinTour(fight, bella);
            await Mort(fight, joueur, bella);
            await Tour(fight, bella);
            Assert.True(Rate(fight, 1098));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Chaque_allie_en_Chocomatose_1405(bool tous, bool rate)
        {
            var mawa = Monstre(5653);
            var (fight, joueur) = Combat(1405, mawa);
            var allie = Allie(fight);
            Entre(fight, joueur, 952, mawa);
            if (tous) Entre(fight, allie, 952, mawa);
            await Fin(fight);
            Assert.Equal(rate, Rate(fight, 1405));
        }

        [Theory]
        [InlineData(2, true, true)]
        [InlineData(2, false, false)]
        [InlineData(3, true, false)]
        public async Task Plus_invulnerable_a_la_deuxieme_vague_2090(int vague, bool invulnerable, bool rate)
        {
            var oeuf = Monstre(8052);
            var (fight, joueur) = Combat(2090, oeuf);
            if (invulnerable) oeuf.Buffs.PonerEstado(56);
            FightEvents.AvisarLlegaOleada(fight, vague);
            await FinTour(fight, joueur);
            Assert.Equal(rate, Rate(fight, 2090));
        }

        // ─── La famille : des défis surveillés qui l'étaient mal ─────────────────────

        [Fact]
        public async Task Les_Tipoune_invulnerables_comptent_les_coups_au_corps_a_corps_1025()
        {
            var pou = Monstre(4278); var tipoune = Monstre(4279, invocateur: pou.Id);
            tipoune.Buffs.PonerEstado(56);
            var (fight, joueur) = Combat(1025, pou, tipoune);
            Lance(fight, joueur, 141);
            EstFrappe(fight, tipoune, joueur, "DM");
            EstFrappe(fight, tipoune, joueur, "DM");   // deux lignes du même lancer
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1025));
            await FinTour(fight, tipoune);             // son tour a fini : le compte repart
            Lance(fight, joueur, 141);
            EstFrappe(fight, tipoune, joueur, "DM");
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1025));
            Lance(fight, joueur, 141);
            EstFrappe(fight, tipoune, joueur, "DM");
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1025));
        }

        [Theory]
        [InlineData(5815)]
        [InlineData(5816)]
        [InlineData(5817)]
        [InlineData(5818)]
        public async Task Les_quatre_coquilles_de_Crocabulia_1031(int coquille)
        {
            var coco = Monstre(854); var c = Monstre(coquille, invocateur: coco.Id);
            var (fight, _) = Combat(1031, coco, c);
            await Tour(fight, c);
            await Tour(fight, c);
            Assert.False(Rate(fight, 1031));
            await Tour(fight, c);
            Assert.True(Rate(fight, 1031));
        }

        [Theory]
        [InlineData(1615, true)]
        [InlineData(1621, true)]
        [InlineData(1593, false)]   // « Invocation Osamodas : 0 invocation replacée », pas une maladie
        public async Task Les_maladies_du_script_1090(int etat, bool rate)
        {
            var corruption = Monstre(6026);
            var (fight, joueur) = Combat(1090, corruption);
            joueur.Buffs.PonerEstado(etat);
            await Coup(fight, corruption, joueur);
            Assert.Equal(rate, Rate(fight, 1090));
        }

        [Fact]
        public async Task Misere_en_Collecte_a_chaque_tour_1092()
        {
            var misere = Monstre(5990);
            var (fight, _) = Combat(1092, misere);
            await FinTour(fight, misere);   // ronde 1 : le script ne juge pas (délai de 1)
            Assert.False(Rate(fight, 1092));
            Ronde(fight, 2);
            misere.Buffs.PonerEstado(1559);
            await FinTour(fight, misere);
            Assert.False(Rate(fight, 1092));
            misere.Buffs.QuitarEstado(1559);
            await FinTour(fight, misere);
            Assert.True(Rate(fight, 1092));
        }

        [Fact]
        public async Task Kawabunga_compte_meme_sans_degat_ni_visee_1043()
        {
            var boss = Monstre(943);
            var (fight, joueur) = Combat(1043, boss);
            Entre(fight, joueur, 4271, boss);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1043));
        }

        [Fact]
        public async Task La_Lanterne_compte_par_son_etat_1052()
        {
            var shogun = Monstre(6388); var autre = Monstre(6383);
            var (fight, joueur) = Combat(1052, shogun, autre);
            Entre(fight, shogun, 2020, joueur);
            await FinTour(fight, joueur);
            Assert.False(Rate(fight, 1052));
            Entre(fight, autre, 2020, joueur);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1052));
        }

        [Theory]
        [InlineData(6419)]
        [InlineData(6638)]
        public async Task Les_autres_Kurookins_du_script_469(int kurookin)
        {
            var k = Monstre(kurookin);
            var (fight, joueur) = Combat(469, k);
            await Mort(fight, k, joueur);
            Assert.True(Rate(fight, 469));
        }

        [Theory]
        [InlineData(502, false)]
        [InlineData(505, false)]
        [InlineData(481, true)]
        [InlineData(507, true)]
        [InlineData(484, false)]
        public async Task Un_2877_casse_sauf_le_defi_que_sa_regle_juge_seule(int defi, bool rate)
        {
            var (fight, joueur) = Combat(defi, Monstre(1));
            fight.ChallengesInvalidated.Add(defi);
            await FinTour(fight, joueur);
            Assert.Equal(rate, Rate(fight, defi));
            Assert.Empty(fight.ChallengesInvalidated);
        }

        // ─── L'activation, à l'imposition ────────────────────────────────────────────

        [Theory]
        [InlineData("GM>0,6472,1&Gm=d", new[] { 6472 }, 1, true)]
        [InlineData("GM>1,6467,1", new[] { 6467 }, 1, false)]
        [InlineData("GM>1,6467,1", new[] { 6467, 6467 }, 1, true)]
        [InlineData("(GM>0,6251,1|GM>0,6252,1)&GM!1,6249,1", new[] { 6251, 6249 }, 1, false)]
        [InlineData("(GM>0,6251,1|GM>0,6252,1)&GM!1,6249,1", new[] { 6251 }, 1, true)]
        [InlineData("GM>0,2848,1&Gm=d&GN>1,0", new[] { 2848 }, 1, false)]
        [InlineData("GM>0,2848,1&Gm=d&GN>1,0", new[] { 2848 }, 2, true)]
        [InlineData("GM>0,6321,1&GN>1,1", new[] { 6321 }, 1, false)]
        public void L_activation_officielle_est_lue(string critere, int[] ennemis, int personnages, bool attendu)
            => Assert.Equal(attendu, Challenges.ActivacionDe(critere, ennemis, personnages));

        [Theory]
        [InlineData("GS>0,17295,0&GM>0,6393,1")]
        [InlineData("GD<9,1&GM>0,6393,1")]
        [InlineData("GM>0,2526,0")]
        [InlineData("")]
        [InlineData("GM>0,6393,1&(")]
        public void Ce_qu_on_ne_sait_pas_lire_ne_retire_aucun_defi(string critere)
            => Assert.NotEqual(false, Challenges.ActivacionDe(critere, new[] { 6393 }, 1));

        [Fact]
        public void Le_Mansot_seul_n_impose_pas_Privilege_royal_et_a_deux_si()
        {
            Assert.DoesNotContain(Challenges.Imposed(new[] { 2848 }, Array.Empty<int>(), 1), r => r.Id == 1040);
            Assert.Contains(Challenges.Imposed(new[] { 2848 }, Array.Empty<int>(), 2), r => r.Id == 1040);
        }

        // ─── Les vrais sorts de world.db dans le moteur ──────────────────────────────

        /// <summary>
        /// Un état qui ne peut pas arriver ferait un défi toujours réussi (« personne n'entre dans l'état »)
        /// ou toujours raté : le vrai sort le pose, et le bus le dit.
        /// </summary>
        [Theory]
        [InlineData(1019, 1, 4271, 0, "joueur")]   // 1043
        [InlineData(9348, 1, 571, 0, "ennemi")]    // 1086, 1087
        [InlineData(11945, 1, 952, 0, "joueur")]   // 1405
        [InlineData(16698, 1, 1976, 0, "joueur")]  // 477
        [InlineData(16700, 1, 3458, 0, "joueur")]  // 475
        [InlineData(17338, 1, 2067, 2031, "joueur")] // 501
        [InlineData(24049, 1, 3541, 3540, "lanceur")] // 1068
        [InlineData(10332, 1, 695, 694, "lanceur")]   // 1088
        [InlineData(17350, 1, 2042, 2041, "lanceur")] // 503
        [InlineData(19794, 2, 2374, 0, "lanceur")]    // 537
        [InlineData(14240, 1, 1362, 0, "lanceur")]    // 1006
        [InlineData(16865, 1, 1882, 0, "lanceur")]    // 1042
        [InlineData(21552, 1, 2726, 0, "lanceur")]    // 1046
        [InlineData(16690, 1, 1977, 0, "lanceur")]    // 479
        [InlineData(15197, 1, 1559, 0, "lanceur")]    // 1092
        public async Task Le_vrai_sort_pose_l_etat_et_le_bus_le_dit(int sort, int rang, int etat, int avant, string cible)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Joueur(10, Case(1, 0));
            var monstre = Monstre(4000, 300); var autre = Monstre(4001, Case(0, 1));
            fight.AddPlayer(joueur);
            fight.AddOpponent(monstre);
            fight.AddOpponent(autre);
            var lanceur = cible == "ennemi" ? joueur : monstre;
            var vise = cible switch { "joueur" => joueur, "ennemi" => autre, _ => lanceur };
            if (avant != 0) vise.Buffs.PonerEstado(avant);

            var vus = new List<string>();
            void Voir(FightInstance f, Fighter qui, string quoi, Fighter par) { if (ReferenceEquals(f, fight) && qui.Id == vise.Id) vus.Add(quoi); }
            FightEvents.SaltaPor += Voir;
            try
            {
                await FightHandler.AplicarEfectosAsync(null!, fight, lanceur, sort, rang, vise, EffectEngine.AlLanzar, vise.CellId);
            }
            finally
            {
                FightEvents.SaltaPor -= Voir;
            }
            Assert.True(vise.Buffs.TieneEstado(etat), $"le sort {sort} ne pose pas l'état {etat}");
            Assert.Contains("EON" + etat, vus);
        }

        /// <summary>Le vrai sort, jusqu'au défi raté : Nécronyx lancé par un joueur sur un ennemi de Bethel.</summary>
        [Fact]
        public async Task Le_vrai_Necronyx_fait_rater_La_mort_sait_attendre_1086()
        {
            var bethel = Monstre(5110, Case(2, 0)); var sbire = Monstre(5101, Case(1, 0));
            var (fight, joueur) = Combat(1086, bethel, sbire);
            await FightHandler.AplicarEfectosAsync(null!, fight, joueur, 9348, 1, sbire, EffectEngine.AlLanzar, sbire.CellId);
            await FinTour(fight, joueur);
            Assert.True(Rate(fight, 1086));
        }

        /// <summary>
        /// Le sort de départ d'un monstre qui porte un script ne doit rien faire rater en se posant
        /// (le 2877 natif est dit au tour suivant par le surveillant).
        /// </summary>
        [Theory]
        [InlineData(6219, 16707, 1, new[] { 473, 479 })]
        [InlineData(6321, 17071, 1, new[] { 482 })]
        [InlineData(6251, 17132, 1, new[] { 487, 488 })]
        [InlineData(6391, 17334, 1, new[] { 501, 507 })]
        [InlineData(6392, 17347, 1, new[] { 503, 507 })]
        [InlineData(6393, 17368, 1, new[] { 505, 507 })]
        [InlineData(6467, 18420, 8, new[] { 523, 524, 529 })]
        [InlineData(6473, 18454, 8, new[] { 522, 523, 524 })]
        [InlineData(6689, 19870, 1, new[] { 537 })]
        public async Task Le_sort_de_depart_n_invalide_rien_en_se_posant(int monstre, int sort, int rang, int[] defis)
        {
            var m = Monstre(monstre, Case(4, 0));
            var fight = new FightInstance(1, 1);
            fight.AddPlayer(Joueur(10, 300));
            fight.AddOpponent(m);
            await FightHandler.AplicarEfectosAsync(null!, fight, m, sort, rang, m, EffectEngine.AlLanzar, m.CellId, conducta: true);
            Assert.Empty(defis.Intersect(fight.ChallengesInvalidated));
        }
    }
}

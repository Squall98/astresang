using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Defis
{
    /// <summary>
    /// Étape D1b-233n : aucun défi tiré sans juge. Ce qui se propose (la pareja) n'est que ce que le
    /// surveillant connaît, ce qui s'impose aussi, et les deux trous de la table : 763 (Élémentaire de
    /// l'anomalie, branché ici sur le 20 par sa description) et 2086 (Autheliere, règle inconnue, hors tirage).
    /// </summary>
    [Collection("Défis")]
    public sealed class DefisNonBranchesTests : IDisposable
    {
        private const int ElementaireAnomalie = 763;
        private const int MonstreDeL763 = 5663;
        private const int Autheliere = 2086;

        /// <summary>Les 30 défis de boss que le banc Donjons (D1b-236) disait non surveillés.</summary>
        public static readonly TheoryData<int> DuBanc = new()
        {
            992, 1405, 1004, 1006, 1027, 1030, 1034, 1040, 1042, 1046, 355, 2090, 225, 763, 1068,
            296, 395, 1076, 1079, 1082, 1086, 1087, 1088, 1089, 1093, 1094, 1095, 1096, 1098, 2086,
        };

        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public DefisNonBranchesTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
            Challenges.Initialize();
            Challenges.OnlyOffer(W.Watched);
        }

        public void Dispose()
        {
            _stream.Dispose();
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
        }

        private static IEnumerable<Challenges.Challenge> Table()
        {
            for (int id = 1; id <= 3000; id++)
            {
                var reto = Challenges.Get(id);
                if (reto != null) yield return reto;
            }
        }

        [Fact]
        public void Chaque_generique_surveille_a_sa_regle_et_la_table_est_lue()
        {
            Assert.Equal(842, Challenges.Count);
            Assert.All(W.Watched, id => Assert.Equal(id, W.Regla(id)));
            Assert.All(W.Watched, id => Assert.NotNull(Challenges.Get(id)));
        }

        [Fact]
        public void La_pareja_ne_propose_jamais_un_defi_sans_juge()
        {
            var vus = new HashSet<int>();
            foreach (int niveau in new[] { 10, 60, 200, 1000 })
            foreach (int graine in Enumerable.Range(0, 40))
            foreach (var reto in Challenges.Pair(niveau, 4, 4, Array.Empty<int>(), new Random(graine)))
                vus.Add(reto.Id);

            Assert.NotEmpty(vus);
            Assert.All(vus, id => Assert.Contains(id, W.Watched));
        }

        [Fact]
        public void Les_generiques_hors_surveillant_ne_sont_pas_proposables()
        {
            // Dúo, Trío, Cuarteto, Crono (BI=1) et les compagnons (Ma=0) : sans seuil de niveau, ils ne vont à personne.
            var horsSurveillant = Table().Where(r => !r.NeedsMonster && !W.Watched.Contains(r.Id)).ToList();
            Assert.Equal(29, horsSurveillant.Count);
            Assert.All(horsSurveillant, r => Assert.False(r.Fits(1000, 8, 8)));
            Assert.All(horsSurveillant, r => Assert.False(W.SabeVigilar(r.Id)));
        }

        [Fact]
        public void On_n_impose_que_ce_qui_a_un_juge_et_seul_2086_reste_dehors()
        {
            var aMonstre = Table().Where(r => r.NeedsMonster).ToList();
            var sansJuge = aMonstre.Where(r => !W.SabeVigilar(r.Id)).Select(r => r.Id).ToList();
            Assert.Equal(new[] { Autheliere }, sansJuge);

            var tous = aMonstre.SelectMany(r => r.Monsters).Distinct().ToList();
            var puestos = Challenges.Imposed(tous, Array.Empty<int>());
            Assert.All(puestos, r => Assert.True(W.SabeVigilar(r.Id)));
            Assert.DoesNotContain(puestos, r => r.Id == Autheliere);
        }

        [Fact]
        public void Elementaire_de_l_anomalie_suit_le_20()
        {
            Assert.Equal(W.Elemental, W.Regla(ElementaireAnomalie));
            Assert.Equal(Challenges.Get(W.Elemental)!.Description, Challenges.Get(ElementaireAnomalie)!.Description);
        }

        [Fact]
        public void Elementaire_de_l_anomalie_est_impose_devant_son_monstre_hors_donjon()
        {
            var puestos = Challenges.ImposedOutsideDungeon(new[] { MonstreDeL763 }, Array.Empty<int>(), 1, _ => 0);
            Assert.Contains(puestos, r => r.Id == ElementaireAnomalie);
            var ailleurs = Challenges.ImposedOutsideDungeon(new[] { 31 }, Array.Empty<int>(), 1, _ => 0);
            Assert.DoesNotContain(ailleurs, r => r.Id == ElementaireAnomalie);
        }

        private static Fighter Combattant(long id, int team, int cell) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static (FightInstance, Fighter, Fighter) Combat()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            var monstre = Combattant(-1, 1, MapGeometry.GetNeighbors(300).First());
            fight.AddPlayer(joueur);
            fight.AddOpponent(monstre);
            fight.ChallengesFixed.Add((ElementaireAnomalie, 0, 0));
            return (fight, joueur, monstre);
        }

        [Fact]
        public async Task Elementaire_de_l_anomalie_tient_avec_un_seul_element()
        {
            var (fight, joueur, monstre) = Combat();
            await W.DamagedAsync(_stream, fight, monstre, 10, joueur, 2, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, monstre, 10, joueur, 2, DamageSource.Direct);
            Assert.DoesNotContain(ElementaireAnomalie, fight.ChallengesBroken);
        }

        [Fact]
        public async Task Elementaire_de_l_anomalie_rate_en_changeant_d_element()
        {
            var (fight, joueur, monstre) = Combat();
            await W.DamagedAsync(_stream, fight, monstre, 10, joueur, 2, DamageSource.Direct);
            await W.DamagedAsync(_stream, fight, monstre, 10, joueur, 3, DamageSource.Direct);
            Assert.Contains(ElementaireAnomalie, fight.ChallengesBroken);
        }

        [Theory]
        [MemberData(nameof(DuBanc))]
        public void Les_defis_du_banc_donjons_sont_surveilles_sauf_2086(int defi)
        {
            Assert.NotNull(Challenges.Get(defi));
            Assert.Equal(defi != Autheliere, W.SabeVigilar(defi));
            if (defi != Autheliere && defi != ElementaireAnomalie) Assert.Equal(W.GuionDeJefe, W.Regla(defi));
        }
    }
}

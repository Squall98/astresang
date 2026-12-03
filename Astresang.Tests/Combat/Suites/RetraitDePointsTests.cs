using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;
using W = Astresang.Server.Handlers.ChallengeWatcher;

namespace Astresang.Tests.Combat.Suites
{
    /// <summary>
    /// D1a-62 : le moteur dit quand un effet retire des PA, des PM ou de la portée
    /// (<see cref="FightEvents.RetiraPuntos"/>), et les 15 défis « ne pas retirer » (<c>Ta=</c>) l'écoutent.
    /// </summary>
    public sealed class RetraitDePointsTests : IDisposable
    {
        private const int Libertad = 207;       // Ta=0,77,1&Ta=0,127,1&Ta=0,169,1&Ta=0,1080,1&Ta=0,116,1&Ta=0,320,1
        private const int Circulando = 213;     // Ta=0,77,1&Ta=0,127,1&Ta=0,169,1&Ta=0,1080,1
        private const int ElTiempoPasa = 182;   // Ta=0,168,1&Ta=0,84,1&Ta=0,101,1&Ta=0,1079,1

        private readonly TcpListener _ecoute;
        private readonly TcpClient _client;
        private readonly TcpClient _serveur;
        private readonly NetworkStream _stream;

        public RetraitDePointsTests()
        {
            _ecoute = new TcpListener(IPAddress.Loopback, 0);
            _ecoute.Start();
            _client = new TcpClient();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _stream = _serveur.GetStream();
            Challenges.Initialize();
            // The watcher listens to the bus from its static constructor, as in a fight with challenges
            // (FightStartedAsync runs it first); here nothing else may have touched it yet.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(W).TypeHandle);
        }

        public void Dispose()
        {
            _stream.Dispose();
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
        }

        private static Fighter Combattant(long id, int team, int cell, long invocateur = 0) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1, Invocador = invocateur,
        };

        private static (FightInstance Fight, Fighter Joueur, Fighter Monstre) Combat(params int[] defis)
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 300);
            var monstre = Combattant(-1, 1, 330);
            fight.AddPlayer(joueur);
            fight.AddOpponent(monstre);
            foreach (int defi in defis) fight.ChallengesFixed.Add((defi, 0, 0));
            return (fight, joueur, monstre);
        }

        [Fact]
        public void Les_quinze_defis_ne_pas_retirer_sont_surveilles()
        {
            var lesTa = Enumerable.Range(1, 5000)
                .Where(id => (Challenges.Get(id)?.Completion ?? "").StartsWith("Ta=", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(15, lesTa.Count);
            Assert.All(lesTa, id => Assert.Equal(W.NoQuitarPuntos, W.Regla(id)));
            Assert.Equal(new[] { 77, 116, 127, 169, 320, 1080 }, W.EfectosProhibidos(Libertad).OrderBy(e => e));
            Assert.Equal(new[] { 84, 101, 168, 1079 }, W.EfectosProhibidos(ElTiempoPasa).OrderBy(e => e));
        }

        [Fact]
        public async Task Retirer_des_PM_a_un_monstre_fait_rater_Libertad_et_Circulando_pas_El_tiempo_pasa()
        {
            var (fight, joueur, monstre) = Combat(Libertad, Circulando, ElTiempoPasa);

            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(monstre.Id, joueur.Id, 127, 23, 2, 0));
            await W.TurnEndedAsync(_stream, fight, joueur);

            Assert.Contains(Libertad, fight.ChallengesBroken);
            Assert.Contains(Circulando, fight.ChallengesBroken);
            Assert.DoesNotContain(ElTiempoPasa, fight.ChallengesBroken);
        }

        [Fact]
        public async Task Retirer_des_PA_fait_rater_El_tiempo_pasa_au_lancer_suivant()
        {
            var (fight, joueur, monstre) = Combat(ElTiempoPasa, Circulando);

            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(monstre.Id, joueur.Id, 101, 1, 1, 0));
            await W.CastAsync(_stream, fight, joueur, 100, monstre, 1);

            Assert.Contains(ElTiempoPasa, fight.ChallengesBroken);
            Assert.DoesNotContain(Circulando, fight.ChallengesBroken);
        }

        /// <summary>
        /// Étape D1b-233v : sans un PA retiré au boss, « El tiempo pasa » est réussi à la fin. Ni un PM
        /// retiré au boss (127, pas dans sa liste), ni les PA que le boss retire au joueur ne le font rater.
        /// </summary>
        [Fact]
        public async Task Sans_retirer_de_PA_au_boss_El_tiempo_pasa_est_reussi()
        {
            var (fight, joueur, monstre) = Combat(ElTiempoPasa);

            W.TurnStarted(fight, joueur);
            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(monstre.Id, joueur.Id, 127, 23, 2, 0));
            await W.CastAsync(_stream, fight, joueur, 100, monstre, 1);
            await W.DamagedAsync(_stream, fight, monstre, 50, joueur, 1, DamageSource.Direct);
            await W.TurnEndedAsync(_stream, fight, joueur);
            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(joueur.Id, monstre.Id, 101, 1, 2, 0));
            await W.TurnEndedAsync(_stream, fight, monstre);
            Assert.DoesNotContain(ElTiempoPasa, fight.ChallengesBroken);

            await W.FightEndedAsync(_stream, fight, won: true);

            Assert.True(fight.ChallengesJudged);
            Assert.DoesNotContain(ElTiempoPasa, fight.RetosFallidos);
        }

        [Fact]
        public async Task Un_monstre_qui_retire_des_PM_au_joueur_ne_fait_rien_rater()
        {
            var (fight, joueur, monstre) = Combat(Libertad);

            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(joueur.Id, monstre.Id, 127, 23, 3, 0));
            await W.TurnEndedAsync(_stream, fight, joueur);

            Assert.DoesNotContain(Libertad, fight.ChallengesBroken);
        }

        [Fact]
        public async Task Une_invocation_du_joueur_compte_pour_son_camp()
        {
            var (fight, joueur, monstre) = Combat(Circulando);
            var invoc = Combattant(-50, 0, 301, invocateur: joueur.Id);
            fight.Invocar(invoc, joueur);

            FightEvents.AvisarRetiraPuntos(fight, new RetiroDePuntos(monstre.Id, invoc.Id, 77, 23, 1, 0));
            await W.TurnEndedAsync(_stream, fight, joueur);

            Assert.Contains(Circulando, fight.ChallengesBroken);
        }

        [Fact]
        public void Le_moteur_signale_une_perte_qui_arrive_et_pas_une_esquivee()
        {
            var (fight, joueur, monstre) = Combat();
            var vus = new System.Collections.Generic.List<RetiroDePuntos>();
            void Anotar(FightInstance f, RetiroDePuntos r) { if (f == fight) vus.Add(r); }
            FightEvents.RetiraPuntos += Anotar;
            try
            {
                var efecto = new SpellEffect { EffectId = 127 };
                FightHandler.AvisarSiRetiraPuntos(fight, joueur, 999, new Outcome
                {
                    Sobre = monstre, Efecto = efecto, Caracteristica = 23, Cuanto = -2, HechizoOrigen = 999,
                });
                FightHandler.AvisarSiRetiraPuntos(fight, joueur, 999, new Outcome
                {
                    Sobre = monstre, Efecto = efecto, HechizoOrigen = 999, PuntosEsquivados = 2,   // tout esquivé
                });
                FightHandler.AvisarSiRetiraPuntos(fight, joueur, 999, new Outcome
                {
                    Sobre = monstre, Efecto = new SpellEffect { EffectId = 128 }, Caracteristica = 23, Cuanto = 2,
                });

                var seul = Assert.Single(vus);
                Assert.Equal(new RetiroDePuntos(monstre.Id, joueur.Id, 127, 23, 2, 999), seul);
            }
            finally
            {
                FightEvents.RetiraPuntos -= Anotar;
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Staff
{
    /// <summary>
    /// D1b-108 (défaut vu par le bot, D1a-82) : « .gagner » dans un donjon à vagues finit le combat
    /// tout de suite, vagues restantes comprises (cahier 5.4). Avant, l'arène vidée par le staff
    /// faisait venir la vague suivante (« dès que tout est nettoyé ») et le combat ne finissait
    /// qu'après la dernière. « .annuler » non plus ne laisse aucune vague derrière lui.
    /// </summary>
    // La fin du combat demande aux songes si la carte est à eux (Dreams.IsDreamMap), qui garde sa
    // réponse pour toujours : avec les tests des songes, l'un après l'autre, et les éléments chargés.
    [Collection("MapManager")]
    public sealed class GagnerFinitLesVaguesTests
    {
        private const long CarteDuBreuil = 236454912;

        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static readonly Lazy<Vagues.Donjon> Breuil =
            new(() => Vagues.Charger(Path.Combine(Depot(), "datos", "meca-donjon"))[CarteDuBreuil]);

        /// <summary>Un combat du Breuil à sa première vague : un joueur (bleu) contre un monstre.</summary>
        private static FightInstance CombatDuBreuil(long id, long joueur)
        {
            var combat = new FightInstance(id, CarteDuBreuil);
            combat.GeneratePlacementCells(new System.Collections.Generic.List<int>());
            combat.AddPlayer(new Fighter { Id = joueur, Name = "Essai", Level = 200, MaxHP = 5000, CurrentHP = 5000 });
            combat.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = 8047, Level = 200, MaxHP = 5000, CurrentHP = 5000 });
            combat.StartFight();
            return combat;
        }

        [Fact]
        public async Task Gagner_finit_le_combat_a_vagues_en_victoire_sans_aucune_vague_de_plus()
        {
            const long id = 990108, joueur = 99010801;
            var donjon = Breuil.Value;
            Assert.Equal(5, donjon.Liste.Count);

            MobSpawnManager.EnsureMonsterData();
            Interactives.Initialize();
            // Le banc est valable : la vague 2 se compose bien (sans le correctif, c'est elle qui arrivait).
            Assert.NotNull(MobSpawnManager.ComposeOffMap(Vagues.Tirer(donjon, 2, 1, new Random(1))));

            var combat = CombatDuBreuil(id, joueur);
            var enCours = Vagues.Commencer(id, donjon, 1);
            Assert.Equal(2, Vagues.QuiArrive(enCours, combat.RoundNumber, videe: true));   // arène vide = vague 2

            using var place = await Place.AsseoirAsync(joueur, combat);
            bool? azulGana = null;
            int vaguesAnnoncees = 0;
            Action<FightInstance, bool> aLaFin = (f, bleu) => { if (f == combat) azulGana = bleu; };
            Action<FightInstance, int> aLaVague = (f, _) => { if (f == combat) vaguesAnnoncees++; };
            FightEvents.Acaba += aLaFin;
            FightEvents.LlegaOleada += aLaVague;
            FightHandler.RejeuInstaller(combat);
            try
            {
                string? refus = await FightHandler.GanarPorElStaffAsync(combat, FightInstance.Azules);

                Assert.Null(refus);
                Assert.Equal(0, vaguesAnnoncees);                              // aucune vague n'est venue
                Assert.Single(combat.Rojo);                                    // personne n'est entré en face
                Assert.False(combat.SigueVivo(FightInstance.Rojos));
                Assert.True(enCours.Finie);                                    // et aucune ne viendra
                Assert.Equal(0, Vagues.QuiArrive(enCours, 40, videe: true));
                Assert.True(azulGana);                                         // fini, en victoire des bleus
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                FightEvents.LlegaOleada -= aLaVague;
                FightHandler.RejeuRetirer(combat);
                Vagues.Oublier(id);
            }
        }

        [Fact]
        public async Task Annuler_ne_laisse_aucune_vague_derriere_lui()
        {
            const long id = 990109;
            var combat = CombatDuBreuil(id, 99010901);
            var enCours = Vagues.Commencer(id, Breuil.Value, 1);
            FightHandler.RejeuInstaller(combat);
            try
            {
                // Personne de connecté : l'annulation lâche le combat, et ses vagues avec.
                Assert.Null(await FightHandler.AnularPorElStaffAsync(combat));
                Assert.True(enCours.Finie);
                Assert.Null(FightHandler.CombatePorId(id));
            }
            finally
            {
                FightHandler.RejeuRetirer(combat);
                Vagues.Oublier(id);
            }
        }

        /// <summary>
        /// D1b-235 lot 17 : « .gagner » pendant le placement arrange le combat sans la cascade des passifs
        /// (un boss y foudroyait le joueur, 1614 et 1806) et le finit en victoire du camp dit.
        /// </summary>
        [Fact]
        public async Task Gagner_pendant_le_placement_finit_en_victoire()
        {
            const long id = 990112, joueur = 99011201;
            MobSpawnManager.EnsureMonsterData();
            Interactives.Initialize();
            var combat = new FightInstance(id, CarteDuBreuil);
            combat.GeneratePlacementCells(new System.Collections.Generic.List<int>());
            combat.AddPlayer(new Fighter { Id = joueur, Name = "Essai", Level = 200, MaxHP = 5000, CurrentHP = 5000 });
            combat.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = 8047, Level = 200, MaxHP = 5000, CurrentHP = 5000 });
            Assert.Equal(FightState.Placement, combat.State);

            using var place = await Place.AsseoirAsync(joueur, combat);
            bool? azulGana = null;
            Action<FightInstance, bool> aLaFin = (f, bleu) => { if (f == combat) azulGana = bleu; };
            FightEvents.Acaba += aLaFin;
            FightHandler.RejeuInstaller(combat);
            try
            {
                Assert.Null(await FightHandler.GanarPorElStaffAsync(combat, FightInstance.Azules));
                Assert.True(azulGana);
                Assert.True(combat.SigueVivo(FightInstance.Azules));
            }
            finally
            {
                FightEvents.Acaba -= aLaFin;
                FightHandler.RejeuRetirer(combat);
            }
        }

        [Fact]
        public void Finir_les_vagues_dit_combien_ne_viennent_pas_et_ne_compte_qu_une_fois()
        {
            const long id = 990110;
            var combat = CombatDuBreuil(id, 99011001);
            var enCours = Vagues.Commencer(id, Breuil.Value, 1);
            try
            {
                enCours.Prochaine = 3;   // les vagues 1 et 2 sont venues
                Assert.Equal(3, FightHandler.AcabarLasOleadas(combat, "essai"));
                Assert.True(enCours.Finie);
                Assert.Equal(0, FightHandler.AcabarLasOleadas(combat, "essai"));
                Assert.Equal(0, FightHandler.AcabarLasOleadas(CombatDuBreuil(990111, 99011101), "sans vagues"));
            }
            finally { Vagues.Oublier(id); }
        }

        /// <summary>
        /// Une session de joueur connecté, avec un vrai socket (le moteur écrit dans un NetworkStream)
        /// dont l'autre bout jette tout ce qui arrive, comme les places du banc de rejeu.
        /// </summary>
        private sealed class Place : IDisposable
        {
            private readonly TcpClient _serveur, _client;
            private readonly GameSession _session;

            private Place(TcpClient serveur, TcpClient client, GameSession session)
            {
                _serveur = serveur;
                _client = client;
                _session = session;
            }

            public static async Task<Place> AsseoirAsync(long personnage, FightInstance combat)
            {
                var ecoute = new TcpListener(IPAddress.Loopback, 0);
                ecoute.Start();
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
                var serveur = await ecoute.AcceptTcpClientAsync();
                ecoute.Stop();
                _ = client.GetStream().CopyToAsync(Stream.Null);

                var session = new GameSession(serveur.GetStream());
                var etat = session.State;
                etat.CharacterId = personnage;
                etat.CharacterName = "Essai";
                etat.CharacterLevel = 200;
                etat.MapId = combat.MapId;
                etat.RoleplayMapId = combat.RoleplayMapId;
                etat.IsInFight = true;
                etat.FightId = combat.FightId;
                Assert.True(SessionRegistry.Register(session));
                return new Place(serveur, client, session);
            }

            public void Dispose()
            {
                SessionRegistry.Unregister(_session);
                _serveur.Dispose();
                _client.Dispose();
            }
        }
    }
}

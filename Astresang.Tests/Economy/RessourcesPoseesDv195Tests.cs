using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-261c (DV.195) : trois ressources jamais posées le sont, d'après le client.
    /// Bloc de pierre : dessin 54736 (un seul élément au monde, 509420 sur la carte 173409283 de l'objectif 11891),
    /// compétence 309 « Extraire un bloc de pierre » (métier 1 « Base », objet 1873), type 262 « Bloc de pierre ».
    /// Cawotte : dessin 2345, compétence 237 « Ramasser une cawotte » (objet 14503), type 223 « Cawotte fraîche » ;
    /// l'ancienne base 2.x donne la compétence 237 à 30 éléments de ce dessin, et à aucun autre.
    /// Papier d'emballage : dessin 5259 (37 éléments, Jardins à la Crème et Carrière Chocolatée), compétence 371
    /// (objet 20821), type 322 ; posé sur décision du responsable (DV.195), sans confirmation de l'ancienne base.
    /// </summary>
    [Collection("MapManager")]
    public sealed class RessourcesPoseesDv195Tests
    {
        private const long CarteDuBloc = 173409283;
        private const int Bloc = 509420;

        private static bool Monter()
        {
            if (!File.Exists(Paths.InteractiveElementsJson)) return false;
            MapManager.Initialize();
            Interactives.Initialize();
            Merkasako.Initialize();
            Zaapis.Initialize();
            Bins.Initialize();
            Houses.Initialize();
            Workshops.Initialize();
            Resources.Initialize();
            TeleportManager.Initialize();
            InteractiveRegistry.Initialize();
            return true;
        }

        [Fact]
        public void Le_bloc_de_pierre_est_une_ressource_du_metier_de_base_qui_donne_l_objet_1873()
        {
            if (!Monter()) return;
            Assert.True(Resources.TryGet(CarteDuBloc, Bloc, out var bloc), "le Bloc de pierre n'est pas posé");
            Assert.Equal((262, 309, 1, 1873, 1), (bloc.Type, bloc.SkillId, bloc.JobId, bloc.ItemId, bloc.LevelMin));

            var surLaCarte = Assert.Single(InteractiveRegistry.OnMap(CarteDuBloc), i => i.Element.Id == Bloc);
            Assert.Contains(surLaCarte.Actions, a => a.Kind == InteractiveActionKind.Gather && a.SkillId == 309);
            Assert.Single(Resources.On(CarteDuBloc), r => r.ItemId == 1873);
        }

        [Fact]
        public void Chaque_cawotte_du_dessin_2345_donne_l_objet_14503_et_pas_les_grosses_cawottes()
        {
            if (!Monter()) return;
            Assert.True(Resources.TryGet(99614720, 482762, out var cawotte), "la Cawotte n'est pas posée");
            Assert.Equal((223, 237, 1, 14503, 1), (cawotte.Type, cawotte.SkillId, cawotte.JobId, cawotte.ItemId, cawotte.LevelMin));

            var cawottes = Interactives.MapIds.SelectMany(Resources.On).Where(r => r.ItemId == 14503).ToList();
            int attendues = Interactives.MapIds.SelectMany(Interactives.ElementsOf)
                                               .Count(e => e.Gfx == 2345 && e.Cell != 0);
            Assert.Equal(attendues, cawottes.Count);
            Assert.True(cawottes.Count >= 50, $"{cawottes.Count} cawottes seulement");
            Assert.All(cawottes, r => Assert.Equal(2345, r.Gfx));

            foreach (var r in cawottes)
            {
                var inter = Assert.Single(InteractiveRegistry.OnMap(r.MapId), i => i.Element.Id == r.ElementId);
                Assert.Contains(inter.Actions, a => a.Kind == InteractiveActionKind.Gather && a.SkillId == 237);
            }
        }

        [Fact]
        public void Chaque_papier_d_emballage_du_dessin_5259_donne_l_objet_20821()
        {
            if (!Monter()) return;
            Assert.True(Resources.TryGet(196346370, 517241, out var papier), "le Papier d'emballage n'est pas posé");
            Assert.Equal((322, 371, 1, 20821, 1), (papier.Type, papier.SkillId, papier.JobId, papier.ItemId, papier.LevelMin));

            var papiers = Interactives.MapIds.SelectMany(Resources.On).Where(r => r.ItemId == 20821).ToList();
            Assert.Equal(37, papiers.Count);
            Assert.Equal(23, papiers.Select(r => r.MapId).Distinct().Count());
            Assert.All(papiers, r => Assert.Equal(5259, r.Gfx));

            foreach (var r in papiers)
            {
                var inter = Assert.Single(InteractiveRegistry.OnMap(r.MapId), i => i.Element.Id == r.ElementId);
                Assert.Contains(inter.Actions, a => a.Kind == InteractiveActionKind.Gather && a.SkillId == 371);
            }
        }

        // ─── L'objectif 11891 « Ramasser un gros bloc de pierre » (quête 1816, étape 2455) ──────────

        private static (GameSession Session, NetworkStream Flux, IDisposable[] AFermer) Joueur(long carte)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            var s = new GameSession(serveur.GetStream());
            s.State.MapId = carte;   // personnage 0 : rien n'est écrit en base
            s.State.Quests = new QuestLog(Server.Managers.Quests.Book!, () => 200, () => carte);
            return (s, serveur.GetStream(), new IDisposable[] { client, serveur });
        }

        [Fact]
        public async Task Cliquer_le_bloc_ferme_l_objectif_11891_et_laisse_la_recolte_se_faire()
        {
            Server.Managers.Quests.Load();
            if (Server.Managers.Quests.Book?.Step(2455) == null) return;

            var liaisons = Server.Managers.Quests.Bindings.At(CarteDuBloc, Bloc);
            var liaison = Assert.Single(liaisons);
            Assert.Equal(11891, liaison.ObjectiveId);
            Assert.True(liaison.Continues);
            var coffre = Server.Managers.Quests.Bindings.Of(11893);
            Assert.NotNull(coffre);
            Assert.DoesNotContain((CarteDuBloc, Bloc), coffre!.Elements);
            Assert.Equal(3, coffre.Elements.Count);

            var (session, flux, aFermer) = Joueur(CarteDuBloc);
            try
            {
                using var _ = SessionContext.Push(session);
                var run = session.State.Quests!.Restore(1816, 2455, null, false);

                // Faux = le clic continue vers le registre, donc vers la récolte du bloc.
                Assert.False(await Server.Managers.Quests.OnInteractiveUsedAsync(flux, CarteDuBloc, Bloc));
                Assert.Contains(11891, run.Done);
                Assert.DoesNotContain(11893, run.Done);
            }
            finally
            {
                foreach (var d in aFermer) d.Dispose();
            }
        }
    }

    /// <summary>D1b-261c : récolter le Bloc de pierre, une Cawotte ou un Papier d'emballage met l'objet au sac (forme commune D1b-202).</summary>
    [Collection("Réglages du serveur")]
    public sealed class RessourcesPoseesDv195SacTests : IDisposable
    {
        private const long Perso = 9_261_300_001;

        public RessourcesPoseesDv195SacTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"DELETE FROM CharacterItems WHERE CharacterId = {Perso};";
            cmd.ExecuteNonQuery();
        }

        /// <summary>L'objet que le fichier des ressources donne à ce dessin.</summary>
        private static int? ObjetDuDessin(int dessin)
        {
            string ruta = Paths.Resolve("recursos_3.6.10.10.json");
            if (!File.Exists(ruta)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(ruta));
            return doc.RootElement.GetProperty("recursos").GetProperty(dessin.ToString()).GetProperty("objeto").GetInt32();
        }

        [Theory]
        [InlineData(54736, 1873)]    // Bloc de pierre
        [InlineData(2345, 14503)]    // Cawotte fraîche
        [InlineData(5259, 20821)]    // Papier d'emballage
        public void Recolter_met_l_objet_au_sac(int dessin, int objet)
        {
            var donne = ObjetDuDessin(dessin);
            if (donne == null) return;
            Assert.Equal(objet, donne);

            var s = GameSession.SinSocket();
            s.BindAccount(9_261_300, 1);
            s.State.CharacterId = Perso;
            using (SessionContext.Push(s))
            {
                int combien = GatheringHandler.Roll(s.State.JobLevel(1), 1);
                Assert.InRange(combien, 1, GatheringHandler.Ceiling(1, 1));
                GatheringHandler.EntrerAuSac(Perso, donne.Value, combien);
                var ligne = Assert.Single(GameState.GetInventoryCopy(), i => i.ItemId == objet);
                Assert.Equal(combien, ligne.Quantity);
            }
        }
    }
}

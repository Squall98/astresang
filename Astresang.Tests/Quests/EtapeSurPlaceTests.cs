using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using QuestsServeur = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (tri des KO du 30/11, familles serveur F6 et F15).
    /// F6 : une étape qui change alors que le joueur est déjà sur la carte ne lui renvoyait ni les PNJ ni les
    /// éléments qu'elle fait apparaître ; ils n'arrivaient qu'à la prochaine arrivée (262 : l'élément 523275
    /// de l'étape 921 sur 213910536 ; 644 : le PNJ 1344 sur 54174539, quête sans vagues).
    /// F15 : un PNJ d'objectif sans dialogue sortait avant de fermer l'objectif « parler » (1549, PNJ 2619).
    /// </summary>
    [Collection("MapManager")]
    public sealed class EtapeSurPlaceTests : IDisposable
    {
        private const int Quete262 = 262, Etape920 = 920, Objectif2782 = 2782;
        private const long Carte262 = 213910536;
        private const int Element523275 = 523275;

        private const int Quete644 = 644, Etape1187 = 1187, Pnj1344 = 1344;
        private const long Carte644 = 54174539;

        private const int Quete1549 = 1549, Etape2183 = 2183, Objectif8985 = 8985, Pnj2619 = 2619;
        private const long Carte1549 = 134222850;

        private readonly List<IDisposable> _a_fermer = new();

        public void Dispose()
        {
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
        }

        private static QuestLog Journal(long carte)
        {
            QuestsServeur.Load();
            return new QuestLog(QuestsServeur.Book!, () => 200, () => carte);
        }

        private static GameSession Joueur(QuestLog log, long carte)
        {
            var s = GameSession.SinSocket();
            s.State.Quests = log;
            s.State.MapId = carte;
            return s;
        }

        [Fact]
        public void L_etape_prise_sur_place_rend_son_element_a_declarer_une_seule_fois()
        {
            if (!System.IO.File.Exists(Astresang.Launcher.Paths.QuestsJson)) return;
            var log = Journal(Carte262);
            log.Restore(Quete262, Etape920, null, false);
            var s = Joueur(log, Carte262);
            var autre = Joueur(Journal(Carte262), Carte262);   // un autre joueur sur la carte, sans la quête

            using (SessionContext.Push(autre)) QuestsServeur.NoterElementsDeclares(Carte262);
            using (SessionContext.Push(s))
            {
                // L'arrivée : le jss part, l'élément de l'étape suivante n'en est pas.
                QuestsServeur.NoterElementsDeclares(Carte262);
                Assert.DoesNotContain(Element523275, QuestsServeur.ElementsDeQueteVisibles(Carte262));
                Assert.Empty(QuestsServeur.ElementsDeQueteNonDeclares(Carte262));

                // L'arrivée ferme 2782 : l'étape 921 commence sur place, son élément est à déclarer.
                Assert.False(log.Tick(Quete262, Objectif2782).Nothing);
                Assert.Contains(Element523275, QuestsServeur.ElementsDeQueteNonDeclares(Carte262));

                // Le jss renvoyé le déclare : plus rien à renvoyer (pas de double).
                QuestsServeur.NoterElementsDeclares(Carte262);
                Assert.Empty(QuestsServeur.ElementsDeQueteNonDeclares(Carte262));

                // Une carte pas encore affichée (téléporté ailleurs) ne se compare pas : l'arrivée enverra tout.
                Assert.Empty(QuestsServeur.ElementsDeQueteNonDeclares(Carte262 + 1));
            }

            // L'autre joueur n'a rien de nouveau.
            using (SessionContext.Push(autre)) Assert.Empty(QuestsServeur.ElementsDeQueteNonDeclares(Carte262));
        }

        [Fact]
        public void Une_quete_sans_vagues_fait_aussi_venir_son_pnj_d_objectif()
        {
            if (!System.IO.File.Exists(Astresang.Launcher.Paths.QuestsJson)) return;
            Assert.False(Vagues.Prises.ContainsKey(Quete644));
            var log = Journal(Carte644);
            log.Restore(Quete644, Etape1187, null, false);
            using (SessionContext.Push(Joueur(log, Carte644)))
                Assert.Contains(QuestsServeur.WaveNpcsFor(Carte644), n => n.Npc == Pnj1344);
        }

        [Fact]
        public async Task Un_pnj_sans_dialogue_ferme_quand_meme_l_objectif_parler()
        {
            if (!System.IO.File.Exists(Astresang.Launcher.Paths.QuestsJson)) return;
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            var stream = serveur.GetStream();

            var log = Journal(Carte1549);
            log.Restore(Quete1549, Etape2183, null, false);
            var s = new GameSession(stream);
            s.State.Quests = log;
            s.State.MapId = Carte1549;

            var ouvrir = typeof(NpcHandler).GetMethod("OpenDialogAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var pnj = new Npcs.Spawn { MapId = Carte1549, NpcId = Pnj2619, Cell = 300, ContextualId = -1 };
            using (SessionContext.Push(s))
                await (Task)ouvrir.Invoke(null, new object[] { stream, pnj, Carte1549 })!;

            Assert.Contains(Objectif8985, log.Run(Quete1549)!.Done);
        }
    }
}

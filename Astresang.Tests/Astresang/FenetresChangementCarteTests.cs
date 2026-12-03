using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Fenetres;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-106 : changer de carte avec une fenêtre ouverte (table de forgemagie, atelier, boutique
    /// de PNJ, coffre du havre-sac, poubelle) la ferme ET le dit au jeu par un khd. Avant, l'atelier était
    /// vidé en silence et le jeu restait bloqué : les tables suivantes ne s'ouvraient plus (D1a-82).
    /// </summary>
    [Collection("Boites")]
    public sealed class FenetresChangementCarteTests : IDisposable
    {
        private const long Perso = 990_106_001;
        private const long CarteA = 154010883, CarteB = 154010371;
        private readonly List<IDisposable> _a_fermer = new();
        private readonly List<GameSession> _sessions = new();

        public void Dispose()
        {
            foreach (var s in _sessions) EtatModules.Oublier(s);
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
        }

        /// <summary>Une connexion locale : le côté serveur (à écrire) et le côté client (à lire).</summary>
        private (NetworkStream Serveur, NetworkStream Client) Tuyau()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            return (serveur.GetStream(), client.GetStream());
        }

        private (GameSession Session, NetworkStream Client) Joueur()
        {
            var (serveur, client) = Tuyau();
            var s = new GameSession(serveur);
            s.BindAccount(Perso, 1);
            s.State.CharacterId = Perso;
            s.State.MapId = CarteA;
            _sessions.Add(s);
            return (s, client);
        }

        /// <summary>Les opcodes des trames reçues, jusqu'à <paramref name="n"/> ou un silence de 600 ms.</summary>
        private static async Task<List<string>> Recues(NetworkStream client, int n = 10)
        {
            var ops = new List<string>();
            for (int i = 0; i < n; i++)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(client);
                if (await Task.WhenAny(lecture, Task.Delay(600)) != lecture) break;
                string texte = Encoding.ASCII.GetString(await lecture);
                int at = texte.IndexOf(ConnectionProtocol.UriPrefix, StringComparison.Ordinal);
                ops.Add(at < 0 ? "?" : string.Concat(texte.Substring(at + ConnectionProtocol.UriPrefix.Length)
                    .TakeWhileLetter()));
            }
            return ops;
        }

        private static async Task Arriver(GameSession s, long carte)
        {
            s.State.MapId = carte;
            await FenetresAuChangementDeCarte.SurCarteAfficheeAsync(s, carte);
        }

        [Fact]
        public async Task Teleporte_table_de_forgemagie_ouverte_le_jeu_recoit_khd()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true };

            // Le changement de carte (WorldMoveHandler, GameNodeProxy au jrh) ne vide plus la table en silence.
            using (SessionContext.Push(s)) WorkshopHandler.Forget();
            Assert.NotNull(s.State.Workshop);

            await Arriver(s, CarteB);
            Assert.Null(s.State.Workshop);
            var ops = await Recues(client);
            Assert.Contains(Op.Khd, ops);
            Assert.Equal(Op.Khd, ops[0]);
        }

        [Fact]
        public async Task La_table_suivante_s_ouvre_apres_la_fermeture()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true };
            await Arriver(s, CarteB);
            await Recues(client);
            Assert.False(WorkshopHandlerIsOpen(s));
        }

        private static bool WorkshopHandlerIsOpen(GameSession s)
        {
            using (SessionContext.Push(s)) return WorkshopHandler.IsOpen;
        }

        [Fact]
        public async Task Teleporte_sur_la_meme_carte_la_table_se_ferme_aussi_avec_khd()
        {
            // Le cas du bot (D1a-82) : .teleport vers la carte où il est déjà, table ouverte.
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true };
            await Arriver(s, CarteA);
            Assert.Null(s.State.Workshop);
            Assert.Equal(Op.Khd, (await Recues(client))[0]);
        }

        [Fact]
        public async Task La_meme_carte_rechargee_laisse_coffre_et_poubelle()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.IsChestOpen = true;
            s.State.IsBinOpen = true;
            await Arriver(s, CarteA);   // fin de combat, carte rechargée
            Assert.True(s.State.IsChestOpen);
            Assert.True(s.State.IsBinOpen);
            Assert.Empty(await Recues(client));
        }

        [Fact]
        public async Task Sur_une_autre_carte_le_coffre_se_ferme()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.IsChestOpen = true;
            await Arriver(s, CarteB);
            Assert.False(s.State.IsChestOpen);
            Assert.Equal(Op.Khd, (await Recues(client))[0]);
        }

        [Fact]
        public async Task La_premiere_carte_apres_la_connexion_ne_ferme_rien()
        {
            var (s, client) = Joueur();
            s.State.IsChestOpen = true;
            await Arriver(s, CarteA);
            Assert.True(s.State.IsChestOpen);
            Assert.Empty(await Recues(client));
        }

        [Fact]
        public async Task Boutique_coffre_et_poubelle_se_ferment_avec_un_khd_chacun()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.OpenNpcShopId = -20_001;
            s.State.OpenNpcShopNpcId = 500;
            s.State.IsChestOpen = true;
            s.State.IsBinOpen = true;

            using (SessionContext.Push(s)) NpcHandler.Forget();
            Assert.Equal(-20_001, s.State.OpenNpcShopId);   // plus oubliée en silence au jrh

            var fermees = await FenetresAuChangementDeCarte.FermerToutAsync(s, "essai");
            Assert.Equal(3, fermees.Count);
            Assert.Equal(0, s.State.OpenNpcShopId);
            Assert.Equal(0, s.State.OpenNpcShopNpcId);
            Assert.False(s.State.IsChestOpen);
            Assert.False(s.State.IsBinOpen);
            var ops = await Recues(client);
            Assert.Equal(3, ops.FindAll(o => o == Op.Khd).Count);
        }

        [Fact]
        public async Task Une_table_de_commande_d_artisan_est_laissee_a_la_commande()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            var commande = new Commission { CrafterId = Perso, CustomerId = Perso + 1 };
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true, Commission = commande };
            var fermees = await FenetresAuChangementDeCarte.FermerToutAsync(s, "essai");
            Assert.Empty(fermees);
            Assert.NotNull(s.State.Workshop);
        }

        [Fact]
        public async Task Avant_une_teleportation_la_table_se_ferme_avant_le_chargement()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true };
            s.State.IsChestOpen = true;
            await FenetresAuChangementDeCarte.AvantDeChangerDeCarteAsync(s, CarteA, CarteA);   // même carte
            Assert.Null(s.State.Workshop);
            Assert.True(s.State.IsChestOpen);
            await FenetresAuChangementDeCarte.AvantDeChangerDeCarteAsync(s, CarteA, CarteB);   // autre carte
            Assert.False(s.State.IsChestOpen);
            Assert.Equal(2, (await Recues(client)).FindAll(o => o == Op.Khd).Count);
            await Arriver(s, CarteB);   // le filet après le lva ne renvoie rien
            Assert.Empty(await Recues(client));
        }

        [Fact]
        public async Task Rien_d_ouvert_rien_d_envoye()
        {
            var (s, client) = Joueur();
            await Arriver(s, CarteA);
            await Arriver(s, CarteB);
            Assert.Empty(await Recues(client));
        }
    }

    internal static class ChaineOps
    {
        /// <summary>Les lettres du début (l'opcode après « type.ankama.com/ »).</summary>
        public static IEnumerable<char> TakeWhileLetter(this string texte)
        {
            foreach (char c in texte)
            {
                if (!char.IsLetter(c)) yield break;
                yield return c;
            }
        }
    }
}

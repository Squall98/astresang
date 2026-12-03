using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-117 : un établi ouvert par-dessus un autre. Le jeu garde la même fenêtre (patch du mod
    /// AtelierResteOuvert) : le serveur y reprend ce qui était posé, sans jamais fermer (pas de khd).
    /// </summary>
    public sealed class AtelierResteOuvertTests : IDisposable
    {
        private readonly TcpClient _jeu = new TcpClient();
        private readonly TcpClient _serveur;

        public AtelierResteOuvertTests()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            _jeu.Connect((IPEndPoint)ecoute.LocalEndpoint);
            _serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
        }

        public void Dispose()
        {
            _jeu.Dispose();
            _serveur.Dispose();
        }

        private async Task<List<string>> Remplacer(WorkshopHandler.Bench? avant)
        {
            await WorkshopHandler.RemplacerAsync(_serveur.GetStream(), avant);
            _serveur.Client.Shutdown(SocketShutdown.Send);
            var recues = new List<string>();
            var flux = _jeu.GetStream();
            while (true)
            {
                byte[]? trame;
                try { trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux); }
                catch (System.IO.IOException) { break; }
                if (trame == null || trame.Length == 0) break;
                string texte = Encoding.ASCII.GetString(trame);
                recues.Add(new[] { Op.Kfs, Op.Khd }.FirstOrDefault(op => texte.Contains(Op.Uri(op))) ?? "?");
            }
            return recues;
        }

        [Fact]
        public async Task Les_piles_de_l_etabli_d_avant_quittent_la_table_sans_la_fermer()
        {
            var avant = new WorkshopHandler.Bench { ElementId = 486769, SkillId = 278 };
            avant.Slots.Add((101, 1));
            avant.Slots.Add((102, 3));

            var recues = await Remplacer(avant);

            Assert.Equal(new[] { Op.Kfs, Op.Kfs }, recues);
            Assert.Empty(avant.Slots);
        }

        [Fact]
        public async Task Sans_etabli_d_avant_rien_n_est_envoye()
        {
            Assert.Empty(await Remplacer(null));
        }

        [Fact]
        public async Task Une_table_de_forgemagie_n_a_pas_de_cases_d_etabli_a_reprendre()
        {
            var avant = new WorkshopHandler.Bench { ElementId = 520559, SkillId = 164, Magus = true };
            avant.Slots.Add((103, 1));

            Assert.Empty(await Remplacer(avant));
            Assert.Single(avant.Slots);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Boites;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-85 : l'atelier (WorkshopHandler) et la commande d'artisan (CommissionHandler) envoyaient
    /// un hlm vide ; le client refait tous ses onglets d'inventaire à chaque hlm, ils disparaissaient
    /// donc jusqu'à la reconnexion. Chaque hlm porte maintenant les boîtes du personnage (ServiceBoites).
    /// </summary>
    [Collection("Boites")]
    public sealed class OngletsApresAtelierTests : IDisposable
    {
        private const long Artisan = 990_085_001;
        private const long Client = 990_085_002;
        private readonly List<IDisposable> _a_fermer = new();

        public OngletsApresAtelierTests() => Nettoyer();

        public void Dispose()
        {
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            Nettoyer();
        }

        private static void Nettoyer()
        {
            foreach (long p in new[] { Artisan, Client })
                foreach (var b in MagasinBoites.De(p)) MagasinBoites.Retirer(p, b.Uuid);
        }

        private sealed class Retrait : IDisposable
        {
            private readonly GameSession _s;
            public Retrait(GameSession s) => _s = s;
            public void Dispose() => SessionRegistry.Unregister(_s);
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

        private GameSession Joueur(long perso, NetworkStream serveur)
        {
            var s = new GameSession(serveur);
            s.BindAccount(perso, 1);
            s.State.CharacterId = perso;
            Assert.True(SessionRegistry.Register(s));
            _a_fermer.Add(new Retrait(s));
            return s;
        }

        internal static string CreerBoite(long perso, string nom)
        {
            var r = ServiceBoites.Traiter(perso, ServiceBoites.Creer, Pb.New().Str(1, nom).Var(2, 4).Build(), new HashSet<long>())!.Value;
            return Encoding.UTF8.GetString(ProtoMessage.Parse(r.Corps).Fields.Single(f => f.FieldNumber == 3).BytesValue);
        }

        /// <summary>Les trames reçues jusqu'au premier hlm ; rend son corps (vide s'il n'en a pas).</summary>
        internal static async Task<byte[]> PremierHlm(NetworkStream client)
        {
            for (int i = 0; i < 20; i++)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(client);
                var fini = await Task.WhenAny(lecture, Task.Delay(3000));
                Assert.True(fini == lecture, "aucun hlm reçu");
                byte[] trame = await lecture;
                if (Encoding.ASCII.GetString(trame).Contains(ConnectionProtocol.UriPrefix + Op.Hlm))
                    return ConnectionProtocol.ReadPayload(trame, Op.Hlm) ?? Array.Empty<byte>();
            }
            throw new Xunit.Sdk.XunitException("aucun hlm dans les 20 premières trames");
        }

        /// <summary>Les boîtes (uuid, nom) d'un corps de hlm : f2 [hma { f1 hlw, f2 hls { f1 uuid, f2 nom } }].</summary>
        internal static List<(string Uuid, string Nom)> Boites(byte[] hlm)
        {
            var l = new List<(string, string)>();
            if (hlm.Length == 0) return l;
            foreach (var hma in ProtoMessage.Parse(hlm).Fields.Where(f => f.FieldNumber == 2))
            {
                var hls = ProtoMessage.Parse(hma.BytesValue).Fields.Single(f => f.FieldNumber == 2).BytesValue;
                var champs = ProtoMessage.Parse(hls).Fields.ToList();
                l.Add((Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 1).BytesValue),
                       Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 2).BytesValue)));
            }
            return l;
        }

        [Fact]
        public async Task Redemander_son_inventaire_itr_renvoie_les_onglets()
        {
            string runes = CreerBoite(Artisan, "Runes");
            var (serveur, client) = Tuyau();
            var s = GameSession.SinSocket();
            s.State.CharacterId = Artisan;
            using (SessionContext.Push(s))
                await WorkshopHandler.InventoryAsync(serveur);

            var boites = Boites(await PremierHlm(client));
            Assert.Equal(new[] { (runes, "Runes") }, boites);
        }

        [Fact]
        public async Task Fermer_un_atelier_renvoie_les_onglets_et_pas_un_hlm_vide()
        {
            string a = CreerBoite(Artisan, "Runes");
            string b = CreerBoite(Artisan, "Ressources");
            var (serveur, client) = Tuyau();
            var s = GameSession.SinSocket();
            s.State.CharacterId = Artisan;
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true };
            using (SessionContext.Push(s))
                await WorkshopHandler.CloseAsync(serveur);

            byte[] hlm = await PremierHlm(client);
            Assert.NotEmpty(hlm);
            Assert.Equal(new[] { (a, "Runes"), (b, "Ressources") }, Boites(hlm));
            Assert.Equal(ServiceBoites.ContenuPour(Artisan), hlm);
            Assert.Null(s.State.Workshop);
        }

        [Fact]
        public async Task Finir_une_commande_d_artisan_renvoie_a_chacun_ses_propres_onglets()
        {
            string runesArtisan = CreerBoite(Artisan, "Runes");
            string butin = CreerBoite(Client, "Butin");
            var (sa, ca) = Tuyau();
            var (sc, cc) = Tuyau();
            var artisan = Joueur(Artisan, sa);
            var client = Joueur(Client, sc);
            var commande = new Commission
            {
                CrafterId = Artisan, CustomerId = Client, InviterId = Artisan, SkillId = 166, Accepted = true,
            };
            artisan.State.Commission = commande;
            client.State.Commission = commande;

            await CommissionHandler.EndAsync(commande);

            Assert.Equal(new[] { (runesArtisan, "Runes") }, Boites(await PremierHlm(ca)));
            Assert.Equal(new[] { (butin, "Butin") }, Boites(await PremierHlm(cc)));
            Assert.Null(artisan.State.Commission);
        }

        [Fact]
        public void Sans_personnage_le_hlm_reste_vide()
            => Assert.Empty(WorkshopHandler.Boxes(0));
    }
}

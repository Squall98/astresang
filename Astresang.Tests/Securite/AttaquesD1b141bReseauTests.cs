using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Reglages;
using Astresang.Server.Securite;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Étape D1b-141b, faille 33 (connexions qui ne disent rien) : une connexion de jeu qui ne présente
    /// pas son ticket dans le délai est fermée, et libère sa place ; une connexion identifiée, elle, reste.
    /// L'essai de charge sur une copie lancée est dans <c>essais\charge\</c> de l'atelier (BILAN-ATTAQUES-2).
    /// </summary>
    public sealed class AttaquesD1b141bReseauTests
    {
        /// <summary>Une paire de sockets reliés sur cette machine : (côté serveur, côté attaquant).</summary>
        private static async Task<(TcpClient Serveur, TcpClient Client)> PaireAsync()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            try
            {
                var client = new TcpClient();
                var accepte = ecoute.AcceptTcpClientAsync();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
                return (await accepte, client);
            }
            finally { ecoute.Stop(); }
        }

        /// <summary>Vrai si le serveur a fermé : la lecture rend 0 octet (ou la connexion casse) avant le délai.</summary>
        private static async Task<bool> FermeeAvantAsync(TcpClient client, TimeSpan delai)
        {
            using var fin = new CancellationTokenSource(delai);
            try { return await client.GetStream().ReadAsync(new byte[16], fin.Token) == 0; }
            catch (OperationCanceledException) { return false; }
            catch (IOException) { return true; }
        }

        [Fact]
        public async Task Une_connexion_qui_ne_s_identifie_pas_est_fermee_apres_le_delai()
        {
            var (serveur, client) = await PaireAsync();
            using (serveur)
            using (client)
            using (DelaiIdentification.Surveiller(serveur.Client, () => false, "essai", TimeSpan.FromMilliseconds(300)))
            {
                Assert.True(await FermeeAvantAsync(client, TimeSpan.FromSeconds(10)));
            }
        }

        [Fact]
        public async Task Une_connexion_identifiee_reste_ouverte_apres_le_delai()
        {
            var (serveur, client) = await PaireAsync();
            using (serveur)
            using (client)
            using (DelaiIdentification.Surveiller(serveur.Client, () => true, "essai", TimeSpan.FromMilliseconds(200)))
            {
                Assert.False(await FermeeAvantAsync(client, TimeSpan.FromSeconds(1)));
                serveur.GetStream().Write(new byte[] { 42 });
                var tampon = new byte[1];
                Assert.Equal(1, await client.GetStream().ReadAsync(tampon));
                Assert.Equal(42, tampon[0]);
            }
        }

        [Fact]
        public async Task La_veille_arretee_ne_ferme_plus_rien()
        {
            var (serveur, client) = await PaireAsync();
            using (serveur)
            using (client)
            {
                var veille = DelaiIdentification.Surveiller(serveur.Client, () => false, "essai", TimeSpan.FromMilliseconds(300));
                veille.Dispose();
                veille.Dispose();   // deux fois : sans effet
                Assert.False(await FermeeAvantAsync(client, TimeSpan.FromSeconds(1)));
            }
        }

        [Fact]
        public async Task Delai_a_zero_ne_coupe_jamais_et_il_est_signale_dangereux()
        {
            var (serveur, client) = await PaireAsync();
            using (serveur)
            using (client)
            using (DelaiIdentification.Surveiller(serveur.Client, () => false, "essai", TimeSpan.Zero))
            {
                Assert.False(await FermeeAvantAsync(client, TimeSpan.FromMilliseconds(600)));
            }

            var reglage = new ReglagesDelaiIdentification().Declarer().Single(r => r.Cle == DelaiIdentification.Cle);
            Assert.True(reglage.Dangereux!("0"));
            Assert.False(reglage.Dangereux!("30"));
        }

        [Fact]
        public void Le_delai_par_defaut_laisse_largement_le_temps_a_un_vrai_jeu()
        {
            // Hors serveur lancé, on lit la valeur de départ : 30 s, quand un vrai jeu présente son ticket en moins d'une seconde.
            Assert.Equal(TimeSpan.FromSeconds(ReglagesDelaiIdentification.ParDefaut), DelaiIdentification.Delai());
            Assert.InRange(ReglagesDelaiIdentification.ParDefaut, 10, 120);
        }

        [Fact]
        public void Au_dela_du_plafond_sans_ticket_d_une_adresse_la_connexion_est_refusee()
        {
            long plafond = ReglagesDelaiIdentification.ParAdresseParDefaut;
            Assert.False(DelaiIdentification.TropSansTicket("10.0.0.1", 1));
            Assert.False(DelaiIdentification.TropSansTicket("10.0.0.1", (int)plafond));
            Assert.True(DelaiIdentification.TropSansTicket("10.0.0.1", (int)plafond + 1));
            Assert.True(DelaiIdentification.TropSansTicket("10.0.0.1", 500));
            // Adresse inconnue : pas plafonnée ici (le terminal TLS borne chaque adresse).
            Assert.False(DelaiIdentification.TropSansTicket("", 500));
            Assert.False(DelaiIdentification.TropSansTicket(null, 500));
        }

        [Fact]
        public void Seules_les_sessions_sans_ticket_de_cette_adresse_sont_comptees()
        {
            string ici = "10.141.0." + new Random().Next(2, 250);
            var sessions = new[] { Astresang.Server.Network.GameSession.SinSocket(), Astresang.Server.Network.GameSession.SinSocket(), Astresang.Server.Network.GameSession.SinSocket() };
            sessions[0].State.ClientIp = ici;
            sessions[1].State.ClientIp = ici;
            sessions[1].BindAccount(4242, 1);          // celle-ci a présenté son ticket
            sessions[2].State.ClientIp = "10.141.1.1";  // une autre adresse
            try
            {
                foreach (var s in sessions) Assert.True(Astresang.Server.Network.SessionRegistry.Register(s));
                Assert.Equal(1, Astresang.Server.Network.SessionRegistry.SansTicketDepuis(ici));
            }
            finally
            {
                foreach (var s in sessions) Astresang.Server.Network.SessionRegistry.Unregister(s);
            }
            Assert.Equal(0, Astresang.Server.Network.SessionRegistry.SansTicketDepuis(ici));
        }

        [Fact]
        public async Task Cent_connexions_muettes_sont_toutes_fermees_et_rien_ne_plante()
        {
            var paires = new (TcpClient Serveur, TcpClient Client)[100];
            var veilles = new IDisposable[paires.Length];
            try
            {
                for (int i = 0; i < paires.Length; i++)
                {
                    paires[i] = await PaireAsync();
                    veilles[i] = DelaiIdentification.Surveiller(paires[i].Serveur.Client, () => false, "essai", TimeSpan.FromMilliseconds(500));
                }
                var fermees = await Task.WhenAll(paires.Select(p => FermeeAvantAsync(p.Client, TimeSpan.FromSeconds(15))));
                Assert.All(fermees, Assert.True);
            }
            finally
            {
                foreach (var v in veilles) v?.Dispose();
                foreach (var (s, c) in paires) { s?.Dispose(); c?.Dispose(); }
            }
        }
    }
}

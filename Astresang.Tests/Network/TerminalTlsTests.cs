using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Network;
using Astresang.Server.Network;
using Astresang.Server.Securite;
using Xunit;

namespace Astresang.Tests.Network
{
    /// <summary>
    /// Le lien chiffré entre le launcher et le serveur (D1a-28) : le vrai terminal, avec le vrai
    /// réglage de confiance du relais, sur des ports de test et un faux service qui répète.
    /// </summary>
    public class TerminalTlsTests
    {
        private static readonly TimeSpan Delai = TimeSpan.FromSeconds(20);

        /// <summary>Un service en clair qui répond « reçu:… » et note l'adresse vue par IpReelle.</summary>
        private sealed class ServiceEcho : IDisposable
        {
            private readonly TcpListener _ecoute = new(IPAddress.Loopback, 0);
            public string? AdresseVue { get; private set; }
            public int Port => ((IPEndPoint)_ecoute.LocalEndpoint).Port;

            public ServiceEcho()
            {
                _ecoute.Start();
                _ = Task.Run(async () =>
                {
                    while (true)
                    {
                        TcpClient c;
                        try { c = await _ecoute.AcceptTcpClientAsync(); }
                        catch (Exception) { return; }
                        _ = Task.Run(async () =>
                        {
                            using (c)
                            {
                                AdresseVue = TerminalTls.IpReelle((IPEndPoint?)c.Client.RemoteEndPoint);
                                var s = c.GetStream();
                                var tampon = new byte[256];
                                int n = await s.ReadAsync(tampon);
                                byte[] reponse = Encoding.UTF8.GetBytes("reçu:" + Encoding.UTF8.GetString(tampon, 0, n));
                                await s.WriteAsync(reponse);
                            }
                        });
                    }
                });
            }

            public void Dispose() => _ecoute.Stop();
        }

        private static (TerminalTls Terminal, ServiceEcho Service, X509Certificate2 Certificat) Monter()
        {
            X509Certificate2 certificat = CertificatServeur.DepuisCle(CertificatServeur.NouvelleCle());
            var service = new ServiceEcho();
            var terminal = new TerminalTls(IPAddress.Loopback, 0, certificat,
                new Dictionary<string, int> { [LienTls.Jeu] = service.Port });
            terminal.Lancer();
            return (terminal, service, certificat);
        }

        private static async Task<SslStream> OuvrirAsync(int port, string service, string[] empreintes)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            using var delai = new CancellationTokenSource(Delai);
            await tls.AuthenticateAsClientAsync(RemoteRelay.Options("127.0.0.1", service, empreintes), delai.Token);
            return tls;
        }

        private static async Task<string> EchangerAsync(Stream s, string texte)
        {
            await s.WriteAsync(Encoding.UTF8.GetBytes(texte));
            var tampon = new byte[256];
            using var delai = new CancellationTokenSource(Delai);
            int n = await s.ReadAsync(tampon, delai.Token);
            return Encoding.UTF8.GetString(tampon, 0, n);
        }

        [Fact]
        public async Task LaBonneCleTraverseJusquAuService()
        {
            var (terminal, service, certificat) = Monter();
            try
            {
                using SslStream tls = await OuvrirAsync(terminal.Port, LienTls.Jeu, new[] { LienTls.EmpreinteDe(certificat) });
                Assert.Equal("reçu:bonjour", await EchangerAsync(tls, "bonjour"));
                Assert.True(tls.SslProtocol is SslProtocols.Tls12 or SslProtocols.Tls13);
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task UneAutreCleEstRefusee()
        {
            var (terminal, service, _) = Monter();
            try
            {
                string autre = LienTls.EmpreinteDe(CertificatServeur.DepuisCle(CertificatServeur.NouvelleCle()));
                await Assert.ThrowsAsync<AuthenticationException>(
                    () => OuvrirAsync(terminal.Port, LienTls.Jeu, new[] { autre }));
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task SansEmpreinteRienNEstAccepte()
        {
            var (terminal, service, _) = Monter();
            try
            {
                await Assert.ThrowsAsync<AuthenticationException>(
                    () => OuvrirAsync(terminal.Port, LienTls.Jeu, Array.Empty<string>()));
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task UneListeAccepteLaCleDeRemplacement()
        {
            var (terminal, service, certificat) = Monter();
            try
            {
                string[] liste = { "ancienne-cle", LienTls.EmpreinteDe(certificat) };
                using SslStream tls = await OuvrirAsync(terminal.Port, LienTls.Jeu, liste);
                Assert.Equal("reçu:x", await EchangerAsync(tls, "x"));
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task UnServiceInconnuNePassePas()
        {
            var (terminal, service, certificat) = Monter();
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, terminal.Port);
                using var tls = new SslStream(client.GetStream());
                var options = RemoteRelay.Options("127.0.0.1", "autre/1", new[] { LienTls.EmpreinteDe(certificat) });
                using var delai = new CancellationTokenSource(Delai);
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                {
                    await tls.AuthenticateAsClientAsync(options, delai.Token);
                    await tls.WriteAsync(Encoding.UTF8.GetBytes("x"), delai.Token);
                    if (await tls.ReadAsync(new byte[8], delai.Token) == 0) throw new EndOfStreamException();
                });
                Assert.Null(service.AdresseVue);
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task DuTexteEnClairNeTraversePas()
        {
            var (terminal, service, _) = Monter();
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, terminal.Port);
                NetworkStream s = client.GetStream();
                await s.WriteAsync(Encoding.ASCII.GetBytes("POST /api/entrar HTTP/1.1\r\nHost: x\r\n\r\n"));
                using var delai = new CancellationTokenSource(Delai);
                try { while (await s.ReadAsync(new byte[256], delai.Token) > 0) { } }
                catch (IOException) { }
                Assert.Null(service.AdresseVue);
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task LeServiceVoitLAdresseDuJoueur()
        {
            var (terminal, service, certificat) = Monter();
            try
            {
                // Le joueur vient de 127.0.0.2 : le service, lui, reçoit la connexion de 127.0.0.1.
                using var client = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
                await client.ConnectAsync(IPAddress.Loopback, terminal.Port);
                using var tls = new SslStream(client.GetStream());
                using var delai = new CancellationTokenSource(Delai);
                await tls.AuthenticateAsClientAsync(RemoteRelay.Options("127.0.0.1", LienTls.Jeu, new[] { LienTls.EmpreinteDe(certificat) }), delai.Token);
                await EchangerAsync(tls, "x");
                Assert.Equal("127.0.0.2", service.AdresseVue);
            }
            finally { terminal.Fermer(); service.Dispose(); }
        }

        [Fact]
        public async Task TropDeConnexionsDUneAdresseSontCoupeesAvantLaPoignee()
        {
            var (terminal, service, _) = Monter();
            var ouvertes = new List<TcpClient>();
            try
            {
                long plafond = Astresang.Server.Reglages.ReglagesServeur.Entier(ReglagesTls.ConnexionsParAdresse);
                for (int i = 0; i < plafond; i++)
                {
                    var c = new TcpClient();
                    await c.ConnectAsync(IPAddress.Loopback, terminal.Port);
                    ouvertes.Add(c);
                }
                await Task.Delay(200);
                using var deTrop = new TcpClient();
                await deTrop.ConnectAsync(IPAddress.Loopback, terminal.Port);
                using var delai = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                int lus;
                try { lus = await deTrop.GetStream().ReadAsync(new byte[8], delai.Token); }
                catch (IOException) { lus = 0; }
                Assert.Equal(0, lus);
            }
            finally
            {
                foreach (var c in ouvertes) c.Dispose();
                terminal.Fermer();
                service.Dispose();
            }
        }

        [Fact]
        public void HorsDuTerminalLAdresseResteCelleDuPoint()
        {
            Assert.Equal("10.1.2.3", TerminalTls.IpReelle(new IPEndPoint(IPAddress.Parse("10.1.2.3"), 4242)));
            Assert.Equal("127.0.0.1", TerminalTls.IpReelle(new IPEndPoint(IPAddress.Loopback, 1)));
            Assert.Equal("", TerminalTls.IpReelle(null));
        }

        [Fact]
        public void LaMemeCleDonneLaMemeEmpreinteQuandLeCertificatChange()
        {
            string cle = CertificatServeur.NouvelleCle();
            using X509Certificate2 un = CertificatServeur.DepuisCle(cle);
            using X509Certificate2 deux = CertificatServeur.DepuisCle(cle);
            Assert.NotEqual(un.SerialNumber, deux.SerialNumber);
            Assert.Equal(LienTls.EmpreinteDe(un), LienTls.EmpreinteDe(deux));
            using X509Certificate2 autre = CertificatServeur.DepuisCle(CertificatServeur.NouvelleCle());
            Assert.NotEqual(LienTls.EmpreinteDe(un), LienTls.EmpreinteDe(autre));
        }

        [Fact]
        public void LaCleTientDansLeCoffreWindows()
        {
            // 2 560 octets au plus par entrée, en UTF-16 : c'est ce qui écarte RSA.
            Assert.True(CertificatServeur.NouvelleCle().Length * 2 <= 2560);
        }

        [Fact]
        public void LeVraiCertificatSeLitDansSesDeuxFichiersPem()
        {
            string dossier = Directory.CreateTempSubdirectory("tls-pem-").FullName;
            try
            {
                string neuve = CertificatServeur.NouvelleCle();
                using var ec = System.Security.Cryptography.ECDsa.Create();
                ec.ImportPkcs8PrivateKey(Convert.FromBase64String(neuve), out _);
                var demande = new CertificateRequest("CN=exemple.test", ec, System.Security.Cryptography.HashAlgorithmName.SHA256);
                using X509Certificate2 certificat = demande.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));

                string fichierCertificat = Path.Combine(dossier, "fullchain.pem");
                string fichierCle = Path.Combine(dossier, "privkey.pem");
                File.WriteAllText(fichierCertificat, certificat.ExportCertificatePem());
                File.WriteAllText(fichierCle, ec.ExportPkcs8PrivateKeyPem());

                using X509Certificate2 lu = CertificatServeur.DepuisPem(fichierCertificat, fichierCle);
                Assert.True(lu.HasPrivateKey);
                Assert.Equal(LienTls.EmpreinteDe(certificat), LienTls.EmpreinteDe(lu));

                Assert.Throws<InvalidOperationException>(() => CertificatServeur.DepuisPem(fichierCertificat, ""));
                Assert.Throws<FileNotFoundException>(() => CertificatServeur.DepuisPem(fichierCertificat, fichierCle + ".non"));
            }
            finally { Directory.Delete(dossier, true); }
        }

        [Fact]
        public void LesServicesEnClairNeSortentJamaisDeCettePC()
        {
            string avant = Environment.GetEnvironmentVariable("ASTRESANG_PUBLIC_BIND") ?? "";
            try
            {
                Environment.SetEnvironmentVariable("ASTRESANG_PUBLIC_BIND", "1");
                Assert.Equal(IPAddress.Loopback, ServerBinding.TcpAddress);
                Assert.Equal(IPAddress.Any, ServerBinding.TerminalAddress);

                Environment.SetEnvironmentVariable("ASTRESANG_PUBLIC_BIND", "");
                Assert.Equal(IPAddress.Loopback, ServerBinding.TcpAddress);
                Assert.Equal(IPAddress.Loopback, ServerBinding.TerminalAddress);
            }
            finally { Environment.SetEnvironmentVariable("ASTRESANG_PUBLIC_BIND", avant); }
        }

        [Fact]
        public void LeDesfaseInterneNeBougeQueLesServicesEnClair()
        {
            Instancia i = Instancia.Leer(@"{ ""desfase"": 400, ""desfase_interno"": 1000 }");
            Assert.Equal(5955, i.PuertoJuego);
            Assert.Equal(7843, i.PuertoTls);
            Assert.Equal(6955, i.Interno(i.PuertoJuego));
            Assert.Equal(5555, Instancia.DeSiempre().Interno(5555));
        }

        [Fact]
        public void LePortDuTerminalSeChoisit()
        {
            Assert.Equal(9000, Instancia.Leer(@"{ ""puertos"": { ""tls"": 9000 } }").PuertoTls);
            Assert.Throws<InvalidOperationException>(() => Instancia.Leer(@"{ ""puertos"": { ""tls"": 8888 } }"));
            Assert.Throws<InvalidOperationException>(() => Instancia.Leer(@"{ ""desfase_interno"": -1 }"));
        }
    }
}

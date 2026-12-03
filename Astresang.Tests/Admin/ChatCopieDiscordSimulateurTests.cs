using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Étape DP-40 : la copie du chat essayée de bout en bout contre un faux salon Discord (un petit serveur HTTP
    /// sur 127.0.0.1, dans le test). Rien ne sort de la machine : l'adresse est locale et l'envoi réel
    /// (<see cref="EnvoiDiscord"/>) la refuserait.
    /// </summary>
    public sealed class ChatCopieDiscordSimulateurTests : IDisposable
    {
        private readonly HttpListener _ecoute = new();
        private readonly string _adresse;
        private readonly Queue<int> _reponses = new();
        private readonly CancellationTokenSource _fin = new();
        private readonly Task _boucle;
        private readonly HttpClient _client = new();

        /// <summary>Ce que le faux salon a reçu : le texte du message, dans l'ordre.</summary>
        public List<(string Chemin, string Contenu, string[] Mentions)> Recus { get; } = new();

        public ChatCopieDiscordSimulateurTests()
        {
            int port;
            using (var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                l.Start();
                port = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
            }
            _adresse = $"http://127.0.0.1:{port}/api/webhooks/essai/";
            _ecoute.Prefixes.Add($"http://127.0.0.1:{port}/");
            _ecoute.Start();
            _boucle = Task.Run(Servir);
        }

        public void Dispose()
        {
            _fin.Cancel();
            try { _ecoute.Close(); } catch { }
            _client.Dispose();
            try { _boucle.Wait(1000); } catch { }
        }

        private async Task Servir()
        {
            while (!_fin.IsCancellationRequested)
            {
                HttpListenerContext c;
                try { c = await _ecoute.GetContextAsync(); }
                catch (Exception) { return; }

                string corps;
                using (var r = new System.IO.StreamReader(c.Request.InputStream, Encoding.UTF8)) corps = await r.ReadToEndAsync();
                int code;
                lock (Recus)
                {
                    code = _reponses.Count > 0 ? _reponses.Dequeue() : 200;
                    if (code == 200)
                    {
                        using var doc = JsonDocument.Parse(corps);
                        var parse = doc.RootElement.GetProperty("allowed_mentions").GetProperty("parse")
                            .EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
                        Recus.Add((c.Request.Url!.AbsolutePath, doc.RootElement.GetProperty("content").GetString() ?? "", parse));
                    }
                }
                c.Response.StatusCode = code;
                byte[] reponse = Encoding.UTF8.GetBytes(code == 200 ? "{\"id\":\"1234\"}" : "{}");
                await c.Response.OutputStream.WriteAsync(reponse);
                c.Response.Close();
            }
        }

        /// <summary>Comme <see cref="EnvoiDiscord.EnvoyerAsync"/> : le même corps, vrai si le salon a pris le message.</summary>
        private async Task<bool> Envoyer(string secret, string texte)
        {
            using var contenu = new StringContent(EnvoiDiscord.Corps(texte), Encoding.UTF8, "application/json");
            using var reponse = await _client.PostAsync(_adresse + secret + "?wait=true", contenu);
            return reponse.IsSuccessStatusCode;
        }

        [Fact]
        public void L_envoi_reel_refuse_une_adresse_locale()
        {
            Assert.False(EnvoiDiscord.AdresseValide(_adresse));
            Assert.False(EnvoiDiscord.AdresseValide("http://discord.com/api/webhooks/1/x"));
            Assert.True(EnvoiDiscord.AdresseValide("https://discord.com/api/webhooks/1/x"));
        }

        [Fact]
        public async Task Un_tour_porte_le_staff_et_le_public_chacun_dans_son_salon()
        {
            var copie = new CopieDiscordChat(Envoyer, () => true);
            copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Zorko", "vends bois");
            copie.Ajouter(DestinationCopie.Staff, CanauxChat.General, "Ana", "salut");
            copie.Ajouter(DestinationCopie.Public, CanauxChat.Recrutement, "Bob", "guilde recrute");

            await copie.TourAsync();

            lock (Recus)
            {
                Assert.Equal(2, Recus.Count);
                Assert.EndsWith(CopieDiscordChat.SecretStaff, Recus[0].Chemin);
                Assert.Equal("[Commerce] Zorko : vends bois\n[Général] Ana : salut", Recus[0].Contenu);
                Assert.EndsWith(CopieDiscordChat.SecretPublic, Recus[1].Chemin);
                Assert.Equal("[Recrutement] Bob : guilde recrute", Recus[1].Contenu);
                Assert.All(Recus, r => Assert.Empty(r.Mentions));   // personne n'est mentionné
            }
            Assert.Equal(3, copie.Envoyees);
            Assert.Equal(0, copie.EnAttente(DestinationCopie.Staff) + copie.EnAttente(DestinationCopie.Public));
        }

        [Theory]
        [InlineData(500)]
        [InlineData(429)]
        public async Task Un_salon_qui_refuse_garde_les_lignes_dans_l_ordre_puis_les_recoit(int code)
        {
            var copie = new CopieDiscordChat(Envoyer, () => true);
            copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Zorko", "premiere");
            lock (Recus) _reponses.Enqueue(code);

            await copie.TourAsync();
            Assert.Equal(0, copie.Envoyees);
            Assert.Equal(1, copie.EnAttente(DestinationCopie.Staff));

            copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Zorko", "seconde");
            await copie.TourAsync();

            lock (Recus) Assert.Equal("[Commerce] Zorko : premiere\n[Commerce] Zorko : seconde", Assert.Single(Recus).Contenu);
            Assert.Equal(2, copie.Envoyees);
            Assert.Equal(0, copie.EnAttente(DestinationCopie.Staff));
        }

        [Fact]
        public async Task Un_texte_hostile_arrive_inoffensif()
        {
            var copie = new CopieDiscordChat(Envoyer, () => true);
            copie.Ajouter(DestinationCopie.Staff, CanauxChat.General, "Vilain", "@everyone **gras** https://exemple.test/x\nligne deux");

            await copie.TourAsync();

            string contenu;
            lock (Recus) contenu = Assert.Single(Recus).Contenu;
            Assert.DoesNotContain("@everyone", contenu, StringComparison.Ordinal);   // un espace invisible suit l'arobase
            Assert.DoesNotContain("://", contenu, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", contenu.Substring(contenu.IndexOf(':') + 1));
            Assert.DoesNotContain("**", contenu, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Beaucoup_de_lignes_sortent_par_tours_de_quatre_messages()
        {
            var copie = new CopieDiscordChat(Envoyer, () => true);
            string longue = new('x', 600);
            for (int i = 0; i < 40; i++) copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Z", longue);

            await copie.TourAsync();

            lock (Recus) Assert.Equal(CopieDiscordChat.MessagesParTour, Recus.Count);
            Assert.True(copie.EnAttente(DestinationCopie.Staff) > 0);
            await copie.TourAsync();
            lock (Recus) Assert.Equal(CopieDiscordChat.MessagesParTour * 2, Recus.Count);
            lock (Recus) Assert.All(Recus, r => Assert.True(r.Contenu.Length <= CopieDiscordChat.TailleMessage));
        }

        [Fact]
        public async Task Coupee_ici_rien_n_atteint_le_salon()
        {
            var copie = new CopieDiscordChat(Envoyer, () => false);
            copie.Ajouter(DestinationCopie.Staff, CanauxChat.Commerce, "Zorko", "vends bois");

            await copie.TourAsync();

            lock (Recus) Assert.Empty(Recus);
            Assert.Contains("[Commerce] Zorko : vends bois", Assert.Single(copie.NonEnvoyees));
        }
    }
}

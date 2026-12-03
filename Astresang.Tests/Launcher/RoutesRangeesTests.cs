using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Server.Admin;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Tests.Comptes;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Les routes rangées par DL-02 : l'ancien lien vit dans <c>Network/LauncherApi/AncienLien.cs</c>, le nouveau
    /// dans <c>LauncherApi.cs</c>, et <see cref="ControlApi"/> ne fait que renvoyer. Même comportement qu'avant
    /// (les tests de DP-15 passent sans changement) ; ici, la preuve que chaque route est servie par son nouveau
    /// rangement, puis le nouveau launcher de bout en bout contre le vrai serveur de comptes.
    /// </summary>
    [Collection("Secrets")]
    public sealed class RoutesRangeesTests : IDisposable
    {
        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;

        public RoutesRangeesTests() => ServiceComptes.Actuel = _b.Service;

        public void Dispose()
        {
            ServiceComptes.Actuel = _avant;
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
        }

        [Fact]
        public void Le_contrat_partagé_et_le_serveur_ont_le_même_préfixe()
            => Assert.Equal(LauncherApi.Prefixe, ContratLanceur.Prefixe);

        [Fact]
        public void Chaque_route_de_l_ancien_lien_est_servie_par_AncienLien()
        {
            // Sans jeton valable : 401 « sesion » pour les routes avec session ; jamais le 404 « ruta ».
            foreach (string route in AncienLien.Routes)
            {
                if (route is "entrar" or "crear-cuenta") continue; // elles lisent la base du jeu : couvertes par les tests de DP-15
                string corps = "{\"token\":\"inconnu\"}";
                var parControl = ControlApi.Responder(Contract.Prefijo + route, "POST", corps, null, "127.0.0.1")!.Value;
                var direct = AncienLien.Responder(Contract.Prefijo + route, "POST", corps, "127.0.0.1");
                Assert.Equal(direct.Codigo, parControl.Codigo);
                Assert.DoesNotContain("\"ruta\"", parControl.Json);
                // D1b-165 : l'ancien chemin est coupé au départ ; coupé, AncienLien répond « ancien-chemin » (même renvoi).
                // Allumé (un autre test peut l'allumer en même temps), une route avec session répond 401 sans jeton.
                if (parControl.Json.Contains("\"motivo\":\"ancien-chemin\"")) continue;
                if (route != "estado" && route != "recordar-token") Assert.Equal(401, parControl.Codigo);
            }
            Assert.Equal(200, ControlApi.Responder(Contract.Prefijo + "estado", "GET", "", null, "127.0.0.1")!.Value.Codigo);
            Assert.Equal(405, ControlApi.Responder(Contract.Prefijo + "personaje", "GET", "{\"token\":\"x\"}", null, "127.0.0.1")!.Value.Codigo);
        }

        [Fact]
        public void Une_route_inconnue_reste_un_404_et_hors_du_préfixe_rien()
        {
            var r = ControlApi.Responder(Contract.Prefijo + "nexiste-pas", "POST", "{}", null, "127.0.0.1")!.Value;
            Assert.Equal(404, r.Codigo);
            Assert.Contains("ruta", r.Json);
            Assert.Null(ControlApi.Responder("/autre/chose", "GET", "", null, "127.0.0.1"));
        }

        [Fact]
        public void Chaque_route_du_contrat_est_servie_par_LauncherApi()
        {
            foreach (string route in ContratLanceur.RoutesPost)
            {
                var r = ControlApi.Responder(ContratLanceur.Prefixe + route, "POST", "{\"jeton\":\"x\",\"appareil\":\"y\"}", null, _b.Ip)!.Value;
                Assert.False(r.Codigo == 404 && r.Json.Contains("\"route\""), $"{route} : non servie");
            }
            Assert.Equal(200, ControlApi.Responder(ContratLanceur.Prefixe + ContratLanceur.RouteEtat, "GET", "", null, _b.Ip)!.Value.Codigo);
        }

        // ─── Le nouveau launcher contre le vrai serveur de comptes ──────────────────────────

        /// <summary>Le fil du launcher branché sur le serveur dans ce processus (même porte que l'écouteur HAAPI).</summary>
        private sealed class TransportServeur : ITransportLanceur
        {
            private readonly string _ip;
            public TransportServeur(string ip) => _ip = ip;
            public Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod m, string route, string corps, TimeSpan d, CancellationToken a)
            {
                var r = ControlApi.Responder(ContratLanceur.Prefixe + route, m.Method, corps, null, _ip);
                return Task.FromResult(r == null ? (false, 0, "") : (true, r.Value.Codigo, r.Value.Json));
            }
        }

        [Fact]
        public async Task Le_launcher_se_connecte_obtient_un_ticket_que_le_Zaap_accepte_une_fois_et_rend_le_compte()
        {
            long id = _b.Actif();
            var r = ReglagesLanceur.Actuels;
            var client = new ClientLanceur(new TransportServeur(_b.Ip), r);
            var session = new SessionLanceur(new PreferencesEnMemoire());

            var rep = await client.Connexion("lina", "mot de passe sur", session.Appareil, "Essai");
            Assert.True(rep.Ok);
            Assert.Equal(ContratLanceur.EtatCodeEmail, rep.Texte("etat"));
            rep = await client.Code(rep.Texte("defi"), Banc.CodeDe(_b.Email(id, TextesEmails.CodeConnexion)));
            Assert.Equal(ContratLanceur.EtatOk, rep.Texte("etat"));
            string jeton = rep.Texte("jeton");

            using var jeu = new FauxJeu();
            var d = new FauxDemarreur();
            var services = new ServicesLancement
            {
                Client = client,
                Chercheur = new ChercheurClient(new PreferencesEnMemoire(), r, () => jeu.Dossier),
                Demarreur = d, Ecran = () => (1920, 1080), DrapeauxPacks = _ => "", EmpreintesTls = () => Array.Empty<string>(),
            };
            var contexte = new ContexteLancement { Jeton = jeton, Appareil = session.Appareil, Idioma = "fr" };
            var res = await EtapesParDefaut.Chaine(services).Lancer(contexte);
            Assert.True(res.Ok, $"{res.EtapeEchouee} : {res.Motif}");

            // Le jeu reçoit le ticket ; le Zaap l'accepte une seule fois.
            Assert.Equal(contexte.Hash, d.Environnement["ZAAP_HASH"]);
            Assert.True(ClientLaunchRegistry.TryConnect(contexte.Instance, contexte.Hash, out _));
            Assert.False(ClientLaunchRegistry.TryConnect(contexte.Instance, contexte.Hash, out _));

            // Deuxième lancement pendant que le jeu tourne : refusé par le serveur, phrase du launcher.
            var d2 = new FauxDemarreur();
            var res2 = await EtapesParDefaut.Chaine(new ServicesLancement { Client = client, Chercheur = services.Chercheur, Demarreur = d2, Ecran = services.Ecran, DrapeauxPacks = _ => "", EmpreintesTls = services.EmpreintesTls })
                .Lancer(new ContexteLancement { Jeton = jeton, Appareil = session.Appareil });
            Assert.Equal(("ticket", ContratLanceur.MotifCompteDejaOuvert), (res2.EtapeEchouee, res2.Motif));
            Assert.Equal(0, d2.Demarrages);

            // Le jeu se ferme : « fin » rend le compte, un nouveau ticket marche.
            d.Fermer();
            await contexte.FinDuJeu.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True((await client.Ticket(jeton, session.Appareil, "fr")).Ok);

            // Le jeton ne vaut que sur ce PC.
            var autre = await client.Ticket(jeton, "autre-pc", "fr");
            Assert.Equal(ContratLanceur.MotifSession, autre.Motif);
        }
    }
}

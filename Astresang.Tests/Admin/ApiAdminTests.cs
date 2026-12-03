using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Des comptes et un serveur pour de faux : l'API ne sait pas la différence.</summary>
    internal sealed class ComptesFaux : IComptesAdmin
    {
        public Dictionary<string, long> Jetons { get; } = new()
        {
            ["jeton-admin"] = 1,
            ["jeton-modo"] = 2,
            ["jeton-joueur"] = 3,
        };

        public long Resoudre(string? jeton) => jeton != null && Jetons.TryGetValue(jeton, out long c) ? c : 0;
        public int Role(long compte) => compte switch { 1 => Roles.Administrador, 2 => Roles.Moderador, _ => Roles.Jugador };
        public string Nom(long compte) => $"compte{compte}";
        public bool EstFondateur(long compte) => compte == 1;
        public bool A(long compte, string droit) => EstFondateur(compte) ? DroitsStaff.Connu(droit) : DroitsStaff.A(Role(compte), droit);
        public IReadOnlyList<string> Droits(long compte) => EstFondateur(compte) ? DroitsStaff.Tous : DroitsStaff.De(Role(compte));
        public string NomRole(long compte) => EstFondateur(compte) ? "Fondateur" : Roles.Nombre(Role(compte));
        public int Rang(long compte) => EstFondateur(compte) ? int.MaxValue : Role(compte);
        public Func<long, long, bool> ControleRang { get; set; } = (_, _) => true;
        public bool PeutAgirSur(long acteur, long cible) => ControleRang(acteur, cible);
        public bool SansValidation(long compte) => EstFondateur(compte);
        public bool Lies(long a, long b) => false;
        public long CompteDuPersonnage(long personnage) => 0;
        public long CompteDuLogin(string login) => 0;
        public int MinutesInactivite => 30;
    }

    internal sealed class ActionsFausses : IActionsServeur
    {
        public List<string> Faits { get; } = new();
        public ResultatGeste Expulsion { get; set; } = new(true);

        public object Etat() => new { enLigne = true };
        public object Joueurs() => new { joueurs = new[] { new { id = 42L, nom = "Lina" } } };
        public object Chiffres() => new { comptes = 12L, personnages = 34L };

        public Task<int> AnnoncerAsync(string texte)
        {
            Faits.Add("annonce:" + texte);
            return Task.FromResult(3);
        }

        public Task<ResultatGeste> ExpulserAsync(long personnage, string motif)
        {
            Faits.Add($"expulsion:{personnage}:{motif}");
            return Task.FromResult(Expulsion);
        }

        public Task<ResultatGeste> SauvegarderAsync()
        {
            Faits.Add("sauvegarde");
            return Task.FromResult(new ResultatGeste(true));
        }

        public object Reglages() => new { reglages = Array.Empty<object>() };

        public ResultatChangement ChangerReglage(string cle, string? valeur, string qui, string motif)
        {
            Faits.Add($"reglage:{cle}={valeur}:{qui}");
            return valeur == "refus"
                ? ResultatChangement.Refus(cle, "ne va pas")
                : new ResultatChangement(true, cle, null, valeur, 1, false, "");
        }

        public Task<ResultatGeste> RedemarrerAsync(int minutes, string qui, string motif)
        {
            Faits.Add($"redemarrage:{minutes}:{motif}");
            return Task.FromResult(new ResultatGeste(true));
        }

        public Task<ResultatGeste> AnnulerRedemarrageAsync(string qui)
        {
            Faits.Add("redemarrage-annule");
            return Task.FromResult(new ResultatGeste(true));
        }

        public ReponseAdmin Registre(string corps)
        {
            Faits.Add("registre");
            return ReponseAdmin.Bien(new { lignes = 0 });
        }

        public ReponseAdmin Arreter(long compte)
        {
            Faits.Add("arret");
            return ReponseAdmin.Bien(new { bien = true });
        }

        public ReponseAdmin ChangerRole(string corps, long compte)
        {
            Faits.Add("role");
            return ReponseAdmin.Bien(new { bien = true });
        }

        public ReponseAdmin ModifierPersonnage(string corps, long compte)
        {
            Faits.Add("personnage");
            return ReponseAdmin.Bien(new { bien = true });
        }
    }

    /// <summary>
    /// L'API en vrai : un écouteur sur un port libre de 127.0.0.1, et de vraies requêtes HTTP.
    /// Ne touche ni au coffre ni à Discord : la clé et les comptes sont donnés, le journal est jetable.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ApiAdminTests : IDisposable
    {
        private const string Cle = "cle-de-service-pour-les-tests";

        private readonly JournalJetable _journal = new();
        private readonly ActionsFausses _actions = new();
        private readonly EcouteurAdmin _ecouteur;
        private readonly HttpClient _http;

        public ApiAdminTests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            int port = PortLibre();
            _ecouteur = new EcouteurAdmin(port, new ApiAdmin(() => Cle, new ComptesFaux(), _actions));
            _ecouteur.Demarrer();
            _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        }

        public void Dispose()
        {
            _ecouteur.Arreter();
            _http.Dispose();
            JournalStaff.Brancher(null);
            _journal.Dispose();
        }

        private static int PortLibre()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private async Task<(HttpStatusCode Code, JsonElement Json)> Appel(HttpMethod methode, string route, string? jeton = "jeton-admin",
                                                                        object? corps = null, string? cle = Cle)
        {
            using var req = new HttpRequestMessage(methode, route);
            if (cle != null) req.Headers.Add(ApiAdmin.EnTeteCle, cle);
            if (jeton != null) req.Headers.Add(ApiAdmin.EnTeteStaff, jeton);
            if (corps != null) req.Content = new StringContent(JsonSerializer.Serialize(corps), Encoding.UTF8, "application/json");
            using var rep = await _http.SendAsync(req);
            string texte = await rep.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(texte);
            return (rep.StatusCode, doc.RootElement.Clone());
        }

        private List<LigneStaff> Lignes() => _journal.Magasin.Dernieres(100).OrderBy(l => l.N).ToList();

        // ─── La clé ─────────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("/admin/v1/etat")]
        [InlineData("/admin/v1/joueurs")]
        [InlineData("/admin/v1/annonce")]
        [InlineData("/admin/v1/route-qui-n-existe-pas")]
        [InlineData("/autre-chose")]
        public async Task Sans_cle_tout_repond_401(string route)
        {
            var (code, json) = await Appel(HttpMethod.Get, route, cle: null);
            Assert.Equal(HttpStatusCode.Unauthorized, code);
            Assert.Equal("cle", json.GetProperty("code").GetString());
        }

        [Theory]
        [InlineData("mauvaise-cle")]
        [InlineData("cle-de-service-pour-les-test")]
        [InlineData("cle-de-service-pour-les-testss")]
        [InlineData("")]
        public async Task Une_fausse_cle_repond_401(string cle)
        {
            var (code, _) = await Appel(HttpMethod.Get, "/admin/v1/etat", cle: cle);
            Assert.Equal(HttpStatusCode.Unauthorized, code);
        }

        [Fact]
        public async Task Sans_cle_un_geste_ne_se_fait_pas_et_le_journal_n_est_pas_remplissable()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/annonce", corps: new { texte = "coucou" }, cle: "faux");
            Assert.Equal(HttpStatusCode.Unauthorized, code);
            Assert.Empty(_actions.Faits);
            Assert.Empty(Lignes());
        }

        [Fact]
        public void La_comparaison_de_cle_refuse_le_vide()
        {
            Assert.False(ApiAdmin.MemeCle("", ""));
            Assert.False(ApiAdmin.MemeCle(null, null));
            Assert.False(ApiAdmin.MemeCle("a", null));
            Assert.True(ApiAdmin.MemeCle("a", "a"));
        }

        [Fact]
        public async Task Serveur_sans_cle_personne_n_entre()
        {
            int port = PortLibre();
            var e = new EcouteurAdmin(port, new ApiAdmin(() => null, new ComptesFaux(), _actions));
            e.Demarrer();
            try
            {
                using var http = new HttpClient();
                var rep = await http.GetAsync($"http://127.0.0.1:{port}/admin/v1/etat");
                Assert.Equal(HttpStatusCode.Unauthorized, rep.StatusCode);
            }
            finally { e.Arreter(); }
        }

        // ─── Le compte du staff ─────────────────────────────────────────────────────────────

        [Fact]
        public async Task La_cle_seule_donne_l_etat_et_rien_d_autre()
        {
            var (code, json) = await Appel(HttpMethod.Get, "/admin/v1/etat", jeton: null);
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.True(json.GetProperty("enLigne").GetBoolean());

            var (joueurs, _) = await Appel(HttpMethod.Get, "/admin/v1/joueurs", jeton: null);
            Assert.Equal(HttpStatusCode.Unauthorized, joueurs);

            var (annonce, erreur) = await Appel(HttpMethod.Post, "/admin/v1/annonce", jeton: null, corps: new { texte = "x" });
            Assert.Equal(HttpStatusCode.Unauthorized, annonce);
            Assert.Equal("session", erreur.GetProperty("code").GetString());
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Un_jeton_inconnu_repond_401()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/sauvegarde", jeton: "pas-un-jeton");
            Assert.Equal(HttpStatusCode.Unauthorized, code);
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Moi_dit_qui_est_connecte_et_ses_droits()
        {
            var (code, moi) = await Appel(HttpMethod.Get, "/admin/v1/moi", jeton: "jeton-modo");

            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal(2, moi.GetProperty("compte").GetInt64());
            Assert.Equal("compte2", moi.GetProperty("nom").GetString());
            Assert.False(moi.GetProperty("fondateur").GetBoolean());
            Assert.Equal(30, moi.GetProperty("inactiviteMinutes").GetInt32());
            var droits = moi.GetProperty("droits").EnumerateArray().Select(d => d.GetString()).ToList();
            Assert.Contains(DroitsStaff.ComptesExpulser, droits);
            Assert.DoesNotContain(DroitsStaff.ServeurPiloter, droits);
            Assert.Empty(Lignes());
        }

        [Fact]
        public async Task Moi_refuse_un_joueur_et_une_session_absente()
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Appel(HttpMethod.Get, "/admin/v1/moi", jeton: null)).Item1);
            Assert.Equal(HttpStatusCode.Forbidden, (await Appel(HttpMethod.Get, "/admin/v1/moi", jeton: "jeton-joueur")).Item1);
        }

        [Fact]
        public async Task Chiffres_avec_une_session_du_staff()
        {
            var (code, json) = await Appel(HttpMethod.Get, "/admin/v1/chiffres", jeton: "jeton-modo");
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal(12, json.GetProperty("comptes").GetInt64());
            Assert.Equal(34, json.GetProperty("personnages").GetInt64());
        }

        [Fact]
        public async Task Demarrage_laisse_une_ligne_au_journal()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/demarrage", jeton: "jeton-modo", corps: new { avantConnexion = true });

            Assert.Equal(HttpStatusCode.OK, code);
            var l = Assert.Single(Lignes());
            Assert.Equal("demarrage", l.Action);
            Assert.Equal(2, l.Compte);
            Assert.Contains("avantConnexion", l.Details);
        }

        [Fact]
        public void Les_droits_suivent_le_role_et_un_droit_inconnu_n_est_a_personne()
        {
            Assert.Equal(68, DroitsStaff.Tous.Distinct().Count());
            Assert.True(DroitsStaff.A(Roles.Moderador, DroitsStaff.ComptesExpulser));
            Assert.False(DroitsStaff.A(Roles.Moderador, DroitsStaff.AnnoncesDiffuser));
            Assert.True(DroitsStaff.A(Roles.GameMasterPadawan, DroitsStaff.AnnoncesDiffuser));
            Assert.False(DroitsStaff.A(Roles.GameMaster, DroitsStaff.ServeurPiloter));
            Assert.Equal(61, DroitsStaff.De(Roles.Administrador).Count);
            Assert.Empty(DroitsStaff.De(Roles.Jugador));
            Assert.False(DroitsStaff.A(Roles.Administrador, "droit.invente"));
        }

        [Fact]
        public async Task Un_role_trop_bas_repond_403_et_la_tentative_est_notee()
        {
            var (code, json) = await Appel(HttpMethod.Post, "/admin/v1/redemarrer", jeton: "jeton-modo", corps: new { minutes = 1 });

            Assert.Equal(HttpStatusCode.Forbidden, code);
            Assert.Equal("droit", json.GetProperty("code").GetString());
            Assert.Empty(_actions.Faits);
            var l = Assert.Single(Lignes());
            Assert.Equal("refus.redemarrage", l.Action);
            Assert.Equal(2, l.Compte);
        }

        [Theory]
        [InlineData("POST", "/admin/v1/sauvegarde")]
        [InlineData("POST", "/admin/v1/redemarrer")]
        [InlineData("POST", "/admin/v1/arreter")]
        [InlineData("POST", "/admin/v1/role")]
        [InlineData("POST", "/admin/v1/personnage")]
        [InlineData("POST", "/admin/v1/registre")]
        [InlineData("GET", "/admin/v1/reglages")]
        [InlineData("GET", "/admin/v1/journal/staff")]
        [InlineData("GET", "/admin/v1/journal/staff/controle")]
        public async Task Un_moderateur_n_a_pas_les_routes_d_administrateur(string methode, string route)
        {
            var (code, _) = await Appel(new HttpMethod(methode), route, jeton: "jeton-modo");
            Assert.Equal(HttpStatusCode.Forbidden, code);
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Un_joueur_n_a_rien()
        {
            var (joueurs, _) = await Appel(HttpMethod.Get, "/admin/v1/joueurs", jeton: "jeton-joueur");
            var (expulsion, _) = await Appel(HttpMethod.Post, "/admin/v1/joueurs/42/expulser", jeton: "jeton-joueur");
            Assert.Equal(HttpStatusCode.Forbidden, joueurs);
            Assert.Equal(HttpStatusCode.Forbidden, expulsion);
            Assert.Empty(_actions.Faits);
        }

        // ─── Les gestes ─────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task L_annonce_part_et_laisse_une_ligne_qui_dit_qui_et_quoi()
        {
            var (code, json) = await Appel(HttpMethod.Post, "/admin/v1/annonce", corps: new { texte = "  Bonjour à tous  " });

            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal(3, json.GetProperty("dits").GetInt32());
            Assert.Equal(new[] { "annonce:Bonjour à tous" }, _actions.Faits);

            var l = Assert.Single(Lignes());
            Assert.Equal("panel", l.Origine);
            Assert.Equal(1, l.Compte);
            Assert.Equal("compte1", l.Nom);
            Assert.Equal("annonce", l.Action);
            Assert.Contains("Bonjour", l.Details);
            Assert.True(_journal.Magasin.Controler().Ok);
        }

        [Theory]
        [InlineData("")]
        [InlineData("    ")]
        public async Task Une_annonce_vide_est_refusee(string texte)
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/annonce", corps: new { texte });
            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Une_annonce_trop_longue_est_refusee()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/annonce", corps: new { texte = new string('x', ApiAdmin.TopeAnnonce + 1) });
            Assert.Equal(HttpStatusCode.BadRequest, code);
        }

        [Fact]
        public async Task Un_moderateur_peut_expulser_et_c_est_note()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/joueurs/42/expulser", jeton: "jeton-modo", corps: new { motif = "insultes" });

            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal(new[] { "expulsion:42:insultes" }, _actions.Faits);
            var l = Assert.Single(Lignes());
            Assert.Equal("expulsion", l.Action);
            Assert.Equal("42", l.Cible);
            Assert.Equal(2, l.Compte);
        }

        [Fact]
        public async Task Expulser_un_absent_repond_404_et_l_echec_est_note()
        {
            _actions.Expulsion = new ResultatGeste(false, "personnage-deconnecte", "Pas là.");

            var (code, json) = await Appel(HttpMethod.Post, "/admin/v1/joueurs/42/expulser");

            Assert.Equal(HttpStatusCode.NotFound, code);
            Assert.Equal("personnage-deconnecte", json.GetProperty("code").GetString());
            Assert.Equal(new[] { "expulsion", "expulsion.echec" }, Lignes().Select(l => l.Action));
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("0")]
        [InlineData("-3")]
        public async Task Un_numero_de_joueur_illisible_est_refuse(string id)
        {
            var (code, _) = await Appel(HttpMethod.Post, $"/admin/v1/joueurs/{id}/expulser");
            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task La_liste_des_joueurs_ne_laisse_pas_de_ligne()
        {
            var (code, json) = await Appel(HttpMethod.Get, "/admin/v1/joueurs", jeton: "jeton-modo");
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal("Lina", json.GetProperty("joueurs")[0].GetProperty("nom").GetString());
            Assert.Empty(Lignes());
        }

        [Fact]
        public async Task La_sauvegarde_est_notee()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/sauvegarde");
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal(new[] { "sauvegarde" }, _actions.Faits);
            Assert.Equal("sauvegarde", Assert.Single(Lignes()).Action);
        }

        [Fact]
        public async Task Changer_un_reglage_dit_qui_et_garde_la_trace()
        {
            var (code, json) = await Appel(HttpMethod.Put, "/admin/v1/reglages", corps: new { cle = "depart.kamas", valeur = "500", motif = "essai" });

            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal("500", json.GetProperty("apres").GetString());
            Assert.Equal(new[] { "reglage:depart.kamas=500:compte1 (compte 1)" }, _actions.Faits);
            var l = Assert.Single(Lignes());
            Assert.Equal("depart.kamas", l.Cible);
            Assert.Contains("500", l.Details);
        }

        [Fact]
        public async Task Un_reglage_refuse_repond_400_et_l_echec_est_note()
        {
            var (code, json) = await Appel(HttpMethod.Put, "/admin/v1/reglages", corps: new { cle = "depart.kamas", valeur = "refus" });

            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.Equal("ne va pas", json.GetProperty("message").GetString());
            Assert.Equal(new[] { "reglage", "reglage.echec" }, Lignes().Select(l => l.Action));
            // D1b-253 : le statut et le motif du refus restent lisibles au journal (plus « Code : *** »).
            var echec = Lignes().Last().Details;
            Assert.Contains("\"statut\":400", echec);
            Assert.DoesNotContain("***", echec);
        }

        [Fact]
        public async Task Redemarrer_et_annuler()
        {
            await Appel(HttpMethod.Post, "/admin/v1/redemarrer", corps: new { minutes = 10, motif = "mise à jour" });
            await Appel(HttpMethod.Post, "/admin/v1/redemarrer", corps: new { annuler = true });

            Assert.Equal(new[] { "redemarrage:10:mise à jour", "redemarrage-annule" }, _actions.Faits);
            Assert.Equal(new[] { "redemarrage", "redemarrage.annule" }, Lignes().Select(l => l.Action));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(1441)]
        public async Task Redemarrer_hors_des_bornes_est_refuse(int minutes)
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/redemarrer", corps: new { minutes });
            Assert.Equal(HttpStatusCode.BadRequest, code);
            Assert.Empty(_actions.Faits);
        }

        [Theory]
        [InlineData("arreter", "arret")]
        [InlineData("role", "role")]
        [InlineData("personnage", "personnage")]
        public async Task Les_gestes_repris_du_launcher_sont_notes(string route, string action)
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/" + route, corps: new { cuenta = "x", rol = 1, personaje = "Lina" });
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Equal(action, Assert.Single(Lignes()).Action);
        }

        [Fact]
        public async Task Lire_le_registre_ne_remplit_pas_le_journal()
        {
            var (code, _) = await Appel(HttpMethod.Post, "/admin/v1/registre", corps: new { desde = 0 });
            Assert.Equal(HttpStatusCode.OK, code);
            Assert.Empty(Lignes());
        }

        [Fact]
        public async Task Le_jeton_ne_va_jamais_au_journal()
        {
            await Appel(HttpMethod.Post, "/admin/v1/personnage", corps: new { token = "jeton-secret", personaje = "Lina", kamas = 5 });
            await Appel(HttpMethod.Post, "/admin/v1/annonce", corps: new { texte = "bonjour", token = "jeton-secret" });

            foreach (var l in Lignes())
            {
                Assert.DoesNotContain("jeton", l.Details);
                Assert.DoesNotContain("jeton", l.Cible);
            }
        }

        // ─── Le journal avant le geste ──────────────────────────────────────────────────────

        [Fact]
        public async Task Si_le_journal_ne_peut_pas_ecrire_le_geste_n_a_pas_lieu()
        {
            // Une base dont on a retiré la table : l'écriture échoue pour de vrai.
            _journal.Sql("DROP TABLE Lignes;");

            var (code, json) = await Appel(HttpMethod.Post, "/admin/v1/annonce", corps: new { texte = "x" });

            Assert.Equal(HttpStatusCode.ServiceUnavailable, code);
            Assert.Equal("journal", json.GetProperty("code").GetString());
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Le_journal_se_lit_par_l_api_et_dit_si_la_chaine_tient()
        {
            await Appel(HttpMethod.Post, "/admin/v1/sauvegarde");
            await Appel(HttpMethod.Post, "/admin/v1/sauvegarde");

            var (_, lecture) = await Appel(HttpMethod.Get, "/admin/v1/journal/staff?n=1");
            Assert.Equal(1, lecture.GetProperty("lignes").GetArrayLength());
            Assert.Equal(2, lecture.GetProperty("lignes")[0].GetProperty("n").GetInt64());

            var (_, controle) = await Appel(HttpMethod.Get, "/admin/v1/journal/staff/controle");
            Assert.True(controle.GetProperty("ok").GetBoolean());
            Assert.Equal(2, controle.GetProperty("lignes").GetInt64());

            _journal.Falsifier("UPDATE Lignes SET Nom = 'quelqu''un' WHERE N = 1;");
            var (_, apres) = await Appel(HttpMethod.Get, "/admin/v1/journal/staff/controle");
            Assert.False(apres.GetProperty("ok").GetBoolean());
            Assert.Equal(1, apres.GetProperty("premiereFausse").GetInt64());
        }

        // ─── Les routes ─────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Une_route_inconnue_repond_404_et_une_mauvaise_methode_405()
        {
            var (inconnue, _) = await Appel(HttpMethod.Get, "/admin/v1/n-existe-pas");
            var (methode, _) = await Appel(HttpMethod.Get, "/admin/v1/annonce");
            var (autre, _) = await Appel(HttpMethod.Get, "/ailleurs");
            Assert.Equal(HttpStatusCode.NotFound, inconnue);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, methode);
            Assert.Equal(HttpStatusCode.NotFound, autre);
        }

        [Fact]
        public async Task Un_corps_illisible_ne_fait_pas_tomber_l_api()
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/admin/v1/annonce");
            req.Headers.Add(ApiAdmin.EnTeteCle, Cle);
            req.Headers.Add(ApiAdmin.EnTeteStaff, "jeton-admin");
            req.Content = new StringContent("{ pas du json", Encoding.UTF8, "application/json");
            using var rep = await _http.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, rep.StatusCode);
        }

        [Fact]
        public async Task Un_corps_demesure_est_refuse()
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/admin/v1/annonce");
            req.Headers.Add(ApiAdmin.EnTeteCle, Cle);
            req.Headers.Add(ApiAdmin.EnTeteStaff, "jeton-admin");
            req.Content = new StringContent(new string('x', 70 * 1024), Encoding.UTF8, "application/json");
            using var rep = await _http.SendAsync(req);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rep.StatusCode);
            Assert.Empty(_actions.Faits);
        }

        [Fact]
        public async Task Par_une_autre_adresse_de_la_machine_meme_la_bonne_cle_n_entre_pas()
        {
            // http.sys aiguille par l'en-tête Host : une connexion par l'adresse du réseau qui dit
            // « Host: 127.0.0.1 » arriverait jusqu'ici. C'est l'adresse de l'appelant qui décide.
            var adresses = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .ToList();
            if (adresses.Count == 0) return;

            using var client = new TcpClient();
            try { await client.ConnectAsync(adresses[0], _ecouteur.Port); }
            catch (SocketException) { return; }   // Refusé dès la connexion : encore mieux.

            var flux = client.GetStream();
            byte[] demande = Encoding.ASCII.GetBytes(
                $"GET /admin/v1/etat HTTP/1.1\r\nHost: 127.0.0.1:{_ecouteur.Port}\r\n{ApiAdmin.EnTeteCle}: {Cle}\r\nConnection: close\r\n\r\n");
            await flux.WriteAsync(demande);
            using var lecteur = new System.IO.StreamReader(flux);
            string reponse = await lecteur.ReadToEndAsync();

            Assert.DoesNotContain("200 OK", reponse);
            Assert.DoesNotContain("enLigne", reponse);
        }
    }

    /// <summary>Les dons passent par le journal et l'alerte, sans jamais sortir du test.</summary>
    [Collection("Réglages du serveur")]
    public sealed class DonsDuStaffTests : IDisposable
    {
        private readonly JournalJetable _journal = new();
        private readonly List<string> _envoyes = new();

        public DonsDuStaffTests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            JournalStaff.PourLesTests(envoyer: t => { lock (_envoyes) _envoyes.Add(t); return Task.FromResult(true); },
                                      permis: () => true, estTest: c => c == 77, lies: (a, b) => a == 5 && b == 6);
        }

        public void Dispose()
        {
            JournalStaff.Brancher(null);
            JournalStaff.PourLesTests(permis: () => false);
            _journal.Dispose();
        }

        private async Task AttendreEnvoi(int combien)
        {
            for (int i = 0; i < 100; i++)
            {
                lock (_envoyes) if (_envoyes.Count >= combien) return;
                await Task.Delay(20);
            }
        }

        [Fact]
        public async Task Une_commande_du_staff_est_notee_et_un_don_a_soi_meme_alerte()
        {
            JournalStaff.Commande(5, "monnaies.donner", "MJ", ".kamas", "5000");
            await AttendreEnvoi(1);

            var lignes = _journal.Magasin.Dernieres(10).OrderBy(l => l.N).ToList();
            Assert.Equal(new[] { "commande", "alerte.don" }, lignes.Select(l => l.Action));
            Assert.Equal("jeu", lignes[0].Origine);
            Assert.Contains("kamas", lignes[0].Details);
            Assert.Contains("don à soi-même", Assert.Single(_envoyes));
        }

        [Fact]
        public void Une_commande_ouverte_a_tous_ne_laisse_rien()
        {
            JournalStaff.Commande(5, null, "Joueur", ".gremio", "info");
            Assert.Empty(_journal.Magasin.Dernieres(10));
        }

        [Fact]
        public async Task Le_compte_de_test_reste_au_journal_sans_alerte()
        {
            JournalStaff.Commande(77, "monnaies.donner", "Bot", ".kamas", "5000");
            await Task.Delay(50);

            Assert.Equal("commande", Assert.Single(_journal.Magasin.Dernieres(10)).Action);
            Assert.Empty(_envoyes);
        }

        [Fact]
        public async Task Le_fondateur_reste_au_journal_sans_alerte()
        {
            JournalStaff.Commande(1, "monnaies.grosse_somme", "Fondateur", ".kamas", "50000000");
            await Task.Delay(50);

            Assert.Equal("commande", Assert.Single(_journal.Magasin.Dernieres(10)).Action);
            Assert.Empty(_envoyes);
        }

        [Fact]
        public async Task Un_don_a_un_compte_lie_alerte()
        {
            JournalStaff.Don(new DonStaff(5, "MJ", 6, "Double", 10, 0, 0, "panel"));
            await AttendreEnvoi(1);
            Assert.Contains("compte lié", Assert.Single(_envoyes));
        }

        [Fact]
        public async Task Sans_permission_rien_ne_part_mais_l_alerte_reste_au_journal()
        {
            JournalStaff.PourLesTests(permis: () => false);
            JournalStaff.Don(new DonStaff(5, "MJ", 5, "MJ", 10, 0, 0, "jeu"));
            await Task.Delay(50);

            Assert.Empty(_envoyes);
            Assert.Equal("alerte.don", Assert.Single(_journal.Magasin.Dernieres(10)).Action);
        }
    }
}

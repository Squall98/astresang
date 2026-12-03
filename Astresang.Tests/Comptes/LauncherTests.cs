using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>Le launcher sur les comptes du site (étape DP-15) : un test par état du compte, le jeton lié au PC, « Se connecter avec le site ».</summary>
    [Collection("Secrets")]
    public sealed class LauncherTests
    {
        private const string Mdp = "mot de passe sur";

        /// <summary>Entre par le launcher (code email s'il le faut) ; le jeton.</summary>
        internal static string EntrerLauncher(Banc b, long compte, string login = "lina", string appareil = "pc-1", string? ip = null)
        {
            var r = b.Service.ConnecterLauncher(login, Mdp, b.Pc(appareil, ip));
            Assert.True(r.Ok, r.Motif);
            var doc = Banc.Json(r);
            if (doc.GetProperty("etat").GetString() == "code-email")
            {
                var v = b.Service.ValiderDefiLauncher(doc.GetProperty("defi").GetString()!, Banc.CodeDe(b.Email(compte, TextesEmails.CodeConnexion)));
                Assert.True(v.Ok, v.Motif);
                doc = Banc.Json(v);
            }
            Assert.Equal("ok", doc.GetProperty("etat").GetString());
            return doc.GetProperty("jeton").GetString()!;
        }

        internal static long Staff(Banc b, bool deuxFa)
        {
            long j = b.Actif("joueur", "joueur@example.com", "mot de passe joueur");
            b.Service.CreerCompteStaff(j, "modo", Mdp, "modo@example.com", "Modo", Roles.Moderador);
            long id = b.Magasin.ParLogin("modo")!.Id;
            Assert.True(b.Service.VerifierEmail(Banc.JetonDe(b.Email(id, TextesEmails.Verification))).Ok);
            return id;
        }

        // ─── Un test par état du compte ─────────────────────────────────────────────────────

        [Fact]
        public void Compte_actif_nouveau_PC_code_email_puis_jeton_lie_au_PC()
        {
            using var b = new Banc();
            long id = b.Actif();
            var r = Banc.Json(b.Service.ConnecterLauncher("lina", Mdp, b.Pc("launcher-1")));
            Assert.Equal("code-email", r.GetProperty("etat").GetString());
            Assert.Equal("nouveau-pc", r.GetProperty("raison").GetString());

            string jeton = EntrerLauncher(b, id, appareil: "launcher-1");
            var s = b.Service.SessionLauncher(jeton, "launcher-1");
            Assert.NotNull(s);
            Assert.Equal(EspaceSession.Launcher, s!.Espace);
            Assert.True(b.Service.Memorisable(id));
            // Le même jeton sur un autre PC ne vaut rien, et ce n'est pas une session du site.
            Assert.Null(b.Service.SessionLauncher(jeton, "autre-pc"));
            Assert.Null(b.Service.Session(jeton, EspaceSession.Site));
            // Le PC est désormais connu : plus de code.
            Assert.Equal("ok", Banc.Json(b.Service.ConnecterLauncher("lina", Mdp, b.Pc("launcher-1"))).GetProperty("etat").GetString());
        }

        [Fact]
        public void Compte_a_verifier_refuse()
        {
            using var b = new Banc();
            Assert.True(b.Service.Inscrire("neuf", Mdp, "neuf@example.com", "Neuf", "", b.Pc()).Ok);
            long id = b.Magasin.ParLogin("neuf")!.Id;
            Assert.Equal("email-a-verifier", b.Service.ConnecterLauncher("neuf", Mdp, b.Pc()).Motif);
            Assert.Equal("email-a-verifier", b.Service.ControlerEntree(id, b.Ip).Motif);
        }

        [Fact]
        public void Compte_verrouille_refuse_et_son_jeton_ne_vaut_plus()
        {
            using var b = new Banc();
            long id = b.Actif();
            string jeton = EntrerLauncher(b, id);
            b.Magasin.Mettre(id, ("Etat", EtatCompte.Verrouille));
            Assert.Equal("verrouille", b.Service.ConnecterLauncher("lina", Mdp, b.Pc()).Motif);
            Assert.Equal("verrouille", b.Service.ControlerEntree(id, b.Ip).Motif);
            Assert.Null(b.Service.SessionLauncher(jeton, "pc-1"));
        }

        [Fact]
        public void Compte_gele_entre_pour_lire_son_motif_S735()
        {
            using var b = new Banc();
            long id = b.Actif();
            Assert.True(b.Service.Geler(id, "insultes répétées", 0, "modo").Ok);
            EntrerLauncher(b, id);
            var v = b.Service.ControlerEntree(id, b.Ip);
            Assert.True(v.Permis);
            Assert.True(v.Gele);
            Assert.Contains("insultes répétées", v.MessageGel);
        }

        [Fact]
        public void Compte_inconnu_et_mauvais_mot_de_passe_meme_reponse()
        {
            using var b = new Banc();
            b.Actif();
            Assert.Equal("identifiants", b.Service.ConnecterLauncher("personne", Mdp, b.Pc()).Motif);
            Assert.Equal("identifiants", b.Service.ConnecterLauncher("lina", "faux mot de passe", b.Pc()).Motif);
            Assert.False(b.Service.ControlerEntree(424242, b.Ip).Permis);
        }

        [Fact]
        public void Launcher_sans_empreinte_du_PC_refuse()
        {
            using var b = new Banc();
            b.Actif();
            Assert.Equal("appareil", b.Service.ConnecterLauncher("lina", Mdp, b.Pc("")).Motif);
        }

        [Fact]
        public void Fondateur_hors_de_ses_adresses_refuse_au_controle()
        {
            using var b = new Banc();
            long id = b.Actif();
            b.Regles = b.Regles with { CompteFondateur = id, IpsFondateur = new[] { "198.51.100.7" } };
            Assert.False(b.Service.ControlerEntree(id, "203.0.113.9").Permis);
            Assert.True(b.Service.ControlerEntree(id, "198.51.100.7").Permis);
            Assert.True(b.Service.ControlerEntree(id, "127.0.0.1").Permis);
        }

        [Fact]
        public void Staff_sans_2FA_refuse_avec_2FA_code_a_chaque_connexion_et_rien_de_memorise_S110()
        {
            using var b = new Banc();
            long id = Staff(b, false);
            Assert.Equal("2fa-staff", b.Service.ConnecterLauncher("modo", Mdp, b.Pc()).Motif);

            var (secret, _) = b.DeuxFa(id, Mdp);
            for (int fois = 0; fois < 2; fois++)
            {
                var r = Banc.Json(b.Service.ConnecterLauncher("modo", Mdp, b.Pc()));
                Assert.Equal("2fa", r.GetProperty("etat").GetString());
                var ok = Banc.Json(b.Service.ValiderDefiLauncher(r.GetProperty("defi").GetString()!, b.CodeTotp(id, secret)));
                Assert.Equal("ok", ok.GetProperty("etat").GetString());
                b.Maintenant = b.Maintenant.AddSeconds(30);
            }
            Assert.False(b.Service.Memorisable(id));
        }

        [Fact]
        public void Un_defi_du_site_ne_se_valide_pas_par_le_launcher()
        {
            using var b = new Banc();
            long id = b.Actif();
            var r = Banc.Json(b.Service.Connecter(new DemandeConnexion("lina", Mdp, b.Pc("navigateur"))));
            Assert.Equal("code-email", r.GetProperty("etat").GetString());
            Assert.Equal("defi", b.Service.ValiderDefiLauncher(r.GetProperty("defi").GetString()!, Banc.CodeDe(b.Email(id, TextesEmails.CodeConnexion))).Motif);
        }

        [Fact]
        public void Jeton_de_30_jours_repousse_a_chaque_usage_S818()
        {
            using var b = new Banc();
            long id = b.Actif();
            string jeton = EntrerLauncher(b, id);
            for (int i = 0; i < 3; i++)
            {
                b.Maintenant = b.Maintenant.AddDays(25);
                Assert.NotNull(b.Service.SessionLauncher(jeton, "pc-1"));
            }
            b.Maintenant = b.Maintenant.AddDays(31);
            Assert.Null(b.Service.SessionLauncher(jeton, "pc-1"));
        }

        [Fact]
        public void Un_autre_PC_ne_prolonge_pas_le_jeton()
        {
            using var b = new Banc();
            long id = b.Actif();
            string jeton = EntrerLauncher(b, id);
            b.Maintenant = b.Maintenant.AddDays(25);
            Assert.Null(b.Service.SessionLauncher(jeton, "voleur"));
            b.Maintenant = b.Maintenant.AddDays(6);
            Assert.Null(b.Service.SessionLauncher(jeton, "pc-1"));
        }

        [Fact]
        public void Deconnecter_partout_efface_les_jetons_du_launcher()
        {
            using var b = new Banc();
            long id = b.Actif();
            string jeton = EntrerLauncher(b, id);
            b.Service.DeconnecterPartout(id);
            Assert.Null(b.Service.SessionLauncher(jeton, "pc-1"));
        }

        // ─── « Se connecter avec le site » ──────────────────────────────────────────────────

        internal static (string Verificateur, string Defi) Pkce()
        {
            string v = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string d = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(v))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return (v, d);
        }

        private const string Etat = "etat-du-launcher-0123456789";

        private static string Demande(Banc b, string defi, string? ip = null, string appareil = "pc-1")
        {
            var r = b.Service.DemanderParSite(appareil, "Windows · launcher", ip ?? b.Ip, 51234, Etat, defi);
            Assert.True(r.Ok, r.Motif);
            var doc = Banc.Json(r);
            Assert.EndsWith("/compte/launcher?demande=" + doc.GetProperty("demande").GetString(), doc.GetProperty("adresse").GetString());
            return doc.GetProperty("demande").GetString()!;
        }

        private static string CodeDuRetour(string retour)
        {
            Assert.StartsWith("http://127.0.0.1:51234/astresang?code=", retour);
            Assert.EndsWith("&etat=" + Etat, retour);
            return Regex.Match(retour, "code=([A-Za-z0-9_-]+)").Groups[1].Value;
        }

        [Fact]
        public void Par_le_site_le_launcher_est_connecte_seul_et_le_PC_devient_de_confiance()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (v, d) = Pkce();
            string demande = Demande(b, d);

            var a = Banc.Json(b.Service.AutoriserLauncher(id, demande, b.Ip, ""));
            Assert.Equal("ok", a.GetProperty("etat").GetString());
            string code = CodeDuRetour(a.GetProperty("retour").GetString()!);

            var e = Banc.Json(b.Service.EchangerCodeSite(code, v, "pc-1", b.Ip));
            Assert.Equal("ok", e.GetProperty("etat").GetString());
            Assert.NotNull(b.Service.SessionLauncher(e.GetProperty("jeton").GetString(), "pc-1"));
            // Une seule fois.
            Assert.Equal("code-site", b.Service.EchangerCodeSite(code, v, "pc-1", b.Ip).Motif);
            // Le PC du launcher est de confiance : la connexion directe n'a plus de code.
            Assert.Equal("ok", Banc.Json(b.Service.ConnecterLauncher("lina", Mdp, b.Pc("pc-1"))).GetProperty("etat").GetString());
            // L'alerte « nouveau PC » est partie.
            Assert.NotNull(b.Email(id, TextesEmails.AlerteNouveauPc));
        }

        [Fact]
        public void Par_le_site_mauvais_verificateur_autre_PC_ou_code_perime_refuses()
        {
            using var b = new Banc();
            long id = b.Actif();

            var (v1, d1) = Pkce();
            string c1 = CodeDuRetour(Banc.Json(b.Service.AutoriserLauncher(id, Demande(b, d1), b.Ip, "")).GetProperty("retour").GetString()!);
            Assert.Equal("code-site", b.Service.EchangerCodeSite(c1, Pkce().Verificateur, "pc-1", b.Ip).Motif);
            // Brûlé même après un essai faux.
            Assert.Equal("code-site", b.Service.EchangerCodeSite(c1, v1, "pc-1", b.Ip).Motif);

            var (v2, d2) = Pkce();
            string c2 = CodeDuRetour(Banc.Json(b.Service.AutoriserLauncher(id, Demande(b, d2), b.Ip, "")).GetProperty("retour").GetString()!);
            Assert.Equal("code-site", b.Service.EchangerCodeSite(c2, v2, "pc-voleur", b.Ip).Motif);

            var (v3, d3) = Pkce();
            string c3 = CodeDuRetour(Banc.Json(b.Service.AutoriserLauncher(id, Demande(b, d3), b.Ip, "")).GetProperty("retour").GetString()!);
            b.Maintenant = b.Maintenant.AddSeconds(61);
            Assert.Equal("code-site", b.Service.EchangerCodeSite(c3, v3, "pc-1", b.Ip).Motif);
        }

        [Fact]
        public void Par_le_site_un_lien_ouvert_ailleurs_ou_trop_tard_est_refuse()
        {
            using var b = new Banc();
            long id = b.Actif();
            var (_, d) = Pkce();
            string demande = Demande(b, d);
            Assert.Equal("autre-pc", b.Service.AutoriserLauncher(id, demande, "198.51.100.200", "").Motif);
            b.Maintenant = b.Maintenant.AddMinutes(11);
            Assert.Equal("demande", b.Service.AutoriserLauncher(id, demande, b.Ip, "").Motif);
            Assert.Equal("demande", b.Service.AutoriserLauncher(id, "inconnue", b.Ip, "").Motif);
            // Deux autorisations : la deuxième est refusée.
            string autre = Demande(b, d);
            Assert.True(b.Service.AutoriserLauncher(id, autre, b.Ip, "").Ok);
            Assert.Equal("demande", b.Service.AutoriserLauncher(id, autre, b.Ip, "").Motif);
        }

        [Fact]
        public void Par_le_site_le_staff_tape_son_code_2FA_sur_le_site()
        {
            using var b = new Banc();
            long id = Staff(b, true);
            var (secret, _) = b.DeuxFa(id, Mdp);
            var (v, d) = Pkce();
            string demande = Demande(b, d);
            Assert.Equal("2fa", Banc.Json(b.Service.AutoriserLauncher(id, demande, b.Ip, "")).GetProperty("etat").GetString());
            Assert.Equal("code", b.Service.AutoriserLauncher(id, demande, b.Ip, "000000").Motif);
            var a = Banc.Json(b.Service.AutoriserLauncher(id, demande, b.Ip, b.CodeTotp(id, secret)));
            string code = CodeDuRetour(a.GetProperty("retour").GetString()!);
            Assert.Equal("ok", Banc.Json(b.Service.EchangerCodeSite(code, v, "pc-1", b.Ip)).GetProperty("etat").GetString());
        }

        [Fact]
        public void Par_le_site_les_valeurs_du_launcher_sont_controlees()
        {
            using var b = new Banc();
            var (_, d) = Pkce();
            Assert.Equal("port", b.Service.DemanderParSite("pc", "", b.Ip, 80, Etat, d).Motif);
            Assert.Equal("etat", b.Service.DemanderParSite("pc", "", b.Ip, 50000, "court", d).Motif);
            Assert.Equal("etat", b.Service.DemanderParSite("pc", "", b.Ip, 50000, "x&y=<script>-----------", d).Motif);
            Assert.Equal("defi-pkce", b.Service.DemanderParSite("pc", "", b.Ip, 50000, Etat, "court").Motif);
            Assert.Equal("appareil", b.Service.DemanderParSite("", "", b.Ip, 50000, Etat, d).Motif);
        }

        [Fact]
        public void Par_le_site_trop_de_demandes_d_une_meme_adresse()
        {
            using var b = new Banc();
            var (_, d) = Pkce();
            for (int i = 0; i < 20; i++) Assert.True(b.Service.DemanderParSite("pc", "", b.Ip, 50000, Etat, d).Ok);
            Assert.Equal("attente", b.Service.DemanderParSite("pc", "", b.Ip, 50000, Etat, d).Motif);
            b.Maintenant = b.Maintenant.AddMinutes(11);
            Assert.True(b.Service.DemanderParSite("pc", "", b.Ip, 50000, Etat, d).Ok);
        }

        [Fact]
        public void La_route_du_site_rend_l_adresse_locale()
        {
            using var b = new Banc();
            long id = b.Actif();
            string session = b.Entrer(id);
            var (_, d) = Pkce();
            string demande = Demande(b, d);
            string route = RoutesSite.Prefixe + "launcher/autoriser";
            var rep = b.Routes.Repondre(new Astresang.Server.Admin.Socle.DemandeAdmin("POST", route, "", null, null,
                JsonSerializer.Serialize(new { demande }), "127.0.0.1", session, b.Ip), route);
            Assert.Equal(200, rep.Code);
            Assert.Contains("http://127.0.0.1:51234/astresang?code=", rep.Json);
        }
    }

    /// <summary>Le ticket de jeu [B2] : 60 s, une seule fois.</summary>
    // Dans « Secrets », avec les tests du launcher : cette classe vide ClientLaunchRegistry, un registre du
    // processus. Dans une collection à part, elle effaçait leurs tickets en plein test (D1b-130).
    [Collection("Secrets")]
    public sealed class TicketDeJeuTests : IDisposable
    {
        public TicketDeJeuTests() => ClientLaunchRegistry.ForgetEverything();
        public void Dispose() => ClientLaunchRegistry.ForgetEverything();

        [Fact]
        public void Un_ticket_sert_une_seule_fois()
        {
            var l = ClientLaunchRegistry.RegisterTicket(71_001, "a1b2c3d4e5f6a7b8c9d0", "fr", "10.0.0.1", TimeSpan.FromSeconds(60));
            Assert.True(ClientLaunchRegistry.TryConnect(l.InstanceId, "a1b2c3d4e5f6a7b8c9d0", out string session));
            Assert.True(ClientLaunchRegistry.TryGetByGameSession(session, out var trouve));
            Assert.Equal(71_001, trouve!.AccountId);
            Assert.False(ClientLaunchRegistry.TryConnect(l.InstanceId, "a1b2c3d4e5f6a7b8c9d0", out _));
        }

        [Fact]
        public void Un_ticket_perime_est_refuse_et_libere_le_compte()
        {
            var l = ClientLaunchRegistry.RegisterTicket(71_002, "perime000000000000001", "fr", "10.0.0.1", TimeSpan.FromSeconds(-1));
            Assert.False(ClientLaunchRegistry.TryConnect(l.InstanceId, "perime000000000000001", out _));
            Assert.False(ClientLaunchRegistry.IsActive(71_002));
        }

        [Fact]
        public void Relancer_apres_un_ticket_perime_ne_dit_pas_compte_deja_ouvert()
        {
            ClientLaunchRegistry.RegisterTicket(71_003, "perime000000000000002", "fr", "10.0.0.1", TimeSpan.FromSeconds(-1));
            var l = ClientLaunchRegistry.RegisterTicket(71_003, "neuf00000000000000003", "fr", "10.0.0.1", TimeSpan.FromSeconds(60));
            Assert.True(ClientLaunchRegistry.TryConnect(l.InstanceId, "neuf00000000000000003", out _));
        }

        [Fact]
        public void Un_ticket_en_cours_bloque_un_deuxieme_lancement()
        {
            ClientLaunchRegistry.RegisterTicket(71_004, "encours00000000000004", "fr", "10.0.0.1", TimeSpan.FromSeconds(60));
            var ex = Assert.Throws<InvalidOperationException>(() =>
                ClientLaunchRegistry.RegisterTicket(71_004, "encours00000000000005", "fr", "10.0.0.1", TimeSpan.FromSeconds(60)));
            Assert.Equal(Contract.MotivoCuentaYaAbierta, ex.Message);
        }

        [Fact]
        public void L_ancien_chemin_garde_son_hash_reutilisable()
        {
            var l = ClientLaunchRegistry.Register(71_005, "", "ancien0000000000000006", "fr", "10.0.0.1");
            Assert.True(ClientLaunchRegistry.TryConnect(l.InstanceId, "ancien0000000000000006", out _));
            Assert.True(ClientLaunchRegistry.TryConnect(l.InstanceId, "ancien0000000000000006", out _));
        }
    }

    /// <summary>
    /// Le lien du launcher de bout en bout, par la porte de l'API (<c>/api/lanceur/</c>). Collection « Secrets » (le
    /// poivre du banc) : le registre des lancements n'est pas vidé ici, seuls les comptes du banc en sont retirés.
    /// </summary>
    [Collection("Secrets")]
    public sealed class LauncherApiTests : IDisposable
    {
        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;

        public LauncherApiTests() => ServiceComptes.Actuel = _b.Service;

        public void Dispose()
        {
            ServiceComptes.Actuel = _avant;
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
        }

        private (int Code, JsonElement Corps) Api(string route, object corps, string? ip = null)
        {
            var r = ControlApi.Responder(LauncherApi.Prefixe + route, "POST", JsonSerializer.Serialize(corps), null, ip ?? _b.Ip);
            Assert.NotNull(r);
            return (r!.Value.Codigo, JsonDocument.Parse(r.Value.Json).RootElement.Clone());
        }

        [Fact]
        public void Connexion_ticket_puis_jeu_et_ticket_reutilise_refuse()
        {
            long id = _b.Actif();
            var (code, c) = Api("connexion", new { identifiant = "lina", motDePasse = "mot de passe sur", appareil = "pc-api", nomAppareil = "Essai" });
            Assert.Equal(200, code);
            Assert.Equal("code-email", c.GetProperty("etat").GetString());
            (code, c) = Api("connexion/code", new { defi = c.GetProperty("defi").GetString(), code = Banc.CodeDe(_b.Email(id, TextesEmails.CodeConnexion)) });
            Assert.Equal(200, code);
            string jeton = c.GetProperty("jeton").GetString()!;
            Assert.True(c.GetProperty("memoriser").GetBoolean());
            Assert.Equal(id, c.GetProperty("compte").GetProperty("id").GetInt64());

            // Le jeton seul, ou depuis un autre PC : rien.
            Assert.Equal(401, Api("ticket", new { jeton }).Code);
            Assert.Equal(401, Api("ticket", new { jeton, appareil = "autre" }).Code);

            (code, c) = Api("ticket", new { jeton, appareil = "pc-api", idioma = "fr" });
            Assert.Equal(200, code);
            int instance = c.GetProperty("instancia").GetInt32();
            string hash = c.GetProperty("hash").GetString()!;
            Assert.Equal(64, hash.Length);
            Assert.Equal(60, c.GetProperty("expireDans").GetInt32());
            Assert.True(ClientLaunchRegistry.TryConnect(instance, hash, out _));
            Assert.False(ClientLaunchRegistry.TryConnect(instance, hash, out _));

            // Le jeu est ouvert : pas de deuxième ticket ; « fin » le libère.
            Assert.Equal(409, Api("ticket", new { jeton, appareil = "pc-api" }).Code);
            Assert.Equal(200, Api("fin", new { jeton, appareil = "pc-api" }).Code);
            Assert.Equal(200, Api("ticket", new { jeton, appareil = "pc-api" }).Code);

            Assert.Equal(200, Api("reprendre", new { jeton, appareil = "pc-api" }).Code);
            Assert.Equal(200, Api("deconnexion", new { jeton, appareil = "pc-api" }).Code);
            Assert.Equal(401, Api("reprendre", new { jeton, appareil = "pc-api" }).Code);
        }

        [Fact]
        public void Ticket_d_un_compte_gele_donne_avec_son_motif()
        {
            long id = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, id, appareil: "pc-api");
            _b.Service.Geler(id, "triche", 0, "modo");
            var (code, c) = Api("ticket", new { jeton, appareil = "pc-api" });
            Assert.Equal(200, code);
            Assert.True(c.GetProperty("gele").GetBoolean());
            Assert.Contains("triche", c.GetProperty("messageGel").GetString());
        }

        [Fact]
        public void Ticket_refuse_pour_un_compte_verrouille_depuis()
        {
            long id = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, id, appareil: "pc-api");
            Assert.Equal(200, Api("ticket", new { jeton, appareil = "pc-api" }).Code);
            ClientLaunchRegistry.RemoveByAccount(id);
            _b.Magasin.Mettre(id, ("Etat", EtatCompte.Verrouille));
            Assert.Equal(401, Api("ticket", new { jeton, appareil = "pc-api" }).Code);
        }

        [Fact]
        public void Par_le_site_de_bout_en_bout()
        {
            long id = _b.Actif();
            var (v, d) = LauncherTests.Pkce();
            var (code, c) = Api("site/demande", new { appareil = "pc-api", nomAppareil = "Essai", port = 50123, etat = "0123456789abcdef0123", defi = d });
            Assert.Equal(200, code);
            string demande = c.GetProperty("demande").GetString()!;
            var a = Banc.Json(_b.Service.AutoriserLauncher(id, demande, _b.Ip, ""));
            string retour = a.GetProperty("retour").GetString()!;
            string codeSite = Regex.Match(retour, "code=([A-Za-z0-9_-]+)").Groups[1].Value;
            (code, c) = Api("site/echanger", new { code = codeSite, verificateur = v, appareil = "pc-api" });
            Assert.Equal(200, code);
            Assert.Equal("ok", c.GetProperty("etat").GetString());
            (code, c) = Api("site/echanger", new { code = codeSite, verificateur = v, appareil = "pc-api" });
            Assert.Equal(410, code);
            Assert.Equal("code-site", c.GetProperty("code").GetString());
        }

        [Fact]
        public void Erreurs_neutres_et_etat()
        {
            _b.Actif();
            var (code, c) = Api("connexion", new { identifiant = "lina", motDePasse = "faux", appareil = "pc" });
            Assert.Equal(401, code);
            Assert.Equal("identifiants", c.GetProperty("code").GetString());
            var etat = ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, "127.0.0.1");
            Assert.Equal(200, etat!.Value.Codigo);
            Assert.Equal(401, Api("inconnue", new { jeton = "x", appareil = "y" }).Code);
            Assert.Equal(405, ControlApi.Responder(LauncherApi.Prefixe + "ticket", "GET", "", null, "127.0.0.1")!.Value.Codigo);
        }

        [Fact]
        public void Routes_d_administration_refusees_en_production()
        {
            var avant = ControlApi.EnProduccion;
            try
            {
                ControlApi.EnProduccion = () => true;
                foreach (string route in new[] { "registro", "apagar", "rol", "personaje" })
                {
                    var r = ControlApi.Responder(Contract.Prefijo + route, "POST", "{\"token\":\"x\"}", null, "127.0.0.1");
                    Assert.Equal(403, r!.Value.Codigo);
                    Assert.Contains("production", r.Value.Json);
                }
                ControlApi.EnProduccion = () => false;
                Assert.Equal(401, ControlApi.Responder(Contract.Prefijo + "apagar", "POST", "{\"token\":\"x\"}", null, "127.0.0.1")!.Value.Codigo);
            }
            finally { ControlApi.EnProduccion = avant; }
        }
    }
}

namespace Astresang.Tests.Comptes
{
    /// <summary>L'ancien chemin du launcher, coupé par son réglage (DP-15).</summary>
    [Collection("Réglages du serveur")]
    public sealed class AncienCheminTests
    {
        [Fact]
        public void Coupe_l_ancien_chemin_repond_ancien_chemin_et_le_nouveau_reste()
        {
            var s = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(Astresang.Server.Reglages.ReglagesServeur).Assembly),
                null, Astresang.Server.Reglages.Profil.Developpement);
            Assert.True(s.Changer("comptes.launcher_ancien_chemin", "false", "test").Ok);
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(s);
            try
            {
                foreach (string route in new[] { "entrar", "crear-cuenta", "recordar-token", "lanzamiento" })
                {
                    var r = ControlApi.Responder(Contract.Prefijo + route, "POST", "{}", null, "127.0.0.1");
                    Assert.Equal(200, r!.Value.Codigo);
                    Assert.Contains("\"motivo\":\"ancien-chemin\"", r.Value.Json);
                }
                Assert.Equal(200, ControlApi.Responder(Contract.Prefijo + "estado", "GET", "", null, "127.0.0.1")!.Value.Codigo);
                Assert.Contains("\"ancienChemin\":false", ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, "127.0.0.1")!.Value.Json);
            }
            finally { Astresang.Server.Reglages.ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void En_production_l_ancien_chemin_et_la_creation_par_le_launcher_sont_coupes_au_depart()
        {
            // D1b-165 : un serveur neuf en production répond « ancien-chemin » sans aucun réglage posé ; le nouveau lien reste.
            var prod = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(Astresang.Server.Reglages.ReglagesServeur).Assembly),
                null, Astresang.Server.Reglages.Profil.Production);
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(prod);
            try
            {
                Assert.False(Astresang.Server.Reglages.ReglagesServeur.Booleen("comptes.launcher_ancien_chemin"));
                Assert.False(Astresang.Server.Reglages.ReglagesServeur.Booleen("comptes.creation_launcher"));
                Assert.False(ReglagesComptes.Actuelles().LauncherAncienChemin);
                var r = ControlApi.Responder(Contract.Prefijo + "entrar", "POST", "{}", null, "127.0.0.1");
                Assert.Contains("\"motivo\":\"ancien-chemin\"", r!.Value.Json);
                Assert.Contains("\"ancienChemin\":false", ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, "127.0.0.1")!.Value.Json);
            }
            finally { Astresang.Server.Reglages.ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public void En_developpement_l_ancienne_fenetre_entre_toujours_par_l_ancien_chemin()
        {
            // Relecture D1b-184 : la nouvelle fenêtre n'est que celle par défaut ; l'ancienne (--ancienne-fenetre) reste disponible.
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(null);
            Assert.True(ReglagesComptes.Actuelles().LauncherAncienChemin);
            var r = ControlApi.Responder(Contract.Prefijo + "entrar", "POST", "{}", null, "127.0.0.1");
            Assert.DoesNotContain("\"motivo\":\"ancien-chemin\"", r!.Value.Json);
            Assert.Contains("\"ancienChemin\":true", ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, "127.0.0.1")!.Value.Json);
        }

        [Fact]
        public void Rallume_l_ancien_chemin_sert_de_nouveau_ses_routes()
        {
            var s = new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(Astresang.Server.Reglages.ReglagesServeur).Assembly),
                null, Astresang.Server.Reglages.Profil.Developpement);
            Assert.True(s.Changer("comptes.launcher_ancien_chemin", "true", "test").Ok);
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(s);
            try
            {
                foreach (string route in new[] { "recordar-token", "lanzamiento" })
                {
                    var r = ControlApi.Responder(Contract.Prefijo + route, "POST", "{\"token\":\"inconnu\"}", null, "127.0.0.1");
                    Assert.DoesNotContain("\"motivo\":\"ancien-chemin\"", r!.Value.Json);
                }
                Assert.Contains("\"ancienChemin\":true", ControlApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", null, "127.0.0.1")!.Value.Json);
            }
            finally { Astresang.Server.Reglages.ReglagesServeur.Remplacer(null); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Les bannissements (étape DP-21b) : la table unique (compte, IP, PC), le point de contrôle de l'entrée
    /// (launcher, jeu, panel ; le site garde le compte banni pour qu'il conteste), le refus du site pour une IP
    /// bannie, les IP qu'on ne bannit jamais, les comptes liés en une action, la levée, et les routes du panel.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class BannissementsTests : IDisposable
    {
        private const string Mdp = "mot de passe sur";
        private const string CleApi = "cle-de-service-pour-les-tests";

        private readonly Banc _b = new();
        private readonly MagasinSanctions _sanctions;
        private readonly MagasinBannissements _bans;
        private readonly List<long> _sortis = new();
        private readonly ServiceReglages _reglages;
        private readonly string _journal = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bans-staff-" + Guid.NewGuid().ToString("N") + ".db");

        public BannissementsTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            string conexion = _b.Magasin.Conexion;
            _sanctions = new MagasinSanctions(conexion);
            _bans = new MagasinBannissements(conexion);
            ServiceSanctions.PourLesTests(_sanctions, () => _b.Maintenant, _ => 0, (_, _) => { }, (_, _) => { });
            ServiceBannissements.PourLesTests(_bans, () => _b.Maintenant, c => { lock (_sortis) _sortis.Add(c); });
            _b.Service.Bannissements = _bans;
            JournalStaff.Brancher(new MagasinJournalStaff(_journal));
        }

        public void Dispose()
        {
            ServiceSanctions.PourLesTests(null);
            ServiceBannissements.PourLesTests(null);
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            _b.Dispose();
            try { System.IO.File.Delete(_journal); } catch (System.IO.IOException) { }
        }

        private ResultatBannissement Bannir(long compte, int minutes = 60, string[]? ips = null, string[]? pcs = null, long[]? lies = null,
                                            int ipJours = 0, int pcMinutes = 0, bool site = true, Func<long, bool>? peutAgirSur = null)
            => ServiceBannissements.Bannir(new DemandeBannissement(compte, "Triche au Kolizéum", 1, "admin (compte 1)", Minutes: minutes,
                Ips: ips, IpJours: ipJours, Pcs: pcs, PcMinutes: pcMinutes, Site: site, ComptesLies: lies), peutAgirSur);

        private ReponseAdmin Site(string methode, string route, string ip, object? corps = null, string? session = null)
            => _b.Routes.Repondre(new DemandeAdmin(methode, RoutesSite.Prefixe + route, "", CleApi, null,
                corps == null ? "" : JsonSerializer.Serialize(corps), "127.0.0.1", session, ip), RoutesSite.Prefixe + route);

        // ─── La preuve : banni 1 h, refusé, puis réadmis ────────────────────────────────────

        [Fact]
        public void Banni_une_heure_refuse_partout_dans_le_jeu_puis_readmis()
        {
            long id = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, id);
            var session = _b.Service.SessionLauncher(jeton, "pc-1")!;

            var r = Bannir(id, minutes: 60);
            Assert.True(r.Ok, r.Message);
            Assert.Equal(new[] { id }, _sortis);

            // Le launcher (ticket, reprise), l'ancien chemin et une nouvelle connexion : refusés, avec la fin et le motif.
            var v = _b.Service.ControlerEntree(id, _b.Ip, session.Appareil);
            Assert.False(v.Permis);
            Assert.Equal("banni", v.Motif);
            Assert.Contains("Triche au Kolizéum", v.Message);
            Assert.Contains("contester", v.Message);
            Assert.Equal("banni", _b.Service.ConnecterLauncher("lina", Mdp, _b.Pc()).Motif);
            Assert.Equal(403, RoutesSite.CodeDe("banni"));

            // 59 minutes plus tard : toujours dehors. Une heure et une seconde : réadmis, sans rien lever.
            _b.Maintenant = _b.Maintenant.AddMinutes(59);
            Assert.False(_b.Service.ControlerEntree(id, _b.Ip).Permis);
            _b.Maintenant = _b.Maintenant.AddMinutes(1).AddSeconds(1);
            Assert.True(_b.Service.ControlerEntree(id, _b.Ip, session.Appareil).Permis);
            Assert.Equal("ok", Banc.Json(_b.Service.ConnecterLauncher("lina", Mdp, _b.Pc())).GetProperty("etat").GetString());

            // La sanction reste dans l'historique, finie.
            var s = _sanctions.DuCompte(id).Single();
            Assert.Equal("ban_temporaire", s.Type);
            Assert.False(s.EnCours(_b.Maintenant));
        }

        [Fact]
        public void Le_compte_banni_garde_le_site_pour_lire_et_contester_mais_pas_le_jeu()
        {
            long id = _b.Actif();
            Assert.True(Bannir(id, minutes: -1).Ok);

            string jeton = _b.Entrer(id);
            var compte = Banc.Json(_b.Service.Compte(id));
            Assert.True(compte.GetProperty("bannissement").GetProperty("definitif").GetBoolean());
            Assert.Contains("définitivement", compte.GetProperty("bannissement").GetProperty("message").GetString());
            Assert.NotNull(_b.Service.Session(jeton, EspaceSession.Site));
            Assert.Equal("banni", _b.Service.ControlerEntree(id, _b.Ip).Motif);
        }

        // ─── Le PC ──────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Un_PC_banni_ferme_le_jeu_a_tous_les_comptes_de_ce_PC_et_seulement_lui()
        {
            long lina = _b.Actif();
            LauncherTests.EntrerLauncher(_b, lina, appareil: "pc-triche");
            string empreinte = _b.Service.EmpreintePc("pc-triche");

            Assert.Equal("pc", Bannir(lina, minutes: 30, pcs: new[] { new string('a', 64) }).Motif);
            var r = Bannir(lina, minutes: 30, pcs: new[] { empreinte }, pcMinutes: -1);
            Assert.True(r.Ok, r.Message);
            Assert.Null(r.Bannissements.Single(x => x.Genre == GenreBan.Pc).Fin);

            // Un autre compte, sur ce PC : refusé (PC) ; sur un autre PC : il entre.
            long autre = _b.Actif("zorko", "zorko@example.com");
            var surLePc = _b.Service.Connecter(new DemandeConnexion("zorko", Mdp, _b.Pc("pc-triche"), Espace: EspaceSession.Launcher));
            Assert.Equal("banni-pc", surLePc.Motif);
            Assert.Contains("Ce PC est banni définitivement", surLePc.Message);
            Assert.DoesNotContain("Kolizéum", surLePc.Message);
            Assert.True(_b.Service.ControlerEntree(autre, _b.Ip, _b.Service.EmpreintePc("pc-propre")).Permis);
            Assert.False(_b.Service.ControlerEntree(autre, _b.Ip, empreinte).Permis);
        }

        // ─── L'IP ───────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Une_IP_bannie_est_refusee_par_le_site_sur_toutes_ses_routes_et_par_le_jeu()
        {
            // Réglage de D4-17 coupé : l'IP bannie ne voit plus rien du site, pas même la contestation.
            _reglages.Changer(ReglagesBannissements.ContestationIpBannie, "false", "test");
            long id = _b.Actif();
            const string ipBannie = "198.51.100.23";
            var r = Bannir(id, minutes: 60 * 24, ips: new[] { ipBannie });
            Assert.True(r.Ok, r.Message);
            var ligne = r.Bannissements.Single(x => x.Genre == GenreBan.Ip);
            Assert.Equal(_b.Maintenant.AddDays(1), ligne.Fin);
            Assert.True(ligne.Site);

            foreach (var (methode, route) in new[] { ("POST", "inscription"), ("POST", "connexion"), ("GET", "public"), ("GET", "compte") })
            {
                var refus = Site(methode, route, ipBannie, new { identifiant = "lina", motDePasse = Mdp });
                Assert.Equal(403, refus.Code);
                Assert.Contains("banni-ip", refus.Json);
                Assert.Contains("Cette adresse IP est bannie", JsonDocument.Parse(refus.Json).RootElement.GetProperty("message").GetString());
            }
            // Une autre adresse passe (le compte, lui, est banni du jeu, pas du site).
            Assert.Equal(200, Site("GET", "public", "198.51.100.24").Code);

            // Le jeu : un autre compte depuis cette IP est refusé ; une IPv4 vue en IPv6 aussi.
            long autre = _b.Actif("zorko", "zorko@example.com");
            Assert.Equal("banni-ip", _b.Service.ControlerEntree(autre, ipBannie).Motif);
            Assert.Equal("banni-ip", _b.Service.ControlerEntree(autre, "::ffff:" + ipBannie).Motif);
            Assert.True(_b.Service.ControlerEntree(autre, "198.51.100.24").Permis);
        }

        [Fact]
        public void Depuis_une_IP_bannie_du_site_on_peut_encore_contester_et_seulement_contester()
        {
            // D4-17 (S7.31, réglage bannissements.contestation_ip_bannie allumé au départ).
            ServiceContestations.PourLesTests(new MagasinContestations(_b.Magasin.Conexion), () => _b.Maintenant);
            try
            {
                Assert.True(_reglages.Booleen(ReglagesBannissements.ContestationIpBannie));
                long id = _b.Actif();
                const string ipBannie = "198.51.100.33";
                var r = Bannir(id, minutes: -1, ips: new[] { ipBannie });
                Assert.True(r.Ok, r.Message);
                long sanction = r.Sanctions[0].Id;

                // Tout le reste du site reste fermé à cette IP, avec ou sans compte.
                foreach (var (methode, route) in new[] { ("POST", "inscription"), ("GET", "public"), ("POST", "mot-de-passe/oublie") })
                    Assert.Equal(403, Site(methode, route, ipBannie, new { identifiant = "lina" }).Code);

                // Se connecter passe (code email compris), depuis l'IP bannie.
                string jeton = _b.Entrer(id, client: _b.Pc("pc-maison", ipBannie));
                foreach (var (methode, route) in new[] { ("GET", "compte"), ("GET", "appareils"), ("GET", "historique"), ("GET", "sessions"),
                                                          ("POST", "compte/ip-mobile"), ("GET", "signalements") })
                {
                    var refus = Site(methode, route, ipBannie, new { valeur = true }, jeton);
                    Assert.Equal(403, refus.Code);
                    Assert.Contains("banni-ip", refus.Json);
                }

                // Lire ses sanctions et contester : oui, une fois.
                var liste = JsonDocument.Parse(Site("GET", "sanctions", ipBannie, session: jeton).Json).RootElement;
                Assert.True(liste.GetProperty("sanctions")[0].GetProperty("contestable").GetBoolean());
                Assert.Equal(200, Site("POST", "sanctions/contester", ipBannie, new { sanction, texte = "Ce n'est pas moi, l'IP est celle de mon école." }, jeton).Code);
                Assert.Contains("une seule contestation", Site("POST", "sanctions/contester", ipBannie, new { sanction, texte = "Encore une fois, ce n'est pas moi." }, jeton).Json);
                Assert.Equal(200, Site("POST", "deconnexion", ipBannie, session: jeton).Code);

                // Réglage coupé : la connexion même est refusée.
                _reglages.Changer(ReglagesBannissements.ContestationIpBannie, "false", "test");
                var coupe = Site("POST", "connexion", ipBannie, new { identifiant = "lina", motDePasse = Mdp });
                Assert.Equal(403, coupe.Code);
                Assert.Contains("banni-ip", coupe.Json);
                Assert.Equal("banni-ip", _b.Service.Connecter(new DemandeConnexion("lina", Mdp, _b.Pc("pc-maison", ipBannie))).Motif);
            }
            finally { ServiceContestations.PourLesTests(null); }
        }

        [Fact]
        public void Un_PC_banni_ne_profite_pas_de_l_exception_de_contestation_par_IP()
        {
            long id = _b.Actif();
            LauncherTests.EntrerLauncher(_b, id, appareil: "pc-triche");
            string empreinte = _b.Service.EmpreintePc("pc-triche");
            const string ipBannie = "198.51.100.34";
            Assert.True(Bannir(id, minutes: 30, ips: new[] { ipBannie }, pcs: new[] { empreinte }, pcMinutes: 30).Ok);

            // L'IP seule passerait ; le PC banni, lui, ferme toujours la connexion au site.
            var r = _b.Service.Connecter(new DemandeConnexion("lina", Mdp, _b.Pc("pc-triche", ipBannie)));
            Assert.Equal("banni-pc", r.Motif);
        }

        [Fact]
        public void Une_IP_du_jeu_seulement_laisse_le_site_ouvert()
        {
            long id = _b.Actif();
            Assert.True(Bannir(id, ips: new[] { "198.51.100.40" }, site: false).Ok);
            Assert.Equal(200, Site("GET", "public", "198.51.100.40").Code);
            long autre = _b.Actif("zorko", "zorko@example.com");
            Assert.Equal("banni-ip", _b.Service.ControlerEntree(autre, "198.51.100.40").Motif);
        }

        [Fact]
        public void Une_IP_se_bannit_30_jours_au_plus_et_jamais_mobile_locale_ou_partagee()
        {
            long id = _b.Actif();
            Assert.Equal("duree-ip", Bannir(id, ips: new[] { "198.51.100.1" }, ipJours: 31).Motif);
            // Un compte banni définitivement : son IP, 30 jours.
            var def = Bannir(id, minutes: -1, ips: new[] { "198.51.100.1" });
            Assert.True(def.Ok, def.Message);
            Assert.Equal(_b.Maintenant.AddDays(30), def.Bannissements.Single(x => x.Genre == GenreBan.Ip).Fin);

            Assert.Equal("ip", Bannir(id, ips: new[] { "192.168.1.20" }).Motif);
            Assert.Equal("ip", Bannir(id, ips: new[] { "127.0.0.1" }).Motif);
            Assert.Equal("ip", Bannir(id, ips: new[] { "pas une ip" }).Motif);

            _reglages.Changer(ReglagesBannissements.IpMobiles, "37.160.0.0/12, 80.12.34.56", "test");
            var mobile = Bannir(id, ips: new[] { "37.170.1.2" });
            Assert.Equal("ip", mobile.Motif);
            Assert.Contains("opérateur mobile", mobile.Message);
            Assert.Equal("ip", Bannir(id, ips: new[] { "80.12.34.56" }).Motif);

            // Une IP où passent 6 PC différents (réglage) est jugée partagée.
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection(_b.Magasin.Conexion))
            {
                c.Open();
                for (int i = 0; i < 6; i++)
                {
                    using var q = c.CreateCommand();
                    q.CommandText = "INSERT INTO AppareilsConfiance (Compte, Empreinte, Nom, PremierVu, DernierVu, DerniereIp) VALUES ($c, $e, 'pc', '2026-10-01', '2026-10-01', '198.51.100.77');";
                    q.Parameters.AddWithValue("$c", 100 + i);
                    q.Parameters.AddWithValue("$e", _b.Service.EmpreintePc("pc-de-la-fac-" + i));
                    q.ExecuteNonQuery();
                }
            }
            var partagee = Bannir(id, ips: new[] { "198.51.100.77" });
            Assert.Equal("ip", partagee.Motif);
            Assert.Contains("partagée", partagee.Message);
            Assert.Contains("partagée", ServiceBannissements.RefusIp("198.51.100.77"));
        }

        // ─── Les réseaux mobiles du fichier de données (DP-43) ──────────────────────────────

        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d, "Astresang.sln"))) d = System.IO.Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        [Fact]
        public void Une_IP_du_fichier_des_reseaux_mobiles_n_est_jamais_bannie_meme_reglage_vide()
        {
            long id = _b.Actif();
            string fichier = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mobiles-" + Guid.NewGuid().ToString("N") + ".json");
            System.IO.File.WriteAllText(fichier, """
                {"source": "essai", "operateurs": [
                  {"nom": "A", "blocs": ["203.0.113.0/25", "pas un bloc", "2001:db8:aa::/48"]},
                  {"nom": "B", "blocs": ["198.51.100.9"]}]}
                """);
            try
            {
                Assert.Equal(3, ReseauxMobiles.Charger(fichier));
                Assert.Equal("essai", ReseauxMobiles.Source);
                Assert.Equal("", ReglagesServeur.Valeur(ReglagesBannissements.IpMobiles));

                var mobile = Bannir(id, ips: new[] { "203.0.113.20" });
                Assert.Equal("ip", mobile.Motif);
                Assert.Contains("opérateur mobile", mobile.Message);
                Assert.Contains("opérateur mobile", ServiceBannissements.RefusIp("198.51.100.9"));
                Assert.Contains("opérateur mobile", ServiceBannissements.RefusIp("2001:db8:aa::1"));
                Assert.Contains("opérateur mobile", ServiceBannissements.RefusIp("::ffff:203.0.113.5"));
                // Juste à côté du bloc : bannissable.
                Assert.Equal("", ServiceBannissements.RefusIp("203.0.113.200"));
                Assert.True(Bannir(id, ips: new[] { "203.0.113.200" }).Ok);

                // Fichier absent : liste vide, rien ne casse.
                Assert.Equal(0, ReseauxMobiles.Charger(fichier + ".absent"));
                Assert.Equal("", ServiceBannissements.RefusIp("203.0.113.21"));
                System.IO.File.WriteAllText(fichier, "{ pas du json");
                Assert.Equal(0, ReseauxMobiles.Charger(fichier));
            }
            finally
            {
                ReseauxMobiles.PourLesTests(null);
                try { System.IO.File.Delete(fichier); } catch (System.IO.IOException) { }
            }
        }

        [Fact]
        public void Le_fichier_livre_couvre_les_quatre_operateurs_francais_sans_le_fixe()
        {
            string chemin = System.IO.Path.Combine(Depot(), "datos", ReseauxMobiles.FichierParDefaut.Replace('/', System.IO.Path.DirectorySeparatorChar));
            var (reseaux, source) = ReseauxMobiles.Lire(System.IO.File.ReadAllText(chemin));
            Assert.Contains("RIPE", source);
            Assert.True(reseaux.Count > 50, $"{reseaux.Count} blocs");
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
            Assert.Contains("licence", doc.RootElement.EnumerateObject().Select(p => p.Name));
            var noms = doc.RootElement.GetProperty("operateurs").EnumerateArray().Select(o => o.GetProperty("nom").GetString()).ToList();
            Assert.Equal(new[] { "Orange", "SFR", "Bouygues Telecom", "Free Mobile" }, noms);
            try
            {
                Assert.True(ReseauxMobiles.Charger(chemin) > 50);
                // Une adresse de chaque réseau mobile relevé (RIPE : Free Mobile, SFR-MOBILE, Bouygues « Division Mobile », Orange Mobile).
                foreach (var ip in new[] { "37.165.10.10", "92.88.130.1", "176.165.0.1", "80.215.4.4", "92.184.100.7" })
                    Assert.Contains("opérateur mobile", ServiceBannissements.RefusIp(ip));
                // Les lignes fixes des mêmes opérateurs restent bannissables (Bouygues ADSL, SFR fixe).
                foreach (var ip in new[] { "176.130.0.1", "109.30.0.1" })
                    Assert.DoesNotContain("opérateur mobile", ServiceBannissements.RefusIp(ip));
            }
            finally { ReseauxMobiles.PourLesTests(null); }
        }

        // ─── Comptes liés, levée, barème ────────────────────────────────────────────────────

        [Fact]
        public void Les_comptes_lies_coches_sont_bannis_dans_la_meme_action_jamais_au_dessus_du_rang()
        {
            long lina = _b.Actif();
            long zorko = _b.Actif("zorko", "zorko@example.com");
            LauncherTests.EntrerLauncher(_b, lina, appareil: "pc-commun");
            LauncherTests.EntrerLauncher(_b, zorko, login: "zorko", appareil: "pc-commun");

            var proposes = _bans.Lies(lina);
            Assert.Contains(proposes, l => l.Compte == zorko && l.Raison.Contains("même PC"));

            Assert.Equal("rang", Bannir(lina, lies: new[] { zorko }, peutAgirSur: c => c != zorko).Motif);
            Assert.Empty(_sanctions.DuCompte(lina));

            var r = Bannir(lina, lies: new[] { zorko });
            Assert.True(r.Ok, r.Message);
            Assert.Equal(2, r.Sanctions.Count);
            Assert.Contains("compte lié", _sanctions.DuCompte(zorko).Single().Motif);
            Assert.False(_b.Service.ControlerEntree(zorko, _b.Ip).Permis);
            Assert.Equal(new[] { lina, zorko }, _sortis);
        }

        [Fact]
        public void Lever_la_sanction_leve_ses_bannissements_et_lever_une_ligne_ne_leve_qu_elle()
        {
            long id = _b.Actif();
            LauncherTests.EntrerLauncher(_b, id, appareil: "pc-x");
            var r = Bannir(id, minutes: -1, ips: new[] { "198.51.100.9" }, pcs: new[] { _b.Service.EmpreintePc("pc-x") });
            Assert.True(r.Ok, r.Message);
            Assert.Equal(3, r.Bannissements.Count);

            // Lever l'IP seule : le compte reste banni.
            var ip = r.Bannissements.Single(x => x.Genre == GenreBan.Ip);
            Assert.True(ServiceBannissements.Lever(ip.Id, "admin", "IP d'une bibliothèque").Ok);
            Assert.Equal("deja", ServiceBannissements.Lever(ip.Id, "admin", "encore").Motif);
            Assert.Equal("banni", _b.Service.ControlerEntree(id, "198.51.100.9").Motif);

            // Lever la sanction : le compte et le PC partent avec elle.
            Assert.True(ServiceSanctions.Lever(r.Sanctions[0].Id, "admin", "Erreur de compte", annuler: true).Ok);
            Assert.True(_b.Service.ControlerEntree(id, "198.51.100.9", _b.Service.EmpreintePc("pc-x")).Permis);
            Assert.All(_bans.DuCompte(id), b => Assert.NotNull(b.LeveeLe));
        }

        [Fact]
        public void Un_type_a_bannissement_se_pose_comme_une_sanction_et_compte_dans_le_bareme()
        {
            long id = _b.Actif();
            var s = ServiceSanctions.Appliquer(new DemandeSanction(id, "ban_temporaire", "Récidive après un malus", 1, "admin"));
            Assert.True(s.Ok, s.Message);
            Assert.Equal(_b.Maintenant.AddDays(7), s.Sanction!.FinBan);
            Assert.Contains("banni jusqu'au", s.Sanction.Reste(_b.Maintenant));
            Assert.Equal("banni", _b.Service.ControlerEntree(id, _b.Ip).Motif);
            Assert.Equal("ban_definitif", ServiceSanctions.Proposer(id).Type!.Code);
            Assert.Contains(_sanctions.Dernieres(10, enCoursSeulement: true, maintenant: _b.Maintenant), x => x.Id == s.Sanction.Id);

            var def = ServiceSanctions.Appliquer(new DemandeSanction(id, "ban_definitif", "Triche prouvée", 1, "admin"));
            Assert.True(def.Ok);
            Assert.Null(def.Sanction!.FinBan);
            Assert.Equal(-1, def.Sanction.BanJours);
            Assert.Contains("définitivement", _b.Service.ControlerEntree(id, _b.Ip).Message);
        }

        // ─── Contester ──────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Le_banni_conteste_depuis_le_site_une_fois_et_la_reponse_acceptee_leve_tout()
        {
            ServiceContestations.PourLesTests(new MagasinContestations(_b.Magasin.Conexion), () => _b.Maintenant);
            try
            {
                long id = _b.Actif();
                var ban = Bannir(id, minutes: -1);
                long sanction = ban.Sanctions[0].Id;
                string jeton = _b.Entrer(id);

                var liste = JsonDocument.Parse(Site("GET", "sanctions", _b.Ip, session: jeton).Json).RootElement;
                Assert.True(liste.GetProperty("sanctions")[0].GetProperty("contestable").GetBoolean());

                Assert.Equal(400, Site("POST", "sanctions/contester", _b.Ip, new { sanction, texte = "court" }, jeton).Code);
                Assert.Equal(400, Site("POST", "sanctions/contester", _b.Ip, new { sanction = sanction + 99, texte = "Ce n'est pas moi, mon frère jouait." }, jeton).Code);
                Assert.Equal(200, Site("POST", "sanctions/contester", _b.Ip, new { sanction, texte = "Ce n'est pas moi, mon frère jouait." }, jeton).Code);
                Assert.Contains("une seule contestation", Site("POST", "sanctions/contester", _b.Ip, new { sanction, texte = "Encore une fois, ce n'est pas moi." }, jeton).Json);

                var attente = JsonDocument.Parse((await Api("GET", "contestations", "jeton-admin")).Json).RootElement.GetProperty("contestations");
                long contestation = attente[0].GetProperty("id").GetInt64();
                Assert.Equal(403, (await Api("POST", $"contestations/{contestation}/repondre", "jeton-joueur",
                    JsonSerializer.Serialize(new { accepter = true, reponse = "ok" }))).Code);

                var r = await Api("POST", $"contestations/{contestation}/repondre", "jeton-admin",
                    JsonSerializer.Serialize(new { accepter = true, reponse = "Vérifié : le PC était celui d'un autre joueur." }));
                Assert.Equal(200, r.Code);
                Assert.True(_b.Service.ControlerEntree(id, _b.Ip).Permis);
                Assert.True(_sanctions.Lire(sanction)!.Annulee);
                Assert.Equal(409, (await Api("POST", $"contestations/{contestation}/repondre", "jeton-admin",
                    JsonSerializer.Serialize(new { accepter = false, reponse = "Changement d'avis" }))).Code);

                var apres = JsonDocument.Parse(Site("GET", "sanctions", _b.Ip, session: jeton).Json).RootElement.GetProperty("sanctions")[0];
                Assert.Equal("acceptee", apres.GetProperty("contestation").GetProperty("etat").GetString());
                Assert.False(apres.GetProperty("contestable").GetBoolean());
            }
            finally { ServiceContestations.PourLesTests(null); }
        }

        // ─── Les routes du panel ────────────────────────────────────────────────────────────

        private static Task<ReponseAdmin> Api(string methode, string route, string staff, string corps = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/sanctions/" + route, "", CleApi, staff, corps));

        [Fact]
        public async Task Le_panel_lit_les_traces_bannit_et_leve_avec_les_bons_droits()
        {
            long id = _b.Actif();
            LauncherTests.EntrerLauncher(_b, id, appareil: "pc-panel", ip: "198.51.100.60");

            var fiche = await Api("GET", "bannissements/compte/" + id, "jeton-admin");
            Assert.Equal(200, fiche.Code);
            var f = JsonDocument.Parse(fiche.Json).RootElement;
            string empreinte = f.GetProperty("pcs").EnumerateArray().First(p => p.GetProperty("nom").GetString()!.Contains("pc-panel"))
                .GetProperty("empreinte").GetString()!;
            Assert.Contains(f.GetProperty("ips").EnumerateArray(), i => i.GetProperty("ip").GetString() == "198.51.100.60");

            // Un modérateur n'a pas le droit de bannir une IP (matrice de départ) ; un joueur rien du tout.
            string corps = JsonSerializer.Serialize(new { compte = id, motif = "Bot de récolte", minutes = 60, ips = new[] { "198.51.100.60" }, pcs = new[] { empreinte } });
            Assert.Equal(403, (await Api("POST", "bannir", "jeton-joueur", corps)).Code);

            var r = await Api("POST", "bannir", "jeton-admin", corps);
            Assert.Equal(200, r.Code);
            var bans = JsonDocument.Parse(r.Json).RootElement.GetProperty("bannissements");
            Assert.Equal(3, bans.GetArrayLength());
            Assert.Equal(8, bans.EnumerateArray().Single(b => b.GetProperty("genre").GetString() == "pc").GetProperty("cible").GetString()!.Length);
            Assert.Equal("banni-ip", _b.Service.ControlerEntree(_b.Actif("zorko", "zorko@example.com"), "198.51.100.60").Motif);

            var liste = await Api("GET", "bannissements", "jeton-admin");
            Assert.Equal(3, JsonDocument.Parse(liste.Json).RootElement.GetProperty("bannissements").GetArrayLength());

            long idIp = bans.EnumerateArray().Single(b => b.GetProperty("genre").GetString() == "ip").GetProperty("id").GetInt64();
            var levee = await Api("POST", $"bannissements/{idIp}/lever", "jeton-admin", JsonSerializer.Serialize(new { motif = "IP partagée finalement" }));
            Assert.Equal(200, levee.Code);
            Assert.False(JsonDocument.Parse(levee.Json).RootElement.GetProperty("bannissements")[0].GetProperty("actif").GetBoolean());

            // Le type à bannissement est posable maintenant, avec le droit de bannir.
            var types = JsonDocument.Parse((await Api("GET", "types", "jeton-admin")).Json).RootElement.GetProperty("types");
            Assert.True(types.EnumerateArray().Single(t => t.GetProperty("code").GetString() == "ban_definitif").GetProperty("posable").GetBoolean());
        }
    }
}

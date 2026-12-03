using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.JournauxDuServeur;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Admin.Suspects;
using Astresang.Server.Comptes.Appareils;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Les comptes suspects et les comptes liés étendus (étape DP-26) [S1.3b, S2.12, S2.14, RF.11, RF.12] : un vrai
    /// <c>auth.db</c> (celui des tests des comptes) et un vrai <c>journaux.db</c>, remplis à la main comme le serveur les
    /// remplit (historique des connexions, appareils de confiance, lignes du journal d'activité).
    /// </summary>
    [Collection("Secrets")]
    public sealed class SuspectsTests : IDisposable
    {
        private const string IpMaison = "198.51.100.20", IpAutre = "198.51.100.77", IpMobile = "37.160.0.9", IpVpn = "203.0.113.66";

        private readonly Banc _b = new();
        private readonly string _journaux = Path.Combine(Path.GetTempPath(), $"journaux-dp26-{Guid.NewGuid():N}.db");
        private readonly MagasinJournaux _mj;
        private readonly ActivityJournal _journal;
        private readonly DateTime _maintenant = DateTime.UtcNow;
        private readonly List<(string Texte, long Compte)> _alertes = new();
        private readonly MagasinSuspects _m;
        private readonly ServiceSuspects _s;

        public SuspectsTests()
        {
            _ = new MagasinAppareils(_b.Magasin.Conexion); // colonnes de DL-09 (code d'appareil)
            _mj = new MagasinJournaux(_journaux, direct: true);
            _journal = new ActivityJournal(_ => { }, () => new DateTimeOffset(_maintenant)) { Copie = _mj.Deposer };
            _m = new MagasinSuspects(_b.Magasin.Conexion, _journaux);
            _s = new ServiceSuspects(_m, () => new ReglesSuspects(), vpn: ip => ip == IpVpn,
                ipMuette: ip => ComptesLies.IpMuette(ip, Mobile), horloge: () => _maintenant, alerter: (t, c) => _alertes.Add((t, c)));
        }

        private static bool Mobile(string ip) => ip == IpMobile;

        public void Dispose()
        {
            ComptesLies.Echanges = null;
            ComptesLies.Combats = null;
            _mj.Dispose();
            _b.Dispose();
            foreach (string f in new[] { _journaux, _journaux + "-wal", _journaux + "-shm" })
                try { File.Delete(f); } catch (IOException) { }
        }

        // ─── Remplir les bases comme le serveur ─────────────────────────────────────────────

        private long Compte(string login, string? email = null, string? ressemblance = null)
        {
            long id = _b.CompteDAvant(login, "mot de passe sur");
            Sql("UPDATE Accounts SET Nickname = $p, Email = $e, EmailRessemblance = $r WHERE Id = $c;",
                ("$p", login + "-pseudo"), ("$e", (object?)email ?? DBNull.Value), ("$r", (object?)ressemblance ?? DBNull.Value), ("$c", id));
            return id;
        }

        private void Sql(string sql, params (string Nom, object Valeur)[] p)
        {
            using var c = new SqliteConnection(_b.Magasin.Conexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            foreach (var (nom, valeur) in p) q.Parameters.AddWithValue(nom, valeur);
            q.ExecuteNonQuery();
        }

        private static string D(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

        private void Connexion(long compte, string ip, DateTime quand, bool reussie = true, string motif = "", string espace = "launcher")
            => Sql("INSERT INTO HistoriqueConnexions (Compte, Quand, Espace, Reussie, Motif, NomAppareil, Ip) VALUES ($c, $q, $e, $r, $m, 'PC', $i);",
                ("$c", compte), ("$q", D(quand)), ("$e", espace), ("$r", reussie ? 1 : 0), ("$m", motif), ("$i", ip));

        private void Appareil(long compte, string empreinte, string code = "")
            => Sql(@"INSERT INTO AppareilsConfiance (Compte, Empreinte, Nom, PremierVu, DernierVu, DerniereIp, CodeAppareil)
                     VALUES ($c, $e, 'PC', $q, $q, '', $k);", ("$c", compte), ("$e", empreinte), ("$q", D(_maintenant.AddDays(-2))), ("$k", code));

        private void Foyer(long foyer, params long[] comptes)
        {
            foreach (long c in comptes) Sql("UPDATE Accounts SET Foyer = $f WHERE Id = $c;", ("$f", foyer), ("$c", c));
        }

        // ─── Le score ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_reglages_du_score_sont_au_panel_et_branches()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal(25, s.Entier("suspects.points_empreinte_vue"));
            Assert.Equal(60, s.Entier("suspects.seuil_rouge"));
            Assert.Equal(30, s.Entier(ReglagesSuspects.FenetreJours));
            Assert.True(s.Booleen(ReglagesSuspects.AlerteRouge));
            Assert.True(s.Booleen(ReglagesSuspects.CommunSeulementProches));
            Assert.All(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly).Where(r => r.Cle.StartsWith("suspects.")),
                r => Assert.True(r.Branche, r.Cle));
        }

        [Fact]
        public void Couleurs_vert_orange_rouge_aux_seuils()
        {
            var r = new ReglesSuspects();
            Assert.Equal(ServiceSuspects.Vert, ServiceSuspects.Couleur(29, r));
            Assert.Equal(ServiceSuspects.Orange, ServiceSuspects.Couleur(30, r));
            Assert.Equal(ServiceSuspects.Orange, ServiceSuspects.Couleur(59, r));
            Assert.Equal(ServiceSuspects.Rouge, ServiceSuspects.Couleur(60, r));
            Assert.Equal(ServiceSuspects.Rouge, ServiceSuspects.Couleur(50, r with { SeuilRouge = 50 }));
        }

        /// <summary>
        /// La preuve de la fiche : un cas fabriqué (deux comptes d'une même personne) passe au rouge, avec ses logs, et le
        /// staff reçoit une alerte, une seule tant qu'il reste rouge.
        /// </summary>
        [Fact]
        public void Cas_fabrique_badge_rouge_logs_et_une_seule_alerte()
        {
            long lina = Compte("lina"), zorko = Compte("zorko"), passant = Compte("passant");
            Appareil(lina, "empreinte-pc-1", "K7Q2-9XMB-3HTD");
            Appareil(zorko, "empreinte-pc-1", "K7Q2-9XMB-3HTD");
            var t = _maintenant.AddHours(-5);
            for (int i = 0; i < 4; i++) Connexion(i % 2 == 0 ? lina : zorko, IpMaison, t.AddMinutes(10 * i)); // 3 relais
            Connexion(zorko, "", t.AddMinutes(45), reussie: false, motif: Astresang.Server.Securite.Monocompte.ServiceMonocompte.MotifPc);
            _journal.Write("monocompte.refus", zorko, details: new { motif = "monocompte-pc", autre = lina, ip = IpMaison, code = "K7Q2-9XMB-3HTD", applique = true });
            _journal.Write("fight.started", lina, 11, new { fightId = 1234, mapId = 1 });
            _journal.Write("fight.started", zorko, 22, new { fightId = 1234, mapId = 1 });
            _journal.Write("echange.fait", lina, 11, new { autre = zorko, autrePerso = 22, objetsA = 3, kamasA = 0, objetsB = 0, kamasB = 1_000_000 });
            // Un inconnu croisé en combat et en échange : rien, il n'est pas proche.
            _journal.Write("fight.started", passant, 33, new { fightId = 1234, mapId = 1 });
            _journal.Write("echange.fait", passant, 33, new { autre = zorko, autrePerso = 22 });

            var s = _s.Calculer(zorko);
            Assert.Equal(ServiceSuspects.Rouge, s.Couleur);
            Assert.Equal(25 + 10 + 15 + 30 + 5 + 10, s.Score);
            Assert.Equal(new[] { "empreinte", "ip", "alternees", "deuxieme_compte", "commun", "echanges" }, s.Preuves.Select(p => p.Critere));
            Assert.Contains("lina-pseudo", s.Preuves.First(p => p.Critere == "empreinte").Texte);
            Assert.Contains("3 relais", s.Preuves.First(p => p.Critere == "alternees").Texte);
            Assert.DoesNotContain(passant, s.Preuves.SelectMany(p => p.Comptes));
            Assert.Equal(0, _s.Calculer(passant).Score);

            var alertees = _s.Verifier();
            Assert.Equal(new[] { lina, zorko }, alertees.Select(a => a.Compte).OrderBy(x => x));
            Assert.Equal(2, _alertes.Count);
            Assert.Contains("rouge", _alertes.Single(a => a.Compte == zorko).Texte);
            Assert.Contains("95 points", _alertes.Single(a => a.Compte == zorko).Texte);
            Assert.Empty(_s.Verifier());   // toujours rouge : pas de deuxième alerte
            Assert.Equal(2, _alertes.Count);
            Assert.Equal("rouge", _m.DerniereCouleur(zorko));

            var liste = _s.Liste();
            Assert.Equal(zorko, liste[0].Compte);
            Assert.DoesNotContain(liste, x => x.Compte == passant);
        }

        [Fact]
        public void Redescendu_puis_remonte_au_rouge_nouvelle_alerte()
        {
            long a = Compte("aa"), b = Compte("bb");
            Appareil(a, "pc-x");
            Appareil(b, "pc-x");
            Connexion(a, "", _maintenant.AddHours(-1), reussie: false, motif: "monocompte-pc");
            Connexion(a, IpVpn, _maintenant.AddHours(-2));
            Assert.Equal(25 + 30 + 10, _s.Calculer(a).Score);
            Assert.Single(_s.Verifier());
            Sql("UPDATE Accounts SET VpnAutorise = 1 WHERE Id = $c;", ("$c", a)); // 55 : orange
            Assert.Equal(ServiceSuspects.Orange, _s.Calculer(a).Couleur);
            Assert.Empty(_s.Verifier());
            Assert.Equal("orange", _m.DerniereCouleur(a));
            Sql("UPDATE Accounts SET VpnAutorise = 0 WHERE Id = $c;", ("$c", a));
            Assert.Single(_s.Verifier());
            Assert.Equal(2, _alertes.Count);
        }

        [Fact]
        public void Foyer_declare_IP_mobile_et_IP_locale_ne_comptent_pas_pour_l_IP()
        {
            long a = Compte("frere"), b = Compte("soeur"), c = Compte("mobile1"), d = Compte("mobile2"), e = Compte("lan1"), f = Compte("lan2");
            Foyer(7, a, b);
            var t = _maintenant.AddHours(-3);
            for (int i = 0; i < 6; i++) Connexion(i % 2 == 0 ? a : b, IpMaison, t.AddMinutes(5 * i));
            Connexion(c, IpMobile, t);
            Connexion(d, IpMobile, t.AddMinutes(1));
            Connexion(e, "192.168.1.14", t);
            Connexion(f, "192.168.1.14", t.AddMinutes(1));
            Connexion(e, "::ffff:127.0.0.1", t);
            Connexion(f, "::ffff:127.0.0.1", t.AddMinutes(1));
            foreach (long x in new[] { a, b, c, d, e, f }) Assert.Equal(0, _s.Calculer(x).Score);
            Assert.Empty(_s.Liste());
        }

        [Fact]
        public void VPN_compte_sauf_la_case_VPN_autorise()
        {
            long a = Compte("voyageur");
            Connexion(a, IpVpn, _maintenant.AddHours(-1));
            Connexion(a, "", _maintenant.AddHours(-1), reussie: false, motif: "vpn");
            var s = _s.Calculer(a);
            Assert.Equal(10, s.Score);
            Assert.Contains("2 connexion(s)", s.Preuves.Single().Texte);
            Assert.Contains(_s.Liste(), x => x.Compte == a);
            Sql("UPDATE Accounts SET VpnAutorise = 1 WHERE Id = $c;", ("$c", a));
            Assert.Equal(0, _s.Calculer(a).Score);
        }

        [Fact]
        public void Le_compte_joueur_et_le_compte_staff_ne_se_comptent_pas()
        {
            long joueur = Compte("modo"), staff = Compte("modo-staff");
            Sql("UPDATE Accounts SET CompteJoueur = $j WHERE Id = $s;", ("$j", joueur), ("$s", staff));
            Appareil(joueur, "pc-modo");
            Appareil(staff, "pc-modo");
            Connexion(joueur, IpMaison, _maintenant.AddHours(-1));
            Connexion(staff, IpMaison, _maintenant.AddMinutes(-50));
            Assert.Equal(0, _s.Calculer(joueur).Score);
            Assert.Equal(0, _s.Calculer(staff).Score);
        }

        [Fact]
        public void Les_vieilles_traces_hors_de_la_fenetre_ne_comptent_plus()
        {
            long a = Compte("ancien1"), b = Compte("ancien2");
            Connexion(a, IpMaison, _maintenant.AddDays(-40));
            Connexion(b, IpMaison, _maintenant.AddDays(-40));
            Assert.Equal(0, _s.Calculer(a).Score);
        }

        [Fact]
        public void Les_comptes_de_test_ont_leur_score_mais_pas_d_alerte()
        {
            long a = Compte("test1"), b = Compte("test2");
            Sql("UPDATE Accounts SET CompteTest = 1 WHERE Id IN ($a, $b);", ("$a", a), ("$b", b));
            Appareil(a, "pc-t");
            Appareil(b, "pc-t");
            Connexion(a, "", _maintenant.AddHours(-1), reussie: false, motif: "monocompte-pc");
            Connexion(b, "", _maintenant.AddHours(-1), reussie: false, motif: "monocompte-pc");
            Connexion(a, IpVpn, _maintenant.AddHours(-1));
            Assert.Equal(ServiceSuspects.Rouge, _s.Calculer(a).Couleur);
            Assert.Empty(_s.Verifier());
            Assert.Empty(_alertes);
        }

        // ─── Adresses proches [RF.12] ───────────────────────────────────────────────────────

        [Fact]
        public void Les_adresses_qui_se_ressemblent_sont_signalees()
        {
            long a = Compte("jean1", "jean.dupont@example.com", "jeandupont@example.com");
            long b = Compte("jean2", "jeandupont@example.com", "jeandupont@example.com");
            Compte("autre", "autre@example.com", "autre@example.com");
            var g = Assert.Single(_m.EmailsProches());
            Assert.Equal(new[] { a, b }, g.Comptes.Select(x => x.Compte));
            Assert.Contains(g.Comptes, x => x.Email == "jean.dupont@example.com");
        }

        // ─── Les comptes liés, étendus ──────────────────────────────────────────────────────

        [Fact]
        public void Meme_PC_par_le_code_d_appareil_meme_si_l_empreinte_a_change()
        {
            long a = Compte("piece1"), b = Compte("piece2");
            Appareil(a, "empreinte-avant", "ABCD-EFGH-JKLM");
            Appareil(b, "empreinte-apres", "ABCD-EFGH-JKLM");
            Assert.True(ComptesLies.Lies(_b.Magasin.Conexion, a, b, mobile: Mobile));
            var l = Assert.Single(ComptesLies.Proposer(_b.Magasin.Conexion, a, mobile: Mobile));
            Assert.True(l.A(ComptesLies.GenrePc));
            Assert.True(l.Coche);
            Assert.Equal(25, _s.Calculer(a).Score);
        }

        [Fact]
        public void IP_mobile_ou_locale_seule_ne_lie_pas_IP_publique_lie()
        {
            long a = Compte("m1"), b = Compte("m2"), c = Compte("m3");
            Connexion(a, IpMobile, _maintenant.AddHours(-1));
            Connexion(b, IpMobile, _maintenant.AddHours(-1));
            Connexion(a, "10.0.0.5", _maintenant.AddHours(-1));
            Connexion(b, "10.0.0.5", _maintenant.AddHours(-1));
            Assert.False(ComptesLies.Lies(_b.Magasin.Conexion, a, b, mobile: Mobile));
            Connexion(a, IpAutre, _maintenant.AddHours(-1));
            Connexion(c, IpAutre, _maintenant.AddHours(-1));
            Assert.True(ComptesLies.Lies(_b.Magasin.Conexion, a, c, mobile: Mobile));
            Assert.Equal("même IP (hors 4G)", ComptesLies.Proposer(_b.Magasin.Conexion, a, mobile: Mobile).Single().Raison);
        }

        [Fact]
        public void Le_foyer_declare_est_propose_mais_decoche()
        {
            long a = Compte("f1"), b = Compte("f2"), c = Compte("f3");
            Foyer(3, a, b);
            Appareil(a, "pc-f");
            Appareil(c, "pc-f");
            var l = ComptesLies.Proposer(_b.Magasin.Conexion, a, mobile: Mobile);
            Assert.Equal(new[] { c, b }, l.Select(x => x.Compte)); // le même PC d'abord
            Assert.False(l.Single(x => x.Compte == b).Coche);
            Assert.True(l.Single(x => x.Compte == b).Foyer);
            Assert.True(l.Single(x => x.Compte == c).Coche);
        }

        [Fact]
        public void Echanges_et_combats_s_ajoutent_aux_raisons_d_un_compte_proche_jamais_seuls()
        {
            long a = Compte("e1"), b = Compte("e2"), inconnu = Compte("e3");
            Connexion(a, IpAutre, _maintenant.AddHours(-2));
            Connexion(b, IpAutre, _maintenant.AddHours(-2));
            _journal.Write("echange.fait", a, 1, new { autre = b });
            _journal.Write("echange.fait", a, 1, new { autre = inconnu });
            _journal.Write("groupe.rejoint", b, 2, new { groupe = 9, chef = 1, chefCompte = a });
            ServiceSuspects.Brancher(_s);
            try
            {
                var l = ComptesLies.Proposer(_b.Magasin.Conexion, a, mobile: Mobile);
                var lie = Assert.Single(l);
                Assert.Equal(b, lie.Compte);
                Assert.Equal(new[] { "ip", "echanges", "combats" }, lie.Raisons.Select(r => r.Genre));
                Assert.Equal("même IP (hors 4G), échanges, combats en commun", lie.Raison);
            }
            finally { ServiceSuspects.Brancher(null); }
        }

        /// <summary>
        /// La preuve de la fiche : l'alerte « compte lié » rejouée. Un membre du staff donne à un compte qui joue sur son
        /// PC (même code d'appareil, empreinte différente : ce que DP-07 ne voyait pas) : l'alerte part. Avec seulement une
        /// IP de 4G en commun : rien.
        /// </summary>
        [Fact]
        public void Alerte_compte_lie_rejouee_avec_les_liens_etendus()
        {
            long staff = Compte("mj"), complice = Compte("complice"), inconnu = Compte("inconnu4g");
            Appareil(staff, "empreinte-mj", "ZZZZ-YYYY-XXXX");
            Appareil(complice, "empreinte-mj-2", "ZZZZ-YYYY-XXXX");
            Connexion(staff, IpMobile, _maintenant.AddHours(-1));
            Connexion(inconnu, IpMobile, _maintenant.AddHours(-1));
            var regles = new ReglesAlertes(1_000_000, 100, -1);
            Func<long, long, bool> lies = (x, y) => ComptesLies.Lies(_b.Magasin.Conexion, x, y, mobile: Mobile);

            Assert.False(_b.Magasin.ComptesLies(staff, complice)); // l'ancienne règle ne le voyait pas
            Assert.Equal("don à un compte lié",
                AlertesStaff.Motif(new DonStaff(staff, "mj", complice, "complice", 1, 0, 0, "jeu"), regles, _ => false, lies));
            Assert.Null(AlertesStaff.Motif(new DonStaff(staff, "mj", inconnu, "inconnu4g", 1, 0, 0, "jeu"), regles, _ => false, lies));
        }

        /// <summary>
        /// DP-26-01, la vraie IP : ce que la couche réseau donne (terminal TLS, <c>IpReelle</c>, ou le site par
        /// <c>X-Astresang-Ip</c>) passe par la vraie connexion du service des comptes jusqu'à l'historique, et le score la lit
        /// sous sa forme normale : « ::ffff:198.51.100.20 » (socket double pile) et « 198.51.100.20 » sont la même IP.
        /// Sur le PC de développement, le launcher arrive en 127.0.0.1 : rien ne compte.
        /// </summary>
        [Fact]
        public void Vraie_IP_de_la_connexion_jusqu_au_score_sous_sa_forme_normale()
        {
            _b.Maintenant = _maintenant.AddMinutes(-30);
            long a = _b.Actif("vraieip1", "vraieip1@example.com");
            long b = _b.Actif("vraieip2", "vraieip2@example.com");
            _b.Entrer(a, "vraieip1", client: _b.Pc("pc-a", "::ffff:" + IpMaison));
            _b.Maintenant = _b.Maintenant.AddMinutes(5);
            _b.Entrer(b, "vraieip2", client: _b.Pc("pc-b", IpMaison));

            var notees = _m.Connexions(a, _maintenant.AddDays(-1)).Where(x => x.Reussie).Select(x => x.Ip).Distinct().ToList();
            Assert.Equal(new[] { IpMaison }, notees);
            Assert.True(ComptesLies.Lies(_b.Magasin.Conexion, a, b, mobile: Mobile));
            var s = _s.Calculer(a);
            Assert.Contains(s.Preuves, p => p.Critere == ServiceSuspects.CritereIp && p.Comptes.Contains(b));
        }

        [Fact]
        public void Sur_le_PC_de_developpement_le_launcher_en_boucle_locale_ne_compte_pas()
        {
            _b.Maintenant = _maintenant.AddMinutes(-30);
            long a = _b.Actif("local1", "local1@example.com");
            long b = _b.Actif("local2", "local2@example.com");
            _b.Entrer(a, "local1", client: _b.Pc("pc-dev", "127.0.0.1"));
            _b.Entrer(b, "local2", client: _b.Pc("pc-dev-2", "::1"));
            Assert.False(ComptesLies.Lies(_b.Magasin.Conexion, a, b, mobile: Mobile));
            Assert.DoesNotContain(_s.Calculer(a).Preuves, p => p.Critere == ServiceSuspects.CritereIp);
        }

        /// <summary>Les routes du panel, par la vraie API d'administration : liste, détail (PC, IP, comptes liés), droits, calcul.</summary>
        [Fact]
        public async Task Les_routes_du_panel_donnent_la_liste_le_detail_et_refont_le_calcul()
        {
            long lina = Compte("rlina"), zorko = Compte("rzorko");
            Appareil(lina, "empreinte-r", "RRRR-SSSS-TTTT");
            Appareil(zorko, "empreinte-r", "RRRR-SSSS-TTTT");
            Connexion(zorko, "", _maintenant.AddHours(-1), reussie: false, motif: "monocompte-pc");
            Connexion(zorko, IpVpn, _maintenant.AddHours(-1));
            Connexion(lina, IpVpn, _maintenant.AddHours(-1));
            var api = new ApiAdmin(() => "cle", new ComptesAvecDroits(), new ActionsFausses(), () => _b.Service, null);
            Task<ReponseAdmin> Appel(string methode, string route, string? jeton)
                => api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", "cle", jeton, ""));
            ServiceSuspects.Brancher(_s);
            try
            {
                Assert.Equal(401, (await Appel("GET", "suspects", "inconnu")).Code);
                var liste = await Appel("GET", "suspects", "modo");
                Assert.Equal(200, liste.Code);
                var l = JsonDocument.Parse(liste.Json).RootElement;
                var premier = l.GetProperty("comptes")[0];
                Assert.Equal(zorko, premier.GetProperty("compte").GetInt64());
                Assert.Equal("rouge", premier.GetProperty("couleur").GetString());
                Assert.Equal(60, l.GetProperty("seuils").GetProperty("rouge").GetInt32());

                var detail = await Appel("GET", $"suspects/{zorko}", "modo");
                Assert.Equal(200, detail.Code);
                var d = JsonDocument.Parse(detail.Json).RootElement;
                Assert.Equal("RRRR-SSSS-TTTT", d.GetProperty("pcs")[0].GetProperty("code").GetString());
                Assert.Equal(1, d.GetProperty("pcs")[0].GetProperty("autresComptes").GetInt32());
                Assert.Equal(IpVpn, d.GetProperty("ips")[0].GetProperty("ip").GetString());
                Assert.Equal(lina, d.GetProperty("lies")[0].GetProperty("compte").GetInt64());
                Assert.True(d.GetProperty("lies")[0].GetProperty("coche").GetBoolean());
                Assert.Equal(404, (await Appel("GET", "suspects/987654", "modo")).Code);

                var v = await Appel("POST", "suspects/verifier", "modo");
                Assert.Equal(200, v.Code);
                Assert.Contains(zorko, JsonDocument.Parse(v.Json).RootElement.GetProperty("alertes").EnumerateArray().Select(x => x.GetProperty("compte").GetInt64()));
                Assert.Contains(_alertes, a => a.Compte == zorko);
            }
            finally { ServiceSuspects.Brancher(null); }
        }

        [Fact]
        public void IP_muette_locales_privees_mobiles()
        {
            foreach (string ip in new[] { "", "pas une ip", "127.0.0.1", "::1", "::ffff:127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.0.1",
                                          "169.254.1.1", "fe80::1", "fd00::1", IpMobile })
                Assert.True(ComptesLies.IpMuette(ip, Mobile), ip);
            foreach (string ip in new[] { IpMaison, "2a01:cb00::1", "::ffff:198.51.100.20", "172.32.0.1" })
                Assert.False(ComptesLies.IpMuette(ip, Mobile), ip);
        }
    }
}

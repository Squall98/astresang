using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Appareil;
using Astresang.Launcher.Reseau;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Appareils;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Securite.ListesIp;
using Astresang.Server.Securite.Monocompte;
using Astresang.Tests.Comptes;
using Astresang.Tests.Launcher;
using Xunit;
using Ban = Astresang.Server.Admin.SanctionsDuJeu.Bannissement;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Les règles du monocompte seules (étape DL-13) [RF.11, S1.3, S1.4] : 1 par PC, 1 par IP, exceptions, profil
    /// développement, phrases avec le code d'appareil. Le registre des lancements n'est pas touché ici.
    /// </summary>
    public sealed class MonocompteReglesTests
    {
        private const string PcA = "empreinte-pc-a", PcB = "empreinte-pc-b";
        private const string Ip = "198.51.100.7", AutreIp = "198.51.100.8", IpMobile = "37.160.0.9";
        private const string Code = "K7Q2-9XMB-3HTD";

        private sealed class Essai
        {
            public ReglesMonocompte Regles = new() { ParPc = true, ParIp = true };
            public bool Applique = true;
            public readonly List<(string Quoi, long Compte)> Journal = new();
            public readonly List<string> Alertes = new();
            public readonly Dictionary<long, ProfilMonocompte> Profils = new();
            public DateTime Maintenant = new(2026, 11, 20, 1, 0, 0, DateTimeKind.Utc);
            public readonly ServiceMonocompte S;

            public Essai() => S = new ServiceMonocompte(() => Regles, () => Applique, ip => ip == IpMobile, () => Maintenant,
                (t, _) => Alertes.Add(t), (q, c, _) => Journal.Add((q, c)));

            public ProfilMonocompte P(long id, int role = Roles.Jugador, bool multi = false, bool test = false, long? foyer = null)
                => Profils[id] = new ProfilMonocompte(id, role, multi, test, foyer);

            public VerdictMonocompte Juger(long arrivant, string ip, string pc, params EnJeu[] enJeu)
                => S.Juger(Profils.TryGetValue(arrivant, out var p) ? p : P(arrivant), ip, pc, Code, "fr", enJeu,
                           id => Profils.TryGetValue(id, out var x) ? x : null);
        }

        [Fact]
        public void Les_reglages_sont_au_panel_eteints_au_depart_sauf_le_VPN()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.False(s.Booleen(ReglagesMonocompte.ParPc));
            Assert.False(s.Booleen(ReglagesMonocompte.ParIp));
            Assert.False(s.Booleen(ReglagesMonocompte.FoyerMemePc));
            Assert.True(s.Booleen(ReglagesMonocompte.VpnRefuse));
            Assert.True(s.Booleen(ReglagesMonocompte.Alertes));
            Assert.Equal(60, s.Entier(ReglagesMonocompte.AlerteRepetitionMinutes));
            Assert.True(s.Changer(ReglagesMonocompte.ParPc, "true", "test").Ok);
            Assert.True(s.Booleen(ReglagesMonocompte.ParPc));
        }

        [Fact]
        public void Reglages_eteints_rien_n_est_refuse()
        {
            var e = new Essai { Regles = new ReglesMonocompte() };
            Assert.True(e.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA)).Permis);
            Assert.Empty(e.Journal);
        }

        [Fact]
        public void Deuxieme_compte_sur_le_meme_PC_refuse_avec_le_code_d_appareil()
        {
            var e = new Essai { Regles = new ReglesMonocompte { ParPc = true } };
            var v = e.Juger(2, AutreIp, PcA, new EnJeu(1, Ip, PcA));
            Assert.False(v.Permis);
            Assert.Equal(ServiceMonocompte.MotifPc, v.Motif);
            Assert.Equal(1, v.AutreCompte);
            Assert.Contains(Code, v.Message);
            Assert.Contains("Copier mon code d'appareil", v.Message);
            Assert.Contains(("monocompte.refus", 2L), e.Journal);
            Assert.Single(e.Alertes);
            Assert.Contains(Code, e.Alertes[0]);

            // Le même compte (il relance) n'est pas un deuxième compte ; un autre PC passe.
            Assert.True(e.Juger(1, Ip, PcA, new EnJeu(1, Ip, PcA)).Permis);
            Assert.True(e.Juger(2, Ip, PcB, new EnJeu(1, Ip, PcA)).Permis); // 1 par IP éteint ici
        }

        [Fact]
        public void Sans_code_d_appareil_la_phrase_reste_claire()
        {
            var e = new Essai { Regles = new ReglesMonocompte { ParPc = true } };
            var v = e.S.Juger(e.P(2), Ip, PcA, "", "fr", new[] { new EnJeu(1, Ip, PcA) }, _ => null);
            Assert.False(v.Permis);
            Assert.DoesNotContain("{0}", v.Message);
            Assert.Contains("un seul compte en jeu par PC", v.Message);
        }

        [Fact]
        public void Deuxieme_compte_sur_la_meme_IP_refuse_puis_accepte_avec_un_foyer()
        {
            var e = new Essai();
            var v = e.Juger(2, Ip, PcB, new EnJeu(1, Ip, PcA));
            Assert.False(v.Permis);
            Assert.Equal(ServiceMonocompte.MotifIp, v.Motif);
            Assert.Contains("foyer", v.Message);
            Assert.Contains(Code, v.Message);

            e.P(1, foyer: 7);
            e.P(2, foyer: 7);
            Assert.True(e.Juger(2, Ip, PcB, new EnJeu(1, Ip, PcA)).Permis);

            // Un autre foyer ne compte pas.
            e.P(2, foyer: 8);
            Assert.False(e.Juger(2, Ip, PcB, new EnJeu(1, Ip, PcA)).Permis);
        }

        [Fact]
        public void IPv4_dans_IPv6_est_la_meme_IP()
        {
            var e = new Essai();
            Assert.Equal(ServiceMonocompte.MotifIp, e.Juger(2, "::ffff:" + Ip, PcB, new EnJeu(1, Ip, PcA)).Motif);
        }

        [Fact]
        public void Une_IP_d_operateur_mobile_n_est_jamais_bloquante()
        {
            var e = new Essai();
            Assert.True(e.Juger(2, IpMobile, PcB, new EnJeu(1, IpMobile, PcA)).Permis);
            // Le PC, lui, reste compté même en 4G.
            Assert.Equal(ServiceMonocompte.MotifPc, e.Juger(2, IpMobile, PcA, new EnJeu(1, IpMobile, PcA)).Motif);
        }

        [Fact]
        public void Le_foyer_ne_couvre_pas_le_meme_PC_sauf_si_le_reglage_le_dit()
        {
            var e = new Essai();
            e.P(1, foyer: 3);
            e.P(2, foyer: 3);
            Assert.Equal(ServiceMonocompte.MotifPc, e.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA)).Motif);
            e.Regles = e.Regles with { FoyerMemePc = true };
            Assert.True(e.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA)).Permis);
        }

        [Theory]
        [InlineData("multi")]
        [InlineData("test")]
        [InlineData("staff")]
        public void Multicompte_autorise_compte_de_test_et_staff_passent_d_un_cote_ou_de_l_autre(string genre)
        {
            ProfilMonocompte Exempte(Essai e, long id) => genre switch
            {
                "multi" => e.P(id, multi: true),
                "test" => e.P(id, test: true),
                _ => e.P(id, role: Roles.Moderador),
            };

            var arrive = new Essai();
            Exempte(arrive, 2);
            Assert.True(arrive.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA)).Permis);

            var deja = new Essai();
            Exempte(deja, 1);
            Assert.True(deja.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA)).Permis);
        }

        [Fact]
        public void Profil_developpement_rien_ne_bloque_et_le_journal_dit_aurait_refuse()
        {
            var e = new Essai { Applique = false };
            var v = e.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA));
            Assert.True(v.Permis);
            Assert.True(v.CoupeEnDeveloppement);
            Assert.Equal(ServiceMonocompte.MotifPc, v.Motif);
            Assert.Contains(("monocompte.aurait_refuse", 2L), e.Journal);
            Assert.DoesNotContain(e.Journal, j => j.Quoi == "monocompte.refus");
            Assert.Empty(e.Alertes);
            Assert.True(e.S.JugerVpn(e.P(3), Ip, true, Code, "fr").Permis);
        }

        [Fact]
        public void Le_profil_et_le_fichier_local_decident()
        {
            Assert.True(MonocompteLocal.Applique(Profil.Production, null));
            Assert.True(MonocompteLocal.Applique(Profil.Production, "{\"developpement\":\"couper\"}"));
            Assert.False(MonocompteLocal.Applique(Profil.Developpement, null));
            Assert.False(MonocompteLocal.Applique(Profil.Developpement, "{\"developpement\":\"couper\"}"));
            Assert.False(MonocompteLocal.Applique(Profil.Developpement, "{ abîmé"));
            Assert.True(MonocompteLocal.Applique(Profil.Developpement, "{\"developpement\":\"Appliquer\"}"));
        }

        [Fact]
        public void VPN_refuse_au_ticket_sauf_la_case_du_compte()
        {
            var e = new Essai();
            var v = e.S.JugerVpn(e.P(1), Ip, true, Code, "fr");
            Assert.False(v.Permis);
            Assert.Equal(ServiceMonocompte.MotifVpn, v.Motif);
            Assert.True(e.S.JugerVpn(e.P(1), Ip, false, Code, "fr").Permis);
            Assert.True(e.S.JugerVpn(new ProfilMonocompte(1, Vpn: true), Ip, true, Code, "fr").Permis);
            e.Regles = e.Regles with { VpnRefuse = false };
            Assert.True(e.S.JugerVpn(e.P(1), Ip, true, Code, "fr").Permis);
        }

        [Fact]
        public void Une_meme_alerte_n_est_redite_qu_apres_le_delai()
        {
            var e = new Essai();
            for (int i = 0; i < 3; i++) Assert.False(e.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA)).Permis);
            Assert.Single(e.Alertes);
            Assert.Equal(3, e.Journal.Count(j => j.Quoi == "monocompte.refus"));
            e.Maintenant = e.Maintenant.AddMinutes(61);
            e.Juger(2, Ip, PcA, new EnJeu(1, Ip, PcA));
            Assert.Equal(2, e.Alertes.Count);
        }

        [Fact]
        public void Le_fichier_de_textes_a_toutes_les_cles_en_francais()
        {
            string chemin = Paths.Resolve(TextesMonocompte.Fichier);
            Assert.True(File.Exists(chemin), chemin);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (string cle in TextesMonocompte.Cles)
                Assert.True(fr.TryGetProperty(cle, out _), "Clé absente du fichier : " + cle);
            Assert.Contains(Code, TextesMonocompte.Get("en", TextesMonocompte.JoueurPc, Code));
            Assert.Contains("device code", TextesMonocompte.Get("en", TextesMonocompte.JoueurPc, Code));
        }
    }

    /// <summary>Le monocompte jugé dans le verrou du registre : deux tickets en même temps depuis un PC, un seul passe.</summary>
    // Dans « Secrets », avec les tests du launcher : cette classe vide ClientLaunchRegistry, un registre du
    // processus. Dans une collection à part, elle effaçait leurs tickets en plein test (D1b-130).
    [Collection("Secrets")]
    public sealed class MonocompteRegistreTests : IDisposable
    {
        public MonocompteRegistreTests() => ClientLaunchRegistry.ForgetEverything();
        public void Dispose() => ClientLaunchRegistry.ForgetEverything();

        private static Func<IReadOnlyList<ClientLaunchRegistry.Launch>, Exception?> MemePc(string pc, long compte)
            => enJeu => enJeu.Any(l => l.AccountId != compte && l.Appareil == pc)
                ? new MonocompteRefuse(new VerdictMonocompte(false, ServiceMonocompte.MotifPc)) : null;

        [Fact]
        public void Le_controle_voit_les_lancements_vivants_et_garde_le_PC()
        {
            var a = ClientLaunchRegistry.RegisterTicket(72_001, "dl13a000000000000001", "fr", "10.0.0.1", TimeSpan.FromSeconds(60), "pc-x", MemePc("pc-x", 72_001));
            Assert.Equal("pc-x", a.Appareil);
            Assert.Throws<MonocompteRefuse>(() =>
                ClientLaunchRegistry.RegisterTicket(72_002, "dl13b000000000000002", "fr", "10.0.0.1", TimeSpan.FromSeconds(60), "pc-x", MemePc("pc-x", 72_002)));
            Assert.True(ClientLaunchRegistry.IsActive(72_001));   // le premier reste
            Assert.False(ClientLaunchRegistry.IsActive(72_002));

            // Le premier a quitté le jeu (« fin ») : le second passe.
            ClientLaunchRegistry.RemoveByAccount(72_001);
            ClientLaunchRegistry.RegisterTicket(72_002, "dl13b000000000000003", "fr", "10.0.0.1", TimeSpan.FromSeconds(60), "pc-x", MemePc("pc-x", 72_002));
        }

        [Fact]
        public void Un_ticket_perime_sans_avoir_servi_ne_tient_plus_le_PC()
        {
            ClientLaunchRegistry.RegisterTicket(72_011, "dl13p000000000000001", "fr", "10.0.0.1", TimeSpan.FromSeconds(-1), "pc-y", null);
            ClientLaunchRegistry.RegisterTicket(72_012, "dl13p000000000000002", "fr", "10.0.0.1", TimeSpan.FromSeconds(60), "pc-y", MemePc("pc-y", 72_012));
        }

        [Fact]
        public void Deux_tickets_en_meme_temps_depuis_le_meme_PC_un_seul_passe()
        {
            int passes = 0, refuses = 0;
            Parallel.For(0, 16, i =>
            {
                long compte = 72_100 + i;
                try
                {
                    ClientLaunchRegistry.RegisterTicket(compte, $"dl13c{i:D16}", "fr", "10.0.0." + (i + 1), TimeSpan.FromSeconds(60), "pc-z", MemePc("pc-z", compte));
                    System.Threading.Interlocked.Increment(ref passes);
                }
                catch (MonocompteRefuse) { System.Threading.Interlocked.Increment(ref refuses); }
            });
            Assert.Equal(1, passes);
            Assert.Equal(15, refuses);
        }
    }

    /// <summary>
    /// La preuve de DL-13 par la porte du launcher (<c>/api/lanceur/ticket</c>), avec une empreinte calculée
    /// par le launcher à partir d'un matériel de référence : le deuxième compte sur ce PC est refusé ; sur un
    /// deuxième PC derrière la même connexion, refusé par « 1 par IP » puis accepté quand le staff déclare le foyer avec les
    /// deux codes d'appareil ; en profil développement, rien ne bloque. Les bannis (compte et PC, table de DP-21b) restent refusés.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class MonocompteLauncherTests : IDisposable
    {
        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private readonly Func<DateTime>? _horlogeAvant = ClientLaunchRegistry.HorlogeDeTest.Value;
        private ReglesMonocompte _regles = new() { ParPc = true, ParIp = true };
        private bool _applique = true;
        private readonly List<string> _journal = new();
        private readonly Xunit.Abstractions.ITestOutputHelper _sortie;

        public MonocompteLauncherTests(Xunit.Abstractions.ITestOutputHelper sortie)
        {
            _sortie = sortie;
            ServiceComptes.Actuel = _b.Service;
            ClientLaunchRegistry.HorlogeDeTest.Value = () => _b.Maintenant;
            _b.Service.Monocompte = new ServiceMonocompte(() => _regles, () => _applique, _ => false, () => _b.Maintenant,
                (_, _) => { }, (q, _, _) => _journal.Add(q));
        }

        public void Dispose()
        {
            ServiceComptes.Actuel = _avant;
            ClientLaunchRegistry.HorlogeDeTest.Value = _horlogeAvant;
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
        }

        private static readonly ReglagesAppareil ReglagesEmpreinte =
            ReglagesAppareil.Charger(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

        private static string PcDeReference() => Appareil(EmpreinteAppareilTests.Portable("-reference"));

        private static string Appareil(MaterielLu m)
            => new EmpreinteAppareil(new SourceFixe(m), ReglagesEmpreinte).Calculer(new PreferencesEnMemoire())!.Appareil;

        private static string CodeDe(string appareil) => EmpreinteMaterielle.Lire(appareil)!.Code;

        private (int Code, JsonElement Corps) Api(string route, object corps, string? ip = null)
        {
            var r = ControlApi.Responder(LauncherApi.Prefixe + route, "POST", JsonSerializer.Serialize(corps), null, ip ?? _b.Ip);
            Assert.NotNull(r);
            return (r!.Value.Codigo, JsonDocument.Parse(r.Value.Json).RootElement.Clone());
        }

        private (int Code, JsonElement Corps) Ticket(string jeton, string appareil)
            => Api("ticket", new { jeton, appareil, idioma = "fr" });

        [Fact]
        public void Deuxieme_compte_sur_ce_PC_refuse_puis_accepte_avec_un_foyer()
        {
            string legion = PcDeReference();
            string deuxiemePc = Appareil(EmpreinteAppareilTests.Portable("-deuxieme-pc"));
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            string jetonA = LauncherTests.EntrerLauncher(_b, a, appareil: legion);
            string jetonB = LauncherTests.EntrerLauncher(_b, b, "mael", legion);

            // A entre en jeu ; B, sur le même PC, est refusé ; A reste.
            Assert.Equal(200, Ticket(jetonA, legion).Code);
            var (code, corps) = Ticket(jetonB, legion);
            Assert.Equal(409, code);
            _sortie.WriteLine($"Code d'appareil calculé par le launcher : {CodeDe(legion)}");
            _sortie.WriteLine($"2e compte, même PC : HTTP {code} {corps}");
            Assert.Equal("monocompte-pc", corps.GetProperty("code").GetString());
            Assert.Equal(CodeDe(legion), corps.GetProperty("codeAppareil").GetString());
            Assert.Contains(CodeDe(legion), corps.GetProperty("message").GetString());
            Assert.True(ClientLaunchRegistry.IsActive(a));
            Assert.Contains("monocompte.refus", _journal);
            Assert.Contains(_b.Magasin.Connexions(b, 5), c => !c.Reussie && c.Motif == "monocompte-pc");

            // B prend un deuxième PC, derrière la même connexion : « 1 par IP » le refuse, avec le code de SON PC.
            string jetonB2 = LauncherTests.EntrerLauncher(_b, b, "mael", deuxiemePc);
            (code, corps) = Ticket(jetonB2, deuxiemePc);
            Assert.Equal(409, code);
            _sortie.WriteLine($"2e compte, 2e PC, même connexion : HTTP {code} {corps}");
            Assert.Equal("monocompte-ip", corps.GetProperty("code").GetString());
            Assert.Equal(CodeDe(deuxiemePc), corps.GetProperty("codeAppareil").GetString());

            // Le staff déclare le foyer avec les deux codes d'appareil que les joueurs lui ont copiés : B entre.
            var foyer = _b.Service.DeclarerFoyer(new[] { CodeDe(legion), CodeDe(deuxiemePc).ToLowerInvariant() }, "staff de test");
            Assert.True(foyer.Ok, foyer.Message);
            Assert.Equal(_b.Magasin.ParId(a)!.Foyer, _b.Magasin.ParId(b)!.Foyer);
            var apres = Ticket(jetonB2, deuxiemePc);
            _sortie.WriteLine($"Foyer déclaré ({foyer.Corps}) : 2e compte HTTP {apres.Code}");
            Assert.Equal(200, apres.Code);
            Assert.True(ClientLaunchRegistry.IsActive(a));
            Assert.True(ClientLaunchRegistry.IsActive(b));
        }

        [Fact]
        public void Le_foyer_ne_suffit_pas_sur_le_meme_PC_sauf_reglage()
        {
            string legion = PcDeReference();
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            string jetonA = LauncherTests.EntrerLauncher(_b, a, appareil: legion);
            string jetonB = LauncherTests.EntrerLauncher(_b, b, "mael", legion);
            _b.Service.ChangerFoyer(a, 5);
            _b.Service.ChangerFoyer(b, 5);
            Assert.Equal(200, Ticket(jetonA, legion).Code);
            Assert.Equal("monocompte-pc", Ticket(jetonB, legion).Corps.GetProperty("code").GetString());
            _regles = _regles with { FoyerMemePc = true };
            Assert.Equal(200, Ticket(jetonB, legion).Code);
        }

        [Fact]
        public void Profil_developpement_sans_blocage()
        {
            _applique = MonocompteLocal.Applique(Profil.Developpement, null);
            string legion = PcDeReference();
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            string jetonA = LauncherTests.EntrerLauncher(_b, a, appareil: legion);
            string jetonB = LauncherTests.EntrerLauncher(_b, b, "mael", legion);
            Assert.Equal(200, Ticket(jetonA, legion).Code);
            var b2 = Ticket(jetonB, legion);
            _sortie.WriteLine($"Profil développement, 2e compte même PC : HTTP {b2.Code}, journal : {string.Join(", ", _journal)}");
            Assert.Equal(200, b2.Code);
            Assert.Contains("monocompte.aurait_refuse", _journal);
            Assert.DoesNotContain("monocompte.refus", _journal);

            // VPN aussi : noté, pas bloqué.
            ClientLaunchRegistry.RemoveByAccount(b);
            _b.Ips[_b.Ip] = new InfosIp { Vpn = true };
            Assert.Equal(200, Ticket(jetonB, legion).Code);
        }

        [Fact]
        public void Reglages_eteints_comme_au_depart_deux_comptes_passent()
        {
            _regles = new ReglesMonocompte();
            string legion = PcDeReference();
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            Assert.Equal(200, Ticket(LauncherTests.EntrerLauncher(_b, a, appareil: legion), legion).Code);
            Assert.Equal(200, Ticket(LauncherTests.EntrerLauncher(_b, b, "mael", legion), legion).Code);
            Assert.Empty(_journal.Where(j => j.StartsWith("monocompte.", StringComparison.Ordinal)));
        }

        [Fact]
        public void La_case_multicompte_du_compte_laisse_passer()
        {
            string legion = PcDeReference();
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            string jetonA = LauncherTests.EntrerLauncher(_b, a, appareil: legion);
            string jetonB = LauncherTests.EntrerLauncher(_b, b, "mael", legion);
            Assert.True(_b.Service.ChangerCase(b, "multicompte", true).Ok);
            Assert.Equal(200, Ticket(jetonA, legion).Code);
            Assert.Equal(200, Ticket(jetonB, legion).Code);
        }

        [Fact]
        public void Un_jeton_memorise_depuis_un_VPN_est_refuse_au_ticket_sauf_la_case()
        {
            string pc = Appareil(EmpreinteAppareilTests.Portable("-vpn"));
            long a = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, a, appareil: pc);
            // Le joueur allume son VPN après la connexion : son jeton de 30 jours ne repasse pas par elle.
            _b.Ips[_b.Ip] = new InfosIp { Vpn = true };
            var (code, corps) = Ticket(jeton, pc);
            Assert.Equal(403, code);
            Assert.Equal("vpn", corps.GetProperty("code").GetString());
            Assert.False(ClientLaunchRegistry.IsActive(a));
            Assert.True(_b.Service.ChangerCase(a, "vpn", true).Ok);
            Assert.Equal(200, Ticket(jeton, pc).Code);
        }

        [Fact]
        public void Machine_virtuelle_refusee_au_ticket_quand_le_reglage_le_dit()
        {
            var vm = EmpreinteAppareilTests.Portable("-vm") with { SystemeFabricant = "VMware, Inc.", SystemeModele = "VMware Virtual Platform" };
            string pc = Appareil(vm);
            Assert.True(EmpreinteMaterielle.Lire(pc)!.MachineVirtuelle);
            long a = _b.Actif();
            string jeton = LauncherTests.EntrerLauncher(_b, a, appareil: pc);
            _b.Service.Materiel = new ServiceAppareils(new MagasinAppareils(_b.Magasin.Conexion), _b.Service.HmacAppareils,
                () => new ReglesAppareils { VmRefusee = true }, () => _b.Maintenant, (_, _, _, _) => { }, (_, _) => { }, (_, _, _) => { });
            var (code, corps) = Ticket(jeton, pc);
            Assert.Equal(403, code);
            Assert.Equal("machine-virtuelle", corps.GetProperty("code").GetString());
        }

        [Fact]
        public void Un_PC_banni_refuse_aussi_un_compte_neuf_et_un_compte_banni_est_refuse()
        {
            string legion = PcDeReference();
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            string jetonA = LauncherTests.EntrerLauncher(_b, a, appareil: legion);
            string jetonB = LauncherTests.EntrerLauncher(_b, b, "mael", legion);
            string fichier = Path.Combine(Path.GetTempPath(), $"bans-dl13-{Guid.NewGuid():N}.db");
            try
            {
                var bans = new MagasinBannissements($"Data Source={fichier.Replace('\\', '/')};Pooling=False");
                _b.Service.Bannissements = bans;

                // Le compte A est banni : refusé au ticket (C10 : on bannit aussi le PC).
                bans.Ajouter(new Ban { Genre = GenreBan.Compte, Cible = a.ToString(), Compte = a, Debut = _b.Maintenant.AddMinutes(-1), Motif = "triche" });
                var (code, corps) = Ticket(jetonA, legion);
                Assert.NotEqual(200, code);
                Assert.StartsWith("banni", corps.GetProperty("code").GetString());

                // Son PC est banni : le compte B, propre, est refusé depuis ce PC.
                bans.Ajouter(new Ban { Genre = GenreBan.Pc, Cible = _b.Service.EmpreintePc(legion), Compte = a, Debut = _b.Maintenant.AddMinutes(-1), Site = true, Motif = "triche", NomCible = "Legion" });
                (code, corps) = Ticket(jetonB, legion);
                Assert.NotEqual(200, code);
                Assert.Equal("banni-pc", corps.GetProperty("code").GetString());
            }
            finally
            {
                _b.Service.Bannissements = null;
                foreach (string f in new[] { fichier, fichier + "-wal", fichier + "-shm" })
                    try { File.Delete(f); } catch (IOException) { }
            }
        }

        [Fact]
        public void Le_launcher_dit_le_refus_avec_le_code_de_ce_PC()
        {
            string legion = PcDeReference();
            long a = _b.Actif();
            long b = _b.Actif("mael", "mael@example.com");
            Assert.Equal(200, Ticket(LauncherTests.EntrerLauncher(_b, a, appareil: legion), legion).Code);
            var r = ControlApi.Responder(LauncherApi.Prefixe + "ticket", "POST",
                JsonSerializer.Serialize(new { jeton = LauncherTests.EntrerLauncher(_b, b, "mael", legion), appareil = legion, idioma = "fr" }), null, _b.Ip)!.Value;

            // Ce que le vrai launcher lit de cette réponse, et la phrase qu'il affiche.
            var lue = ReponseLanceur.Lire(true, r.Codigo, r.Json);
            Assert.Equal("monocompte-pc", lue.Motif);
            var textes = Astresang.Launcher.Socle.TextesLanceur.Actuels;
            string phrase = textes.Motif(lue.Motif, null, CodeDe(legion));
            Assert.Contains(CodeDe(legion), phrase);
            Assert.Contains("foyer", phrase);
            Assert.DoesNotContain("⟦", phrase);
            string sansCode = textes.Motif("monocompte-ip", null, "");
            Assert.DoesNotContain("⟦", sansCode);
            Assert.DoesNotContain("{0}", sansCode);
            Assert.Contains("foyer", sansCode);

            // Les autres refus gardent leur phrase.
            Assert.Equal(Astresang.Launcher.Socle.TextesLanceur.Actuels.T("motifs.vpn"), Astresang.Launcher.Socle.TextesLanceur.Actuels.Motif("vpn"));
        }

        [Fact]
        public void Declarer_un_foyer_demande_deux_codes_connus()
        {
            string pc1 = Appareil(EmpreinteAppareilTests.Portable("-f1"));
            long a = _b.Actif();
            LauncherTests.EntrerLauncher(_b, a, appareil: pc1);
            Assert.Equal("foyer-codes", _b.Service.DeclarerFoyer(new[] { CodeDe(pc1), CodeDe(pc1) }, "staff").Motif);
            Assert.Equal("code-inconnu", _b.Service.DeclarerFoyer(new[] { CodeDe(pc1), "ZZZZ-ZZZZ-ZZZZ" }, "staff").Motif);
        }
    }
}

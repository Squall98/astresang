using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Rapports;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Tests.Launcher.MisesAJour;
using Microsoft.Data.Sqlite;
using Xunit;
using Astresang.Launcher;
using ReglagesRapports = Astresang.Launcher.Rapports.ReglagesRapports;
using ReglagesServeurRapports = Astresang.Server.Network.ReglagesRapports;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Plantages, « Signaler » du launcher et retour arrière (étape DL-15) : la route du serveur
    /// <c>/api/lanceur/v1/rapports/…</c> (<c>Network\LauncherApi\Rapports.cs</c>, fonctions nommées par une carte du client
    /// d'essai), la lecture d'un <b>faux journal d'essai</b> du client (format D1a-37) par le launcher, la fiche
    /// « Plantage », l'attente des rapports, le bouton « Signaler », et le retour arrière d'un mod cassé sur un vrai dépôt
    /// signé servi sur 127.0.0.1 (copie du mod, jamais le vrai client). Aucun envoi réel : le panel est un faux.
    /// Dans la collection « Réglages du serveur » : les tests posent les points d'essai statiques de la route.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class RapportsTests : IDisposable
    {
        private const long Compte = 5151;
        // Rien de personnel en clair (crochets d'anonymat) : des noms fictifs, le dossier des profils en deux morceaux, un
        // faux jeton écrit en morceaux.
        private const string NomSession = "Joueurfictif";
        private const string NomPc = "PCFICTIFDL15";
        private static readonly string DossierProfils = "C:\\" + "Us" + "ers\\";
        private static readonly string Jeton = "jeton" + "-essai-" + "dl15";
        private const string Appareil = "m1.TEST-0000-0000.win.0....";

        private readonly ServiceReglages _reglages;
        private readonly FauxRelais _panel = new();
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dl15-" + Guid.NewGuid().ToString("N"));
        private readonly IRelaisRapports _panelAvant = RapportsLanceur.Panel;
        private readonly Func<string, string, long> _jetonAvant = RapportsLanceur.CompteDuJeton;
        private readonly Func<long, string> _pseudoAvant = RapportsLanceur.PseudoDe;
        private readonly Func<string?> _carteAvant = RapportsLanceur.CheminCarte;

        public RapportsTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            RapportsLanceur.Oublier();
            RapportsLanceur.Panel = _panel;
            RapportsLanceur.CompteDuJeton = (j, a) => j == Jeton && a == Appareil ? Compte : 0;
            RapportsLanceur.PseudoDe = c => c == Compte ? "Testeuse Lina" : "";
            RapportsLanceur.CheminCarte = () => null;
            Directory.CreateDirectory(_dossier);
        }

        public void Dispose()
        {
            RapportsLanceur.Oublier();
            RapportsLanceur.Panel = _panelAvant;
            RapportsLanceur.CompteDuJeton = _jetonAvant;
            RapportsLanceur.PseudoDe = _pseudoAvant;
            RapportsLanceur.CheminCarte = _carteAvant;
            ReglagesServeur.Remplacer(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (Exception) { }
        }

        // ─── Faux journal d'essai du client (format 2 de D1a-37) ──────────────────────────

        /// <summary>Écrit une session du journal comme le mod AstresangJournal : résumé JSON, journal, journal Unity.</summary>
        private string FauxJournal(string jeu, string nom, int pid, string fin, string[] lignes, bool jalon = false, string[]? unity = null, DateTime? debut = null)
        {
            string dossier = Path.Combine(jeu, "UserData", "Journal");
            Directory.CreateDirectory(dossier);
            var lancement = new Dictionary<string, object> { ["processus"] = 0, ["premiere_image"] = 8.9 };
            if (jalon) lancement["ecran_selection"] = 30.2;
            var resume = new Dictionary<string, object?>
            {
                ["format"] = 2,
                ["session"] = "session-" + nom,
                ["debut"] = (debut ?? DateTime.Now.AddSeconds(-1)).ToString("yyyy-MM-ddTHH:mm:ss.fff"),
                ["processus"] = pid,
                ["versions"] = new { client = "3.6.10.11", unity = "6000.3.16f1", melonloader = "0.7.3", journal = "2.0.0" },
                ["mods"] = new[] { "AstresangJournal 2.0.0", "AstresangFix 1.3.5" },
                ["lancement"] = lancement,
                ["erreurs"] = new { EXCEPTION = 1, ERREUR = 2 },
                ["fin"] = fin,
                ["dernier_signe_de_vie"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
                ["reseau"] = new { connexions = 2, connexions_ratees = 0, deconnexions = 1 },
                ["gels"] = new { nombre = 1, pendant_chargement = 0, plus_long_s = 7 },
                ["premiere_erreur"] = "texte libre qui ne doit pas partir",
            };
            File.WriteAllText(Path.Combine(dossier, "session-" + nom + ".json"), JsonSerializer.Serialize(resume));
            File.WriteAllLines(Path.Combine(dossier, "session-" + nom + ".log"), lignes);
            if (unity != null) File.WriteAllLines(Path.Combine(dossier, "unity-" + nom + ".log"), unity);
            return dossier;
        }

        private static readonly string[] PlantageNul =
        {
            "# Journal d'Astresang 2.0.0",
            "16:24:30.100 | INFO | reseau | connexion « jeu » vers 127.0.0.1:6255",
            "16:24:31.000 | EXCEPTION | reseau | TcpConnectionLayer : System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).",
            "    à Ankama.SpinConnection.Network.Layers.FrameDelimiter.OnDataReceived (System.Byte[] data)",
            "16:24:50.000 | ERREUR | reseau | chat : Unable to write: current state is Disconnected.",
            "16:25:10.500 | EXCEPTION | jeu | Combat : System.NullReferenceException: Object reference not set to an instance of an object | carte=191105024",
            "    à Core.Combat.TourSuivant (System.Int32 tour)",
            "    à ecg.vpl (UnityWebRequest a)",
            "    à Core.Monde.Jouer ()",
            "    ┌ 2 dernier(s) message(s) réseau (n° 10 à 11) :",
            "    │ 16:25:10.400 → kmr 36 o (jeu)",
            "    │ 16:25:10.450 ← jew 120 o (jeu)",
            "16:25:12.000 | INFO | contexte | ouvert depuis " + "C:\\" + "Us" + "ers\\" + NomSession + "\\Jeu sur " + NomPc,
        };

        private static ReglagesRapports Reglages(string json = "{}")
            => new(new ReglagesLanceur((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!));

        private ReglagesRapports ReglagesEssai(bool automatique = true) => Reglages(JsonSerializer.Serialize(new
        {
            envoi = new { automatique, dossier_attente = Path.Combine(_dossier, "attente"), delai_secondes = 5 },
            launcher = new { journal = Path.Combine(_dossier, "launcher.log") },
            lancement = new { relecture_ms = 0 },
        }));

        private static TextesLanceur Textes() => ReglagesRapports.Textes();

        // ─── Lecture du journal et fiche « Plantage » (launcher) ───────────────────────────

        [Fact]
        public void Le_faux_journal_d_un_plantage_donne_une_fiche_avec_l_exception_des_dernieres_secondes_et_sa_pile()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            FauxJournal(jeu, "20261119-230000", 4321, "en_cours", PlantageNul,
                unity: new[] { "Crash!!!", "ouvert depuis " + DossierProfils + NomSession + "\\AppData" });
            var r = ReglagesEssai();

            var s = LecteurJournal.Trouver(LecteurJournal.Dossier(Path.Combine(jeu, "Dofus.exe"), r), 4321, null);
            Assert.NotNull(s);
            var l = LecteurJournal.Lire(s, r);
            var v = FichePlantage.Juger(l, TimeSpan.FromSeconds(42), r);
            Assert.True(v.Plantage);
            Assert.True(v.LancementRate); // pas d'écran de sélection
            Assert.Equal(VerdictFin.MotifException, v.Motif);
            Assert.Equal(3, l.DerniereException!.Pile.Count);
            Assert.Equal(3, l.DerniereException.Messages.Count); // le bloc « ┌ … │ »

            var corps = FichePlantage.Corps(l, v, TimeSpan.FromSeconds(42), r, Textes(), new NettoyageRapport(NomSession, NomPc), "1.4.0", "fr", DateTimeOffset.Now);
            Assert.Equal("System.NullReferenceException", corps["type"]);
            Assert.Equal("exception", corps["fin"]);
            Assert.StartsWith("Object reference", (string)corps["message"]!);
            Assert.Equal(new[] { "Core.Combat.TourSuivant (System.Int32 tour)", "ecg.vpl (UnityWebRequest a)", "Core.Monde.Jouer ()" }, (List<string>)corps["fonctions"]!);
            Assert.Equal("3.6.10.11", corps["versionClient"]);
            Assert.Equal("1.3.5", corps["versionMod"]);
            string journal = (string)corps["journal"]!;
            Assert.Contains("┌ 2 dernier(s) message(s)", journal);
            Assert.Contains("Crash!!!", journal);
            Assert.Contains("unity-20261119-230000.log", journal);
            Assert.DoesNotContain(NomSession, journal);
            Assert.DoesNotContain(NomPc, journal);
            Assert.Contains(NettoyageRapport.Utilisateur, journal);
        }

        [Fact]
        public void Une_exception_ancienne_n_est_pas_la_cause_d_une_fin_anormale_bien_plus_tard()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            FauxJournal(jeu, "20261119-230100", 99, "anormale", new[]
            {
                "16:24:31.000 | EXCEPTION | reseau | TcpConnectionLayer : System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).",
                "    à Ankama.SpinConnection.Network.Layers.FrameDelimiter.OnDataReceived (System.Byte[] data)",
                "16:40:00.000 | INFO | jeu | carte 191105024",
            }, jalon: true);
            var r = ReglagesEssai();
            var l = LecteurJournal.Lire(LecteurJournal.Trouver(Path.Combine(jeu, "UserData", "Journal"), 99, null), r);
            var v = FichePlantage.Juger(l, TimeSpan.FromMinutes(16), r);
            Assert.True(v.Plantage);
            Assert.False(v.LancementRate); // l'écran de sélection avait été atteint
            Assert.Equal(VerdictFin.MotifFinAnormale, v.Motif);
            var corps = FichePlantage.Corps(l, v, TimeSpan.FromMinutes(16), r, Textes(), new NettoyageRapport(), "1", "fr", DateTimeOffset.Now);
            Assert.Equal(FichePlantage.TypeFinAnormale, corps["type"]);
            Assert.Empty((List<string>)corps["fonctions"]!);
        }

        [Fact]
        public void Un_gel_reste_ouvert_donne_une_fiche_Gel_et_un_gel_fini_non()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            var gel = new[]
            {
                "16:26:00.475 | GEL | gel | le jeu ne répond plus : aucune image depuis 5.0 s (dernière à 16:25:55.433), scène « DofusUnity » | carte=191105024",
                "    ┌ 1 dernier(s) message(s) réseau (n° 128 à 128) :",
                "    │ 16:24:37.997 → jiy 36 o (jeu)",
            };
            FauxJournal(jeu, "20261119-230200", 7, "en_cours", gel, jalon: true);
            var r = ReglagesEssai();
            var l = LecteurJournal.Lire(LecteurJournal.Trouver(Path.Combine(jeu, "UserData", "Journal"), 7, null), r);
            var v = FichePlantage.Juger(l, TimeSpan.FromMinutes(5), r);
            Assert.Equal(VerdictFin.MotifGel, v.Motif);
            Assert.Equal("gel", v.Fin);
            var corps = FichePlantage.Corps(l, v, TimeSpan.FromMinutes(5), r, Textes(), new NettoyageRapport(), "1", "fr", DateTimeOffset.Now);
            Assert.Equal(FichePlantage.TypeGel, corps["type"]);
            Assert.Contains("scène « DofusUnity »", (string)corps["message"]!);

            FauxJournal(jeu, "20261119-230300", 8, "en_cours", gel.Append("16:26:07.000 | AVERT | gel | fin du gel : 7.0 s sans image").ToArray(), jalon: true);
            var l2 = LecteurJournal.Lire(LecteurJournal.Trouver(Path.Combine(jeu, "UserData", "Journal"), 8, null), r);
            Assert.Null(l2.GelOuvert);
            Assert.Equal(VerdictFin.MotifFinAnormale, FichePlantage.Juger(l2, TimeSpan.FromMinutes(5), r).Motif);
        }

        [Fact]
        public void Une_fermeture_normale_n_envoie_rien_et_sans_journal_seul_un_arret_rapide_est_un_lancement_rate()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            FauxJournal(jeu, "20261119-230400", 11, "normale", new[] { "16:00:00.000 | INFO | jeu | fermeture normale" });
            var r = ReglagesEssai();
            var l = LecteurJournal.Lire(LecteurJournal.Trouver(Path.Combine(jeu, "UserData", "Journal"), 11, null), r);
            var v = FichePlantage.Juger(l, TimeSpan.FromSeconds(3), r);
            Assert.False(v.Plantage);
            Assert.False(v.LancementRate);

            var vide = LecteurJournal.Lire(null, r);
            var vite = FichePlantage.Juger(vide, TimeSpan.FromSeconds(4), r);
            Assert.True(vite.Plantage);
            Assert.True(vite.LancementRate);
            Assert.Equal(VerdictFin.MotifSansJournal, vite.Motif);
            Assert.False(FichePlantage.Juger(vide, TimeSpan.FromMinutes(30), r).Plantage);
        }

        [Fact]
        public void La_session_du_lancement_est_celle_du_processus_sinon_la_plus_recente_depuis_le_lancement()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            string d = FauxJournal(jeu, "20261119-220000", 1, "normale", new[] { "x" }, debut: DateTime.Now.AddHours(-1));
            FauxJournal(jeu, "20261119-230000", 2, "en_cours", new[] { "y" });
            Assert.Equal("session-20261119-220000", LecteurJournal.Trouver(d, 1, null)!.Nom);
            Assert.Equal("session-20261119-230000", LecteurJournal.Trouver(d, 0, DateTime.Now.AddMinutes(-5))!.Nom);
            Assert.Null(LecteurJournal.Trouver(d, 0, DateTime.Now.AddMinutes(5)));
            Assert.Null(LecteurJournal.Trouver(Path.Combine(_dossier, "rien"), 1, null));
        }

        // ─── La route du serveur ───────────────────────────────────────────────────────────

        private static string Corps(object o) => JsonSerializer.Serialize(o);

        private ControlApi.Respuesta Plantage(object corps, string route = RapportsLanceur.RoutePlantage, string methode = "POST")
            => RapportsLanceur.Responder(route, methode, Corps(corps), "127.0.0.1");

        private static object PlantageNorme(string jeton) => new
        {
            jeton, appareil = Appareil, type = "System.NullReferenceException", message = "Object reference not set",
            fin = "exception", fonctions = new[] { "Core.Combat.TourSuivant (System.Int32 tour)", "ecg.vpl (UnityWebRequest a)", "---", "Core.Monde.Jouer ()" },
            journal = "l1\nl2\nl3", versionClient = "3.6.10.11", versionMod = "1.3.5", versionLauncher = "1.4.0", dureeS = 42.0,
            resume = new { reseau = new { connexions = 2 }, gels = new { nombre = 1 }, premiere_erreur = "texte libre" },
            session = "session-20261119-230000", lancementRate = true,
        };

        [Fact]
        public void La_route_relaie_un_plantage_au_panel_avec_compte_pseudo_et_fonctions_sans_arguments()
        {
            _panel.Repondre(200, "{\"id\":12,\"occurrences\":1,\"nouveau\":true,\"rouvert\":false}");
            var rep = Plantage(PlantageNorme(Jeton));
            Assert.Equal(200, rep.Codigo);
            using var r = JsonDocument.Parse(rep.Json);
            Assert.Equal(12, r.RootElement.GetProperty("id").GetInt64());
            Assert.True(r.RootElement.GetProperty("nouveau").GetBoolean());

            var envoi = JsonDocument.Parse(_panel.Plantages.Single()).RootElement;
            Assert.Equal("launcher", envoi.GetProperty("source").GetString());
            Assert.Equal(Compte, envoi.GetProperty("compte").GetInt64());
            Assert.Equal("Testeuse Lina", envoi.GetProperty("pseudo").GetString());
            Assert.Equal("System.NullReferenceException", envoi.GetProperty("type").GetString());
            Assert.Equal(new[] { "Core.Combat.TourSuivant", "ecg.vpl", "Core.Monde.Jouer" },
                envoi.GetProperty("fonctions").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.Equal("exception", envoi.GetProperty("fin").GetString());
            var ctx = envoi.GetProperty("contexte");
            Assert.Equal(2, ctx.GetProperty("resume").GetProperty("reseau").GetProperty("connexions").GetInt32());
            Assert.DoesNotContain("texte libre", envoi.ToString());
            Assert.False(ctx.GetProperty("carteDuClient").GetBoolean());
            Assert.DoesNotContain(Jeton, _panel.Plantages.Single());
        }

        [Fact]
        public void Les_fonctions_sont_nommees_par_la_carte_du_client()
        {
            string carte = Path.Combine(_dossier, "carte.db");
            using (var c = new SqliteConnection("Data Source=" + carte))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = """
                    CREATE TABLE types(id INTEGER PRIMARY KEY, assemblee TEXT, ns TEXT, nom TEXT, complet TEXT, nom_mod TEXT);
                    CREATE TABLE methodes(id INTEGER PRIMARY KEY, type_id INT, nom TEXT, signature TEXT, rva INT);
                    CREATE TABLE textes(id INTEGER PRIMARY KEY, texte TEXT);
                    CREATE TABLE textes_utilises(de INT, texte_id INT);
                    INSERT INTO types VALUES (1, 'Core', '', 'ecg', 'ecg', 'Il2Cpp.ecg');
                    INSERT INTO methodes VALUES (1, 1, 'vpl', 'void vpl(UnityWebRequest a)', 22990240);
                    INSERT INTO types VALUES (2, 'Core', 'Core', 'Combat', 'Core.Combat', 'Il2CppCore.Combat');
                    INSERT INTO methodes VALUES (2, 2, 'TourSuivant', 'void TourSuivant(int tour)', 4096);
                    INSERT INTO textes VALUES (1, 'configs/useractivities.json');
                    INSERT INTO textes_utilises VALUES (22990240, 1);
                    """;
                q.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            RapportsLanceur.CheminCarte = () => carte;
            _panel.Repondre(200, "{\"id\":3,\"occurrences\":2,\"nouveau\":false,\"rouvert\":false}");

            Assert.Equal(200, Plantage(PlantageNorme(Jeton)).Codigo);
            var envoi = JsonDocument.Parse(_panel.Plantages.Single()).RootElement;
            var f = envoi.GetProperty("fonctions").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Equal("ecg.vpl [Il2Cpp.ecg, « configs/useractivities.json »]", f[1]);
            Assert.Equal("Core.Combat.TourSuivant", f[0]); // nom lisible : laissé tel quel, le détail est dans le contexte
            Assert.Equal("Core.Monde.Jouer", f[2]);        // absente de la carte
            var nommees = envoi.GetProperty("contexte").GetProperty("fonctionsNommees").EnumerateArray().ToList();
            Assert.Equal("0x15ECDA0", nommees[1].GetProperty("rva").GetString());
            Assert.Equal("0x1000", nommees[0].GetProperty("rva").GetString());
            Assert.Equal("Il2CppCore.Combat", nommees[0].GetProperty("type").GetString());
            Assert.False(nommees[2].TryGetProperty("rva", out _));
            Assert.True(envoi.GetProperty("contexte").GetProperty("carteDuClient").GetBoolean());
        }

        [Fact]
        public void La_route_relaie_un_retour_arriere()
        {
            _panel.Repondre(200, "{\"id\":5,\"occurrences\":1,\"nouveau\":true,\"rouvert\":false}");
            var rep = Plantage(new { jeton = Jeton, appareil = Appareil, versionDe = "mod 2", versionVers = "mod 1", motif = "2 lancements ratés", journal = "j" },
                RapportsLanceur.RouteRetourArriere);
            Assert.Equal(200, rep.Codigo);
            var envoi = JsonDocument.Parse(_panel.Retours.Single()).RootElement;
            Assert.Equal("mod 2", envoi.GetProperty("versionDe").GetString());
            Assert.Equal("mod 1", envoi.GetProperty("versionVers").GetString());
            Assert.Equal("launcher", envoi.GetProperty("source").GetString());
            Assert.Equal(Compte, envoi.GetProperty("compte").GetInt64());
        }

        [Fact]
        public void La_route_refuse_ce_qui_doit_l_etre()
        {
            Assert.Equal(401, Plantage(PlantageNorme("faux")).Codigo);
            Assert.Equal(400, Plantage(new { jeton = Jeton, appareil = Appareil, type = "" }).Codigo);
            Assert.Equal(400, Plantage(new { jeton = Jeton, appareil = Appareil }, RapportsLanceur.RouteRetourArriere).Codigo);
            Assert.Equal(404, Plantage(PlantageNorme(Jeton), RapportsLanceur.Prefixe + "autre").Codigo);
            Assert.Equal(405, Plantage(PlantageNorme(Jeton), RapportsLanceur.RoutePlantage, "GET").Codigo);
            Assert.Equal(400, RapportsLanceur.Responder(RapportsLanceur.RoutePlantage, "POST", "{pas du json", "127.0.0.1").Codigo);
            Assert.Empty(_panel.Plantages);

            // Panel muet : 503, et l'essai ne compte pas dans la limite.
            _reglages.Changer(ReglagesServeurRapports.ParHeure, "1", "test");
            _panel.Repondre(0, "");
            _panel.Repondre(500, "{}");
            _panel.Repondre(200, "{\"id\":1,\"occurrences\":1}");
            Assert.Equal(503, Plantage(PlantageNorme(Jeton)).Codigo);
            Assert.Equal(502, Plantage(PlantageNorme(Jeton)).Codigo);
            Assert.Equal(200, Plantage(PlantageNorme(Jeton)).Codigo);
            var trop = Plantage(PlantageNorme(Jeton));
            Assert.Equal(429, trop.Codigo);
            Assert.Equal("limite", JsonDocument.Parse(trop.Json).RootElement.GetProperty("code").GetString());

            _reglages.Changer(ReglagesServeurRapports.Actif, "false", "test");
            Assert.Equal(403, Plantage(PlantageNorme(Jeton)).Codigo);
        }

        [Fact]
        public void La_route_est_branchee_sur_le_HAAPI_et_annoncee_par_etat()
        {
            _panel.Repondre(200, "{\"id\":9,\"occurrences\":1,\"nouveau\":true}");
            var rep = LauncherApi.Responder(LauncherApi.Prefixe + RapportsLanceur.RoutePlantage, "POST", Corps(PlantageNorme(Jeton)), "127.0.0.1");
            Assert.Equal(200, rep.Codigo);
            var etat = LauncherApi.Responder(LauncherApi.Prefixe + "etat", "GET", "", "127.0.0.1");
            Assert.Contains(RapportsLanceur.RoutePlantage, etat.Json);
            Assert.Contains(RapportsLanceur.RouteRetourArriere, etat.Json);
        }

        [Fact]
        public void Les_phrases_existent_en_trois_langues_dans_datos()
        {
            string chemin = Path.Combine(Racine(), "datos", TextesRapports.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var textes = doc.RootElement.GetProperty("textes");
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesRapports.Cles)
                    Assert.False(string.IsNullOrWhiteSpace(textes.GetProperty(langue).GetProperty(cle).GetString()), langue + " " + cle);
            Assert.EndsWith("carte.db", doc.RootElement.GetProperty("carte_client").GetString());
        }

        [Fact]
        public void Les_textes_du_launcher_existent_pour_chaque_cle_lue()
        {
            var t = Textes();
            foreach (string cle in new[]
            {
                "rapports.signaler.titre", "rapports.signaler.explication", "rapports.signaler.bouton", "rapports.signaler.envoi",
                "rapports.signaler.ouvert", "rapports.signaler.adresse", "rapports.signaler.separateur",
                "rapports.motif.session", "rapports.motif.limite", "rapports.motif.coupe", "rapports.motif.panel", "rapports.motif.injoignable", "rapports.motif.autre",
                "rapports.plantage.envoye", "rapports.plantage.garde", "rapports.retour.fait", "rapports.retour.motif",
                "rapports.journal.unity", "rapports.journal.sans_journal", "rapports.journal.fin_anormale", "rapports.journal.gel",
            })
                Assert.True(t.A(cle), cle);
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("solution introuvable");
        }

        // ─── De bout en bout : launcher → vraie route du serveur → panel (faux) ───────────

        /// <summary>Le fil du launcher branché directement sur la vraie route du serveur (sans réseau).</summary>
        private sealed class FilVersServeur : ITransportLanceur
        {
            public bool Coupe { get; set; }
            public List<(string Route, string Corps)> Demandes { get; } = new();

            public Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod methode, string route, string corps, TimeSpan delai, CancellationToken annuler)
            {
                lock (Demandes) Demandes.Add((route, corps));
                if (Coupe) return Task.FromResult((false, 0, ""));
                var r = LauncherApi.Responder(LauncherApi.Prefixe + route, methode.Method, corps, "127.0.0.1");
                return Task.FromResult((true, r.Codigo, r.Json));
            }
        }

        private sealed record FauxProcessus(int Id, Task Fin) : IProcessusJeu;

        [Fact]
        public async Task Un_ancien_reglage_actif_ne_declenche_ni_envoi_de_plantage_ni_reprise_de_la_file()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            FauxJournal(jeu, "20261119-231000", 4321, "en_cours", PlantageNul);
            File.WriteAllText(Path.Combine(_dossier, ReglagesRapports.Fichier), JsonSerializer.Serialize(new
            {
                envoi = new { actif = true, dossier_attente = Path.Combine(_dossier, "attente") },
                lancement = new { relecture_ms = 0 },
            }));
            var r = ReglagesRapports.Charger(_dossier);
            Assert.False(r.EnvoiAutomatique);
            Assert.False(Reglages("{}").EnvoiAutomatique);
            var fil = new FilVersServeur();
            var envoi = new EnvoiRapports(fil, r);
            Assert.True(envoi.Garder(r.RoutePlantage, new Dictionary<string, object?> { ["type"] = "X" }));
            var etape = new EtapeRapports(new ServicesRapports
            {
                Reglages = r,
                Envoi = envoi,
                Journal = new JournalLanceur(Path.Combine(_dossier, "launcher.log"), 100),
                RetourArriere = new RetourArriere(Path.Combine(_dossier, "etat"), DepotEssai.Reglages()),
            });
            var c = new ContexteLancement { Jeton = Jeton, Appareil = Appareil, CheminClient = Path.Combine(jeu, "Dofus.exe"), Processus = new FauxProcessus(4321, Task.CompletedTask) };

            Assert.True((await etape.Executer(c, default)).Ok);
            var resultat = await (Task<ResultatRapports?>)c.Extra[EtapeRapports.CleSuivi];

            Assert.NotNull(resultat);
            Assert.True(resultat.Verdict.Plantage);
            Assert.Null(resultat.Plantage);
            Assert.False(resultat.PlantageGarde);
            Assert.Empty(fil.Demandes);
            Assert.Equal(1, envoi.EnAttente);
        }

        [Fact]
        public async Task Un_plantage_provoque_part_du_launcher_et_arrive_regroupe_au_panel()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            FauxJournal(jeu, "20261119-231000", 4321, "en_cours", PlantageNul);
            var fil = new FilVersServeur();
            var r = ReglagesEssai();
            var s = new ServicesRapports
            {
                Reglages = r,
                Envoi = new EnvoiRapports(fil, r),
                Journal = new JournalLanceur(Path.Combine(_dossier, "launcher.log"), 100),
                RetourArriere = new RetourArriere(Path.Combine(_dossier, "etat"), DepotEssai.Reglages()),
                Nettoyage = new NettoyageRapport(NomSession, NomPc),
            };
            var etape = new EtapeRapports(s);
            string? annonce = null;
            etape.Annonce += a => annonce = a;
            _panel.Repondre(200, "{\"id\":21,\"occurrences\":1,\"nouveau\":true}");
            _panel.Repondre(200, "{\"id\":21,\"occurrences\":2,\"nouveau\":false}");

            for (int i = 0; i < 2; i++)
            {
                var c = new ContexteLancement { Jeton = Jeton, Appareil = Appareil, CheminClient = Path.Combine(jeu, "Dofus.exe"), Processus = new FauxProcessus(4321, Task.CompletedTask) };
                Assert.True((await etape.Executer(c, default)).Ok);
                var res = await (Task<ResultatRapports?>)c.Extra[EtapeRapports.CleSuivi];
                Assert.NotNull(res);
                Assert.True(res!.Plantage!.Ok);
                Assert.Equal(i + 1, res.Plantage.Nombre("occurrences"));
            }
            Assert.Equal(2, _panel.Plantages.Count);
            // Même plantage deux fois = même type et mêmes 3 premières fonctions : le panel les regroupe par signature.
            var a = JsonDocument.Parse(_panel.Plantages[0]).RootElement;
            var b = JsonDocument.Parse(_panel.Plantages[1]).RootElement;
            Assert.Equal(a.GetProperty("type").GetString(), b.GetProperty("type").GetString());
            Assert.Equal(a.GetProperty("fonctions").ToString(), b.GetProperty("fonctions").ToString());
            Assert.DoesNotContain(NomSession, _panel.Plantages[0]);
            Assert.Equal(Textes().T("rapports.plantage.envoye"), annonce);
            Assert.Contains("Fiche « Plantage » envoyée", File.ReadAllText(Path.Combine(_dossier, "launcher.log")));
        }

        [Fact]
        public async Task Un_rapport_qui_ne_part_pas_attend_sans_le_jeton_et_repart_au_lancement_suivant()
        {
            var fil = new FilVersServeur { Coupe = true };
            var r = ReglagesEssai();
            var envoi = new EnvoiRapports(fil, r);
            var (rep, garde) = await envoi.EnvoyerOuGarderAsync(r.RoutePlantage, new Dictionary<string, object?> { ["type"] = "X", ["fin"] = "anormale" }, Jeton, Appareil);
            Assert.False(rep.Ok);
            Assert.True(garde);
            Assert.Equal(1, envoi.EnAttente);
            Assert.DoesNotContain(Jeton, File.ReadAllText(Directory.GetFiles(r.DossierAttente).Single()));

            fil.Coupe = false;
            _panel.Repondre(200, "{\"id\":2,\"occurrences\":1}");
            Assert.Equal(1, await envoi.RenvoyerEnAttenteAsync(Jeton, Appareil));
            Assert.Equal(0, envoi.EnAttente);
            Assert.Single(_panel.Plantages);
        }

        // ─── « Signaler » du launcher ──────────────────────────────────────────────────────

        [Fact]
        public async Task Signaler_du_launcher_envoie_versions_et_journaux_nettoyes_puis_ouvre_le_formulaire()
        {
            string jeu = Path.Combine(_dossier, "jeu");
            FauxJournal(jeu, "20261119-232000", 50, "anormale", PlantageNul);
            var t = new FauxTransport().Repondre("v1/bugs/brouillon", 200,
                "{\"bien\":true,\"id\":31,\"adresse\":\"https://127.0.0.1:8891/bugs/brouillon/AbCdEf0123456789\",\"expireLe\":\"x\"}");
            var r = ReglagesEssai(automatique: false);
            var journal = new JournalLanceur(Path.Combine(_dossier, "launcher.log"), 100);
            journal.Noter("[Launcher] Étape « client » : introuvable dans " + DossierProfils + NomSession + "\\Jeux");
            string? ouvert = null;
            var sig = new SignalerLancement(new EnvoiRapports(t, r), null, new NettoyageRapport(NomSession, NomPc), journal)
            {
                Ouvrir = a => { ouvert = a; return true; },
                VersionLauncher = "1.4.0",
            };

            var res = await sig.EnvoyerAsync(Jeton, Appareil, Path.Combine(jeu, "Dofus.exe"));
            Assert.True(res.Ok);
            Assert.Equal(31, res.Id);
            Assert.Equal("https://127.0.0.1:8891/bugs/brouillon/AbCdEf0123456789", ouvert);
            var (route, corps) = t.Demandes.Single();
            Assert.Equal("v1/bugs/brouillon", route);
            var e = JsonDocument.Parse(corps).RootElement;
            Assert.Equal(Jeton, e.GetProperty("jeton").GetString());
            Assert.Equal("1.4.0", e.GetProperty("versionLauncher").GetString());
            Assert.Equal("3.6.10.11", e.GetProperty("versionClient").GetString());
            Assert.Equal("1.3.5", e.GetProperty("versionMod").GetString());
            string j = e.GetProperty("journal").GetString()!;
            Assert.Contains("introuvable dans", j);
            Assert.Contains("session-20261119-232000", j);
            Assert.DoesNotContain(NomSession, j);
            Assert.DoesNotContain(NomPc, j);
        }

        [Fact]
        public async Task Signaler_refuse_une_adresse_qui_porte_autre_chose_que_la_cle_et_dit_le_motif()
        {
            Assert.True(SignalerLancement.AdresseOuvrable("https://site/bugs/brouillon/AbCdEf0123456789"));
            Assert.False(SignalerLancement.AdresseOuvrable("https://site/bugs/brouillon/AbCdEf0123456789?compte=5"));
            Assert.False(SignalerLancement.AdresseOuvrable("https://site/bugs/brouillon/AbCdEf0123456789#j"));
            Assert.False(SignalerLancement.AdresseOuvrable("file:///C:/bugs/brouillon/AbCdEf0123456789"));
            Assert.False(SignalerLancement.AdresseOuvrable("https://site/autre/AbCdEf0123456789"));

            var r = ReglagesEssai();
            var t = new FauxTransport().Repondre("v1/bugs/brouillon", 200, "{\"bien\":true,\"id\":1,\"adresse\":\"https://site/bugs/brouillon/abc12345?x=1\"}");
            bool ouvert = false;
            var sig = new SignalerLancement(new EnvoiRapports(t, r), null, null, new JournalLanceur(Path.Combine(_dossier, "l.log"), 10)) { Ouvrir = _ => ouvert = true };
            var res = await sig.EnvoyerAsync(Jeton, Appareil, null);
            Assert.False(res.Ok);
            Assert.False(ouvert);

            var t2 = new FauxTransport().Repondre("v1/bugs/brouillon", 429, "{\"code\":\"limite\",\"message\":\"…\"}");
            var sig2 = new SignalerLancement(new EnvoiRapports(t2, r), null, null, new JournalLanceur(Path.Combine(_dossier, "l.log"), 10));
            var res2 = await sig2.EnvoyerAsync(Jeton, Appareil, null);
            Assert.Equal("limite", res2.Motif);
            Assert.Equal(sig2.Textes.T("rapports.motif.limite"), res2.Phrase);
            var res3 = await new SignalerLancement(new EnvoiRapports(new FauxTransport(), r), null, null, new JournalLanceur(Path.Combine(_dossier, "l.log"), 10))
                .EnvoyerAsync(Jeton, Appareil, null);
            Assert.Equal(ContratLanceur.MotifInjoignable, res3.Motif);
        }

        // ─── Retour arrière d'un mod cassé (copie du mod sur un dépôt signé d'essai) ───────

        private static readonly string[] Base = { "client", "mod" };

        [Fact]
        public async Task Mod_casse_deux_lancements_rates_retour_a_la_version_precedente_et_version_refusee()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(3000, 1))),
                      d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("mod v1")), ("Mods/Vieux.dll", Encoding.UTF8.GetBytes("vieux"))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, Base, false, null, default);

            // La mise à jour cassée : le mod change, un fichier s'ajoute, un autre est retiré.
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(3000, 1))),
                      d.Paquet("mod", "2", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("mod v2 cassé")), ("Mods/Nouveau.dll", Encoding.UTF8.GetBytes("neuf"))));
            var r2 = await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.Equal("2", r2.Versions["mod"]);
            Assert.False(File.Exists(d.Chemin("Mods/Vieux.dll")));
            var gardes = new VersionsGardees(d.Etat, s.Reglages);
            var g = gardes.Lire(d.Jeu, "mod")!;
            Assert.Equal("1", g.Version);
            Assert.Equal("2", g.VersionNouvelle);
            Assert.Contains("Mods/Nouveau.dll", g.Ajoutes);

            var retour = new RetourArriere(d.Etat, s.Reglages);
            Assert.Null(retour.Noter(d.Jeu, rate: true, "exception").Retour);         // 1er raté
            var issue = retour.Noter(d.Jeu, rate: true, "exception");                  // 2e raté de suite
            Assert.NotNull(issue.Retour);
            Assert.Equal("2", issue.Retour!.VersionDe);
            Assert.Equal("1", issue.Retour.VersionVers);
            Assert.Equal("mod v1", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));
            Assert.Equal("vieux", File.ReadAllText(d.Chemin("Mods/Vieux.dll")));
            Assert.False(File.Exists(d.Chemin("Mods/Nouveau.dll")));
            Assert.True(gardes.EstRefusee(d.Jeu, "mod", "2"));

            // Le lancement suivant ne remet pas la version cassée : le mod reste en 1 (et ses fichiers sont revérifiés).
            var r3 = await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.Equal("1", r3.Versions["mod"]);
            Assert.Equal("mod v1", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));

            // Si le serveur exige la version cassée [B5] : « mise à jour en panne, l'équipe est prévenue ».
            var exige = new MiseAJourAuLancement(s)
            {
                AvecLauncher = false,
                Exigences = new ExigencesServeur("", 0, new Dictionary<string, string> { ["mod"] = "2" }),
            };
            var panne = await exige.FaireAsync(d.Jeu, false, false, null, default);
            Assert.Equal(IssuesMiseAJour.Panne, panne.Issue);
            Assert.Contains("paquet:mod", panne.Motif);

            // Une version corrigée (3) s'installe normalement.
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(3000, 1))),
                      d.Paquet("mod", "3", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("mod v3 corrigé"))));
            var r4 = await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.Equal("3", r4.Versions["mod"]);
            Assert.Equal("mod v3 corrigé", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));
        }

        [Fact]
        public async Task Un_lancement_reussi_entre_deux_rates_remet_le_compte_a_zero_et_sans_garde_rien_ne_bouge()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("v1"))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, new[] { "mod" }, false, null, default);
            var retour = new RetourArriere(d.Etat, s.Reglages);

            // Aucune mise à jour encore : deux ratés ne trouvent aucune version à remettre.
            retour.Noter(d.Jeu, true, "x");
            Assert.Null(retour.Noter(d.Jeu, true, "x").Retour);
            Assert.Equal("v1", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));

            d.Publier(d.Paquet("mod", "2", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("v2"))));
            await s.AppliquerAsync(d.Jeu, new[] { "mod" }, false, null, default);
            retour.Noter(d.Jeu, false, "normale");           // réussi : le compte repart de zéro
            Assert.Null(retour.Noter(d.Jeu, true, "x").Retour);
            retour.Noter(d.Jeu, false, "normale");
            Assert.Null(retour.Noter(d.Jeu, true, "x").Retour);
            Assert.Equal("v2", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));
            Assert.Equal(1, retour.Lire(d.Jeu).RatesDeSuite);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Deux_plantages_retablissent_le_mod_et_alertent_le_panel_si_autorise(bool automatique)
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("mod", "2.0.0", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("bon"))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, new[] { "mod" }, false, null, default);
            d.Publier(d.Paquet("mod", "2.1.0", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("cassé"))));
            await s.AppliquerAsync(d.Jeu, new[] { "mod" }, false, null, default);

            var fil = new FilVersServeur();
            var r = ReglagesEssai(automatique);
            var services = new ServicesRapports
            {
                Reglages = r,
                Envoi = new EnvoiRapports(fil, r),
                Journal = new JournalLanceur(Path.Combine(_dossier, "launcher.log"), 100),
                RetourArriere = new RetourArriere(d.Etat, s.Reglages),
                Nettoyage = new NettoyageRapport(NomSession, NomPc),
            };
            var etape = new EtapeRapports(services);
            _panel.Repondre(200, "{\"id\":40,\"occurrences\":1,\"nouveau\":true}");
            _panel.RepondreRetour(200, "{\"id\":41,\"occurrences\":1,\"nouveau\":true}");

            ResultatRapports? dernier = null;
            for (int i = 0; i < 2; i++)
            {
                // Le jeu « plante » au chargement : faux journal d'essai sans écran de sélection, pour ce processus.
                FauxJournal(d.Jeu, "20261119-2330" + i.ToString("00"), 600 + i, "en_cours", PlantageNul);
                var c = new ContexteLancement { Jeton = Jeton, Appareil = Appareil, CheminClient = d.Chemin("Dofus.exe"), Processus = new FauxProcessus(600 + i, Task.CompletedTask) };
                await etape.Executer(c, default);
                dernier = await (Task<ResultatRapports?>)c.Extra[EtapeRapports.CleSuivi];
            }
            Assert.NotNull(dernier!.Lancement!.Retour);
            Assert.Equal("bon", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));
            Assert.Equal(services.Textes.T("rapports.retour.fait", "mod 2.1.0", "2.0.0"), dernier.Annonce);
            if (!automatique)
            {
                Assert.Empty(fil.Demandes);
                Assert.Null(dernier.Alerte);
                return;
            }
            Assert.Equal(2, _panel.Plantages.Count);
            var alerte = JsonDocument.Parse(_panel.Retours.Single()).RootElement;
            Assert.Equal("mod 2.1.0", alerte.GetProperty("versionDe").GetString());
            Assert.Equal("mod 2.0.0", alerte.GetProperty("versionVers").GetString());
            Assert.Contains("2 lancements ratés", alerte.GetProperty("motif").GetString());
            Assert.True(dernier.Alerte!.Ok);
        }

        // ─── Le faux panel ─────────────────────────────────────────────────────────────────

        private sealed class FauxRelais : IRelaisRapports
        {
            private readonly Queue<ReponsePanel> _plantage = new(), _retour = new();
            public List<string> Plantages { get; } = new();
            public List<string> Retours { get; } = new();

            public void Repondre(int code, string json) { lock (_plantage) _plantage.Enqueue(new ReponsePanel(code, json)); }
            public void RepondreRetour(int code, string json) { lock (_retour) _retour.Enqueue(new ReponsePanel(code, json)); }

            private static ReponsePanel Suivante(Queue<ReponsePanel> q)
            {
                lock (q) return q.Count == 0 ? new ReponsePanel(200, "{\"id\":1,\"occurrences\":1}") : q.Count > 1 ? q.Dequeue() : q.Peek();
            }

            public Task<ReponsePanel> PlantageAsync(string json, CancellationToken arret = default)
            {
                var r = Suivante(_plantage);
                if (r.Code is > 0 and < 400) lock (Plantages) Plantages.Add(json);
                return Task.FromResult(r);
            }

            public Task<ReponsePanel> RetourArriereAsync(string json, CancellationToken arret = default)
            {
                var r = Suivante(_retour);
                if (r.Code is > 0 and < 400) lock (Retours) Retours.Add(json);
                return Task.FromResult(r);
            }
        }
    }
}

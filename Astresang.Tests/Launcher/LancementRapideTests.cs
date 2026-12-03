using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Le lancement rapide (étape DL-16, reprise adaptée de <c>launcher-rapide</c>, cahier 11.2) : préchauffage (L0),
    /// sondes courtes (L2), fenêtre tout de suite (L3), <c>--quitfix</c> (F1), sans fenêtre ni jeu.
    /// </summary>
    public sealed class LancementRapideTests
    {
        private readonly ITestOutputHelper _sortie;
        public LancementRapideTests(ITestOutputHelper sortie) => _sortie = sortie;

        private static readonly ReglagesLanceur R = ReglagesLanceur.Charger(Path.GetTempPath());

        // ─── Réglages ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_réglages_embarqués_sont_lus()
        {
            var r = ReglagesRapides.Charger(Path.GetTempPath());
            Assert.True(r.Prechauffage);
            Assert.True(r.PrechauffageAuDemarrage);
            Assert.True(r.PrechauffageAuClic);
            Assert.Equal(32, r.FilsPrechauffage);
            Assert.True(r.FenetreImmediate(nouvelle: false));
            Assert.False(r.FenetreImmediate(nouvelle: true));
            Assert.Equal(TimeSpan.FromMilliseconds(300), r.SondeConnexion);
            Assert.Equal(TimeSpan.FromMilliseconds(100), r.AttenteEntreSondes);
            Assert.Equal(TimeSpan.FromSeconds(90), r.AttenteAvantJouer);
            Assert.Equal("--quitfix", r.ArgumentsEnPlus);
            Assert.Equal("AstresangServidor", r.VerrouServeur);
            Assert.Equal("lanzador.log", r.FichierJournal);
            // Le .NET portable de MelonLoader (DL-11) est préchauffé en plus de la liste du 16/10.
            Assert.Contains(r.DossiersPrechauffes, d => d.Chemin == "dotnet/shared/Microsoft.NETCore.App" && d.SousDossiers);
            Assert.Contains(r.DossiersPrechauffes, d => d.Chemin == "MelonLoader/Il2CppAssemblies" && !d.SousDossiers);
        }

        [Fact]
        public void Sans_réglage_chaque_valeur_a_son_repli()
        {
            var r = new ReglagesRapides(new JsonObject());
            Assert.True(r.Prechauffage);
            Assert.Equal(32, r.FilsPrechauffage);
            Assert.True(r.FenetreImmediate(false));
            Assert.False(r.FenetreImmediate(true));
            Assert.Equal(TimeSpan.FromMilliseconds(300), r.SondeConnexion);
            Assert.Equal("--quitfix", r.ArgumentsEnPlus);
            Assert.Equal(ReglagesRapides.DossiersParDefaut, r.DossiersPrechauffes);
        }

        [Fact]
        public void Un_fichier_à_côté_remplace_clé_par_clé()
        {
            string dossier = Dossier();
            try
            {
                File.WriteAllText(Path.Combine(dossier, ReglagesRapides.Fichier),
                    "{ \"jeu\": { \"arguments_en_plus\": \"\" }, \"prechauffage\": { \"fils\": 500 }, \"fenetre\": { \"immediate_nouvelle\": true } }");
                var r = ReglagesRapides.Charger(dossier);
                Assert.Equal("", r.ArgumentsEnPlus);
                Assert.Equal(64, r.FilsPrechauffage); // borné
                Assert.True(r.FenetreImmediate(true));
                Assert.True(r.FenetreImmediate(false)); // clé absente du fichier : la valeur embarquée
                Assert.Contains(r.DossiersPrechauffes, d => d.Chemin == "Mods");
            }
            finally { Effacer(dossier); }
        }

        // ─── F1 : --quitfix ─────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_jeu_reçoit_quitfix_avec_les_options_de_MelonLoader()
        {
            string args = LauncherService.ClientArguments(1920, 1080, 7, "h", "fr", "", 15881, 5555);
            Assert.Contains("--melonloader.disablestartscreen --quitfix --port 15881 ", args);
            Assert.Single(args.Split(' '), a => a == "--quitfix");
        }

        // ─── L3 : fenêtre tout de suite ─────────────────────────────────────────────────────

        [Fact]
        public async Task Fenêtre_immédiate_le_serveur_démarre_en_arrière_plan()
        {
            var d = new DemarrageServeur();
            var libere = new TaskCompletionSource();
            var chrono = Stopwatch.StartNew();
            var t = Program.PreparerServeur(immediate: true, () => libere.Task, d);
            long ms = chrono.ElapsedMilliseconds;

            Assert.True(t.IsCompleted, "La fenêtre ne doit rien attendre.");
            Assert.True(ms < 200, $"Avant la fenêtre : {ms} ms");
            Assert.False(d.EstPret);
            Assert.False(await d.Attendre(TimeSpan.FromMilliseconds(50)));

            libere.SetResult();
            Assert.True(await d.Attendre(TimeSpan.FromSeconds(5)));
            _sortie.WriteLine($"Fenêtre immédiate : {ms} ms avant la fenêtre (le serveur n'était pas prêt).");
        }

        [Fact]
        public async Task Fenêtre_qui_attend_le_serveur_comme_avant()
        {
            var d = new DemarrageServeur();
            var chrono = Stopwatch.StartNew();
            await Program.PreparerServeur(immediate: false, () => Task.Delay(300), d);
            Assert.True(chrono.ElapsedMilliseconds >= 250);
            Assert.True(d.EstPret);
        }

        [Fact]
        public async Task Un_démarrage_qui_échoue_rend_quand_même_la_main()
        {
            var d = new DemarrageServeur();
            d.Commencer(() => throw new InvalidOperationException("essai"));
            Assert.True(await d.Attendre(TimeSpan.FromSeconds(5)));
            d.Commencer(() => Task.Delay(Timeout.Infinite)); // une seule fois
            Assert.True(d.EstPret);
        }

        [Fact]
        public async Task Jouer_pendant_le_démarrage_attend_le_serveur()
        {
            using var jeu = new FauxJeu();
            var f = new FauxTransport().Repondre("etat", 200, "{\"version\":\"3.6.10.11\"}");
            var d = new DemarrageServeur();
            var libere = new TaskCompletionSource();
            d.Commencer(() => libere.Task);
            var s = new ServicesLancement
            {
                Client = new ClientLanceur(f, R),
                Chercheur = new ChercheurClient(new PreferencesEnMemoire(), R, () => jeu.Dossier),
                Demarrage = () => d,
                Prechauffer = (_, _) => { },
            };

            var etape = new EtapeServeur(s).Executer(new ContexteLancement(), CancellationToken.None);
            await Task.Delay(150);
            Assert.False(etape.IsCompleted);
            Assert.Equal(0, f.Nombre("etat")); // pas de sonde tant qu'il démarre

            libere.SetResult();
            var r = await etape.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(r.Ok, r.Motif);
            Assert.Equal(1, f.Nombre("etat"));
        }

        [Fact]
        public async Task Jouer_n_attend_pas_au_delà_du_réglage()
        {
            var f = new FauxTransport().Silence("etat");
            var d = new DemarrageServeur();
            d.Commencer(() => Task.Delay(Timeout.Infinite));
            var s = new ServicesLancement
            {
                Client = new ClientLanceur(f, R),
                Demarrage = () => d,
                Rapides = new ReglagesRapides(JsonNode.Parse("{\"serveur\":{\"attente_avant_jouer_secondes\":0.2}}")!.AsObject()),
                Prechauffer = (_, _) => { },
            };
            var chrono = Stopwatch.StartNew();
            var r = await new EtapeServeur(s).Executer(new ContexteLancement(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(r.Ok);
            Assert.Equal(ContratLanceur.MotifInjoignable, r.Motif);
            Assert.True(chrono.Elapsed < TimeSpan.FromSeconds(20));
        }

        [Fact]
        public async Task Le_clic_sur_Jouer_repréchauffe_le_dossier_du_jeu()
        {
            using var jeu = new FauxJeu();
            string? vu = null, raison = null;
            var s = new ServicesLancement
            {
                Chercheur = new ChercheurClient(new PreferencesEnMemoire(), R, () => jeu.Dossier),
                Prechauffer = (pourquoi, dossier) => { raison = pourquoi; vu = dossier; },
            };
            var r = await new EtapeClient(s).Executer(new ContexteLancement(), CancellationToken.None);
            Assert.True(r.Ok);
            Assert.Equal("jouer", raison);
            Assert.Equal(Path.GetFullPath(jeu.Dossier), Path.GetFullPath(vu!));

            // Réglage coupé : rien.
            vu = null;
            var coupe = new ServicesLancement
            {
                Chercheur = s.Chercheur,
                Rapides = new ReglagesRapides(JsonNode.Parse("{\"prechauffage\":{\"au_clic\":false}}")!.AsObject()),
                Prechauffer = (_, dossier) => vu = dossier,
            };
            await new EtapeClient(coupe).Executer(new ContexteLancement(), CancellationToken.None);
            Assert.Null(vu);
        }

        // ─── L2 : verrou du serveur ─────────────────────────────────────────────────────────

        [Fact]
        public void Le_verrou_du_serveur_se_voit_en_quelques_millisecondes()
        {
            if (!OperatingSystem.IsWindows()) return;
            string nom = "EssaiDL16-" + Guid.NewGuid().ToString("N");
            Assert.False(DemarrageServeur.ProcessusDuServeur(nom));
            using var m = new Mutex(true, @"Local\" + Instancia.Actual.Candado(nom), out bool nouveau);
            Assert.True(nouveau);
            var chrono = Stopwatch.StartNew();
            Assert.True(DemarrageServeur.ProcessusDuServeur(nom));
            Assert.True(chrono.ElapsedMilliseconds < 100, $"{chrono.ElapsedMilliseconds} ms");
            m.ReleaseMutex();
        }

        [Fact]
        public async Task Une_sonde_courte_voit_un_port_fermé_tout_de_suite()
        {
            // Le même client que ControlClient.ClienteLocalDeSondeo : délai de connexion du réglage, sans proxy.
            using var reservation = ReserverPortFerme();
            int port = ((IPEndPoint)reservation.LocalEndPoint!).Port;
            var r = ReglagesRapides.Charger(Path.GetTempPath());
            using var court = new HttpClient(new SocketsHttpHandler { ConnectTimeout = r.SondeConnexion, UseProxy = false })
                { Timeout = TimeSpan.FromSeconds(2) };
            var chrono = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<Exception>(() => court.GetAsync($"http://127.0.0.1:{port}/api/estado"));
            long ms = chrono.ElapsedMilliseconds;
            _sortie.WriteLine($"Sonde courte sur un port fermé : {ms} ms.");
            Assert.True(ms < 1500, $"{ms} ms");
        }

        // ─── L0 : préchauffage ──────────────────────────────────────────────────────────────

        [Fact]
        public void La_liste_des_fichiers_suit_les_dossiers_réglés()
        {
            string jeu = Dossier();
            try
            {
                Fichier(jeu, "GameAssembly.dll");
                Fichier(jeu, "Dofus.exe");
                Fichier(jeu, "notes.txt");
                Fichier(jeu, Path.Combine("MelonLoader", "net6", "MelonLoader.dll"));
                Fichier(jeu, Path.Combine("MelonLoader", "net6", "sous", "Profond.dll"));
                Fichier(jeu, Path.Combine("MelonLoader", "net35", "Ancien.dll"));
                Fichier(jeu, Path.Combine("Mods", "Astresang.dll"));
                Fichier(jeu, Path.Combine("dotnet", "shared", "Microsoft.NETCore.App", "6.0.36", "coreclr.dll"));

                var liste = Precalentado.Ficheros(jeu, ReglagesRapides.Charger(Path.GetTempPath()).DossiersPrechauffes)
                    .Select(p => Path.GetRelativePath(jeu, p).Replace('\\', '/')).OrderBy(p => p).ToList();
                Assert.Equal(new[]
                {
                    "Dofus.exe", "GameAssembly.dll", "MelonLoader/net6/MelonLoader.dll", "MelonLoader/net6/sous/Profond.dll",
                    "Mods/Astresang.dll", "dotnet/shared/Microsoft.NETCore.App/6.0.36/coreclr.dll",
                }.OrderBy(p => p), liste);

                // Un même dossier réglé deux fois : chaque fichier une fois.
                var doubles = new[] { new DossierPrechauffe("Mods", "*.dll", false), new DossierPrechauffe("Mods", "*.*", false), new DossierPrechauffe("absent", "*.dll", true) };
                Assert.Single(Precalentado.Ficheros(jeu, doubles));
            }
            finally { Effacer(jeu); }
        }

        [Fact]
        public void Le_préchauffage_crée_la_section_d_une_vraie_DLL_et_pas_d_un_faux_fichier()
        {
            if (!OperatingSystem.IsWindows()) return;
            string jeu = Dossier();
            try
            {
                // Une vraie image PE (une DLL de .NET) et un faux fichier au nom de DLL.
                File.Copy(typeof(object).Assembly.Location, Path.Combine(jeu, "Vraie.dll"));
                Fichier(jeu, "Fausse.dll");
                var r = Precalentado.Hacer(jeu, new ReglagesRapides(new JsonObject()));
                Assert.Equal(2, r.Total);
                Assert.Equal(1, r.Faits);
            }
            finally { Effacer(jeu); }
        }

        [Fact]
        public void Le_journal_horodaté_s_écrit_dans_son_dossier()
        {
            string dossier = Dossier();
            string? avant = Precalentado.Registro.Dossier;
            try
            {
                Precalentado.Registro.Dossier = dossier;
                Precalentado.Registro.Escribir("[Essai] DL-16");
                string chemin = Precalentado.Registro.Chemin;
                Assert.StartsWith(dossier, chemin);
                string texte = File.ReadAllText(chemin);
                Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}  \[Essai\] DL-16", texte);
            }
            finally
            {
                Precalentado.Registro.Dossier = avant;
                Effacer(dossier);
            }
        }

        // ─── Banc de mesures (seulement sur demande : ASTRESANG_BANC_DL16=<dossier du jeu>) ──

        /// <summary>
        /// Mesures de l'étape DL-16, sans fenêtre ni jeu : préchauffage du vrai dossier du jeu (lecture seule, rien
        /// d'exécuté) et sonde d'un port fermé avec l'ancien et le nouveau client. Sauté sans la variable.
        /// </summary>
        [Fact]
        public async Task Banc_de_mesures_DL16()
        {
            string? jeu = Environment.GetEnvironmentVariable("ASTRESANG_BANC_DL16");
            if (string.IsNullOrWhiteSpace(jeu) || !Directory.Exists(jeu)) return;
            var reglages = ReglagesRapides.Charger(Path.GetTempPath());

            for (int i = 1; i <= 3; i++)
            {
                var p = Precalentado.Hacer(jeu, reglages);
                _sortie.WriteLine($"BANC prechauffage passage {i} : {p.Faits}/{p.Total} fichiers en {p.Millisecondes} ms (le plus lent {p.PlusLentMs} ms)");
            }
            var sansDotnet = new ReglagesRapides(new JsonObject());
            var q = Precalentado.Hacer(jeu, sansDotnet);
            _sortie.WriteLine($"BANC prechauffage liste du 16/10 (sans dotnet) : {q.Faits}/{q.Total} fichiers en {q.Millisecondes} ms");

            using var reservation = ReserverPortFerme();
            int port = ((IPEndPoint)reservation.LocalEndPoint!).Port;
            using var ancien = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var nouveau = new HttpClient(new SocketsHttpHandler { ConnectTimeout = reglages.SondeConnexion, UseProxy = false })
                { Timeout = TimeSpan.FromSeconds(2) };
            foreach (var (nom, client) in new[] { ("ancienne sonde (2 s)", ancien), ("nouvelle sonde (300 ms)", nouveau) })
            {
                for (int i = 1; i <= 3; i++)
                {
                    var chrono = Stopwatch.StartNew();
                    try { await client.GetAsync($"http://127.0.0.1:{port}/api/estado"); } catch { }
                    _sortie.WriteLine($"BANC {nom}, port fermé, essai {i} : {chrono.ElapsedMilliseconds} ms");
                }
            }

            var d = new DemarrageServeur();
            var c2 = Stopwatch.StartNew();
            _ = Program.PreparerServeur(true, () => Task.Delay(4000), d);
            _sortie.WriteLine($"BANC avant la fenêtre, serveur de 4 s en arrière-plan : {c2.ElapsedMilliseconds} ms");
            var c3 = Stopwatch.StartNew();
            await Program.PreparerServeur(false, () => Task.Delay(4000), new DemarrageServeur());
            _sortie.WriteLine($"BANC avant la fenêtre, serveur de 4 s attendu (comme avant) : {c3.ElapsedMilliseconds} ms");
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        internal static Socket ReserverPortFerme()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.ExclusiveAddressUse = true;
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static string Dossier()
        {
            string d = Path.Combine(Path.GetTempPath(), "dl16-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        private static void Fichier(string racine, string relatif)
        {
            string p = Path.Combine(racine, relatif);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "x");
        }

        private static void Effacer(string d)
        {
            try { Directory.Delete(d, true); } catch (Exception) { }
        }
    }
}

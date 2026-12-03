using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;
using Astresang.Launcher;
using Astresang.Launcher.Controle;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Controle;
using Astresang.Server.Admin.ComptesDeJeu;
using Astresang.Server.Admin.ModsDuJeu;
using Astresang.Server.Comptes;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Astresang.Tests.Launcher.MisesAJour;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Launcher.Controle
{
    /// <summary>
    /// Le contrôle des fichiers du jeu dans le launcher (étape DL-12) : de bout en bout, le vrai launcher (chaîne de lancement,
    /// étapes « controle » et « modules ») contre le vrai serveur (routes <c>v1/controle/…</c> de DP-30, jeton du launcher, fiche,
    /// badge) et, pour les fichiers modifiés, une vraie liste signée servie sur 127.0.0.1 (banc de DL-08). Seul le démarrage du
    /// jeu et la lecture des modules sont des faux.
    /// </summary>
    [Collection("Secrets")]
    public sealed class ControleDuJeuLanceurTests : IDisposable
    {
        private const string Appareil = "pc-controle";

        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private readonly MagasinSignaux _signaux;
        private readonly MagasinFiches _fiches;
        private readonly List<(string Texte, long Compte)> _alertes = new();
        private readonly string _etat = Path.Combine(Path.GetTempPath(), "dl12-etat-" + Guid.NewGuid().ToString("N"));
        private DateTime _maintenant = new(2026, 11, 19, 23, 0, 0, DateTimeKind.Utc);

        public ControleDuJeuLanceurTests()
        {
            ServiceComptes.Actuel = _b.Service;
            _signaux = new MagasinSignaux(_b.Magasin.Conexion);
            _fiches = new MagasinFiches(_b.Magasin.Conexion);
            ServiceControle.PourLesTests(_signaux, (compte, quand, auteur, texte) => _fiches.AjouterNote(compte, quand, 0, auteur, texte),
                () => _maintenant, (texte, compte) => { lock (_alertes) _alertes.Add((texte, compte)); });
        }

        public void Dispose()
        {
            ServiceControle.PourLesTests(null);
            ServiceComptes.Actuel = _avant;
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_etat, true); } catch (Exception) { }
        }

        // ─── Le banc ────────────────────────────────────────────────────────────────────────

        /// <summary>Le fil du launcher branché sur le serveur dans ce processus (même porte que l'écouteur HAAPI), avec la trace des envois.</summary>
        private sealed class TransportServeur : ITransportLanceur
        {
            private readonly string _ip;
            public TransportServeur(string ip) => _ip = ip;
            public List<(string Route, string Corps)> Envois { get; } = new();

            public Task<(bool Arrivee, int Http, string Json)> Envoyer(HttpMethod m, string route, string corps, TimeSpan d, CancellationToken a)
            {
                lock (Envois) Envois.Add((route, corps));
                var r = ControlApi.Responder(ContratLanceur.Prefixe + route, m.Method, corps, null, _ip);
                return Task.FromResult(r == null ? (false, 0, "") : (true, r.Value.Codigo, r.Value.Json));
            }
        }

        /// <summary>Un faux lecteur des modules : la liste donnée, comme la rendrait Windows pour le jeu.</summary>
        private sealed class LecteurDonne : ILecteurModules
        {
            private readonly IReadOnlyList<string> _modules;
            public LecteurDonne(params string[] modules) => _modules = modules;
            public int Lectures;
            public IReadOnlyList<string>? Lire(int pid, string exe) { Interlocked.Increment(ref Lectures); return _modules; }
        }

        /// <summary>Les modules d'un vrai Dofus avec MelonLoader, Discord et un pilote graphique (rien à signaler).</summary>
        private static string[] ModulesPropres(string jeu) => new[]
        {
            Path.Combine(jeu, "Dofus.exe"), @"C:\WINDOWS\SYSTEM32\ntdll.dll", @"C:\WINDOWS\System32\KERNEL32.DLL",
            Path.Combine(jeu, "UnityPlayer.dll"), Path.Combine(jeu, "GameAssembly.dll"), Path.Combine(jeu, "version.dll"),
            Path.Combine(jeu, "MelonLoader", "net6", "MelonLoader.NativeHost.dll"), Path.Combine(jeu, "dotnet", "host", "fxr", "6.0.36", "hostfxr.dll"),
            @"D:\Applis\Discord\app-1.0.9\modules\discord_hook\DiscordHook64.dll",
            @"C:\WINDOWS\System32\DriverStore\FileRepository\nv_dispi.inf_amd64\nvldumdx.dll",
        };

        /// <summary>Réglages d'essai : état dans un dossier temporaire, relevé des modules tout de suite ; <paramref name="modules"/> s'ajoute à « modules ».</summary>
        private ReglagesControle Reglages(string modules = "")
            => ReglagesControle.Depuis("{ \"etat\": { \"dossier\": " + JsonSerializer.Serialize(_etat) + " }, "
                + "\"modules\": { \"premier_releve_secondes\": 0, \"entre_releves_secondes\": 0, \"releves\": 1" + modules + " } }");

        private (string Jeton, long Id, TransportServeur Fil) Joueur()
        {
            long id = _b.Actif();
            return (LauncherTests.EntrerLauncher(_b, id, appareil: Appareil), id, new TransportServeur(_b.Ip));
        }

        /// <summary>Un lancement complet : la vraie chaîne par défaut, avec le contrôle branché comme dans la fenêtre.</summary>
        private async Task<(ResultatLancement Res, ContexteLancement C, FauxDemarreur D)> Lancer(
            string jeton, ITransportLanceur fil, string dossierJeu, ReglagesControle r, Func<IReferenceJeu?>? reference = null, ILecteurModules? lecteur = null)
        {
            var R = ReglagesLanceur.Actuels;
            var d = new FauxDemarreur();
            var services = new ServicesLancement
            {
                Client = new ClientLanceur(fil, R),
                Chercheur = new ChercheurClient(new PreferencesEnMemoire(), R, () => dossierJeu),
                Demarreur = d, Ecran = () => (1920, 1080), DrapeauxPacks = _ => "", EmpreintesTls = () => Array.Empty<string>(),
            };
            var chaine = ControleDuJeu.Brancher(EtapesParDefaut.Chaine(services), fil, r, reference ?? (() => null), lecteur ?? new LecteurDonne(ModulesPropres(dossierJeu)));
            var c = new ContexteLancement { Jeton = jeton, Appareil = Appareil, Idioma = "fr" };
            var res = await chaine.Lancer(c);
            return (res, c, d);
        }

        private static async Task Fermer(ContexteLancement c, FauxDemarreur d)
        {
            if (c.Extra.TryGetValue(EtapeModules.CleReleve, out var t) && t is Task<ReleveModules> releve) await releve.WaitAsync(TimeSpan.FromSeconds(10));
            d.Fermer();
            await c.FinDuJeu.WaitAsync(TimeSpan.FromSeconds(10));
        }

        private static RapportControle Rapport(ContexteLancement c) => (RapportControle)c.Extra[EtapeControle.CleRapport];

        private static void Poser(string dossier, string relatif, byte[] contenu)
        {
            string chemin = Path.Combine(dossier, relatif.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllBytes(chemin, contenu);
        }

        /// <summary>Un jeu installé depuis une vraie liste signée : client (exe, deux bundles) et mod (les deux DLL autorisées).</summary>
        private static async Task<(ServiceDistribution S, ReferenceSignee Ref)> Installer(DepotEssai d)
        {
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(5000, 1)), ("Dofus_Data/a.bundle", DepotEssai.Octets(70000, 2)), ("Dofus_Data/b.bundle", DepotEssai.Octets(30000, 3))),
                      d.Paquet("mod", "1", ("Mods/Astresang.dll", DepotEssai.Octets(4000, 4)), ("Mods/AstresangJournal.dll", DepotEssai.Octets(3000, 5))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, new[] { "client", "mod" }, reparer: false, null, CancellationToken.None);
            return (s, new ReferenceSignee(s, new[] { "client", "mod" }));
        }

        // ─── La preuve : DLL inconnue refusée ───────────────────────────────────────────────

        [Fact]
        public async Task Une_DLL_inconnue_refuse_le_jeu_avec_son_nom_sans_prendre_de_ticket()
        {
            var (jeton, id, fil) = Joueur();
            using var jeu = new FauxJeu();
            Poser(jeu.Dossier, "Mods/Astresang.dll", Encoding.UTF8.GetBytes("le mod du serveur"));
            Poser(jeu.Dossier, "Mods/Triche.dll", Encoding.UTF8.GetBytes("un mod en trop"));

            var (res, c, d) = await Lancer(jeton, fil, jeu.Dossier, Reglages());

            Assert.False(res.Ok);
            Assert.Equal((EtapeControle.NomEtape, EtapeControle.MotifModInconnu), (res.EtapeEchouee, res.Motif));
            Assert.Equal(0, d.Demarrages);
            Assert.DoesNotContain(fil.Envois, e => e.Route == ContratLanceur.RouteTicket);   // refusé avant le ticket
            string message = MessageRefus.Lire(c)!;
            Assert.Contains("Triche.dll", message);
            Assert.Contains("Mods", message);
            Assert.DoesNotContain("Astresang.dll", message);
            Assert.DoesNotContain(TextesLanceur.MarqueManquant, message);

            // Le serveur a noté la fiche (mod inconnu), sans badge ni sanction ; aucun dossier du PC n'est parti.
            Assert.Contains("Triche.dll", Assert.Single(_fiches.Notes(id)).Texte);
            Assert.Equal(TypeSignal.ModInconnu, Assert.Single(_signaux.Liste(id)).Type);
            Assert.False(_signaux.ABadge(id));
            Assert.True(_b.Service.ControlerEntree(id, _b.Ip).Permis);
            Assert.DoesNotContain(fil.Envois, e => e.Corps.Contains(jeu.Dossier.Replace("\\", "\\\\")) || e.Corps.Contains(Path.GetFileName(jeu.Dossier)));

            // Le mod retiré : le jeu se lance.
            File.Delete(Path.Combine(jeu.Dossier, "Mods", "Triche.dll"));
            var (ok, c2, d2) = await Lancer(jeton, fil, jeu.Dossier, Reglages());
            Assert.True(ok.Ok, $"{ok.EtapeEchouee} : {ok.Motif}");
            Assert.Equal(1, d2.Demarrages);
            Assert.Null(MessageRefus.Lire(c2));
            await Fermer(c2, d2);
        }

        [Fact]
        public async Task Une_DLL_de_Plugins_est_refusee_et_ce_que_le_chargeur_ne_prend_pas_n_est_pas_juge()
        {
            var (jeton, _, fil) = Joueur();
            using var jeu = new FauxJeu();
            Poser(jeu.Dossier, "Plugins/Injecteur.dll", Encoding.UTF8.GetBytes("x"));
            var (res, c, _) = await Lancer(jeton, fil, jeu.Dossier, Reglages());
            Assert.Equal(EtapeControle.MotifModInconnu, res.Motif);
            Assert.Contains("Injecteur.dll", MessageRefus.Lire(c));

            // Un fichier d'un autre type dans Mods, ou une DLL dans un sous-dossier, n'est pas chargé : pas jugé.
            File.Delete(Path.Combine(jeu.Dossier, "Plugins", "Injecteur.dll"));
            Poser(jeu.Dossier, "Mods/lisez-moi.txt", Encoding.UTF8.GetBytes("x"));
            Poser(jeu.Dossier, "Mods/vieux/Ancien.dll", Encoding.UTF8.GetBytes("x"));
            var (ok, c2, d2) = await Lancer(jeton, fil, jeu.Dossier, Reglages());
            Assert.True(ok.Ok, $"{ok.EtapeEchouee} : {ok.Motif}");
            Assert.Equal(0, Rapport(c2).Mods);
            await Fermer(c2, d2);
        }

        // ─── La preuve : fichier modifié réparé (badge du staff) ────────────────────────────

        [Fact]
        public async Task Un_fichier_modifie_est_signale_en_silence_repare_et_le_staff_voit_le_badge()
        {
            var (jeton, id, fil) = Joueur();
            using var depot = new DepotEssai();
            var (_, reference) = await Installer(depot);
            string bundle = depot.Chemin("Dofus_Data/a.bundle");
            string bon = Empreinte.DeFichier(bundle);

            // Quelqu'un change le fichier (même taille, autre contenu).
            byte[] triche = File.ReadAllBytes(bundle);
            triche[100] ^= 0x5A;
            File.WriteAllBytes(bundle, triche);
            File.SetLastWriteTimeUtc(bundle, DateTime.UtcNow.AddMinutes(5));

            var (res, c, d) = await Lancer(jeton, fil, depot.Jeu, Reglages(), () => reference);
            Assert.True(res.Ok, $"{res.EtapeEchouee} : {res.Motif}");   // le jeu se lance : rien d'automatique, rien de dit
            Assert.Null(MessageRefus.Lire(c));
            var rapport = Rapport(c);
            Assert.Equal((1, 1, "verifies"), (rapport.Modifies, rapport.Repares, rapport.Fichiers));
            Assert.Equal(bon, Empreinte.DeFichier(bundle));               // réparé, depuis la liste signée

            var s = Assert.Single(_signaux.Liste(id));
            Assert.Equal(TypeSignal.FichierModifie, s.Type);
            Assert.Equal("a.bundle", s.Fichier);                          // le nom seul
            Assert.Equal(Empreinte.DeOctets(triche), s.Empreinte);        // l'empreinte du fichier trafiqué, pour le staff
            Assert.True(_signaux.ABadge(id));                             // badge « suspect » pour le staff
            Assert.Contains("a.bundle", Assert.Single(_fiches.Notes(id)).Texte);
            Assert.Single(_alertes);
            Assert.True(_b.Service.ControlerEntree(id, _b.Ip).Permis);
            await Fermer(c, d);

            // Le lancement suivant : réparé, rien de nouveau, et rien n'est relu.
            var (res2, c2, d2) = await Lancer(jeton, fil, depot.Jeu, Reglages(), () => reference);
            Assert.True(res2.Ok);
            Assert.Equal(0, Rapport(c2).Alertes);
            Assert.Single(_signaux.Liste(id));
            await Fermer(c2, d2);
        }

        [Fact]
        public async Task Un_fichier_efface_est_repare_sans_signal_et_un_fichier_touche_mais_identique_ne_dit_rien()
        {
            var (jeton, id, fil) = Joueur();
            using var depot = new DepotEssai();
            var (_, reference) = await Installer(depot);
            File.Delete(depot.Chemin("Dofus_Data/b.bundle"));                                        // un antivirus, un disque qui lâche
            File.SetLastWriteTimeUtc(depot.Chemin("Dofus_Data/a.bundle"), DateTime.UtcNow.AddDays(1)); // date changée, contenu pareil

            var (res, c, d) = await Lancer(jeton, fil, depot.Jeu, Reglages(), () => reference);
            Assert.True(res.Ok);
            var r = Rapport(c);
            Assert.Equal((0, 1, 1), (r.Modifies, r.Manquants, r.Repares));
            Assert.True(File.Exists(depot.Chemin("Dofus_Data/b.bundle")));
            Assert.Empty(_signaux.Liste(id));
            Assert.Empty(_fiches.Notes(id));
            await Fermer(c, d);
        }

        [Fact]
        public async Task Une_nouvelle_version_publiee_n_est_pas_une_fausse_alerte()
        {
            var (jeton, id, fil) = Joueur();
            using var depot = new DepotEssai();
            var (_, _) = await Installer(depot);
            // La version 2 du client change a.bundle ; le PC a encore la version 1 (la mise à jour n'est pas passée).
            depot.Publier(depot.Paquet("client", "2", ("Dofus.exe", DepotEssai.Octets(5000, 1)), ("Dofus_Data/a.bundle", DepotEssai.Octets(70000, 9)), ("Dofus_Data/b.bundle", DepotEssai.Octets(30000, 3))),
                          depot.Paquet("mod", "1", ("Mods/Astresang.dll", DepotEssai.Octets(4000, 4)), ("Mods/AstresangJournal.dll", DepotEssai.Octets(3000, 5))));
            var reference = new ReferenceSignee(depot.Service(), new[] { "client", "mod" });

            var (res, c, d) = await Lancer(jeton, fil, depot.Jeu, Reglages(), () => reference);
            Assert.True(res.Ok);
            Assert.Equal(0, Rapport(c).Alertes);
            Assert.Empty(_signaux.Liste(id));
            await Fermer(c, d);
        }

        // ─── La preuve : aucune fausse alerte sur 3 lancements ──────────────────────────────

        [Fact]
        public async Task Trois_lancements_d_un_jeu_propre_ne_donnent_aucune_alerte()
        {
            var (jeton, id, fil) = Joueur();
            using var depot = new DepotEssai();
            var (_, reference) = await Installer(depot);
            // Ce qu'un joueur a normalement dans son dossier, hors de la liste : réglages, journaux, captures.
            Poser(depot.Jeu, "UserData/MelonPreferences.cfg", Encoding.UTF8.GetBytes("[x]"));
            Poser(depot.Jeu, "MelonLoader/Latest.log", Encoding.UTF8.GetBytes("journal"));
            Poser(depot.Jeu, "UserData/captures/ecran.png", DepotEssai.Octets(2000, 7));
            var lecteur = new LecteurDonne(ModulesPropres(depot.Jeu));

            for (int lancement = 1; lancement <= 3; lancement++)
            {
                var (res, c, d) = await Lancer(jeton, fil, depot.Jeu, Reglages(), () => reference, lecteur);
                Assert.True(res.Ok, $"lancement {lancement} : {res.EtapeEchouee} : {res.Motif}");
                Assert.Equal(1, d.Demarrages);
                var r = Rapport(c);
                Assert.Equal("serveur", r.SourceListes);
                Assert.Equal("verifies", r.Fichiers);
                Assert.Equal((2, 0, 0, 0, 0), (r.Mods, r.Interdits, r.Modifies, r.Manquants, r.SignauxEnvoyes));
                Assert.True(r.ModsJugesParLeServeur);
                await Fermer(c, d);
                var releve = await ((Task<ReleveModules>)c.Extra[EtapeModules.CleReleve]);
                Assert.Equal(1, releve.Releves);
                Assert.Empty(releve.Signales);
            }

            Assert.Empty(_signaux.Liste(id));
            Assert.Empty(_fiches.Notes(id));
            Assert.False(_signaux.ABadge(id));
            Assert.Empty(_alertes);
            Assert.DoesNotContain(fil.Envois, e => e.Route.EndsWith("/signal", StringComparison.Ordinal));
            Assert.Equal(3, lecteur.Lectures);
        }

        // ─── Fichiers interdits et modules greffés : discret ────────────────────────────────

        [Fact]
        public async Task Un_fichier_interdit_est_signale_sans_rien_dire_au_joueur()
        {
            var (jeton, id, fil) = Joueur();
            using var jeu = new FauxJeu();
            Poser(jeu.Dossier, "Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"));
            Poser(jeu.Dossier, "UserData/tables/dofus.CT", Encoding.UTF8.GetBytes("table"));

            var (res, c, d) = await Lancer(jeton, fil, jeu.Dossier, Reglages());
            Assert.True(res.Ok);
            Assert.Null(MessageRefus.Lire(c));
            Assert.Equal(1, Rapport(c).Interdits);
            var s = Assert.Single(_signaux.Liste(id));
            Assert.Equal((TypeSignal.FichierInterdit, "dofus.CT"), (s.Type, s.Fichier));
            Assert.True(_signaux.ABadge(id));
            Assert.DoesNotContain(fil.Envois, e => e.Corps.Contains("tables"));   // le nom seul, jamais le chemin
            await Fermer(c, d);
        }

        [Fact]
        public async Task Un_programme_greffe_sur_le_jeu_est_signale_apres_le_lancement_et_seulement_lui()
        {
            var (jeton, id, fil) = Joueur();
            using var jeu = new FauxJeu();
            var modules = ModulesPropres(jeu.Dossier).Append(@"C:\Program Files\Cheat Engine 7.5\speedhack-x86_64.dll").ToArray();

            var (res, c, d) = await Lancer(jeton, fil, jeu.Dossier, Reglages(), lecteur: new LecteurDonne(modules));
            Assert.True(res.Ok);
            var releve = await ((Task<ReleveModules>)c.Extra[EtapeModules.CleReleve]).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(new[] { "speedhack-x86_64.dll" }, releve.Signales);

            var s = Assert.Single(_signaux.Liste(id));
            Assert.Equal((TypeSignal.OutilDetecte, "speedhack-x86_64.dll"), (s.Type, s.Fichier));
            Assert.True(_signaux.ABadge(id));
            // Les autres modules ne quittent jamais le PC, ni le dossier de l'outil.
            string envoye = string.Join("\n", fil.Envois.Where(e => e.Route.EndsWith("/signal", StringComparison.Ordinal)).Select(e => e.Corps));
            Assert.DoesNotContain("KERNEL32", envoye);
            Assert.DoesNotContain("Discord", envoye);
            Assert.DoesNotContain("Cheat Engine", envoye);
            await Fermer(c, d);
        }

        [Fact]
        public void Une_DLL_du_dossier_hors_liste_n_est_signalee_que_si_le_reglage_est_allume()
        {
            using var jeu = new FauxJeu();
            var listes = new ListesRecues { Revision = "r", FichiersInterdits = new[] { new LigneControle("speedhack*.dll", "") } };
            var greffee = Path.Combine(jeu.Dossier, "greffe.dll");
            var modules = ModulesPropres(jeu.Dossier).Append(greffee).ToList();
            var duJeu = new HashSet<string>(new[]
            {
                "DOFUS.EXE", "UNITYPLAYER.DLL", "GAMEASSEMBLY.DLL", "VERSION.DLL",
                // Le chargeur les liste : depuis le lot L01 ces dossiers ne sont plus ignorés en bloc.
                "MELONLOADER/NET6/MELONLOADER.NATIVEHOST.DLL", "DOTNET/HOST/FXR/6.0.36/HOSTFXR.DLL",
            }, StringComparer.Ordinal);

            var eteint = Reglages(", \"signaler_inconnus_du_dossier\": false"); // allumé par défaut depuis le lot L01 (INV-363)
            Assert.Empty(JugeModules.Juger(modules, jeu.Dossier, listes, eteint, duJeu, CacheEmpreintes.EnMemoire()));
            var allume = Reglages(", \"signaler_inconnus_du_dossier\": true");
            Assert.Equal(new[] { "greffe.dll" }, JugeModules.Juger(modules, jeu.Dossier, listes, allume, duJeu, CacheEmpreintes.EnMemoire()).Select(f => f.Nom));
            // Sans liste signée : jamais (on ne sait pas ce qui est du jeu).
            Assert.Empty(JugeModules.Juger(modules, jeu.Dossier, listes, allume, null, CacheEmpreintes.EnMemoire()));
        }

        // ─── Serveur ancien, contrôle coupé, serveur muet ───────────────────────────────────

        private static FauxTransport ServeurDeTheatre()
            => new FauxTransport()
                .Repondre(ContratLanceur.RouteEtat, 200, "{\"version\":\"x\"}")
                .Repondre(ContratLanceur.RouteTicket, 200, "{\"instancia\":3,\"hash\":\"" + new string('a', 64) + "\",\"compte\":7,\"role\":1}")
                .Repondre(ContratLanceur.RouteFin, 200, "{}");

        [Fact]
        public async Task Contrôle_coupé_ou_serveur_ancien_le_jeu_se_lance_et_serveur_muet_les_listes_gardées_jugent()
        {
            using var jeu = new FauxJeu();
            Poser(jeu.Dossier, "Mods/Triche.dll", Encoding.UTF8.GetBytes("x"));
            var r = Reglages();

            // Contrôle coupé (503 controle) : jamais de refus sans avis.
            var coupe = ServeurDeTheatre().Repondre("v1/controle/listes", 503, "{\"code\":\"controle\"}").Repondre("v1/controle/mods", 503, "{\"code\":\"controle\"}");
            var (a, ca, da) = await Lancer("j", coupe, jeu.Dossier, r);
            Assert.True(a.Ok, a.Motif);
            Assert.Equal("aucune", Rapport(ca).SourceListes);
            await Fermer(ca, da);

            // Serveur d'avant DP-30 (404 route) : pareil.
            var ancien = ServeurDeTheatre().Repondre("v1/controle/listes", 404, "{\"code\":\"route\"}").Repondre("v1/controle/mods", 404, "{\"code\":\"route\"}");
            var (b, cb, db) = await Lancer("j", ancien, jeu.Dossier, r);
            Assert.True(b.Ok, b.Motif);
            await Fermer(cb, db);

            // Muet sans aucune liste jamais reçue : on ne refuse pas sans savoir.
            var muet = ServeurDeTheatre();
            var (m, cm, dm) = await Lancer("j", muet, jeu.Dossier, r);
            Assert.True(m.Ok, m.Motif);
            await Fermer(cm, dm);

            // Des listes reçues une fois, puis le serveur se tait sur le contrôle : les listes gardées refusent le mod.
            var listes = "{\"version\":\"v1\",\"revision\":\"0123456789abcdef\",\"modsAutorises\":[{\"nom\":\"Astresang\",\"empreinte\":\"\"}],\"fichiersInterdits\":[]}";
            var bavard = ServeurDeTheatre().Repondre("v1/controle/listes", 200, listes).Repondre("v1/controle/mods", 200, "{\"permis\":true,\"inconnus\":[]}");
            var (v, cv, dv) = await Lancer("j", bavard, jeu.Dossier, r);
            Assert.True(v.Ok);
            Assert.True(File.Exists(ListesRecues.CheminDans(_etat)));
            await Fermer(cv, dv);

            var (refus, cr, dr) = await Lancer("j", ServeurDeTheatre(), jeu.Dossier, r);
            Assert.Equal(EtapeControle.MotifModInconnu, refus.Motif);
            Assert.Equal("gardees", Rapport(cr).SourceListes);
            Assert.Contains("Triche.dll", MessageRefus.Lire(cr));
            Assert.Equal(0, dr.Demarrages);
        }

        [Fact]
        public async Task Coupé_par_son_réglage_le_contrôle_ne_se_branche_pas()
        {
            using var jeu = new FauxJeu();
            Poser(jeu.Dossier, "Mods/Triche.dll", Encoding.UTF8.GetBytes("x"));
            var r = ReglagesControle.Depuis("{ \"actif\": false }");
            var chaine = ControleDuJeu.Brancher(new ChaineLancement().Ajouter(new EtapeClient(new ServicesLancement())), new FauxTransport(), r);
            Assert.DoesNotContain(EtapeControle.NomEtape, chaine.Noms);

            var branchee = ControleDuJeu.Brancher(EtapesParDefaut.Chaine(new ServicesLancement()), new FauxTransport(), Reglages());
            var noms = branchee.Noms.ToList();
            Assert.Equal(noms.IndexOf(EtapesParDefaut.Client) + 1, noms.IndexOf(EtapeControle.NomEtape));
            Assert.Equal(noms.IndexOf(EtapeControle.NomEtape) + 1, noms.IndexOf(EtapesParDefaut.Ticket));
            Assert.Equal(noms.IndexOf(EtapesParDefaut.Demarrage) + 1, noms.IndexOf(EtapeModules.NomEtape));
            await Task.CompletedTask;
        }

        // ─── Rapide ─────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Le_controle_rapide_ne_relit_pas_un_fichier_qui_n_a_pas_bouge()
        {
            var (jeton, _, fil) = Joueur();
            using var depot = new DepotEssai();
            var (s, reference) = await Installer(depot);
            for (int i = 0; i < 400; i++) Poser(depot.Jeu, $"UserData/f{i}.txt", Encoding.UTF8.GetBytes("x"));

            var (res, c, d) = await Lancer(jeton, fil, depot.Jeu, Reglages(), () => reference);
            Assert.True(res.Ok);
            var r = Rapport(c);
            Assert.Equal(5, r.FichiersRegardes);
            Assert.True(r.Millisecondes < 5000, $"{r.Millisecondes} ms");
            await Fermer(c, d);

            var etat = EtatInstallation.Charger(s.DossierEtat, depot.Jeu);
            var constat = ControleFichiers.Constater(depot.Jeu, (await reference.ListesAsync(CancellationToken.None))!, etat);
            Assert.Equal((5, 0), (constat.Regardes, constat.Relus));   // taille et date inchangées : rien n'est relu
        }

        /// <summary>
        /// L'essai sur un vrai dossier du jeu (lecture seule) : variable <c>DL12_CLIENT</c> = le dossier de <c>Dofus.exe</c>.
        /// Trois contrôles de suite par la vraie route du serveur, avec en plus une ligne « * + empreinte » pour mesurer le
        /// pire cas (toutes les DLL et EXE relues la première fois). Sans la variable, l'essai ne fait rien.
        /// </summary>
        [Fact]
        public async Task Essai_sur_un_vrai_dossier_du_jeu_trois_controles_sans_alerte()
        {
            string? client = Environment.GetEnvironmentVariable("DL12_CLIENT");
            if (string.IsNullOrEmpty(client) || !File.Exists(Path.Combine(client, "Dofus.exe"))) return;
            var (jeton, id, fil) = Joueur();
            var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(reglages);
            var change = reglages.Changer(ReglagesMods.FichiersInterdits, ReglagesMods.InterditsDeDepart + "\n*:" + new string('0', 64) + " # pire cas", "essai DL-12");
            Assert.True(change.Ok, change.Erreur);
            string? sortie = Environment.GetEnvironmentVariable("DL12_SORTIE");
            void Noter(string ligne) { Console.WriteLine(ligne); if (!string.IsNullOrEmpty(sortie)) File.AppendAllText(sortie, ligne + Environment.NewLine); }
            try
            {
                var etape = new EtapeControle(new ClientControle(fil, Reglages()), Reglages());
                for (int i = 1; i <= 3; i++)
                {
                    var c = new ContexteLancement { Jeton = jeton, Appareil = Appareil, Idioma = "fr", CheminClient = Path.Combine(client, "Dofus.exe") };
                    var r = await etape.Executer(c, CancellationToken.None);
                    var rapport = Rapport(c);
                    Noter($"[DL-12] {DateTime.Now:HH:mm:ss} contrôle {i} sur {client} : {(r.Ok ? "jeu permis" : "refusé " + r.Motif)} ; {rapport}");
                    Assert.True(r.Ok, r.Motif);
                    Assert.Equal(0, rapport.Alertes);
                }
                Assert.Empty(_signaux.Liste(id));
            }
            finally { ReglagesServeur.Remplacer(null); }
        }

        // ─── Les règles de jugement sont celles du serveur ──────────────────────────────────

        [Theory]
        [InlineData("UnityExplorer*.dll", "UnityExplorer.ML.IL2CPP.CoreCLR.dll")]
        [InlineData("UnityExplorer*.dll", "unityexplorer.dll")]
        [InlineData("*.CT", "table.ct")]
        [InlineData("*.CT", "Dofus.CTX")]
        [InlineData("a?c*.dll", "abcdef.dll")]
        [InlineData("a?c*.dll", "acdef.dll")]
        [InlineData("speedhack*.dll", "speedhack-x86_64.dll")]
        [InlineData("x.dll", "version.dll")]
        public void Les_motifs_se_jugent_comme_sur_le_serveur(string motif, string nom)
            => Assert.Equal(ListesControle.Correspond(motif, nom), ListesRecues.Correspond(motif, nom));

        [Fact]
        public void Les_listes_du_serveur_se_lisent_et_une_empreinte_epingle_le_mod()
        {
            const string sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            var corps = JsonDocument.Parse("{\"revision\":\"abcdefabcdefabcd\",\"modsAutorises\":[{\"nom\":\"Astresang\",\"empreinte\":\"\"},{\"nom\":\"Confort\",\"empreinte\":\"" + sha.ToUpperInvariant() + "\"}],"
                + "\"fichiersInterdits\":[{\"motif\":\"*.CT\",\"empreinte\":\"\"},{\"motif\":\"*\",\"empreinte\":\"" + sha + "\"}]}").RootElement;
            var l = ListesRecues.Lire(corps)!;
            Assert.True(l.ModAutorise(@"C:\Jeu\Mods\ASTRESANG.DLL", ""));
            Assert.True(l.ModAutorise("Confort.dll", sha));
            Assert.False(l.ModAutorise("Confort.dll", new string('f', 64)));
            Assert.False(l.ModAutorise("AstresangFix.dll", ""));
            Assert.NotNull(l.Interdit("x.CT", () => throw new InvalidOperationException("pas besoin d'empreinte")));
            Assert.NotNull(l.Interdit("renomme.dll", () => sha));
            Assert.Null(l.Interdit("renomme.dll", () => new string('f', 64)));
            Assert.True(l.DemandeEmpreinte("renomme.dll", new[] { ".dll" }));
            Assert.False(l.DemandeEmpreinte("image.png", new[] { ".dll" }));   // « * » : seulement les extensions réglées
            Assert.Null(ListesRecues.Lire(JsonDocument.Parse("{}").RootElement));
        }

        // ─── Rien en dur ────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_phrases_et_les_reglages_sont_dans_leurs_fichiers()
        {
            var t = PhrasesControle.Charger();
            Assert.DoesNotContain(TextesLanceur.MarqueManquant, t.ModsRefuses(new[] { "A.dll" }, new[] { "Mods", "Plugins" }));
            Assert.DoesNotContain(TextesLanceur.MarqueManquant, t.ModsRefuses(new[] { "A.dll", "B.dll" }, new[] { "Mods" }));
            Assert.Contains("Mods ou Plugins", t.ModsRefuses(new[] { "A.dll" }, new[] { "Mods", "Plugins" }));

            var lanceur = TextesLanceur.Charger("fr");
            foreach (string cle in new[] { "lancement.etape." + EtapeControle.NomEtape, "lancement.etape." + EtapeModules.NomEtape, "motifs." + EtapeControle.MotifModInconnu })
                Assert.True(lanceur.A(cle), cle);

            // Le fichier embarqué donne les mêmes valeurs que les replis du code.
            var embarque = ReglagesControle.Charger(Path.Combine(_etat, "aucun"));
            var replis = ReglagesControle.Depuis("{}");
            Assert.Equal(replis.DossiersMods, embarque.DossiersMods);
            Assert.Equal(replis.RouteMods, embarque.RouteMods);
            Assert.Equal(replis.RouteSignal, embarque.RouteSignal);
            Assert.Equal(replis.RouteListes, embarque.RouteListes);
            Assert.Equal(replis.PremierReleve, embarque.PremierReleve);
            Assert.Equal(replis.SignalerInconnusDuDossier, embarque.SignalerInconnusDuDossier);
            Assert.Equal(replis.FichiersParSignal, embarque.FichiersParSignal);
        }
    }
}

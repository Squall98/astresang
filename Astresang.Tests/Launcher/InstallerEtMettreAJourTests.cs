using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;
using Astresang.Publication;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Astresang.Launcher;
using Astresang.Launcher.Controle;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Ecrans;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Packs;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;
using Astresang.Launcher.UI.Installation;
using Astresang.Tests.Launcher.MisesAJour;
using Xunit;
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using TextBox = Avalonia.Controls.TextBox;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Lot L01 « Launcher : installer et mettre à jour » (étape DL-20) : INV-005, 236, 051, 054, 151, 153, 154, 363.
    /// Clés jetables, dépôt sur 127.0.0.1, faux Windows : aucun registre, aucun raccourci.
    /// </summary>
    public sealed class InstallerEtMettreAJourTests : IDisposable
    {
        private readonly string _racine = Path.Combine(Path.GetTempPath(), "astresang-dl20-" + Guid.NewGuid().ToString("N")[..8]);
        private readonly FauxWindows _windows = new();

        public InstallerEtMettreAJourTests() => Directory.CreateDirectory(_racine);

        public void Dispose()
        {
            try { Directory.Delete(_racine, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static byte[] O(string s) => Encoding.UTF8.GetBytes(s);

        private static ReglagesInstallation Installation(string json = "{}")
        {
            var racine = FichierJson.Embarque(ReglagesInstallation.Fichier);
            FichierJson.Fusionner(racine, (JsonObject)JsonNode.Parse(json)!);
            return new ReglagesInstallation(racine);
        }

        private string ExeTelecharge()
        {
            string f = Path.Combine(_racine, "telecharge", "Astresang.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, "faux launcher");
            return f;
        }

        private AssistantInstallation Assistant(long? libre = 500L << 30, string reglages = "{}")
            => new(new Installateur(Installation(reglages), _windows), TextesLanceur.Charger("fr"), _ => libre, ExeTelecharge());

        // ─── INV-005 : « Où installer Astresang ? » ──────────────────────────────────────────

        [Fact]
        public void L_ecran_se_montre_au_seul_paquet_joueur_pas_encore_installe()
        {
            Assert.True(AssistantInstallation.AProposer(_racine, paquetJoueur: true, Installation()));
            Assert.False(AssistantInstallation.AProposer(_racine, paquetJoueur: false, Installation()));
            Assert.False(AssistantInstallation.AProposer(_racine, true, Installation("{\"installation\":{\"proposer\":\"jamais\"}}")));
            Assert.True(AssistantInstallation.AProposer(_racine, false, Installation("{\"installation\":{\"proposer\":\"toujours\"}}")));

            string installe = Path.Combine(_racine, "installe");
            Assert.True(new Installateur(Installation(), _windows).Installer(installe, ExeTelecharge()).Reussie);
            Assert.False(AssistantInstallation.AProposer(installe, true, Installation()));
            // Les tests tournent sur la copie de développement : jamais un paquet joueur.
            Assert.False(PaquetJoueur.Est);
        }

        [Fact]
        public void Un_dossier_choisi_qui_sert_deja_ou_une_racine_recoit_un_sous_dossier()
        {
            var a = Assistant();
            string jeux = Path.Combine(_racine, "Jeux");
            Directory.CreateDirectory(jeux);
            Assert.Equal(jeux, a.DepuisLeChoix(jeux));   // vide : tel quel
            File.WriteAllText(Path.Combine(jeux, "autre.txt"), "x");
            Assert.Equal(Path.Combine(jeux, "Astresang"), a.DepuisLeChoix(jeux));
            string disque = Path.GetPathRoot(_racine)!;
            Assert.Equal(Path.Combine(disque, "Astresang"), a.DepuisLeChoix(disque));
        }

        [Fact]
        public void Le_dossier_se_juge_avant_d_installer()
        {
            string bon = Path.Combine(_racine, "Astresang");
            Assert.True(Assistant().Juger(bon).Permis);
            Assert.False(Assistant().Juger("").Permis);
            Assert.False(Assistant().Juger("Jeux\\Astresang").Permis);   // relatif : à quoi ?
            Assert.False(Assistant().Juger(Path.GetPathRoot(_racine)!).Permis);
            var (permis, phrase) = Assistant(libre: 2L << 30).Juger(bon);
            Assert.False(permis);
            Assert.Contains("14", phrase);
            Assert.True(Assistant(libre: null).Juger(bon).Permis);   // place illisible : on ne bloque pas
            string fichier = Path.Combine(_racine, "un-fichier");
            File.WriteAllText(fichier, "x");
            Assert.False(Assistant().Juger(fichier).Permis);
            foreach (string m in new[] { MotifsInstallation.DossierRefuse, MotifsInstallation.DossierPasEcrivable, MotifsInstallation.DossierPasVide, MotifsInstallation.Disque })
                Assert.True(TextesLanceur.Charger("fr").A("ouInstaller.motif." + m), m);
        }

        [Fact]
        public async Task Installer_puis_reinstaller_au_meme_endroit()
        {
            string dossier = Path.Combine(_racine, "Astresang");
            var a = Assistant();
            Assert.Equal("", await a.InstallerAsync(dossier));
            Assert.Equal(dossier, a.Faite!.DossierLauncher);
            Assert.Equal(dossier, Assistant().DossierPropose);   // relu dans l'inscription de Windows

            var bascule = new Bascule(dossier);
            bascule.Noter(new TemoinBascule { Contenu = "c", ExeAvant = "Astresang.exe", ExeApres = "Astresang.exe" });
            Assert.NotNull(bascule.EnAttente());
            Assert.Equal("", await Assistant().InstallerAsync(dossier));
            Assert.Null(bascule.EnAttente());   // réinstaller repart de zéro
        }

        [Fact]
        public void Une_installation_d_essai_n_ecrit_ni_ne_retire_rien_dans_Windows()
        {
            var r = Installation("{\"installation\":{\"inscrire_windows\":false,\"cle_desinstallation\":\"Astresang-essai-DL-20\"}}");
            var w = InscriptionWindows.Pour(r);
            Assert.IsNotType<InscriptionWindows>(w);
            Assert.Null(w.LireCommande(r.CleDesinstallation));
            Assert.IsType<InscriptionWindows>(InscriptionWindows.Pour(Installation()));   // seulement construite, jamais appelée
        }

        [Fact]
        public void Un_raccourci_refuse_par_Windows_ne_fait_pas_rater_l_installation()
        {
            _windows.RefuserRaccourcis = true;
            Assert.True(new Installateur(Installation(), _windows).Installer(Path.Combine(_racine, "A"), ExeTelecharge()).Reussie);
        }

        [AvaloniaFact]
        public async Task L_ecran_Ou_installer_installe_et_se_ferme()
        {
            string dossier = Path.Combine(_racine, "Mes jeux", "Astresang");
            var a = Assistant();
            var f = new FenetreInstallation(a, ReglagesLanceur.Actuels) { ChoisirDossier = () => Task.FromResult<string?>(dossier) };
            bool fermee = false;
            f.Closed += (_, _) => fermee = true;
            f.Show();
            var champ = Trouver<TextBox>(f, "ChampDossierInstallation");
            var bouton = Trouver<Button>(f, "BoutonInstaller");

            champ.Text = "pas un chemin complet";
            Dispatcher.UIThread.RunJobs();
            Assert.False(bouton.IsEnabled);

            Trouver<Button>(f, "BoutonParcourir").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(dossier, champ.Text);
            Assert.True(bouton.IsEnabled);
            foreach (var t in f.GetLogicalDescendants().OfType<TextBlock>()) Assert.DoesNotContain(TextesLanceur.MarqueManquant, t.Text ?? "");
            Capturer(f, "ou-installer");

            bouton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Attendre(() => fermee);
            Assert.True(File.Exists(Path.Combine(dossier, "Astresang.exe")));
        }

        [Fact]
        public async Task Le_premier_telechargement_coupe_apres_l_exe_reprend()
        {
            string dossier = Path.Combine(_racine, "Astresang");
            var res = new Installateur(Installation(), _windows).Installer(dossier, ExeTelecharge());
            File.WriteAllText(Path.Combine(res.DossierJeu, "Dofus.exe"), "arrivé seul");   // coupé avant Dofus_Data
            int appels = 0;
            var etape = new EtapePremierTelechargement(dossier, (_, _) => { appels++; return Task.FromResult(new IssueMiseAJour(IssuesMiseAJour.AJour)); });
            await etape.Executer(new ContexteLancement(), CancellationToken.None);
            Assert.Equal(1, appels);

            Directory.CreateDirectory(Path.Combine(res.DossierJeu, "Dofus_Data"));
            await etape.Executer(new ContexteLancement(), CancellationToken.None);
            Assert.Equal(1, appels);
        }

        // ─── INV-236 : le paquet joueur ──────────────────────────────────────────────────────

        [Fact]
        public void Le_projet_sait_publier_Astresang_exe_autonome_sans_toucher_a_l_exe_de_developpement()
        {
            var projet = System.Xml.Linq.XDocument.Load(Path.Combine(SocleLanceurTests.RacineDeLaSolution(), "Astresang.Launcher", "Astresang.Launcher.csproj"));
            var joueur = projet.Descendants("PropertyGroup").Single(g => ((string?)g.Attribute("Condition") ?? "").Contains("PaquetJoueur"));
            Assert.Equal("Astresang", (string?)joueur.Element("AssemblyName"));
            Assert.Equal("true", (string?)joueur.Element("SelfContained"));
            Assert.Equal("true", (string?)joueur.Element("SkipRootDeploy"));
            Assert.Equal("nouvelle", ReglagesLanceur.Charger(_racine).FenetrePaquetJoueur);
            Assert.Equal("nouvelle", ReglagesLanceur.Charger(_racine).FenetreParDefaut);   // D1b-165 : la copie de développement aussi (l'ancienne est refusée en production)
        }

        // ─── INV-051 : réparer, décors HD et 4K ──────────────────────────────────────────────

        private static string Hd(string nom) => TexturePack.Hd.RelativeFolder.Replace('\\', '/') + "/" + nom;

        private static PaquetAPublier[] Jeu(DepotEssai d, bool hd)
        {
            var p = new List<PaquetAPublier>
            {
                d.Paquet("chargeur", "1", ("version.dll", O("chargeur"))),
                d.Paquet("client", "3.6.10.11", ("Dofus.exe", O("exe")), ("Dofus_Data/StreamingAssets/version", O("Version=3.6.10.11\n"))),
                d.Paquet("mod", "1", ("Mods/Astresang.dll", O("mod-bon"))),
            };
            if (hd) p.Add(d.Paquet("hd", "3.6.10.11", (Hd("carte.bundle"), O("texture"))));
            return p.ToArray();
        }

        private EntretienDuJeu Entretien(DepotEssai d, bool hd = false, string? chemin = null)
            => new(() => d.Service(), () => chemin ?? d.Chemin("Dofus.exe"), () => (hd, false), _racine);

        [Fact]
        public async Task Reparer_remet_un_fichier_abime_a_taille_et_date_egales()
        {
            using var d = new DepotEssai();
            d.Publier(Jeu(d, hd: false));
            var e = Entretien(d);
            await e.ReparerAsync(null, default);
            string mod = d.Chemin("Mods/Astresang.dll");
            AbimerSansQueCaSeVoie(mod);

            var r = await e.ReparerAsync(null, default);
            Assert.Equal(1, r.Telecharges);
            Assert.Equal("mod-bon", File.ReadAllText(mod));
            Assert.Contains("1", new SuiviMiseAJour().Fin(r, decors: false));
        }

        [Fact]
        public async Task Les_decors_choisis_se_posent_avec_leur_repere_et_le_jeu_recoit_hdReady()
        {
            using var d = new DepotEssai();
            d.Publier(Jeu(d, hd: true));
            await Entretien(d).ReparerAsync(null, default);
            var packs = new TexturePackService(d.Jeu, Path.Combine(_racine, "cache"));
            Assert.Equal("", packs.LaunchFlags(useHd: true, use4k: false));

            await Entretien(d, hd: true).InstallerDecorsAsync(null, default);
            Assert.Equal(PackState.Installed, packs.Status(TexturePack.Hd).State);
            Assert.Equal(TexturePack.Hd.LaunchFlag, packs.LaunchFlags(useHd: true, use4k: false));
        }

        [Fact]
        public async Task La_mise_a_jour_au_lancement_pose_aussi_le_repere_du_pack_choisi()
        {
            using var d = new DepotEssai();
            d.Publier(Jeu(d, hd: true));
            var issue = await new MiseAJourAuLancement(d.Service()) { AvecLauncher = false }.FaireAsync(d.Jeu, true, false, null, default);
            Assert.Equal(IssuesMiseAJour.AJour, issue.Issue);
            Assert.Equal(TexturePack.Hd.LaunchFlag, new TexturePackService(d.Jeu, Path.Combine(_racine, "cache")).LaunchFlags(true, false));
        }

        [Fact]
        public async Task L_entretien_dit_pourquoi_il_ne_peut_pas()
        {
            using var d = new DepotEssai();
            d.Publier(Jeu(d, hd: false));
            async Task<string> Motif(Func<Task> f) => (await Assert.ThrowsAsync<DistributionException>(f)).Motif;
            Assert.Equal(MotifsDistribution.AucunPack, await Motif(() => Entretien(d).InstallerDecorsAsync(null, default)));
            Assert.Equal(MotifsDistribution.PaquetAbsent, await Motif(() => Entretien(d, hd: true).InstallerDecorsAsync(null, default)));
            Assert.Equal(MotifsDistribution.JeuIntrouvable, await Motif(() => Entretien(d, chemin: "").ReparerAsync(null, default)));
            var sansDepot = new EntretienDuJeu(() => null, () => d.Chemin("Dofus.exe"), () => (false, false), _racine);
            Assert.Equal(MotifsDistribution.NonConfiguree, await Motif(() => sansDepot.ReparerAsync(null, default)));
            var t = new SuiviMiseAJour().T;
            foreach (string cle in new[] { MotifsDistribution.AucunPack, MotifsDistribution.JeuIntrouvable, MotifsDistribution.Annule })
                Assert.True(t.A("maj.motif." + cle), cle);
        }

        [Fact]
        public void Le_repere_des_packs_ne_part_jamais_dans_un_paquet()
        {
            string regles = File.ReadAllText(Path.Combine(SocleLanceurTests.RacineDeLaSolution(), "Astresang.Publication", "paquets-joueur.json"));
            var lu = JsonNode.Parse(regles, documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            var exclus = lu["exclure_de_partout"]!.AsArray().Select(n => Desinstallateur.Compiler(n!.GetValue<string>())).ToList();
            Assert.Contains(exclus, m => m.IsMatch(Hd(TexturePackService.MarkerName)));
        }

        [Fact]
        public void Une_panne_que_le_joueur_peut_regler_se_dit()
        {
            var c = new ContexteLancement();
            BranchementsLanceur.Expliquer(c, new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.Place) { Besoin = 5L << 30, Libre = 1L << 30 });
            string phrase = Astresang.Launcher.UI.Controle.MessageRefus.Lire(c)!;
            Assert.Contains("5", phrase);
            Assert.Contains("place", phrase);

            var v = new ContexteLancement();
            BranchementsLanceur.Expliquer(v, new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.VersionMinimale + ":launcher"));
            Assert.Contains("version plus récente", Astresang.Launcher.UI.Controle.MessageRefus.Lire(v)!);
        }

        [AvaloniaFact]
        public async Task Options_porte_Reparer_les_fichiers_et_les_decors()
        {
            using var d = new DepotEssai();
            d.Publier(Jeu(d, hd: false));
            var m = new PreferencesEnMemoire();
            var r = ReglagesLanceur.Actuels;
            var chercheur = new ChercheurClient(m, r, () => d.Jeu);
            var c = new ControleurLanceur(new ClientLanceur(new FauxTransport()), new SessionLanceur(m), chercheur, () => new ChaineLancement(),
                TextesLanceur.Actuels, r, a => Dispatcher.UIThread.Post(a), entretien: Entretien(d), installe: true);
            Assert.True(c.JeuATelecharger);
            var f = new FenetreLanceur(c, r, demarrer: false) { Width = 1280, Height = 720 };
            f.Show();
            c.Naviguer(EcranId.Options);
            Dispatcher.UIThread.RunJobs();

            var reparer = Trouver<Button>(f, "BoutonReparer");
            Assert.True(reparer.IsEnabled);
            Assert.False(Trouver<Button>(f, "BoutonInstallerDecors").IsEnabled);   // qualité standard
            var ligne = Trouver<TextBlock>(f, "LigneMaj");
            reparer.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Attendre(() => (ligne.Text ?? "").StartsWith("Réparé", StringComparison.Ordinal));
            Assert.Equal("mod-bon", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));
            await Attendre(() => !c.Occupe);
            Capturer(f, "options-reparer");
            f.Close();
        }

        // ─── INV-054 : le launcher cassé revient en arrière ──────────────────────────────────

        private static ReglagesDistribution Rapides() => DepotEssai.Reglages(
            "{\"bascule\":{\"essais\":2,\"sonde_ms\":50,\"attente_confirmation_secondes\":2},\"auto_maj\":{\"attente_ancien_secondes\":2}}");

        /// <summary>La v1 reste en place jusqu'à ce que le gardien applique le plan de la v2.</summary>
        private async Task<(string Dossier, string Exe, AutoMiseAJour Auto)> Basculer(DepotEssai d, Func<ProcessStartInfo, Process?>? demarrer = null)
        {
            d.Publier(d.Paquet("launcher", "2.0.0", ("Astresang.exe", O("launcher v2")), ("licences/L.txt", O("licence")), ("neuf.txt", O("ajout"))));
            string dossier = Path.Combine(_racine, "lanceur");
            Directory.CreateDirectory(Path.Combine(dossier, "licences"));
            string exe = Path.Combine(dossier, "Astresang.exe");
            File.WriteAllText(exe, "launcher v1");
            File.WriteAllText(Path.Combine(dossier, "licences", "L.txt"), "licence");
            File.WriteAllText(Path.Combine(dossier, "licences", "L.txt.precedent"), "très vieille licence");   // reste d'une mise à jour d'avant
            var auto = new AutoMiseAJour(d.Service(), dossier, exe) { Demarrer = demarrer ?? (_ => null) };
            auto.Basculer(await auto.PreparerAsync(null, default));
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            return (dossier, exe, auto);
        }

        private static Process Console_(int code) => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit " + code) { UseShellExecute = false, CreateNoWindow = true })!;

        private static Process Fige() => Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;

        [Fact]
        public async Task Les_licences_d_une_installation_neuve_se_posent_sans_relancer_le_launcher()
        {
            using var d = new DepotEssai();
            var paquets = Jeu(d, hd: false).Append(d.Paquet("launcher", "1.0.0", ("Astresang.exe", O("launcher v1")), ("licences/L.txt", O("licence")))).ToArray();
            d.Publier(paquets);
            string dossier = Path.Combine(_racine, "neuf");
            Directory.CreateDirectory(dossier);
            string exe = Path.Combine(dossier, "Astresang.exe");
            File.WriteAllText(exe, "launcher v1");   // l'installation ne recopie que l'exe téléchargé

            var issue = await new MiseAJourAuLancement(d.Service()) { DossierLauncher = dossier, ExeLauncher = exe }.FaireAsync(d.Jeu, false, false, null, default);
            Assert.Equal(IssuesMiseAJour.AJour, issue.Issue);   // pas « relancer » : le premier « Jouer » télécharge le jeu
            Assert.True(File.Exists(Path.Combine(dossier, "licences", "L.txt")));
            Assert.True(File.Exists(d.Chemin("Dofus.exe")));
            Assert.Null(new Bascule(dossier, dossierEtat: d.Etat).EnAttente());
        }

        [Fact]
        public async Task Le_point_entree_reste_en_place_avant_le_demarrage_du_gardien()
        {
            using var d = new DepotEssai();
            string dossier = Path.Combine(_racine, "lanceur");
            Directory.CreateDirectory(dossier);
            string exe = Path.Combine(dossier, "Astresang.exe");
            File.WriteAllText(exe, "launcher v1");
            d.Publier(d.Paquet("launcher", "2", ("Astresang.exe", O("launcher v2")), ("neuf.txt", O("ajout"))));
            var auto = new AutoMiseAJour(d.Service(), dossier, exe);

            auto.Basculer(await auto.PreparerAsync(null, default));

            Assert.NotNull(new Bascule(dossier).EnAttente());
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            Assert.False(File.Exists(Path.Combine(dossier, "neuf.txt")));
        }

        [Fact]
        public async Task Le_gardien_est_une_copie_de_l_ancien_launcher()
        {
            using var d = new DepotEssai();
            ProcessStartInfo? lance = null;
            var (dossier, exe, auto) = await Basculer(d, psi => { lance = psi; return Process.GetCurrentProcess(); });
            using var gardien = auto.RelancerGarde();
            Assert.NotEqual(exe, lance!.FileName);
            Assert.Equal("launcher v1", File.ReadAllText(lance.FileName));
            Assert.Equal(new[] { "--garder-mise-a-jour", dossier, Environment.ProcessId.ToString() }, lance.ArgumentList);
        }

        [Fact]
        public async Task Le_journal_seul_ne_peut_pas_remplacer_le_plan_de_confiance()
        {
            using var d = new DepotEssai();
            var (dossier, exe, auto) = await Basculer(d);
            var plan = Assert.IsType<TemoinBascule>(auto.Bascule.EnAttente());
            File.Move(Path.Combine(dossier, Bascule.FichierPlan), Path.Combine(dossier, "plan-isole.json"));
            auto.Bascule.Noter(plan);
            int lancements = 0;
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = _ => { lancements++; return null; },
            };

            Assert.Equal(IssueBascule.RetourImpossible, garde.Garder(0));
            Assert.Equal(0, lancements);
            Assert.Equal("launcher v1", File.ReadAllText(exe));
        }

        [Fact]
        public async Task Un_gardien_modifie_est_refuse_avant_le_demarrage()
        {
            using var d = new DepotEssai();
            int lancements = 0;
            var (dossier, _, auto) = await Basculer(d, _ => { lancements++; return null; });
            var plan = Assert.IsType<TemoinBascule>(auto.Bascule.EnAttente());
            File.WriteAllText(Path.Combine(dossier, plan.Gardien), "gardien modifié");

            Assert.Throws<IOException>(() => auto.RelancerGarde());
            Assert.Equal(0, lancements);
        }

        [Fact]
        public void Un_ancien_gardien_peut_recevoir_la_confirmation_de_la_version_deja_lancee()
        {
            string exe = ExeTelecharge();
            var bascule = new Bascule(Path.GetDirectoryName(exe)!, Rapides()) { Demarrer = _ => throw new InvalidOperationException() };
            bascule.Noter(new TemoinBascule { ExeApres = Path.GetFileName(exe), Preparation = "mise-a-jour", Gardien = "ancien.exe" });
            Assert.False(bascule.ReprendreAuDemarrage());
            Assert.Null(bascule.CompterDemarrage());
            bascule.Confirmer(exe);
            Assert.Null(bascule.EnAttente());
        }

        [Fact]
        public async Task Un_etat_actif_sans_reference_de_publication_est_refuse()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            var plan = Assert.IsType<TemoinBascule>(new Bascule(dossier).EnAttente());
            const string fichier = "texte-de-test.exe";
            string chemin = Path.Combine(dossier, fichier);
            File.WriteAllText(chemin, "témoin de test inerte");
            File.WriteAllBytes(Path.Combine(dossier, Bascule.FichierActif),
                global::Astresang.Manifeste.Json.Ecrire(new { plan.Id, Exe = fichier, Empreinte = global::Astresang.Manifeste.Empreinte.DeFichier(chemin) }));

            var lances = new List<string>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = psi => { lances.Add(psi.FileName); return null; },
            };

            try { garde.DemarrerDepuisRaccourci(Path.GetFileName(exe), Array.Empty<string>()); }
            catch (IOException) { }
            Assert.DoesNotContain(chemin, lances);
        }

        [Fact]
        public async Task Un_plan_signe_plus_ancien_que_le_catalogue_accepte_ne_lance_pas_la_mise_a_jour()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            d.Publier(d.Paquet("launcher", "3", ("Astresang.exe", O("launcher v3"))));
            var service = d.Service();
            await service.LireCatalogueAsync(service.NouvelleSource(), new[] { "launcher" }, default);
            var lances = new List<string>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = psi =>
                {
                    string contenu = File.ReadAllText(psi.FileName);
                    if (contenu != "launcher v1") throw new InvalidOperationException("La publication ancienne ne doit pas être lancée.");
                    lances.Add(contenu);
                    return null;
                },
            };

            // Relecture D1b-197 (M2) : le plan devenu obsolète n'est jamais posé, mais la reprise n'est
            // plus bloquée : l'installation d'avant, vérifiée, repart et le plan n'attend plus.
            Assert.Equal(IssueBascule.Revenue, garde.Garder(0));
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            Assert.Null(garde.EnAttente());
            Assert.Equal(new[] { "launcher v1" }, lances);
        }

        [Fact]
        public async Task Le_raccourci_reprend_le_lanceur_intact_apres_un_catalogue_accepte_plus_recent()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            d.Publier(d.Paquet("launcher", "3", ("Astresang.exe", O("launcher v3"))));
            var service = d.Service();
            await service.LireCatalogueAsync(service.NouvelleSource(), new[] { "launcher" }, default);
            var lances = new List<string>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = psi => { lances.Add(File.ReadAllText(psi.FileName)); return Process.GetCurrentProcess(); },
            };

            Assert.True(garde.DemarrerDepuisRaccourci(Path.GetFileName(exe), Array.Empty<string>()));
            Assert.Null(garde.EnAttente());
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            Assert.DoesNotContain("launcher v2", lances);
            Assert.Contains("launcher v1", lances);
            // Démarrage suivant : plus de plan en attente, le lanceur intact repart directement.
            Assert.True(garde.DemarrerDepuisRaccourci(Path.GetFileName(exe), Array.Empty<string>()));
        }

        [Fact]
        public async Task Le_raccourci_repart_sur_le_lanceur_intact_si_la_sauvegarde_manque_avant_la_pose()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            File.Move(exe + ".precedent", exe + ".isole");
            var lances = new List<string>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = psi => { lances.Add(File.ReadAllText(psi.FileName)); return Process.GetCurrentProcess(); },
            };

            Assert.True(garde.DemarrerDepuisRaccourci(Path.GetFileName(exe), Array.Empty<string>()));
            Assert.Null(garde.EnAttente());
            Assert.Equal(new[] { "launcher v1" }, lances);
        }

        [Fact]
        public async Task Une_sauvegarde_modifiee_ne_devient_pas_un_programme_de_repli()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            File.WriteAllText(exe + ".precedent", "sauvegarde étrangère");
            var lances = new List<string>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = psi => { lances.Add(File.ReadAllText(psi.FileName)); return null; },
            };

            Assert.Equal(IssueBascule.RetourImpossible, garde.Garder(0));
            Assert.Empty(lances);
            Assert.Equal("launcher v1", File.ReadAllText(exe));
        }

        [Fact]
        public async Task Le_raccourci_reste_capable_de_reprendre_apres_le_remplacement_de_l_exe()
        {
            using var d = new DepotEssai();
            string dossier = Path.Combine(_racine, "installe");
            var installation = new Installateur(Installation(), _windows).Installer(dossier, ExeTelecharge());
            Assert.True(installation.Reussie);
            string raccourci = Assert.Single(_windows.CiblesRaccourcis.Distinct());
            d.Publier(d.Paquet("launcher", "2", ("Astresang.exe", O("launcher cassé avant Main"))));
            var auto = new AutoMiseAJour(d.Service(), dossier, installation.Exe);
            auto.Basculer(await auto.PreparerAsync(null, default));
            var interrompu = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                ApresRemplacement = () => throw new InvalidOperationException("coupure"),
            };
            Assert.Throws<InvalidOperationException>(() => interrompu.Garder(0));
            Assert.Equal("launcher cassé avant Main", File.ReadAllText(installation.Exe));
            Assert.Equal("faux launcher", File.ReadAllText(raccourci));
            var lances = new List<string>();
            var reprise = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = psi => { lances.Add(File.ReadAllText(psi.FileName)); return null; },
            };
            Assert.True(reprise.DemarrerDepuisRaccourci(Path.GetFileName(installation.Exe), Array.Empty<string>()));
            Assert.Equal(new[] { "launcher cassé avant Main", "launcher cassé avant Main", "faux launcher" }, lances);
            Assert.Equal("faux launcher", File.ReadAllText(installation.Exe));
            Assert.Null(reprise.EnAttente());
        }

        [Fact]
        public async Task Un_launcher_qui_meurt_revient_en_arriere_et_n_est_plus_reinstalle()
        {
            using var d = new DepotEssai();
            var (dossier, exe, auto) = await Basculer(d);
            var lances = new List<ProcessStartInfo>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat) { EstUnProgramme = _ => true, Demarrer = psi => { lances.Add(psi); return Console_(7); }, Journal = _ => { } };

            Assert.Equal(IssueBascule.Revenue, await Task.Run(() => garde.Garder(0)));
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            Assert.False(File.Exists(Path.Combine(dossier, "neuf.txt")));   // ajouté par la v2 : retiré
            Assert.Equal("licence", File.ReadAllText(Path.Combine(dossier, "licences", "L.txt")));   // inchangé : le vieux .precedent n'y revient pas
            Assert.Equal(3, lances.Count);   // deux essais de la v2, puis l'ancienne
            Assert.Equal("--sous-gardien", lances[0].ArgumentList.Single());
            Assert.Empty(lances[2].ArgumentList);

            var retour = garde.PrendreRetour();
            Assert.Equal("2.0.0", retour!.VersionDe);
            Assert.Null(garde.PrendreRetour());   // dit une fois

            var revu = await auto.PreparerAsync(null, default);
            Assert.True(revu.AJour && revu.Refusee);
            d.Publier(d.Paquet("launcher", "2.0.1", ("Astresang.exe", O("launcher v2 réparé")), ("licences/L.txt", O("licence"))));
            Assert.False((await auto.PreparerAsync(null, default)).AJour);   // un autre contenu, oui
        }

        [Fact]
        public async Task Un_launcher_fige_est_arrete_puis_revient_en_arriere()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            var lances = new List<Process>();
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                Journal = _ => { },
                EstUnProgramme = _ => true,
                Demarrer = psi =>
                {
                    var p = psi.ArgumentList.Count > 0 ? Fige() : Console_(0);
                    lances.Add(Process.GetProcessById(p.Id));
                    return p;
                },
            };
            Assert.Equal(IssueBascule.Revenue, await Task.Run(() => garde.Garder(0)));
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            Assert.Equal(3, lances.Count);
            foreach (var p in lances) using (p) Assert.True(p.WaitForExit(5000));
        }

        [Fact]
        public async Task Un_launcher_qui_n_est_pas_un_programme_revient_aussi()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            // Jamais de vrai Process.Start sur un faux exe : Windows peut ouvrir une boîte d'erreur sur l'écran de qui lance les tests.
            int lancements = 0;
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat) { Journal = _ => { }, Demarrer = _ => { lancements++; return null; } };
            Assert.Equal(IssueBascule.Revenue, await Task.Run(() => garde.Garder(0)));
            Assert.Equal(0, lancements);   // pas un programme : reconnu à son en-tête, jamais lancé
            Assert.True(Bascule.EstUnExe64(Path.Combine(Environment.SystemDirectory, "cmd.exe")));   // lu seulement
            Assert.False(Bascule.EstUnExe64(exe));
            Assert.Equal("launcher v1", File.ReadAllText(exe));
        }

        [Fact]
        public async Task Un_launcher_qui_confirme_reste()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            var garde = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                Journal = _ => { },
                EstUnProgramme = _ => true,
                Demarrer = _ => { new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat) { Journal = __ => { } }.Confirmer(); return Console_(0); },
            };
            Assert.Equal(IssueBascule.Confirmee, await Task.Run(() => garde.Garder(0)));
            Assert.Equal("launcher v2", File.ReadAllText(exe));
            Assert.Null(garde.CompterDemarrage());
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public async Task Une_interruption_pendant_la_bascule_laisse_le_point_entree_et_le_plan(int etape)
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            int poses = 0;
            var interrompu = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                ApresRemplacement = () =>
                {
                    Assert.True(File.Exists(exe));
                    if (++poses == etape) throw new InvalidOperationException("coupure simulée");
                },
            };
            Assert.Throws<InvalidOperationException>(() => interrompu.Garder(0));
            Assert.True(File.Exists(exe));
            Assert.True(interrompu.EnAttente()?.EnCours);
            Assert.Equal("launcher v1", File.ReadAllText(exe + ".precedent"));

            ProcessStartInfo? lancement = null;
            var redemarrage = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                Demarrer = psi => { lancement = psi; return Process.GetCurrentProcess(); },
            };
            Assert.True(redemarrage.ReprendreAuDemarrage());
            Assert.NotEqual(exe, lancement!.FileName);

            var reprise = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat)
            {
                EstUnProgramme = _ => true,
                Demarrer = _ => { new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat).Confirmer(); return Process.GetCurrentProcess(); },
            };
            Assert.Equal(IssueBascule.Confirmee, reprise.Garder(0));
            Assert.Equal("launcher v2", File.ReadAllText(exe));
            Assert.Equal("ajout", File.ReadAllText(Path.Combine(dossier, "neuf.txt")));
            Assert.Null(reprise.EnAttente());
        }

        [Fact]
        public async Task Sans_gardien_le_troisieme_demarrage_jamais_confirme_revient_en_arriere()
        {
            using var d = new DepotEssai();
            var (dossier, exe, _) = await Basculer(d);
            var b = new Bascule(dossier, Rapides(), d.E.Trousseau, d.Etat) { Journal = _ => { } };
            b.Installer(Assert.IsType<TemoinBascule>(b.EnAttente()));
            Assert.Null(b.CompterDemarrage());
            Assert.Null(b.CompterDemarrage());
            Assert.Equal(exe, b.CompterDemarrage());
            Assert.Equal("launcher v1", File.ReadAllText(exe));
        }

        // ─── INV-151 : la version minimale ───────────────────────────────────────────────────

        [Fact]
        public async Task Le_ticket_dit_la_version_du_launcher()
        {
            var f = new FauxTransport().Repondre(ContratLanceur.RouteTicket, 200, "{}");
            await new ClientLanceur(f).Ticket("j", "a", "fr");
            string corps = f.Demandes.Single().Corps;
            Assert.Equal(VersionMinimale.DuLauncher(), JsonNode.Parse(corps)!["versionLanceur"]!.GetValue<string>());
            Assert.True(TextesLanceur.Charger("fr").A("motifs.version"));
        }

        [Fact]
        public async Task Un_echec_de_lecture_des_exigences_differe_d_une_route_absente()
        {
            var delai = TimeSpan.FromSeconds(2);
            var silence = new FauxTransport().Silence(VersionMinimale.RouteLanceur);
            var absent = new FauxTransport().Repondre(VersionMinimale.RouteLanceur, 404, "");
            Assert.Null(await VersionMinimale.LireAsync(silence, delai, default));
            Assert.Equal(ExigencesServeur.Aucune, await VersionMinimale.LireAsync(absent, delai, default));
        }

        [Fact]
        public async Task Une_panne_de_la_route_version_garde_les_seuils_meme_apres_redemarrage()
        {
            using var d = new DepotEssai();
            var delai = TimeSpan.FromSeconds(2);
            var route = VersionMinimale.RouteLanceur;
            string cache = Path.Combine(d.Etat, "version.json");
            var relais = new FauxTransport().Repondre(route, 200, "{\"serieMin\":4,\"paquetsMin\":{\"mod\":\"3\"}}");
            Assert.NotNull(await VersionMinimale.LireAvecCacheAsync(relais, cache, delai, default));

            var redemarre = new FauxTransport().Repondre(route, 503, "");
            var ex = Assert.IsType<ExigencesServeur>(await VersionMinimale.LireAvecCacheAsync(redemarre, cache, delai, default));
            Assert.Equal(4, ex.SerieMin);
            Assert.Equal("3", ex.PaquetsMin["mod"]);
            Assert.Equal(ex.SerieMin, (await VersionMinimale.LireAvecCacheAsync(
                new FauxTransport().Repondre(route, 404, ""), cache, delai, default))?.SerieMin);

            var service = new ServiceDistribution(DepotEssai.Reglages(), d.E.Trousseau,
                new[] { "http://127.0.0.1:1/" }, d.Client, d.Etat);
            var miseAJour = new MiseAJourAuLancement(service) { AvecLauncher = false, Exigences = ex };
            var installation = new EtatInstallation { Racine = d.Jeu, Serie = 3, Paquets = new() { ["mod"] = "2" } };
            installation.Sauver(d.Etat);
            var refusee = await miseAJour.FaireAsync(d.Jeu, false, false, null, default);
            Assert.False(refusee.PeutJouer);
            Assert.Contains("paquet:mod", refusee.Motif);

            installation.Serie = 4;
            installation.Paquets["mod"] = "3";
            installation.Sauver(d.Etat);
            Assert.Equal(IssuesMiseAJour.HorsLigne, (await miseAJour.FaireAsync(d.Jeu, false, false, null, default)).Issue);

            var levee = new FauxTransport().Repondre(route, 200, "{\"launcherMin\":\"\",\"serieMin\":0,\"paquetsMin\":{}}");
            await VersionMinimale.LireAvecCacheAsync(levee, cache, delai, default);
            Assert.Empty(Assert.IsType<ExigencesServeur>(
                await VersionMinimale.LireAvecCacheAsync(redemarre, cache, delai, default)).PaquetsMin);
        }

        [Fact]
        public async Task Les_exigences_se_lisent_par_le_fil_du_launcher_et_une_version_trop_vieille_ne_joue_pas()
        {
            var f = new FauxTransport().Repondre(VersionMinimale.RouteLanceur, 200, "{\"launcherMin\":\"9.0\",\"serieMin\":0,\"paquetsMin\":{}}");
            var ex = await VersionMinimale.LireAsync(f, TimeSpan.FromSeconds(2), default);
            Assert.Equal("9.0", Assert.IsType<ExigencesServeur>(ex).LauncherMin);
            Assert.Null(await VersionMinimale.LireAsync(new FauxTransport(), TimeSpan.FromSeconds(2), default));

            using var d = new DepotEssai();
            d.Publier(Jeu(d, hd: false));
            var issue = await new MiseAJourAuLancement(d.Service()) { AvecLauncher = false, Exigences = ex, VersionLauncher = "1.0" }
                .FaireAsync(d.Jeu, false, false, null, default);
            Assert.False(issue.PeutJouer);
        }

        // ─── INV-153 : relais et empreintes dans la liste signée ─────────────────────────────

        private static string Empreinte32(byte graine) => Convert.ToBase64String(Enumerable.Repeat(graine, 32).ToArray());

        private static ResultatPublication Publier(DepotEssai d, int minute, ReglagesRelais? relais, string version)
            => new Publieur(new ReglagesPublication { Relais = relais ?? new ReglagesRelais() })
                .Publier(d.E.Depot, new[] { d.Paquet("mod", version, ("Mods/Astresang.dll", O(version))) }, d.E.Anonymat(), d.E.Principale, d.E.Trousseau, DepotEssai.T0.AddMinutes(minute));

        [Fact]
        public async Task Le_relais_vient_de_la_liste_signee_et_sert_encore_depot_eteint()
        {
            using var d = new DepotEssai();
            Publier(d, 1, new ReglagesRelais { Adresse = "jeu.exemple.test", Empreintes = new() { Empreinte32(1) } }, "1");
            Publier(d, 2, null, "2");   // republier sans le redire : il reste

            var lu = await RelaisSigne.LireAsync(d.Service(), TimeSpan.FromSeconds(5), _ => { });
            Assert.Equal("jeu.exemple.test", lu!.Adresse);
            Assert.Equal(Empreinte32(1), Assert.Single(lu.Empreintes));

            d.Http.DepotHorsLigne = true;
            var eteint = d.Service();
            var garde = await RelaisSigne.LireAsync(eteint, TimeSpan.FromSeconds(2), _ => { });
            Assert.Equal("jeu.exemple.test", garde!.Adresse);

            string copie = d.Service().CheminAntiRejeu;
            var publication = JsonNode.Parse(File.ReadAllText(copie))!;
            byte[] octets = Convert.FromBase64String(publication["octets"]!.GetValue<string>());
            string alteree = Encoding.UTF8.GetString(octets).Replace("jeu.exemple.test", "autre.exemple.test");
            publication["octets"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(alteree));
            File.WriteAllText(copie, publication.ToJsonString());
            Assert.Null(d.Service().DerniereListe());   // la copie gardée est revérifiée
        }

        [Fact]
        public void Revenir_garde_le_relais_du_jour()
        {
            using var d = new DepotEssai();
            Publier(d, 1, new ReglagesRelais { Adresse = "ancien.exemple.test", Empreintes = new() { Empreinte32(1) } }, "1");
            Publier(d, 2, new ReglagesRelais { Adresse = "nouveau.exemple.test", Empreintes = new() { Empreinte32(2) } }, "2");
            var l = new Publieur(new ReglagesPublication()).Revenir(d.E.Depot, 1, d.E.Principale, d.E.Trousseau, DepotEssai.T0.AddMinutes(3));
            Assert.Equal("nouveau.exemple.test", l.Relais!.Adresse);
        }

        [Theory]
        [InlineData("http://jeu.exemple.test", true)]
        [InlineData("jeu.exemple.test/chemin", true)]
        [InlineData("jeu.exemple.test", false)]
        public void Un_relais_mal_forme_n_est_pas_publie(string adresse, bool avecEmpreinte)
        {
            using var d = new DepotEssai();
            var relais = new ReglagesRelais { Adresse = adresse, Empreintes = avecEmpreinte ? new() { Empreinte32(1) } : new() };
            Assert.Equal("relais", Assert.Throws<PublicationException>(() => Publier(d, 1, relais, "1")).Motif);
            Assert.False(File.Exists(Path.Combine(d.E.Depot, Depot.Paquets)));
        }

        [Fact]
        public void Le_lecteur_refuse_un_relais_piege_meme_bien_signe()
        {
            using var d = new DepotEssai();
            byte[] json = Json.Ecrire(new ListePaquets
            {
                Serie = 1, FabriqueLe = DepotEssai.T0,
                Relais = new RelaisPublie { Adresse = "x.test", Empreintes = new() { "pas-une-empreinte" } },
            });
            var e = Assert.Throws<ManifesteException>(() => d.E.Lecteur().LirePaquets(json, d.E.Principale.SignerEnOctets(json), null, DepotEssai.T0.AddMinutes(1)));
            Assert.Equal(Motifs.Format, e.Motif);
        }

        [Fact]
        public void Le_choix_du_joueur_passe_devant_la_liste()
        {
            var signe = new RelaisPublie { Adresse = "jeu.exemple.test", Empreintes = new() { Empreinte32(2) } };
            Assert.Equal("jeu.exemple.test", RelaisSigne.Adresse("", signe));
            Assert.Equal("127.0.0.1", RelaisSigne.Adresse("127.0.0.1", signe));
            Assert.Equal("", RelaisSigne.Adresse("", null));
            Assert.Equal(Empreinte32(2), RelaisSigne.Empreintes("jeu.exemple.test", "ancienne", signe));
            Assert.Equal("la-sienne", RelaisSigne.Empreintes("ami.exemple.test", "la-sienne", signe));
        }

        // ─── INV-154 : taille et date égales ─────────────────────────────────────────────────

        private static void AbimerSansQueCaSeVoie(string chemin)
        {
            var date = File.GetLastWriteTimeUtc(chemin);
            byte[] octets = File.ReadAllBytes(chemin);
            octets[0] ^= 0xFF;
            Thread.Sleep(30);   // l'horloge du système de fichiers avance
            File.WriteAllBytes(chemin, octets);
            File.SetLastWriteTimeUtc(chemin, date);
            Assert.Equal(date, File.GetLastWriteTimeUtc(chemin));
        }

        [Theory]
        [InlineData("Dofus_Data/carte.bundle", false)]   // vu par l'heure de changement
        [InlineData("Plugins.dll", true)]                // vu par la relecture systématique
        public void Un_fichier_modifie_a_taille_et_date_egales_est_vu(string relatif, bool oublierLeChangement)
        {
            string chemin = Path.Combine(_racine, relatif.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllText(chemin, "contenu publié");
            var entree = new EntreeFichier { Chemin = relatif, Taille = new FileInfo(chemin).Length, Empreinte = Empreinte.DeFichier(chemin) };
            var etat = new EtatInstallation { Racine = _racine };
            string cle = CheminSur.Cle(relatif);
            etat.Noter(cle, chemin, entree.Empreinte);
            AbimerSansQueCaSeVoie(chemin);
            // Comme si l'heure de changement avait été falsifiée, elle aussi.
            if (oublierLeChangement) etat.Fichiers[cle].Changement = HorodatageFichier.Changement(chemin);

            var listes = new[] { new ListeFichiers { Paquet = "client", Version = "1", Fichiers = { entree } } };
            var constat = ControleFichiers.Constater(_racine, listes, etat, ReglagesControle.Charger(_racine).ARelireToujours(), 2);
            Assert.Single(constat.Modifies);
        }

        [Fact]
        public void Un_fichier_touche_mais_identique_ne_signale_rien()
        {
            string chemin = Path.Combine(_racine, "carte.bundle");
            File.WriteAllText(chemin, "pareil");
            var entree = new EntreeFichier { Chemin = "carte.bundle", Taille = new FileInfo(chemin).Length, Empreinte = Empreinte.DeFichier(chemin) };
            var etat = new EtatInstallation { Racine = _racine };
            etat.Noter(CheminSur.Cle("carte.bundle"), chemin, entree.Empreinte);
            Thread.Sleep(30);
            File.WriteAllText(chemin, "pareil");
            var listes = new[] { new ListeFichiers { Paquet = "client", Version = "1", Fichiers = { entree } } };

            var premier = ControleFichiers.Constater(_racine, listes, etat);
            Assert.Empty(premier.Modifies);
            Assert.True(premier.ANoter);
            var second = ControleFichiers.Constater(_racine, listes, etat);
            Assert.Equal((0, false), (second.Relus, second.ANoter));   // rapide de nouveau
        }

        [Fact]
        public void Les_fichiers_de_code_et_de_donnees_sont_toujours_relus_pas_les_textures()
        {
            var relire = ReglagesControle.Charger(_racine).ARelireToujours();
            foreach (string f in new[] { "GameAssembly.dll", "Dofus.exe", "MelonLoader/net6/MelonLoader.dll", "Dofus_Data/il2cpp_data/Metadata/global-metadata.dat",
                                         "Dofus_Data/StreamingAssets/Content/Data/data_assets_spells.bundle" })
                Assert.True(relire(f), f);
            Assert.False(relire(Hd("carte.bundle")));
        }

        // ─── INV-363 : DLL inconnues du dossier ──────────────────────────────────────────────

        [Fact]
        public void Une_DLL_inconnue_du_dossier_est_signalee_meme_cachee_chez_MelonLoader_ou_dotnet()
        {
            var r = ReglagesControle.Charger(_racine);
            Assert.True(r.SignalerInconnusDuDossier);
            string[] duJeu = { "Dofus.exe", "VERSION.dll", "MelonLoader/net6/MelonLoader.dll", "dotnet/host/fxr/6.0.36/hostfxr.dll" };
            var listes = new HashSet<string>(duJeu.Select(CheminSur.Cle), StringComparer.Ordinal);
            string[] poses = { "Mods/Astresang.dll", "MelonLoader/Dependencies/Il2CppAssemblyGenerator/Cpp2IL/cpp2il_out/Core.dll" };
            string[] greffes = { "MelonLoader/greffe.dll", "dotnet/greffe2.dll", "greffe3.dll" };
            var modules = duJeu.Concat(poses).Concat(greffes).Select(m => Path.Combine(_racine, m.Replace('/', '\\'))).Append(@"C:\Windows\System32\kernel32.dll");

            var vus = JugeModules.Juger(modules, _racine, ListesRecues.Aucune, r, listes, CacheEmpreintes.EnMemoire()).Select(f => f.Nom);
            Assert.Equal(new[] { "greffe.dll", "greffe2.dll", "greffe3.dll" }, vus);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Les_DLL_ne_se_jugent_que_si_la_liste_du_jeu_est_complete(bool avecChargeur)
        {
            using var d = new DepotEssai();
            var paquets = Jeu(d, hd: false).Where(p => avecChargeur || p.Nom != "chargeur").ToArray();
            d.Publier(paquets);
            var noms = paquets.Select(p => p.Nom).ToList();
            var service = d.Service();
            await service.AppliquerAsync(d.Jeu, noms, false, null, default);
            var r = ReglagesControle.Depuis("{\"etat\":{\"dossier\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(_racine, "controle")) + "}}");
            var etape = new EtapeControle(new ClientControle(new FauxTransport(), r), r, () => new ReferenceSignee(service, noms), CacheEmpreintes.EnMemoire);
            var c = new ContexteLancement { CheminClient = d.Chemin("Dofus.exe") };
            await etape.Executer(c, CancellationToken.None);
            Assert.Equal(avecChargeur, c.Extra.ContainsKey(EtapeControle.CleListeDuJeu));
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private static T Trouver<T>(Control racine, string nom) where T : Control
            => racine.GetLogicalDescendants().OfType<T>().First(c => c.Name == nom);

        private static void Capturer(Window f, string nom)
        {
            Dispatcher.UIThread.RunJobs();
            f.CaptureRenderedFrame();
            Dispatcher.UIThread.RunJobs();
            string dossier = Path.Combine(SocleLanceurTests.RacineDeLaSolution(), "capturas-lanzador");
            Directory.CreateDirectory(dossier);
            f.CaptureRenderedFrame()!.Save(Path.Combine(dossier, $"dl20-{nom}.png"));
        }

        private static async Task Attendre(Func<bool> condition)
        {
            for (int i = 0; i < 500 && !condition(); i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(20);
            }
            Assert.True(condition(), "attendu, pas arrivé en 10 s");
        }

        private sealed class FauxWindows : IInscriptionWindows
        {
            private readonly Dictionary<string, string> _commandes = new();
            public bool RefuserRaccourcis { get; set; }
            public List<string> CiblesRaccourcis { get; } = new();
            public void Inscrire(InscriptionDesinstallation i) => _commandes[i.Cle] = i.CommandeDesinstaller;
            public void Desinscrire(string cle) => _commandes.Remove(cle);
            public string? LireCommande(string cle) => _commandes.TryGetValue(cle, out string? c) ? c : null;

            public void PoserRaccourci(DossierRaccourci ou, string nom, string cible, string dossierTravail)
            {
                if (RefuserRaccourcis) throw new UnauthorizedAccessException("dossier protégé");
                CiblesRaccourcis.Add(cible);
            }

            public void RetirerRaccourci(DossierRaccourci ou, string nom) { }
        }
    }
}

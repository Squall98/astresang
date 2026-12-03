using System.Text.Json.Nodes;
using Astresang.Publication;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Socle;
using Astresang.Tests.Launcher.MisesAJour;
using Astresang.Tests.Manifeste;
using Xunit;

namespace Astresang.Tests.Launcher.Installation
{
    /// <summary>
    /// Étape DL-11 : première installation sans droits (dossier refusé, exe recopié, repère, inscription et raccourcis par
    /// un faux Windows), Loader.cfg réglé avec le chemin absolu du .NET portable, désinstalleur qui ne retire que ce qui a
    /// été posé (fichiers du joueur gardés), et paquets joueur préparés depuis une référence.
    /// </summary>
    public sealed class InstallationTests : IDisposable
    {
        private readonly string _racine = Path.Combine(Path.GetTempPath(), "astresang-dl11-" + Guid.NewGuid().ToString("N")[..8]);
        private readonly FauxWindows _windows = new();

        public InstallationTests() => Directory.CreateDirectory(_racine);

        public void Dispose()
        {
            try { Directory.Delete(_racine, recursive: true); } catch (IOException) { }
        }

        private static ReglagesInstallation Reglages(string json = "{}")
            => new((JsonObject)JsonNode.Parse(json)!);

        private static ReglagesInstallation Embarques() => new(FichierJson.Embarque(ReglagesInstallation.Fichier));

        private string Exe()
        {
            string f = Path.Combine(_racine, "telecharge", "Astresang.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, "faux launcher DL-11");
            return f;
        }

        // ─── Réglages ──────────────────────────────────────────────────────────

        [Fact]
        public void Les_reglages_embarques_sont_dans_l_exe_et_sans_droits()
        {
            var r = Embarques();
            Assert.Contains("Programs", r.DossierParDefaut);
            Assert.DoesNotContain("%", r.DossierParDefaut);
            Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), r.DossierParDefaut);
            Assert.Equal("Astresang.exe", r.Exe);
            Assert.Equal("dotnet/host/fxr/6.0.36/hostfxr.dll", r.Hostfxr);
            Assert.True(r.ReglagesLoader.ContainsKey("unityengine.force_offline_generation"));
            Assert.NotEmpty(r.DossiersRefuses);
        }

        // ─── Installer ─────────────────────────────────────────────────────────

        [Fact]
        public void Installer_dans_un_dossier_vide_recopie_l_exe_pose_le_repere_et_s_inscrit()
        {
            var i = new Installateur(Embarques(), _windows);
            string dossier = Path.Combine(_racine, "Mes jeux", "Astresang");
            var res = i.Installer(dossier, Exe(), "1.2.3", new DateTimeOffset(2026, 11, 20, 1, 0, 0, TimeSpan.Zero));

            Assert.True(res.Reussie, res.Motif);
            Assert.Equal("faux launcher DL-11", File.ReadAllText(Path.Combine(dossier, "Astresang.exe")));
            Assert.True(Directory.Exists(Path.Combine(dossier, "jeu")));
            var repere = RepereInstallation.Lire(dossier, Embarques());
            Assert.NotNull(repere);
            Assert.Equal("1.2.3", repere!.Version);
            Assert.Equal(Path.Combine(dossier, "jeu"), repere.DossierJeu(dossier));
            Assert.Equal(Path.Combine(dossier, "jeu"), RepereInstallation.JeuACote(dossier, Embarques()));

            var inscrit = Assert.Single(_windows.Inscrits.Values);
            Assert.Equal("Astresang", inscrit.Nom);
            Assert.Equal($"\"{Path.Combine(dossier, "Astresang.exe")}\" --desinstaller", inscrit.CommandeDesinstaller);
            Assert.Equal(2, _windows.Raccourcis.Count);   // menu Démarrer et bureau
        }

        [Fact]
        public void Un_dossier_systeme_ou_une_racine_de_disque_est_refuse()
        {
            var i = new Installateur(Embarques(), _windows);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            Assert.Equal(MotifsInstallation.DossierRefuse, i.Installer(Path.Combine(pf, "Astresang"), Exe()).Motif);
            Assert.Equal(MotifsInstallation.DossierRefuse, i.Juger(Path.GetPathRoot(_racine)!));
            Assert.Empty(_windows.Inscrits);
        }

        [Fact]
        public void Un_dossier_plein_d_autre_chose_est_refuse_mais_une_ancienne_installation_se_reprend()
        {
            var i = new Installateur(Embarques(), _windows);
            string plein = Path.Combine(_racine, "plein");
            Directory.CreateDirectory(plein);
            File.WriteAllText(Path.Combine(plein, "photo.jpg"), "à moi");
            Assert.Equal(MotifsInstallation.DossierPasVide, i.Installer(plein, Exe()).Motif);

            string dossier = Path.Combine(_racine, "astresang");
            Assert.True(i.Installer(dossier, Exe()).Reussie);
            Assert.True(i.Installer(dossier, Exe()).Reussie);   // réinstaller au même endroit
        }

        // ─── Chargeur de mods ──────────────────────────────────────────────────

        private static void FauxChargeur(string jeu)
        {
            Directory.CreateDirectory(Path.Combine(jeu, "dotnet", "host", "fxr", "6.0.36"));
            File.WriteAllText(Path.Combine(jeu, "dotnet", "host", "fxr", "6.0.36", "hostfxr.dll"), "faux");
            File.WriteAllText(Path.Combine(jeu, "version.dll"), "faux");
        }

        [Fact]
        public void Loader_cfg_recoit_le_chemin_absolu_du_dotnet_portable_et_garde_le_reste()
        {
            string jeu = Path.Combine(_racine, "jeu");
            FauxChargeur(jeu);
            Directory.CreateDirectory(Path.Combine(jeu, "UserData"));
            File.WriteAllText(Path.Combine(jeu, "UserData", "Loader.cfg"),
                "[loader]\n# un commentaire de MelonLoader\ndisable = false\nhostfxr_path_override = \"E:/ailleurs/hostfxr.dll\"\n\n[logs]\nmax_logs = 10\n");

            EtatChargeur e = ChargeurMods.Preparer(jeu, Embarques());

            Assert.True(e.Pret, e.Motif);
            Assert.True(e.Modifie);
            string cfg = File.ReadAllText(e.Loader);
            string attendu = Path.Combine(jeu, "dotnet", "host", "fxr", "6.0.36", "hostfxr.dll").Replace('\\', '/');
            Assert.Contains($"hostfxr_path_override = \"{attendu}\"", cfg);
            Assert.DoesNotContain("E:/ailleurs", cfg);
            Assert.Contains("# un commentaire de MelonLoader", cfg);
            Assert.Contains("max_logs = 10", cfg);
            Assert.Contains("disable_start_screen = true", cfg);
            Assert.Contains("[console]\nhide_console = true", cfg);
            Assert.Contains("force_offline_generation = true", cfg);
            Assert.True(Path.IsPathRooted(attendu));

            Assert.False(ChargeurMods.Preparer(jeu, Embarques()).Modifie);   // deuxième passage : rien à changer
        }

        [Fact]
        public void Loader_cfg_suit_le_jeu_deplace()
        {
            string jeu = Path.Combine(_racine, "a", "jeu");
            FauxChargeur(jeu);
            ChargeurMods.Preparer(jeu, Embarques());
            string ailleurs = Path.Combine(_racine, "b", "jeu");
            Directory.CreateDirectory(Path.GetDirectoryName(ailleurs)!);
            Directory.Move(jeu, ailleurs);

            EtatChargeur e = ChargeurMods.Preparer(ailleurs, Embarques());
            Assert.True(e.Modifie);
            Assert.Contains(ailleurs.Replace('\\', '/'), File.ReadAllText(e.Loader));
        }

        [Fact]
        public void Sans_dotnet_portable_le_chargeur_n_est_pas_pret_et_rien_n_est_ecrit()
        {
            string jeu = Path.Combine(_racine, "jeu");
            Directory.CreateDirectory(jeu);
            File.WriteAllText(Path.Combine(jeu, "version.dll"), "faux");
            EtatChargeur e = ChargeurMods.Preparer(jeu, Embarques());
            Assert.False(e.Pret);
            Assert.Equal(ChargeurMods.Motifs.DotnetAbsent, e.Motif);
            Assert.False(File.Exists(e.Loader));
            Assert.Equal(ChargeurMods.Motifs.ChargeurAbsent, ChargeurMods.Preparer(Path.Combine(_racine, "vide"), Embarques()).Motif);
        }

        [Fact]
        public void Fusionner_ajoute_une_section_absente_et_ne_touche_pas_un_commentaire_du_meme_nom()
        {
            string toml = "[loader]\n# disable = true\ndebug_mode = false\n";
            string sortie = ChargeurMods.Fusionner(toml, new Dictionary<string, JsonNode?>
            {
                ["loader.disable"] = false,
                ["console.hide_console"] = true,
                ["loader.hostfxr_path_override"] = "C:/x \"y\"/hostfxr.dll",
            });
            Assert.Contains("# disable = true", sortie);
            Assert.Contains("disable = false", sortie);
            Assert.Contains("hostfxr_path_override = \"C:/x \\\"y\\\"/hostfxr.dll\"", sortie);
            Assert.EndsWith("[console]\nhide_console = true\n", sortie);
        }

        // ─── Désinstaller ──────────────────────────────────────────────────────

        [Fact]
        public async Task Desinstaller_retire_ce_qui_a_ete_pose_et_garde_les_fichiers_du_joueur()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", EssaiPublication.Texte("jeu")), ("Dofus_Data/a.bundle", DepotEssai.Octets(5000, 1))),
                      d.Paquet("chargeur", "1", ("version.dll", EssaiPublication.Texte("ml")), ("dotnet/host/fxr/6.0.36/hostfxr.dll", EssaiPublication.Texte("fx"))),
                      d.Paquet("mod", "1", ("Mods/Astresang.dll", EssaiPublication.Texte("mod"))));

            var r = Embarques();
            string dossier = Path.Combine(_racine, "installe");
            var inst = new Installateur(r, _windows).Installer(dossier, Exe());
            Assert.True(inst.Reussie);

            // Le launcher installé se met à jour puis télécharge le jeu dans jeu\ (DL-08), et règle le chargeur.
            var service = d.Service();
            var issue = await new MiseAJourAuLancement(service) { AvecLauncher = false }.FaireAsync(inst.DossierJeu, false, false, null, default);
            Assert.True(issue.PeutJouer, issue.Issue + " " + issue.Motif);
            Assert.True(ChargeurMods.Preparer(inst.DossierJeu, r).Pret);
            File.WriteAllText(Path.Combine(inst.DossierJeu, "MelonLoader-Latest.txt"), "inutile");
            Directory.CreateDirectory(Path.Combine(inst.DossierJeu, "MelonLoader"));
            File.WriteAllText(Path.Combine(inst.DossierJeu, "MelonLoader", "Latest.log"), "journal");
            // À lui : ses captures et un réglage.
            Directory.CreateDirectory(Path.Combine(inst.DossierJeu, "captures"));
            File.WriteAllText(Path.Combine(inst.DossierJeu, "captures", "boss.png"), "à moi");
            File.WriteAllText(Path.Combine(inst.DossierJeu, "UserData", "MesReglages.txt"), "à moi");

            var des = new Desinstallateur(r, DepotEssai.Reglages(), _windows, d.Etat);
            PlanDesinstallation plan = des.Planifier(dossier);
            Assert.True(plan.Installe);
            Assert.Contains(plan.ARetirer, f => f.EndsWith("Dofus.exe", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(plan.ARetirer, f => f.EndsWith("Loader.cfg", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(plan.ARetirer, f => f.EndsWith(Path.Combine("MelonLoader", "Latest.log"), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(plan.ARetirer, f => f.EndsWith("Astresang.exe", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(plan.ARetirer, f => f.Contains("captures") || f.EndsWith("MesReglages.txt") || f.EndsWith("MelonLoader-Latest.txt"));
            Assert.Equal(3, plan.Gardes.Count);

            var res = des.Executer(plan);
            Assert.Equal(0, res.Echecs);
            Assert.False(File.Exists(Path.Combine(dossier, "Astresang.exe")));
            Assert.False(File.Exists(Path.Combine(inst.DossierJeu, "Dofus_Data", "a.bundle")));
            Assert.False(Directory.Exists(Path.Combine(inst.DossierJeu, "Dofus_Data")));   // dossier vide retiré
            Assert.True(File.Exists(Path.Combine(inst.DossierJeu, "captures", "boss.png")));
            Assert.True(File.Exists(Path.Combine(inst.DossierJeu, "UserData", "MesReglages.txt")));
            Assert.Empty(_windows.Inscrits);
            Assert.Empty(_windows.Raccourcis);
            Assert.False(File.Exists(EtatInstallation.CheminPour(d.Etat, inst.DossierJeu)));
        }

        [Fact]
        public void Desinstaller_sans_repere_ne_retire_rien()
        {
            string dossier = Path.Combine(_racine, "pas-installe");
            Directory.CreateDirectory(dossier);
            File.WriteAllText(Path.Combine(dossier, "Astresang.exe"), "x");
            int? code = PointEntree.Traiter(new[] { "--desinstaller-suite", dossier, "0", "--oui" }, null, _ => { }, Embarques(), _windows,
                                            Path.Combine(_racine, "etat"));
            Assert.Equal(2, code);
            Assert.True(File.Exists(Path.Combine(dossier, "Astresang.exe")));
        }

        [Fact]
        public void Desinstaller_par_la_suite_demande_confirmation_sauf_oui()
        {
            string dossier = Path.Combine(_racine, "inst");
            Assert.True(new Installateur(Embarques(), _windows).Installer(dossier, Exe()).Reussie);
            string etat = Path.Combine(_racine, "etat");
            Assert.Equal(1, PointEntree.Traiter(new[] { "--desinstaller-suite", dossier, "0" }, _ => false, _ => { }, Embarques(), _windows, etat));
            Assert.True(File.Exists(Path.Combine(dossier, "Astresang.exe")));
            Assert.Equal(0, PointEntree.Traiter(new[] { "--desinstaller-suite", dossier, "0", "--oui" }, _ => false, _ => { }, Embarques(), _windows, etat));
            Assert.False(Directory.Exists(dossier));
        }

        [Fact]
        public void La_copie_dans_temp_desinstalle_avec_les_reglages_poses_a_cote_du_launcher_installe()
        {
            // Trouvé par l'essai de bout en bout : la copie de %TEMP% lisait ses propres réglages (aucun) et laissait le
            // jeu, l'inscription et le raccourci d'une installation réglée autrement.
            string exe = Exe();
            string tele = Path.GetDirectoryName(exe)!;
            string etat = Path.Combine(_racine, "etat-a-part");
            File.WriteAllText(Path.Combine(tele, "installation.json"), "{ \"installation\": { \"cle_desinstallation\": \"Cle-essai\", \"nom_raccourci\": \"Raccourci essai\" } }");
            File.WriteAllText(Path.Combine(tele, "distribution.json"), "{ \"etat\": { \"dossier\": " + System.Text.Json.JsonSerializer.Serialize(etat) + " } }");
            string dossier = Path.Combine(_racine, "inst");
            var inst = new Installateur(ReglagesInstallation.Charger(tele), _windows).Installer(dossier, exe);
            Assert.True(inst.Reussie);
            Assert.Contains("Cle-essai", _windows.Inscrits.Keys);

            File.WriteAllText(Path.Combine(inst.DossierJeu, "Dofus.exe"), "jeu");
            var e = new EtatInstallation { Racine = inst.DossierJeu };
            e.Fichiers["DOFUS.EXE"] = new EtatInstallation.FichierConnu { Taille = 3, Empreinte = new string('a', 64) };
            e.Sauver(etat);
            new EtatInstallation { Racine = Path.Combine(dossier, "mise-a-jour") }.Sauver(etat);   // auto-mise à jour (DL-08)

            int? code = PointEntree.Traiter(new[] { "--desinstaller-suite", dossier, "0", "--oui" }, null, _ => { }, null, _windows, null);
            Assert.Equal(0, code);
            Assert.False(File.Exists(Path.Combine(inst.DossierJeu, "Dofus.exe")));
            Assert.Empty(_windows.Inscrits);
            Assert.Empty(_windows.Raccourcis);
            Assert.False(Directory.Exists(dossier));
            Assert.Empty(Directory.GetFiles(Path.Combine(etat, "installations")));
        }

        [Fact]
        public void Sans_argument_d_installation_le_launcher_demarre_normalement()
            => Assert.Null(PointEntree.Traiter(new[] { "--nouvelle-fenetre" }, null, _ => { }, Embarques(), _windows));

        [Fact]
        public void Le_chercheur_trouve_le_jeu_du_repere()
        {
            string dossier = Path.Combine(_racine, "i");
            var inst = new Installateur(Embarques(), _windows).Installer(dossier, Exe());
            Directory.CreateDirectory(Path.Combine(inst.DossierJeu, "Dofus_Data"));
            File.WriteAllText(Path.Combine(inst.DossierJeu, "Dofus.exe"), "x");
            var c = new ChercheurClient(new FauxMagasin(), null, () => RepereInstallation.JeuACote(dossier, Embarques()));
            Assert.Equal(Path.Combine(inst.DossierJeu, "Dofus.exe"), c.Chercher().Chemin);
        }

        // ─── Vrai Windows (raccourci .lnk, dans un dossier d'essai) ──────────────

        [Fact]
        public void Un_vrai_raccourci_lnk_pointe_sur_l_exe_installe()
        {
            if (!OperatingSystem.IsWindows()) return;
            string lnk = Path.Combine(_racine, "Astresang.lnk");
            string cible = Exe();
            Lnk.Ecrire(lnk, cible, Path.GetDirectoryName(cible)!);
            Assert.Equal(cible, Lnk.Cible(lnk), ignoreCase: true);
        }

        // ─── Paquets joueur (outil de publication) ──────────────────────────────

        private string Reference()
        {
            string c = Path.Combine(_racine, "reference");
            foreach (string f in new[]
            {
                "Dofus.exe", "GameAssembly.dll", "UnityPlayer.dll", "version.dll", "zaap.yml", "crashpad_handler.exe.coupe",
                "Dofus_Data/StreamingAssets/Content/Map/Textures/1x/a.bundle", "Dofus_Data/StreamingAssets/Content/Map/Textures/2x/a.bundle",
                "Dofus_Data/StreamingAssets/Content/Map/Textures/4x/a.bundle", "MelonLoader/net6/MelonLoader.dll",
                "MelonLoader/Documentation/LICENSE.md", "MelonLoader/Documentation/NOTICE.txt", "MelonLoader/net6/MelonLoader.pdb",
                "MelonLoader/Logs/vieux.log", "dotnet/host/fxr/6.0.36/hostfxr.dll", "UserData/Loader.cfg", "Mods/Astresang.dll", ".cytrus/x.manifest",
            })
            {
                string p = Path.Combine(c, f.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, f);
            }
            return c;
        }

        private Dictionary<string, string> Sources()
        {
            string mod = Path.Combine(_racine, "mod"); Directory.CreateDirectory(mod);
            File.WriteAllText(Path.Combine(mod, "Astresang.dll"), "mod neuf");
            string lanceur = Path.Combine(_racine, "launcher"); Directory.CreateDirectory(lanceur);
            File.WriteAllText(Path.Combine(lanceur, "Astresang.exe"), "launcher");
            string lic = Path.Combine(_racine, "licences");
            foreach (string s in new[] { "chargeur", "launcher" }) { Directory.CreateDirectory(Path.Combine(lic, s)); File.WriteAllText(Path.Combine(lic, s, "LICENCES.txt"), s); }
            return new() { ["client"] = Reference(), ["mod"] = mod, ["launcher"] = lanceur, ["licences"] = lic };
        }

        private static ReglesPaquets ReglesDuDepot()
        {
            // Les vraies règles, celles livrées avec l'outil.
            string chemin = Path.Combine(AppContext.BaseDirectory, ReglesPaquets.NomFichier);
            if (!File.Exists(chemin)) chemin = Path.Combine(EssaiDepot.Racine(), "Astresang.Publication", ReglesPaquets.NomFichier);
            return ReglesPaquets.Charger(chemin);
        }

        [Fact]
        public void Preparer_range_chaque_fichier_de_la_reference_dans_un_seul_paquet()
        {
            string sortie = Path.Combine(_racine, "paquets");
            var res = new Preparation(ReglesDuDepot(), Sources()).Preparer(sortie);

            Assert.Empty(res.NonClasses);
            string P(string paquet, string f) => Path.Combine(sortie, paquet, f.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(P("client", "Dofus.exe")));
            Assert.True(File.Exists(P("client", "Dofus_Data/StreamingAssets/Content/Map/Textures/1x/a.bundle")));
            Assert.False(File.Exists(P("client", "Dofus_Data/StreamingAssets/Content/Map/Textures/2x/a.bundle")));
            Assert.True(File.Exists(P("hd", "Dofus_Data/StreamingAssets/Content/Map/Textures/2x/a.bundle")));
            Assert.True(File.Exists(P("4k", "Dofus_Data/StreamingAssets/Content/Map/Textures/4x/a.bundle")));
            Assert.True(File.Exists(P("chargeur", "version.dll")));
            Assert.True(File.Exists(P("chargeur", "dotnet/host/fxr/6.0.36/hostfxr.dll")));
            Assert.True(File.Exists(P("chargeur", "MelonLoader/Documentation/NOTICE.txt")));
            Assert.True(File.Exists(P("chargeur", "licences/LICENCES.txt")));
            Assert.False(File.Exists(P("chargeur", "MelonLoader/net6/MelonLoader.pdb")));
            Assert.False(File.Exists(P("chargeur", "MelonLoader/Logs/vieux.log")));
            Assert.Equal("mod neuf", File.ReadAllText(P("mod", "Mods/Astresang.dll")));
            Assert.True(File.Exists(P("launcher", "Astresang.exe")));
            Assert.True(File.Exists(P("launcher", "licences/LICENCES.txt")));
            foreach (string paquet in new[] { "client", "chargeur", "mod", "launcher", "hd", "4k" })
                Assert.False(Directory.Exists(P(paquet, "UserData")));   // les fichiers du joueur ne sont dans aucune liste
            Assert.False(File.Exists(P("client", "crashpad_handler.exe.coupe")));
        }

        [Fact]
        public void Un_fichier_de_la_reference_dans_aucun_paquet_est_signale_et_un_paquet_incomplet_refuse()
        {
            var s = Sources();
            var etroites = new ReglesPaquets { Paquets = new() { ["chargeur"] = new RegleDePaquet { Source = "client", Inclure = new() { "version.dll" } } } };
            var res = new Preparation(etroites, s).Preparer(Path.Combine(_racine, "p1"));
            Assert.Contains("client:Dofus.exe", res.NonClasses);

            var regles = ReglesDuDepot();
            File.Delete(Path.Combine(s["client"], "dotnet", "host", "fxr", "6.0.36", "hostfxr.dll"));
            var e = Assert.Throws<PublicationException>(() => new Preparation(regles, s).Preparer(Path.Combine(_racine, "p2"), new[] { "chargeur" }));
            Assert.Equal("fichier-exige", e.Motif);
        }

        [Fact]
        public void Un_fichier_promis_a_deux_paquets_est_refuse()
        {
            var regles = new ReglesPaquets
            {
                Paquets = new()
                {
                    ["client"] = new RegleDePaquet { Source = "client", Inclure = new() { "**" } },
                    ["chargeur"] = new RegleDePaquet { Source = "client", Inclure = new() { "version.dll" } },
                },
            };
            var e = Assert.Throws<PublicationException>(() => new Preparation(regles, Sources()).Preparer(Path.Combine(_racine, "p")));
            Assert.Equal("fichier-double", e.Motif);
        }

        [Fact]
        public void Les_paquets_prepares_se_publient_avec_l_outil_et_le_nettoyage()
        {
            string sortie = Path.Combine(_racine, "paquets");
            new Preparation(ReglesDuDepot(), Sources()).Preparer(sortie, new[] { "chargeur", "mod", "launcher" });
            using var e = new EssaiPublication();
            var res = new Publieur(e.Reglages) { DossierTravail = Path.Combine(_racine, "travail") }.Publier(e.Depot,
                new[] { new PaquetAPublier("chargeur", "0.7.3", Path.Combine(sortie, "chargeur")),
                        new PaquetAPublier("mod", "1", Path.Combine(sortie, "mod")),
                        new PaquetAPublier("launcher", "1.0.0", Path.Combine(sortie, "launcher")) },
                e.Anonymat(), e.Principale, e.Trousseau, DateTimeOffset.UtcNow);
            Assert.Equal(1, res.Serie);
            Assert.Equal(3, res.Liste.Paquets.Count);
            Assert.False(Directory.EnumerateFileSystemEntries(Path.Combine(_racine, "travail")).Any());   // copie de nettoyage rangée
        }

        [Fact]
        public void Une_exemption_ne_vaut_que_pour_ce_fichier_de_tiers_et_ce_motif()
        {
            using var e = new EssaiPublication();
            string tiers = e.Source("client", ("I18n/fr.bin", EssaiPublication.Texte("texte du jeu : " + EssaiPublication.NomPlante + " le marchand")));
            var publieur = new Publieur(e.Reglages) { DossierTravail = Path.Combine(_racine, "t") };
            var refus = Assert.Throws<RefusAnonymat>(() => publieur.Publier(e.Depot, new[] { new PaquetAPublier("client", "1", tiers) },
                e.Anonymat(), e.Principale, e.Trousseau, DateTimeOffset.UtcNow));

            // L'outil propose, sans rien appliquer.
            var proposees = Exemptions.Proposer(tiers, refus.Rapports["client"], "texte d'Ankama");
            var une = Assert.Single(proposees);
            Assert.Equal("I18n/fr.bin", une.Chemin);
            Assert.Contains(une.Motifs, m => m.StartsWith("nom:"));
            string fichier = Path.Combine(_racine, "exemptions.json");
            Exemptions.Ecrire(fichier, proposees, "essai");
            var lues = Exemptions.Charger(fichier);
            Assert.True(lues.Couvre(une.Empreinte, "nom", int.Parse(une.Motifs[0].Split(':')[1])));
            Assert.False(lues.Couvre(une.Empreinte, "chemin", 1));
            Assert.False(lues.Couvre(new string('0', 64), "nom", 1));

            var res = new Publieur(e.Reglages) { DossierTravail = Path.Combine(_racine, "t"), Exemptions = lues }
                .Publier(e.Depot, new[] { new PaquetAPublier("client", "1", tiers) }, e.Anonymat(), e.Principale, e.Trousseau, DateTimeOffset.UtcNow);
            Assert.NotEmpty(res.Rapports["client"].Exemptes!);

            // Le même nom dans un AUTRE fichier (autre empreinte) reste refusé.
            string autre = e.Source("mod", ("Mods/Astresang.dll", EssaiPublication.Texte("fait par " + EssaiPublication.NomPlante)));
            Assert.Throws<RefusAnonymat>(() => new Publieur(e.Reglages) { DossierTravail = Path.Combine(_racine, "t"), Exemptions = lues }
                .Publier(e.Depot, new[] { new PaquetAPublier("mod", "1", autre) }, e.Anonymat(), e.Principale, e.Trousseau, DateTimeOffset.UtcNow.AddMinutes(1)));
        }

        [Fact]
        public void Un_paquet_de_tiers_est_publie_octet_pour_octet_et_le_mod_est_nettoye()
        {
            // Une vraie DLL compilée (elle porte le chemin de son .pdb) : retouchée dans « mod », intacte dans « client »
            // (sinon GameAssembly.dll changerait d'empreinte et MelonLoader régénérerait ses assemblages chez le joueur).
            byte[] dll = File.ReadAllBytes(typeof(global::Astresang.Manifeste.Empreinte).Assembly.Location);
            using var e = new EssaiPublication();
            string client = e.Source("client", ("GameAssembly.dll", dll));
            string mod = e.Source("mod", ("Mods/Astresang.dll", dll));
            var res = new Publieur(e.Reglages) { DossierTravail = Path.Combine(_racine, "t") }.Publier(e.Depot,
                new[] { new PaquetAPublier("client", "1", client), new PaquetAPublier("mod", "1", mod) },
                e.Anonymat(), e.Principale, e.Trousseau, DateTimeOffset.UtcNow);
            string source = global::Astresang.Manifeste.Empreinte.DeOctets(dll);
            Assert.Empty(res.Rapports["client"].Retouches);
            Assert.NotEmpty(res.Rapports["mod"].Retouches);
            Assert.True(File.Exists(Path.Combine(e.Depot, global::Astresang.Manifeste.Depot.CheminObjet(source).Replace('/', Path.DirectorySeparatorChar))));
        }

        [Fact]
        public void Sans_fichier_d_exemptions_rien_n_est_exempte()
        {
            Assert.Equal(0, Exemptions.Charger(null).Nombre);
            Assert.Throws<PublicationException>(() => Exemptions.Charger(Path.Combine(_racine, "absent.json")));
        }

        [Fact]
        public void Les_reglages_d_essai_poses_a_cote_de_l_exe_telecharge_suivent_l_exe_installe()
        {
            string exe = Exe();
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(exe)!, "distribution.json"), "{ \"depot\": { \"adresses\": [ \"http://127.0.0.1:1/\" ] } }");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(exe)!, "autre.txt"), "pas recopié");
            string dossier = Path.Combine(_racine, "inst");
            Assert.True(new Installateur(Embarques(), _windows).Installer(dossier, exe).Reussie);
            Assert.True(File.Exists(Path.Combine(dossier, "distribution.json")));
            Assert.False(File.Exists(Path.Combine(dossier, "autre.txt")));
        }

        // ─── Faux ──────────────────────────────────────────────────────────────

        private sealed class FauxWindows : IInscriptionWindows
        {
            public Dictionary<string, InscriptionDesinstallation> Inscrits { get; } = new();
            public HashSet<(DossierRaccourci, string)> Raccourcis { get; } = new();
            public void Inscrire(InscriptionDesinstallation i) => Inscrits[i.Cle] = i;
            public void Desinscrire(string cle) => Inscrits.Remove(cle);
            public string? LireCommande(string cle) => Inscrits.TryGetValue(cle, out var i) ? i.CommandeDesinstaller : null;
            public void PoserRaccourci(DossierRaccourci ou, string nom, string cible, string dossierTravail) => Raccourcis.Add((ou, nom));
            public void RetirerRaccourci(DossierRaccourci ou, string nom) => Raccourcis.Remove((ou, nom));
        }

        private sealed class FauxMagasin : Astresang.Launcher.Reseau.IMagasinPreferences
        {
            public string Lire(string cle) => "";
            public void Ecrire(string cle, string valeur) { }
        }

        private static class EssaiDepot
        {
            /// <summary>La racine du dépôt (le dossier qui contient Astresang.sln), en remontant depuis les tests.</summary>
            public static string Racine()
            {
                string? d = AppContext.BaseDirectory;
                while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
                return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
            }
        }
    }
}

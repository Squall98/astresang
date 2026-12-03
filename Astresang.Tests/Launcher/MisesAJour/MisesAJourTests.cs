using System.Diagnostics;
using System.Text;
using Astresang.Manifeste;
using Astresang.Launcher.Controle;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Packs;
using Astresang.Launcher.UI.Installation;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Launcher.MisesAJour
{
    /// <summary>
    /// Les mises à jour signées du launcher (étape DL-08) : nouvelle version appliquée, fichier réparé, reprise, 4 à la
    /// fois, place, jeu ouvert, anti-rejeu, adresses d'Ankama refusées, packs HD/4K, version minimale, auto-mise à jour.
    /// Tout passe par un vrai dépôt signé (clés jetables) servi en HTTP sur 127.0.0.1.
    /// </summary>
    public class MisesAJourTests
    {
        private static readonly string[] Base = { "client", "mod" };

        // ─── Nouvelle version appliquée ───────────────────────────────────────────────────

        [Fact]
        public async Task Une_nouvelle_version_s_applique_et_ne_retire_que_ce_qui_est_liste()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(5000, 1)), ("Dofus_Data/a.bundle", DepotEssai.Octets(70000, 2))),
                      d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("mod v1")), ("Mods/Vieux.dll", Encoding.UTF8.GetBytes("vieux"))));
            var s = d.Service();

            var r1 = await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.Equal(4, r1.Telecharges);
            Assert.Equal("mod v1", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));

            // Un fichier du joueur, jamais listé, ne doit pas bouger.
            Directory.CreateDirectory(d.Chemin("UserData"));
            File.WriteAllText(d.Chemin("UserData/reglages.cfg"), "à moi");

            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(5000, 1)), ("Dofus_Data/a.bundle", DepotEssai.Octets(70000, 2))),
                      d.Paquet("mod", "2", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("mod v2 !"))));
            var r2 = await s.AppliquerAsync(d.Jeu, Base, false, null, default);

            Assert.Equal("2", r2.Versions["mod"]);
            Assert.Equal(1, r2.Telecharges);
            Assert.Equal(1, r2.Supprimes);
            Assert.Equal("mod v2 !", File.ReadAllText(d.Chemin("Mods/Astresang.dll")));
            Assert.False(File.Exists(d.Chemin("Mods/Vieux.dll")));
            Assert.Equal("à moi", File.ReadAllText(d.Chemin("UserData/reglages.cfg")));
            Assert.Empty(Directory.GetFiles(d.Jeu, "*.part", SearchOption.AllDirectories));

            // Rien à faire au lancement suivant, et sans relire les fichiers (l'état les connaît).
            var r3 = await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.True(r3.RienAFaire);
        }

        // ─── Réparer ─────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Une_lecture_ancienne_finissant_apres_la_nouvelle_ne_recule_pas_le_cache()
        {
            using var d = new DepotEssai();
            var v1 = d.Publier(d.Paquet("client", "1", ("jeu.dat", Encoding.UTF8.GetBytes("1"))));
            var enAttente = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var liberer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string ancienneListe = v1.Liste.Paquets.Single().Liste;
            d.Http.AvantRequete = async (chemin, annuler) =>
            {
                if (!chemin.EndsWith(ancienneListe, StringComparison.Ordinal)) return;
                enAttente.TrySetResult();
                await liberer.Task.WaitAsync(annuler);
            };
            var s1 = d.Service();
            var ancienne = s1.LireCatalogueAsync(s1.NouvelleSource(), new[] { "client" }, default);
            await enAttente.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var v2 = d.Publier(d.Paquet("client", "2", ("jeu.dat", Encoding.UTF8.GetBytes("2"))));
            var s2 = d.Service();
            try
            {
                await s2.LireCatalogueAsync(s2.NouvelleSource(), new[] { "client" }, default);
            }
            finally { liberer.TrySetResult(); }
            var refus = await Assert.ThrowsAsync<ManifesteException>(() => ancienne);
            Assert.Equal(Motifs.Rejeu, refus.Motif);
            Assert.Equal(v2.Serie, s1.DernierAccepte?.Serie);
            Assert.Equal(v2.Serie, s1.DerniereListe()?.Serie);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Un_etat_herite_sans_heure_de_changement_exige_une_empreinte(bool controle)
        {
            using var d = new DepotEssai();
            const string relatif = "asset.bundle";
            d.Publier(d.Paquet("client", "1", (relatif, Encoding.UTF8.GetBytes("bon"))));
            var s = d.Service();
            var installation = await s.AppliquerAsync(d.Jeu, new[] { "client" }, false, null, default);
            var etat = EtatInstallation.Charger(d.Etat, d.Jeu);
            var connu = etat.Fichiers[CheminSur.Cle(relatif)];
            connu.Changement = 0;
            var fichier = d.Chemin(relatif);
            var date = File.GetLastWriteTimeUtc(fichier);
            File.WriteAllText(fichier, "mal");
            File.SetLastWriteTimeUtc(fichier, date);

            if (controle)
            {
                var constat = ControleFichiers.Constater(d.Jeu, installation.Listes.Values, etat);
                Assert.Equal(relatif, Assert.Single(constat.Modifies).Entree.Chemin);
                Assert.Equal(0, connu.Changement);
            }
            else
            {
                var plan = Planificateur.Planifier(d.Jeu, installation.Listes.Values, etat, reparer: false);
                Assert.Equal(relatif, Assert.Single(plan.ATelecharger).Chemin);
            }
        }

        [Fact]
        public async Task Un_fichier_abime_en_douce_est_vu_au_lancement_et_Reparer_retrouve_meme_un_horodatage_falsifie()
        {
            using var d = new DepotEssai();
            byte[] bon = DepotEssai.Octets(40000, 3);
            d.Publier(d.Paquet("client", "1", ("Dofus_Data/b.bundle", bon)), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, Base, false, null, default);

            // Abîmé « en douce » : même taille, même date.
            string f = d.Chemin("Dofus_Data/b.bundle");
            DateTime date = File.GetLastWriteTimeUtc(f);
            byte[] abime = (byte[])bon.Clone();
            abime[1234] ^= 0xFF;
            File.WriteAllBytes(f, abime);
            File.SetLastWriteTimeUtc(f, date);

            // Lot L01 (INV-154) : la date remise ne suffit plus, le lancement le voit et le remet.
            Assert.Equal(1, (await s.AppliquerAsync(d.Jeu, Base, false, null, default)).Telecharges);
            Assert.Equal(bon, File.ReadAllBytes(f));

            // Même l'heure de changement falsifiée : le lancement rapide passe, « Réparer » relit tout.
            File.WriteAllBytes(f, abime);
            var etat = EtatInstallation.Charger(d.Etat, d.Jeu);
            var info = new FileInfo(f);
            var connu = etat.Fichiers[CheminSur.Cle("Dofus_Data/b.bundle")];
            (connu.Date, connu.Changement) = (info.LastWriteTimeUtc.Ticks, HorodatageFichier.Changement(f));
            etat.Racine = d.Jeu;
            etat.Sauver(d.Etat);
            Assert.True((await s.AppliquerAsync(d.Jeu, Base, false, null, default)).RienAFaire);
            var r = await s.ReparerAsync(d.Jeu, Base, null, default);
            Assert.Equal(1, r.Telecharges);
            Assert.Equal(bon, File.ReadAllBytes(f));
        }

        // ─── Reprise et 4 à la fois ──────────────────────────────────────────────────────

        [Fact]
        public async Task Un_telechargement_coupe_reprend_la_ou_il_en_etait()
        {
            using var d = new DepotEssai();
            byte[] gros = DepotEssai.Octets(300_000, 4);
            var pub = d.Publier(d.Paquet("client", "1", ("Dofus_Data/gros.bundle", gros)), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            string objet = "/" + Depot.CheminObjet(Empreinte.DeOctets(gros));
            d.Http.CouperApres[objet] = 120_000;

            await d.Service().AppliquerAsync(d.Jeu, Base, false, null, default);

            Assert.Equal(gros, File.ReadAllBytes(d.Chemin("Dofus_Data/gros.bundle")));
            var demandes = d.Http.Demandes.Where(x => x.Chemin == objet).ToList();
            Assert.Equal(2, demandes.Count);
            Assert.Null(demandes[0].Debut);
            Assert.Equal(120_000, demandes[1].Debut);
        }

        [Fact]
        public async Task Quatre_fichiers_se_telechargent_en_meme_temps_pas_plus()
        {
            using var d = new DepotEssai();
            var fichiers = Enumerable.Range(0, 12).Select(i => ($"Dofus_Data/f{i}.bundle", DepotEssai.Octets(3000 + i, 10 + i))).ToArray();
            d.Publier(d.Paquet("client", "1", fichiers), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            d.Http.Retard = TimeSpan.FromMilliseconds(150);
            var s = d.Service();
            d.Http.MaxEnCours = 0;
            await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.Equal(4, d.Http.MaxEnCours);
        }

        // ─── Place, jeu ouvert ───────────────────────────────────────────────────────────

        [Fact]
        public async Task Pas_assez_de_place_arrete_avant_d_ecrire()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("Dofus_Data/c.bundle", DepotEssai.Octets(50000, 5))), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            var s = d.Service(libre: _ => 1000);
            var e = await Assert.ThrowsAsync<DistributionException>(() => s.AppliquerAsync(d.Jeu, Base, false, null, default));
            Assert.Equal(MotifsDistribution.Place, e.Motif);
            Assert.Equal(50001 + (256L << 20), e.Besoin);
            Assert.False(File.Exists(d.Chemin("Dofus_Data/c.bundle")));
            Assert.Contains("256", new SuiviMiseAJour().Motif(e));
        }

        [Fact]
        public async Task Le_jeu_ouvert_empeche_d_ecrire()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("Dofus.exe", DepotEssai.Octets(10, 5))), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            var e = await Assert.ThrowsAsync<DistributionException>(() => d.Service(jeuOuvert: _ => true).AppliquerAsync(d.Jeu, Base, false, null, default));
            Assert.Equal(MotifsDistribution.JeuOuvert, e.Motif);
        }

        [Fact]
        public void Sur_ReFS_une_copie_locale_ne_compte_pas_dans_la_place()
        {
            var f = new EntreeFichier { Chemin = "a.bin", Taille = 1000, Empreinte = new string('a', 64) };
            string racine = Path.GetTempPath();
            var copiables = new HashSet<string> { f.Empreinte };
            Assert.Equal(0, PlaceDisque.Besoin(racine, new[] { f }, copiables, clones: true));
            Assert.Equal(1000, PlaceDisque.Besoin(racine, new[] { f }, copiables, clones: false));
            Assert.NotNull(PlaceDisque.Libre(racine));
        }

        [Fact]
        public async Task Un_fichier_deja_present_sous_un_autre_nom_est_copie_sans_telecharger()
        {
            using var d = new DepotEssai();
            byte[] meme = DepotEssai.Octets(20000, 6);
            d.Publier(d.Paquet("client", "1", ("Dofus_Data/x.bundle", meme)), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            d.Publier(d.Paquet("client", "2", ("Dofus_Data/x.bundle", meme), ("Dofus_Data/y.bundle", meme)), d.Paquet("mod", "1", ("Mods/Astresang.dll", Encoding.UTF8.GetBytes("m"))));
            int avant = d.Http.Demandes.Count(x => x.Chemin.Contains("/objets/"));
            var r = await s.AppliquerAsync(d.Jeu, Base, false, null, default);
            Assert.Equal(1, r.Copies);
            Assert.Equal(0, r.Telecharges);
            Assert.Equal(avant, d.Http.Demandes.Count(x => x.Chemin.Contains("/objets/")));
            Assert.Equal(meme, File.ReadAllBytes(d.Chemin("Dofus_Data/y.bundle")));
        }

        // ─── Sécurité : rejeu, signature, Ankama ─────────────────────────────────────────

        [Fact]
        public async Task Une_ancienne_liste_renvoyee_est_refusee()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("a", Encoding.UTF8.GetBytes("1"))), d.Paquet("mod", "1", ("Mods/M.dll", Encoding.UTF8.GetBytes("m"))));
            byte[] vieux = d.E.Lire(Depot.Paquets), vieuxSig = d.E.Lire(Depot.Paquets + Depot.ExtensionSignature);
            d.Publier(d.Paquet("client", "2", ("a", Encoding.UTF8.GetBytes("2"))), d.Paquet("mod", "1", ("Mods/M.dll", Encoding.UTF8.GetBytes("m"))));
            var s = d.Service();
            await s.AppliquerAsync(d.Jeu, Base, false, null, default);

            File.WriteAllBytes(Path.Combine(d.E.Depot, Depot.Paquets), vieux);
            File.WriteAllBytes(Path.Combine(d.E.Depot, Depot.Paquets + Depot.ExtensionSignature), vieuxSig);
            var e = await Assert.ThrowsAsync<ManifesteException>(() => s.AppliquerAsync(d.Jeu, Base, false, null, default));
            Assert.Equal(Motifs.Rejeu, e.Motif);
            Assert.Equal("2", File.ReadAllText(d.Chemin("a")));
        }

        [Fact]
        public async Task Une_liste_modifiee_en_route_est_refusee_sans_rien_ecrire()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("a", Encoding.UTF8.GetBytes("1"))), d.Paquet("mod", "1", ("Mods/M.dll", Encoding.UTF8.GetBytes("m"))));
            string p = Path.Combine(d.E.Depot, Depot.Paquets);
            File.WriteAllText(p, File.ReadAllText(p).Replace("\"serie\": 1", "\"serie\": 9"));
            var e = await Assert.ThrowsAsync<ManifesteException>(() => d.Service().AppliquerAsync(d.Jeu, Base, false, null, default));
            Assert.Equal(Motifs.Signature, e.Motif);
            Assert.False(Directory.Exists(d.Jeu) && Directory.EnumerateFiles(d.Jeu, "*", SearchOption.AllDirectories).Any());
        }

        [Theory]
        [InlineData("https://cytrus.cdn.ankama.com/")]
        [InlineData("https://launcher.cdn.ankama.com/dofus")]
        [InlineData("http://ANKAMA.com/")]
        [InlineData("ftp://depot.astresang.example/")]
        [InlineData("file:///C:/")]
        public void Aucune_adresse_d_Ankama_ni_autre_protocole(string adresse)
        {
            var interdites = DepotEssai.Reglages().AdressesInterdites;
            var e = Assert.Throws<DistributionException>(() => SourceDepot.ExigerAdresse(adresse, interdites));
            Assert.Equal(MotifsDistribution.AdresseInterdite, e.Motif);
            Assert.Throws<DistributionException>(() => new SourceDepot(new[] { adresse }, new HttpClient(), interdites));
        }

        [Fact]
        public void Le_code_des_mises_a_jour_ne_contient_aucune_adresse_d_Ankama()
        {
            string racine = Path.Combine(Astresang.Tests.Launcher.SocleLanceurTests.RacineDeLaSolution(), "Astresang.Launcher");
            foreach (string dossier in new[] { "Distribution", Path.Combine("UI", "Installation") })
                foreach (string f in Directory.GetFiles(Path.Combine(racine, dossier)))
                {
                    string texte = File.ReadAllText(f);
                    Assert.DoesNotContain("ankama.com", texte, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("CytrusCdn", texte, StringComparison.Ordinal);
                }
            // Le seul réglage d'adresse embarqué est vide (hébergeur choisi à la mise en ligne).
            Assert.Empty(ReglagesDistribution.Charger(Path.GetTempPath()).Adresses);
            Assert.Null(ReglagesDistribution.ChargerTrousseau(Path.GetTempPath()));
            Assert.Null(ServiceDistribution.SiConfiguree(Path.GetTempPath()));
        }

        // ─── Packs HD et 4K ──────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("hd")]
        [InlineData("4k")]
        public async Task Les_packs_HD_et_4K_viennent_de_la_liste_signee(string id)
        {
            using var d = new DepotEssai();
            TexturePack pack = id == "hd" ? TexturePack.Hd : TexturePack.FourK;
            string dossier = pack.RelativeFolder.Replace('\\', '/');
            d.Publier(d.Paquet(id, "1", ($"{dossier}/t1.bundle", DepotEssai.Octets(9000, 7)), ($"{dossier}/t2.bundle", DepotEssai.Octets(8000, 8))));

            Directory.CreateDirectory(d.Chemin("Dofus_Data/StreamingAssets"));
            File.WriteAllBytes(d.Chemin("Dofus.exe"), new byte[] { 1 });
            File.WriteAllText(d.Chemin("Dofus_Data/StreamingAssets/version"), "Version=3.6.10.11\n");
            var packs = new TexturePackService(d.Jeu, Path.Combine(d.E.Racine, "cache")) { AnkamaCut = true, SourceSignee = d.Service(), IsClientRunning = _ => false };

            int n = await packs.InstallAsync(pack, null, default);
            Assert.Equal(2, n);
            Assert.Equal(PackState.Installed, packs.Status(pack).State);
            Assert.Equal(pack.LaunchFlag, packs.LaunchFlags(id == "hd", id == "4k"));
            Assert.DoesNotContain(d.Http.Demandes, x => x.Chemin.Contains("cytrus", StringComparison.OrdinalIgnoreCase));

            // Sans liste signée : coupé, comme avant (rien d'Ankama).
            var coupe = new TexturePackService(d.Jeu, "") { AnkamaCut = true, IsClientRunning = _ => false };
            var e = await Assert.ThrowsAsync<PackException>(() => coupe.InstallAsync(pack, null, default));
            Assert.Equal(PackError.SourceCut, e.Error);
        }

        [Fact]
        public async Task Un_pack_dont_la_liste_sort_de_son_dossier_est_refuse()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("hd", "1", ("Dofus_Data/autre.bundle", DepotEssai.Octets(10, 1))));
            Directory.CreateDirectory(d.Chemin("Dofus_Data/StreamingAssets"));
            File.WriteAllBytes(d.Chemin("Dofus.exe"), new byte[] { 1 });
            File.WriteAllText(d.Chemin("Dofus_Data/StreamingAssets/version"), "Version=3.6.10.11\n");
            var packs = new TexturePackService(d.Jeu, "") { SourceSignee = d.Service(), IsClientRunning = _ => false };
            var e = await Assert.ThrowsAsync<PackException>(() => packs.InstallAsync(TexturePack.Hd, null, default));
            Assert.Equal(PackError.BadManifest, e.Error);
            Assert.False(File.Exists(d.Chemin("Dofus_Data/autre.bundle")));
        }

        // ─── Version minimale [B5] ───────────────────────────────────────────────────────

        [Theory]
        [InlineData("1.10", "1.9", 1)]
        [InlineData("1.2", "1.2.0", 0)]
        [InlineData("1.2.0+abc", "1.2.1", -1)]
        [InlineData("2", "10", -1)]
        public void Les_versions_se_comparent_en_nombres_des_deux_cotes(string a, string b, int attendu)
        {
            Assert.Equal(attendu, VersionMinimale.Comparer(a, b));
            Assert.Equal(attendu, VersionLanceur.Comparer(a, b));
        }

        [Fact]
        public void La_route_version_du_serveur_et_sa_lecture_par_le_launcher()
        {
            var r = VersionLanceur.Responder();
            Assert.Equal(200, r.Codigo);
            var ex = VersionMinimale.Lire(r.Json);
            Assert.Equal("", ex.LauncherMin);
            Assert.Null(VersionLanceur.Refus("")); // aucune version minimale posée : personne n'est refusé
            Assert.Equal(new Dictionary<string, string> { ["mod"] = "3", ["client"] = "1" }, VersionLanceur.Paquets(" mod=3 ; client=1;=x;y= "));

            var exige = VersionMinimale.Lire("{\"launcherMin\":\"1.5.0\",\"serieMin\":4,\"paquetsMin\":{\"mod\":\"3\"}}");
            var v = VersionMinimale.Juger(exige, "1.4.9", 3, new Dictionary<string, string> { ["mod"] = "2" });
            Assert.Equal(new[] { "launcher", "serie", "paquet:mod" }, v.Manques);
            Assert.True(VersionMinimale.Juger(exige, "1.5", 4, new Dictionary<string, string> { ["mod"] = "3.0" }).Permis);
        }

        [Fact]
        public async Task Exigee_et_pas_publiee_la_mise_a_jour_est_en_panne_sinon_on_joue()
        {
            using var d = new DepotEssai();
            d.Publier(d.Paquet("client", "1", ("a", Encoding.UTF8.GetBytes("1"))), d.Paquet("mod", "2", ("Mods/M.dll", Encoding.UTF8.GetBytes("m"))));
            var s = d.Service("{ \"paquets\": { \"base\": [\"client\", \"mod\"] }, \"telechargement\": { \"attente_entre_essais_secondes\": 0 } }");

            var bon = await new MiseAJourAuLancement(s) { AvecLauncher = false, Exigences = VersionMinimale.Lire("{\"serieMin\":1,\"paquetsMin\":{\"mod\":\"2\"}}") }
                .FaireAsync(d.Jeu, false, false, null, default);
            Assert.Equal(IssuesMiseAJour.AJour, bon.Issue);

            var panne = await new MiseAJourAuLancement(s) { AvecLauncher = false, Exigences = VersionMinimale.Lire("{\"paquetsMin\":{\"mod\":\"3\"}}") }
                .FaireAsync(d.Jeu, false, false, null, default);
            Assert.Equal(IssuesMiseAJour.Panne, panne.Issue);
            Assert.False(panne.PeutJouer);
            Assert.Contains("l'équipe est prévenue", new SuiviMiseAJour().Issue(panne));

            // Dépôt injoignable, rien d'exigé : on joue avec ce qu'on a.
            d.Http.DepotHorsLigne = true;
            var injoignable = d.Service();
            var horsLigne = await new MiseAJourAuLancement(injoignable) { AvecLauncher = false }.FaireAsync(d.Jeu, false, false, null, default);
            Assert.Equal(IssuesMiseAJour.HorsLigne, horsLigne.Issue);
            Assert.True(horsLigne.PeutJouer);

            Assert.Equal(IssuesMiseAJour.NonConfiguree, (await new MiseAJourAuLancement(null).FaireAsync(d.Jeu, false, false, null, default)).Issue);
        }

        // ─── Auto-mise à jour ────────────────────────────────────────────────────────────

        [Fact]
        public async Task Le_launcher_passe_de_v1_a_v2_et_garde_la_v1_a_cote()
        {
            using var d = new DepotEssai();
            string dossier = Path.Combine(d.E.Racine, "launcher");
            Directory.CreateDirectory(dossier);
            string exe = Path.Combine(dossier, "Astresang.exe");
            File.WriteAllText(exe, "launcher v1");
            File.WriteAllText(Path.Combine(dossier, "commun.dll"), "commun");
            d.Publier(d.Paquet("launcher", "2.0.0", ("Astresang.exe", Encoding.UTF8.GetBytes("launcher v2")), ("commun.dll", Encoding.UTF8.GetBytes("commun"))));

            ProcessStartInfo? lance = null;
            var auto = new AutoMiseAJour(d.Service(), dossier, exe) { Demarrer = i => { lance = i; return null; } };
            var etat = await auto.PreparerAsync(null, default);
            Assert.False(etat.AJour);
            Assert.Equal("launcher v1", File.ReadAllText(exe)); // rien de remplacé avant la bascule

            string apres = auto.Basculer(etat);
            Assert.Equal(exe, apres);
            Assert.Equal("launcher v1", File.ReadAllText(exe));
            var garde = auto.Bascule;
            garde.Installer(Assert.IsType<TemoinBascule>(garde.EnAttente()));
            garde.Confirmer();
            Assert.Equal("launcher v2", File.ReadAllText(exe));
            Assert.Equal("launcher v1", File.ReadAllText(exe + ".precedent"));
            Assert.False(File.Exists(Path.Combine(dossier, "commun.dll.precedent"))); // inchangé : pas touché

            auto.Relancer(apres);
            Assert.NotNull(lance);
            Assert.Equal(exe, lance!.FileName);
            Assert.Equal("--apres-mise-a-jour", lance.ArgumentList[0]);
            Assert.Equal(Environment.ProcessId.ToString(), lance.ArgumentList[1]);

            Assert.True((await auto.PreparerAsync(null, default)).AJour);

            // Retour arrière (S8.17, pour DL-15).
            Assert.Equal(1, auto.Revenir(etat.Liste!));
            Assert.Equal("launcher v1", File.ReadAllText(exe));
        }

        [Fact]
        public async Task Une_bascule_ratee_remet_l_ancien_launcher()
        {
            using var d = new DepotEssai();
            string dossier = Path.Combine(d.E.Racine, "launcher");
            Directory.CreateDirectory(dossier);
            string exe = Path.Combine(dossier, "Astresang.exe");
            File.WriteAllText(exe, "launcher v1");
            d.Publier(d.Paquet("launcher", "2", ("Astresang.exe", Encoding.UTF8.GetBytes("launcher v2")), ("z.dll", Encoding.UTF8.GetBytes("z"))));
            var auto = new AutoMiseAJour(d.Service(), dossier, exe);
            var etat = await auto.PreparerAsync(null, default);
            File.WriteAllText(Path.Combine(etat.Preparation!, "z.dll"), "abîmé"); // préparé puis abîmé avant la bascule
            var e = Assert.Throws<DistributionException>(() => auto.Basculer(etat));
            Assert.Equal(MotifsDistribution.Bascule, e.Motif);
            Assert.Equal("launcher v1", File.ReadAllText(exe));
        }

        // ─── Textes ──────────────────────────────────────────────────────────────────────

        [Fact]
        public void Chaque_phase_issue_et_motif_a_sa_phrase()
        {
            var s = new SuiviMiseAJour();
            foreach (PhaseDistribution p in Enum.GetValues<PhaseDistribution>())
                Assert.DoesNotContain("⟦", s.Phase(new ProgresDistribution(p, 5, 10)));
            foreach (var f in typeof(IssuesMiseAJour).GetFields())
                Assert.DoesNotContain("⟦", s.Issue(new IssueMiseAJour((string)f.GetValue(null)!)));
            foreach (var f in typeof(MotifsDistribution).GetFields())
                Assert.DoesNotContain("⟦", s.Motif(new DistributionException((string)f.GetValue(null)!) { Besoin = 3L << 30, Libre = 1L << 30 }));
            Assert.Equal("3,00 Go", s.Taille(3L << 30));
        }
    }
}

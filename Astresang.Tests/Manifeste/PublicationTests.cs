using System.Buffers.Binary;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection.PortableExecutable;
using System.Text;
using Astresang.Manifeste;
using Astresang.Publication;
using Astresang.Server.Securite;
using Xunit;

namespace Astresang.Tests.Manifeste
{
    /// <summary>
    /// DL-03 : l'outil de publication de bout en bout, sur un dépôt temporaire : publier, lire comme le
    /// launcher, revenir, vérifier, servir ; et le nettoyage d'anonymat avec un nom interdit planté au coffre.
    /// </summary>
    public class PublicationTests
    {
        private static readonly DateTimeOffset T0 = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

        // ─── Publier, lire, revenir ─────────────────────────────────────────────

        [Fact]
        public void Publier_puis_lire_comme_le_launcher()
        {
            using var e = new EssaiPublication();
            string mod = e.Source("mod", ("Mods/AstresangFix.dll", EssaiPublication.Texte("mod v1")), ("UserData/Loader.cfg", EssaiPublication.Texte("[loader]")));
            string client = e.Source("client", ("Dofus.exe", EssaiPublication.Texte("client")));
            var res = e.Publier(T0, new PaquetAPublier("mod", "1.0.0", mod), new PaquetAPublier("client", "3.6.10.11", client));
            Assert.Equal(1, res.Serie);
            Assert.Equal(3, res.ObjetsNeufs);

            ListePaquets lp = e.Lecteur().LirePaquets(e.Lire(Depot.Paquets), e.Lire(Depot.Paquets + ".sig"), null, T0);
            EntreePaquet entree = lp.Paquets.Single(p => p.Nom == "mod");
            ListeFichiers liste = e.Lecteur().LireListe(entree, e.Lire(entree.Liste), e.Lire(entree.Liste + ".sig"));
            Assert.Equal(new[] { "Mods/AstresangFix.dll", "UserData/Loader.cfg" }, liste.Fichiers.Select(f => f.Chemin));
            foreach (EntreeFichier f in liste.Fichiers)
                Assert.Equal(f.Empreinte, Empreinte.DeOctets(e.Lire(Depot.CheminObjet(f.Empreinte))));

            Assert.Empty(new Publieur(e.Reglages).Verifier(e.Depot, e.Trousseau, profond: true));
        }

        [Fact]
        public void Republier_le_mod_garde_le_client_et_liste_les_fichiers_retires()
        {
            using var e = new EssaiPublication();
            string client = e.Source("client", ("Dofus.exe", EssaiPublication.Texte("client")));
            e.Publier(T0, new PaquetAPublier("client", "1", client),
                          new PaquetAPublier("mod", "1", e.Source("mod", ("Mods/A.dll", EssaiPublication.Texte("A1")), ("Mods/Vieux.dll", EssaiPublication.Texte("V")))));
            var res2 = e.Publier(T0.AddHours(1), new PaquetAPublier("mod", "2", e.Source("mod", ("Mods/A.dll", EssaiPublication.Texte("A2")))));
            Assert.Equal(2, res2.Serie);

            ListePaquets lp = e.Lecteur().LirePaquets(e.Lire(Depot.Paquets), e.Lire(Depot.Paquets + ".sig"), new EtatAccepte(1, T0), T0.AddHours(1));
            Assert.Equal("1", lp.Paquets.Single(p => p.Nom == "client").Version);
            EntreePaquet mod = lp.Paquets.Single(p => p.Nom == "mod");
            ListeFichiers l2 = e.Lecteur().LireListe(mod, e.Lire(mod.Liste));
            Assert.Equal(new[] { "Mods/Vieux.dll" }, l2.Supprimes);
        }

        [Fact]
        public void Une_ancienne_liste_renvoyee_est_refusee_rejeu()
        {
            using var e = new EssaiPublication();
            e.Publier(T0, new PaquetAPublier("mod", "1", e.Source("mod", ("a.dll", EssaiPublication.Texte("1")))));
            byte[] v1 = e.Lire(Depot.Paquets), sig1 = e.Lire(Depot.Paquets + ".sig");
            e.Publier(T0.AddHours(1), new PaquetAPublier("mod", "2", e.Source("mod", ("a.dll", EssaiPublication.Texte("2")))));

            // Le launcher a accepté la série 2 ; quelqu'un lui resert la série 1, bien signée.
            EtatAccepte apres2 = AntiRejeu.Etat(e.Lecteur().LirePaquets(e.Lire(Depot.Paquets), e.Lire(Depot.Paquets + ".sig"), null, T0.AddHours(1)));
            var ex = Assert.Throws<ManifesteException>(() => e.Lecteur().LirePaquets(v1, sig1, apres2, T0.AddHours(2)));
            Assert.Equal(Motifs.Rejeu, ex.Motif);
        }

        [Fact]
        public void Revenir_republie_l_ancien_contenu_sous_une_serie_neuve()
        {
            using var e = new EssaiPublication();
            var publieur = new Publieur(e.Reglages);
            e.Publier(T0, new PaquetAPublier("mod", "1", e.Source("mod", ("Mods/A.dll", EssaiPublication.Texte("A1")))));
            e.Publier(T0.AddHours(1), new PaquetAPublier("mod", "2", e.Source("mod", ("Mods/A.dll", EssaiPublication.Texte("A2")), ("Mods/Casse.dll", EssaiPublication.Texte("bug")))));
            EtatAccepte chezLeJoueur = new(2, T0.AddHours(1));

            ListePaquets retour = publieur.Revenir(e.Depot, 1, e.Principale, e.Trousseau, T0.AddHours(2));
            Assert.Equal(3, retour.Serie);
            Assert.Equal(1, retour.RevenuDe);

            // Le launcher qui avait la série 2 accepte la 3 (pas un rejeu) et retrouve le mod 1.
            ListePaquets lu = e.Lecteur().LirePaquets(e.Lire(Depot.Paquets), e.Lire(Depot.Paquets + ".sig"), chezLeJoueur, T0.AddHours(2));
            EntreePaquet mod = lu.Paquets.Single();
            Assert.Equal("1", mod.Version);
            ListeFichiers liste = e.Lecteur().LireListe(mod, e.Lire(mod.Liste), e.Lire(mod.Liste + ".sig"));
            Assert.Equal("A1", Encoding.UTF8.GetString(e.Lire(Depot.CheminObjet(liste.Fichiers.Single().Empreinte))));
            Assert.Equal(new[] { "Mods/Casse.dll" }, liste.Supprimes);   // le fichier ajouté par la 2 est retiré

            // Sur le disque d'un joueur en version 2 : A.dll retéléchargé, Casse.dll effacé.
            string jeu = Path.Combine(e.Racine, "jeu");
            Directory.CreateDirectory(Path.Combine(jeu, "Mods"));
            File.WriteAllText(Path.Combine(jeu, "Mods", "A.dll"), "A2");
            File.WriteAllText(Path.Combine(jeu, "Mods", "Casse.dll"), "bug");
            PlanInstallation plan = PlanInstallation.Calculer(jeu, liste);
            Assert.Equal(new[] { "Mods/A.dll" }, plan.ATelecharger.Select(f => f.Chemin));
            Assert.Single(plan.ASupprimer);

            Assert.Empty(publieur.Verifier(e.Depot, e.Trousseau, profond: true));
            Assert.Throws<PublicationException>(() => publieur.Revenir(e.Depot, 3, e.Principale, e.Trousseau, T0.AddHours(3)));
            Assert.Throws<PublicationException>(() => publieur.Revenir(e.Depot, 1, e.Principale, e.Trousseau, T0.AddHours(1)));   // horloge qui recule
        }

        [Fact]
        public void Verifier_trouve_un_fichier_abime_ou_une_liste_falsifiee()
        {
            using var e = new EssaiPublication();
            var res = e.Publier(T0, new PaquetAPublier("mod", "1", e.Source("mod", ("a.dll", EssaiPublication.Texte("contenu")))));
            var publieur = new Publieur(e.Reglages);
            EntreePaquet entree = res.Liste.Paquets.Single();
            ListeFichiers liste = e.Lecteur().LireListe(entree, e.Lire(entree.Liste));
            string objet = Path.Combine(e.Depot, Depot.CheminObjet(liste.Fichiers[0].Empreinte));
            File.WriteAllText(objet, "CONTENU");   // même taille, autre contenu
            Assert.Empty(publieur.Verifier(e.Depot, e.Trousseau, profond: false));
            Assert.Contains(publieur.Verifier(e.Depot, e.Trousseau, profond: true), p => p.StartsWith("objet-empreinte"));

            File.AppendAllText(Path.Combine(e.Depot, Depot.Paquets), " ");
            Assert.Contains(publieur.Verifier(e.Depot, e.Trousseau, profond: false), p => p.StartsWith(Motifs.Signature));
        }

        [Fact]
        public void Une_cle_hors_trousseau_ne_publie_pas()
        {
            using var e = new EssaiPublication();
            var (pem, _) = Signatures.FabriquerPaire(EssaiPublication.MotDePasse, "autre", 1000);
            using var autre = Signataire.Ouvrir(pem, EssaiPublication.MotDePasse);
            var ex = Assert.Throws<PublicationException>(() => new Publieur(e.Reglages).Publier(e.Depot,
                new[] { new PaquetAPublier("mod", "1", e.Source("mod", ("a.dll", EssaiPublication.Texte("x")))) }, e.Anonymat(), autre, e.Trousseau, T0));
            Assert.Equal("cle-inconnue", ex.Motif);
            Assert.False(File.Exists(Path.Combine(e.Depot, Depot.Paquets)));
        }

        [Fact]
        public void Un_paquet_inconnu_ou_un_fichier_au_nom_piege_ne_publie_pas()
        {
            using var e = new EssaiPublication();
            Assert.Equal("paquet-inconnu", Assert.Throws<PublicationException>(() =>
                e.Publier(T0, new PaquetAPublier("triche", "1", e.Source("x", ("a.dll", EssaiPublication.Texte("x")))))).Motif);
            var refus = Assert.Throws<RefusAnonymat>(() => e.Publier(T0, new PaquetAPublier("mod", "1", e.Source("mod", ("Mods/aux.dll", EssaiPublication.Texte("x"))))));
            Assert.Contains(refus.Rapports["mod"].Refuses, r => r.StartsWith("chemin-nom-reserve"));
            Assert.False(File.Exists(Path.Combine(e.Depot, Depot.Paquets)));
        }

        // ─── Nettoyage d'anonymat ───────────────────────────────────────────────

        public static IEnumerable<object[]> FormesDuNom() => new[]
        {
            new object[] { "utf8", Encoding.UTF8.GetBytes("auteur : " + EssaiPublication.NomPlante) },
            new object[] { "majuscules", Encoding.UTF8.GetBytes("by " + EssaiPublication.NomPlante.ToUpperInvariant()) },
            new object[] { "utf16", Encoding.Unicode.GetBytes("Company=" + EssaiPublication.NomPlante.ToLowerInvariant()) },
            new object[] { "chemin", Encoding.UTF8.GetBytes("build D:\\dossier-piege\\Mods\\x.cs") },
        };

        /// <summary>La preuve demandée : un nom interdit planté au coffre bloque la publication, rien n'est écrit.</summary>
        [Theory]
        [MemberData(nameof(FormesDuNom))]
        public void Un_nom_interdit_plante_bloque_la_publication(string forme, byte[] contenu)
        {
            using var e = new EssaiPublication();
            string mod = e.Source("mod", ("Mods/AstresangFix.dll", contenu), ("propre.txt", EssaiPublication.Texte("rien")));
            var refus = Assert.Throws<RefusAnonymat>(() => e.Publier(T0, new PaquetAPublier("mod", "1", mod)));
            Trace t = Assert.Single(refus.Rapports["mod"].Traces);
            Assert.Equal("Mods/AstresangFix.dll", t.Fichier);
            Assert.Equal(forme == "chemin" ? "chemin" : "nom", t.Type);
            Assert.False(Directory.Exists(Path.Combine(e.Depot, Depot.DossierObjets)), forme);
            Assert.False(File.Exists(Path.Combine(e.Depot, Depot.Paquets)));
            Assert.DoesNotContain(EssaiPublication.NomPlante, refus.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Un_nom_interdit_dans_un_nom_de_fichier_bloque()
        {
            using var e = new EssaiPublication();
            string mod = e.Source("mod", ($"Mods/{EssaiPublication.NomPlante}-outil.dll", EssaiPublication.Texte("x")));
            var refus = Assert.Throws<RefusAnonymat>(() => e.Publier(T0, new PaquetAPublier("mod", "1", mod)));
            Assert.Contains(refus.Rapports["mod"].Traces, t => t.Ou == "nom-de-fichier");
        }

        [Fact]
        public void Le_nom_d_utilisateur_et_son_dossier_bloquent_aussi()
        {
            using var e = new EssaiPublication();
            string profil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string mod = e.Source("mod",
                ("a.txt", EssaiPublication.Texte("compilé par " + Environment.UserName)),
                ("b.txt", Encoding.Unicode.GetBytes(profil + "\\source\\x.cs")));
            var refus = Assert.Throws<RefusAnonymat>(() => e.Publier(T0, new PaquetAPublier("mod", "1", mod)));
            Assert.Contains(refus.Rapports["mod"].Traces, t => t.Fichier == "a.txt");
            Assert.Contains(refus.Rapports["mod"].Traces, t => t.Fichier == "b.txt");
        }

        [Fact]
        public void Sans_noms_au_coffre_pas_de_publication()
        {
            using var e = new EssaiPublication(planterNom: false);
            var ex = Assert.Throws<PublicationException>(() => e.Anonymat());
            Assert.Equal("noms-absents", ex.Motif);

            // Des noms, mais pas la liste des chemins interdits : refusé aussi.
            using var e2 = new EssaiPublication();
            Assert.Equal("chemins-absents", Assert.Throws<PublicationException>(() =>
                ContexteAnonymat.Charger(new FichierProtege(e2.Coffre), e2.Reglages, null)).Motif);
        }

        [Fact]
        public void Un_nom_a_cheval_sur_deux_morceaux_est_trouve()
        {
            using var e = new EssaiPublication();
            var detecteur = new Detecteur(e.Anonymat(), tailleMorceau: 4096);
            byte[] gros = new byte[4096 * 3];
            Encoding.ASCII.GetBytes(EssaiPublication.NomPlante).CopyTo(gros, 4096 - 3);
            string f = Path.Combine(e.Racine, "gros.bin");
            File.WriteAllBytes(f, gros);
            Trace t = Assert.Single(detecteur.ChercherContenu(f, "gros.bin"));
            Assert.Equal(4096 - 3, t.Position);
        }

        [Fact]
        public void Le_chemin_du_pdb_est_retire_d_une_dll()
        {
            using var e = new EssaiPublication();
            string dll = typeof(CheminSur).Assembly.Location;           // Astresang.Manifeste.dll, compilée ici
            string avant = CheminPdb(dll)!;
            Assert.True(Path.IsPathRooted(avant), avant);

            string copie = Path.Combine(e.Racine, "copie.dll");
            File.Copy(dll, copie);
            Assert.Equal("chemin-pdb", Nettoyeurs.NettoyerPe(copie, e.Reglages.Anonymat));
            Assert.Equal(Path.GetFileName(avant), CheminPdb(copie));
            Assert.Equal(-1, File.ReadAllBytes(copie).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Path.GetDirectoryName(avant)!)));
            Assert.Equal(new FileInfo(dll).Length, new FileInfo(copie).Length);
            Assert.Null(Nettoyeurs.NettoyerPe(copie, e.Reglages.Anonymat));   // deuxième passage : rien à faire

            // Publiée avec un chemin interdit qui vise le dossier de compilation : propre une fois nettoyée.
            File.WriteAllText(e.FichierChemins, "{ \"chemins_interdits\": [" + System.Text.Json.JsonSerializer.Serialize(Path.GetDirectoryName(avant)) + "] }");
            string mod = e.Source("mod", ("Mods/Astresang.Manifeste.dll", File.ReadAllBytes(dll)));
            var res = e.Publier(T0, new PaquetAPublier("mod", "1", mod));
            Assert.Contains(res.Rapports["mod"].Retouches, r => r.Quoi == "chemin-pdb");
        }

        private static string? CheminPdb(string dll)
        {
            using var pe = new PEReader(File.OpenRead(dll));
            foreach (DebugDirectoryEntry d in pe.ReadDebugDirectory())
                if (d.Type == DebugDirectoryEntryType.CodeView) return pe.ReadCodeViewDebugDirectoryData(d).Path;
            return null;
        }

        [Fact]
        public void Le_nom_cache_dans_une_image_est_retire_avant_le_controle()
        {
            using var e = new EssaiPublication();
            byte[] png = Png(("tEXt", Encoding.ASCII.GetBytes("Author\0" + EssaiPublication.NomPlante)));
            byte[] jpeg = Jpeg(0xFE, Encoding.ASCII.GetBytes("photo de " + EssaiPublication.NomPlante));
            string mod = e.Source("mod", ("img/a.png", png), ("img/b.jpg", jpeg));
            var res = e.Publier(T0, new PaquetAPublier("mod", "1", mod));
            Assert.Equal(2, res.Rapports["mod"].Retouches.Count);

            ListeFichiers liste = e.Lecteur().LireListe(res.Liste.Paquets[0], e.Lire(res.Liste.Paquets[0].Liste));
            byte[] pngPublie = e.Lire(Depot.CheminObjet(liste.Fichiers.Single(f => f.Chemin == "img/a.png").Empreinte));
            Assert.Equal(-1, pngPublie.AsSpan().IndexOf(Encoding.ASCII.GetBytes(EssaiPublication.NomPlante)));
            Assert.Equal(Png(), pngPublie);   // l'image elle-même est intacte
        }

        /// <summary>Un PNG minimal (1×1) avec des morceaux en plus avant IDAT.</summary>
        private static byte[] Png(params (string Type, byte[] Donnees)[] extra)
        {
            using var m = new MemoryStream();
            m.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            void Morceau(string type, byte[] d)
            {
                Span<byte> l = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(l, (uint)d.Length);
                m.Write(l);
                byte[] td = Encoding.ASCII.GetBytes(type).Concat(d).ToArray();
                m.Write(td);
                BinaryPrimitives.WriteUInt32BigEndian(l, Crc32(td));
                m.Write(l);
            }
            Morceau("IHDR", new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0 });
            foreach (var (t, d) in extra) Morceau(t, d);
            Morceau("IDAT", new byte[] { 0x78, 0x9C, 0x63, 0x60, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01 });
            Morceau("IEND", Array.Empty<byte>());
            return m.ToArray();
        }

        private static uint Crc32(byte[] octets)
        {
            uint c = 0xFFFFFFFF;
            foreach (byte b in octets)
            {
                c ^= b;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return c ^ 0xFFFFFFFF;
        }

        private static byte[] Jpeg(byte marque, byte[] donnees)
        {
            var o = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
            o.AddRange(Encoding.ASCII.GetBytes("JFIF\0")); o.AddRange(new byte[] { 1, 1, 0, 0, 1, 0, 1, 0, 0 });
            o.AddRange(new byte[] { 0xFF, marque, (byte)((donnees.Length + 2) >> 8), (byte)(donnees.Length + 2) });
            o.AddRange(donnees);
            o.AddRange(new byte[] { 0xFF, 0xDA, 0x00, 0x02, 0x11, 0x22, 0xFF, 0xD9 });
            return o.ToArray();
        }

        // ─── Servir ─────────────────────────────────────────────────────────────

        [Fact]
        public async Task Servir_donne_les_fichiers_avec_reprise_et_refuse_de_sortir_du_depot()
        {
            using var e = new EssaiPublication();
            e.Publier(T0, new PaquetAPublier("mod", "1", e.Source("mod", ("a.dll", EssaiPublication.Texte("0123456789")))));
            File.WriteAllText(Path.Combine(e.Racine, "secret.txt"), "hors du dépôt");
            using var serveur = new ServeurDepot(e.Depot, 0);
            serveur.Demarrer();
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{serveur.Port}/") };

            Assert.Equal(e.Lire(Depot.Paquets), await http.GetByteArrayAsync(Depot.Paquets));

            string objet = Depot.CheminObjet(Empreinte.DeOctets(EssaiPublication.Texte("0123456789")));
            var demande = new HttpRequestMessage(HttpMethod.Get, objet);
            demande.Headers.Range = new RangeHeaderValue(4, null);
            using HttpResponseMessage partiel = await http.SendAsync(demande);
            Assert.Equal(System.Net.HttpStatusCode.PartialContent, partiel.StatusCode);
            Assert.Equal("456789", await partiel.Content.ReadAsStringAsync());

            using var tcp = new System.Net.Sockets.TcpClient();
            await tcp.ConnectAsync(System.Net.IPAddress.Loopback, serveur.Port);
            var flux = tcp.GetStream();
            await flux.WriteAsync(Encoding.ASCII.GetBytes("GET /../secret.txt HTTP/1.1\r\nHost: x\r\n\r\n"));
            string reponse = await new StreamReader(flux).ReadToEndAsync();
            Assert.StartsWith("HTTP/1.1 400", reponse);
            Assert.DoesNotContain("hors du", reponse);

            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync("rien.json")).StatusCode);
        }

        [Fact]
        public void Les_plages_de_reprise()
        {
            Assert.True(ServeurDepot.LirePlage("bytes=0-", 10, out long d, out long f)); Assert.Equal((0L, 9L), (d, f));
            Assert.True(ServeurDepot.LirePlage("bytes=2-4", 10, out d, out f)); Assert.Equal((2L, 4L), (d, f));
            Assert.True(ServeurDepot.LirePlage("bytes=-3", 10, out d, out f)); Assert.Equal((7L, 9L), (d, f));
            Assert.True(ServeurDepot.LirePlage("bytes=5-99", 10, out d, out f)); Assert.Equal((5L, 9L), (d, f));
            Assert.False(ServeurDepot.LirePlage("bytes=10-", 10, out _, out _));
            Assert.False(ServeurDepot.LirePlage("bytes=4-2", 10, out _, out _));
            Assert.False(ServeurDepot.LirePlage("bytes=0-1,3-4", 10, out _, out _));
        }
    }
}

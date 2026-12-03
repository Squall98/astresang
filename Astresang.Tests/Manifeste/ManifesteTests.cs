using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Astresang.Manifeste;
using Xunit;

namespace Astresang.Tests.Manifeste
{
    /// <summary>DL-03 : signature (deux clés), anti-rejeu, chemins piégés, plan d'installation.</summary>
    public class ManifesteTests
    {
        private static readonly byte[] Donnees = Encoding.UTF8.GetBytes("{\"serie\":1}");

        // ─── Signature ─────────────────────────────────────────────────────────

        [Fact]
        public void Une_signature_de_la_cle_principale_ou_de_secours_est_acceptee()
        {
            using var e = new EssaiPublication(planterNom: false);
            Assert.Equal("principale", e.Trousseau.Verifier(Donnees, e.Principale.SignerEnOctets(Donnees))?.Role);
            Assert.Equal("secours", e.Trousseau.Verifier(Donnees, e.Secours.SignerEnOctets(Donnees))?.Role);
        }

        [Fact]
        public void Un_octet_change_casse_la_signature()
        {
            using var e = new EssaiPublication(planterNom: false);
            byte[] sig = e.Principale.SignerEnOctets(Donnees);
            byte[] modifie = (byte[])Donnees.Clone();
            modifie[^2] ^= 1;
            Assert.Null(e.Trousseau.Verifier(modifie, sig));
            Assert.Throws<ManifesteException>(() => e.Trousseau.Exiger(modifie, sig, "x"));
        }

        [Fact]
        public void Une_cle_hors_du_trousseau_est_refusee_meme_si_elle_se_dit_connue()
        {
            using var e = new EssaiPublication(planterNom: false);
            var (pem, _) = Signatures.FabriquerPaire(EssaiPublication.MotDePasse, "pirate", 1000);
            using var pirate = Signataire.Ouvrir(pem, EssaiPublication.MotDePasse);
            Assert.Null(e.Trousseau.Verifier(Donnees, pirate.SignerEnOctets(Donnees)));

            // Il recopie l'identifiant de la vraie clé dans son .sig : la vérification échoue quand même.
            FichierSignature sig = pirate.Signer(Donnees);
            var deguise = sig with { Signatures = new List<SignatureCle> { new() { Cle = e.Principale.Id, Valeur = sig.Signatures[0].Valeur } } };
            Assert.Null(e.Trousseau.Verifier(Donnees, Json.Ecrire(deguise)));
        }

        [Fact]
        public void Mauvais_mot_de_passe_ou_trousseau_truque_refuses()
        {
            var (pem, pub) = Signatures.FabriquerPaire(EssaiPublication.MotDePasse, "principale", 1000);
            var ex = Assert.Throws<ManifesteException>(() => Signataire.Ouvrir(pem, "pas-le-bon-mot-de-passe"));
            Assert.Equal(Motifs.Cle, ex.Motif);
            Assert.DoesNotContain(EssaiPublication.MotDePasse, pem);   // la clé est chiffrée, pas en clair

            // Une clé publique dont l'identifiant ne correspond pas à son contenu : refusée au chargement.
            var faux = pub with { Id = "0000000000000000" };
            Assert.Equal(Motifs.Cle, Assert.Throws<ManifesteException>(() => new Trousseau(new[] { faux })).Motif);
        }

        [Fact]
        public void Une_cle_d_une_autre_courbe_est_refusee()
        {
            using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            string pem = p384.ExportEncryptedPkcs8PrivateKeyPem(EssaiPublication.MotDePasse,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
            Assert.Equal(Motifs.Cle, Assert.Throws<ManifesteException>(() => Signataire.Ouvrir(pem, EssaiPublication.MotDePasse)).Motif);
        }

        // ─── Anti-rejeu ────────────────────────────────────────────────────────

        private static readonly DateTimeOffset T0 = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

        [Fact]
        public void Anti_rejeu_serie_et_date()
        {
            var dernier = new EtatAccepte(5, T0);
            TimeSpan marge = TimeSpan.FromMinutes(10);
            Assert.Null(AntiRejeu.Controler(new ListePaquets { Serie = 5, FabriqueLe = T0 }, dernier, T0, marge));            // la même, relue
            Assert.Null(AntiRejeu.Controler(new ListePaquets { Serie = 6, FabriqueLe = T0.AddHours(1) }, dernier, T0.AddHours(2), marge));
            Assert.Equal(Motifs.Rejeu, AntiRejeu.Controler(new ListePaquets { Serie = 4, FabriqueLe = T0.AddHours(1) }, dernier, T0.AddHours(2), marge));
            Assert.Equal(Motifs.Rejeu, AntiRejeu.Controler(new ListePaquets { Serie = 6, FabriqueLe = T0.AddHours(-1) }, dernier, T0, marge));
            Assert.Equal(Motifs.Rejeu, AntiRejeu.Controler(new ListePaquets { Serie = 5, FabriqueLe = T0.AddSeconds(1) }, dernier, T0.AddHours(1), marge));
            Assert.Equal(Motifs.DateFuture, AntiRejeu.Controler(new ListePaquets { Serie = 6, FabriqueLe = T0.AddHours(1) }, dernier, T0, marge));
            Assert.Null(AntiRejeu.Controler(new ListePaquets { Serie = 1, FabriqueLe = T0 }, null, T0, marge));
        }

        [Fact]
        public void L_etat_accepte_se_garde_sur_le_disque()
        {
            string f = Path.Combine(Path.GetTempPath(), "astresang-etat-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Assert.Null(AntiRejeu.Charger(f));
                AntiRejeu.Sauver(f, new EtatAccepte(7, T0));
                Assert.Equal(new EtatAccepte(7, T0), AntiRejeu.Charger(f));
            }
            finally { File.Delete(f); }
        }

        // ─── Chemins piégés ────────────────────────────────────────────────────

        [Theory]
        [InlineData("../evil.dll")]
        [InlineData("Mods/../../evil.dll")]
        [InlineData("/etc/passwd")]
        [InlineData("C:/Windows/evil.dll")]
        [InlineData("C:evil.dll")]
        [InlineData("Mods\\evil.dll")]
        [InlineData("\\\\serveur\\partage\\evil.dll")]
        [InlineData("Mods/./evil.dll")]
        [InlineData("Mods//evil.dll")]
        [InlineData("Mods/")]
        [InlineData("")]
        [InlineData("jeu.exe:flux")]
        [InlineData("CON")]
        [InlineData("Mods/aux.txt")]
        [InlineData("nul.dll")]
        [InlineData("COM1.log")]
        [InlineData("fin.")]
        [InlineData("fin ")]
        [InlineData("a\u0001b")]
        [InlineData("a*b")]
        public void Les_chemins_pieges_sont_refuses(string chemin)
        {
            Assert.False(CheminSur.EstValide(chemin, out string raison));
            Assert.NotEmpty(raison);
            Assert.Throws<ManifesteException>(() => CheminSur.Resoudre(Path.GetTempPath(), chemin));
        }

        [Theory]
        [InlineData("Dofus.exe")]
        [InlineData("Mods/AstresangFix.dll")]
        [InlineData("Dofus_Data/StreamingAssets/Content/data.bundle")]
        [InlineData("UserData/Loader.cfg")]
        [InlineData("console.log.txt")]
        public void Les_chemins_normaux_passent(string chemin)
        {
            Assert.True(CheminSur.EstValide(chemin, out _));
            string complet = CheminSur.Resoudre(Path.GetTempPath(), chemin);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), complet, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Un_chemin_trop_long_est_refuse()
        {
            Assert.False(CheminSur.EstValide(new string('a', 241), out string raison));
            Assert.Equal("trop-long", raison);
        }

        /// <summary>Une jonction posée dans l'installation (vers un autre dossier) : rien ne s'écrit à travers.</summary>
        [Fact]
        public void Une_jonction_dans_l_installation_est_refusee()
        {
            string racine = Path.Combine(Path.GetTempPath(), "astresang-jonction-" + Guid.NewGuid().ToString("N"));
            string ailleurs = racine + "-ailleurs";
            Directory.CreateDirectory(racine);
            Directory.CreateDirectory(ailleurs);
            try
            {
                Assert.True(Jonction(Path.Combine(racine, "Mods"), ailleurs), "la jonction d'essai n'a pas pu être créée");
                var ex = Assert.Throws<ManifesteException>(() => CheminSur.Resoudre(racine, "Mods/evil.dll"));
                Assert.Equal(Motifs.Lien, ex.Motif);

                var liste = new ListeFichiers
                {
                    Paquet = "mod", Version = "1",
                    Fichiers = { new EntreeFichier { Chemin = "Mods/evil.dll", Taille = 1, Empreinte = Empreinte.DeOctets(new byte[1]) } },
                };
                Assert.Equal(Motifs.Lien, Assert.Throws<ManifesteException>(() => PlanInstallation.Calculer(racine, liste)).Motif);
                Assert.Empty(Directory.GetFiles(ailleurs));
            }
            finally
            {
                Directory.Delete(Path.Combine(racine, "Mods"));   // retire la jonction, pas sa cible
                Directory.Delete(racine, true);
                Directory.Delete(ailleurs, true);
            }
        }

        internal static bool Jonction(string lien, string cible)
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{lien}\" \"{cible}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            p.WaitForExit(10_000);
            return Directory.Exists(lien);
        }

        // ─── Listes et plan d'installation ─────────────────────────────────────

        [Fact]
        public void Une_liste_signee_mais_piegee_est_refusee()
        {
            var liste = new ListeFichiers
            {
                Paquet = "mod", Version = "1",
                Fichiers = { new EntreeFichier { Chemin = "../../Windows/evil.dll", Taille = 1, Empreinte = new string('a', 64) } },
            };
            byte[] octets = Json.Ecrire(liste);
            var entree = new EntreePaquet { Nom = "mod", Version = "1", Empreinte = Empreinte.DeOctets(octets) };
            entree = entree with { Liste = Depot.CheminListe(entree.Empreinte) };
            using var e = new EssaiPublication(planterNom: false);
            var ex = Assert.Throws<ManifesteException>(() => e.Lecteur().LireListe(entree, octets, e.Principale.SignerEnOctets(octets)));
            Assert.Equal(Motifs.Chemin, ex.Motif);
        }

        [Fact]
        public void Doublons_sans_casse_et_fichier_sur_dossier_refuses()
        {
            string h = new('b', 64);
            var deux = new ListeFichiers { Fichiers = { new() { Chemin = "Mods/A.dll", Empreinte = h }, new() { Chemin = "mods/a.DLL", Empreinte = h } } };
            Assert.Equal(Motifs.Doublon, Assert.Throws<ManifesteException>(() => LecteurManifeste.Valider(deux)).Motif);
            var dossier = new ListeFichiers { Fichiers = { new() { Chemin = "Mods", Empreinte = h }, new() { Chemin = "Mods/a.dll", Empreinte = h } } };
            Assert.Equal(Motifs.Doublon, Assert.Throws<ManifesteException>(() => LecteurManifeste.Valider(dossier)).Motif);
            var suppr = new ListeFichiers { Fichiers = { new() { Chemin = "a.dll", Empreinte = h } }, Supprimes = { "A.DLL" } };
            Assert.Equal(Motifs.Doublon, Assert.Throws<ManifesteException>(() => LecteurManifeste.Valider(suppr)).Motif);
        }

        [Fact]
        public void Le_plan_ne_supprime_que_les_fichiers_listes()
        {
            string racine = Path.Combine(Path.GetTempPath(), "astresang-plan-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(racine, "Mods"));
            Directory.CreateDirectory(Path.Combine(racine, "UserData"));
            try
            {
                byte[] bon = Encoding.UTF8.GetBytes("mod v2");
                File.WriteAllBytes(Path.Combine(racine, "Mods", "Bon.dll"), bon);
                File.WriteAllBytes(Path.Combine(racine, "Mods", "Change.dll"), Encoding.UTF8.GetBytes("ancien"));
                File.WriteAllBytes(Path.Combine(racine, "Mods", "Vieux.dll"), Encoding.UTF8.GetBytes("v1"));
                File.WriteAllBytes(Path.Combine(racine, "UserData", "capture.png"), Encoding.UTF8.GetBytes("au joueur"));

                byte[] change = Encoding.UTF8.GetBytes("nouveau!");
                var liste = new ListeFichiers
                {
                    Paquet = "mod", Version = "2",
                    Fichiers =
                    {
                        new() { Chemin = "Mods/Bon.dll", Taille = bon.Length, Empreinte = Empreinte.DeOctets(bon) },
                        new() { Chemin = "Mods/Change.dll", Taille = change.Length, Empreinte = Empreinte.DeOctets(change) },
                        new() { Chemin = "Mods/Neuf.dll", Taille = 3, Empreinte = Empreinte.DeOctets(new byte[3]) },
                    },
                    Supprimes = { "Mods/Vieux.dll", "Mods/DejaParti.dll" },
                };
                PlanInstallation plan = PlanInstallation.Calculer(racine, liste);
                Assert.Equal(new[] { "Mods/Bon.dll" }, plan.Gardes.Select(f => f.Chemin));
                Assert.Equal(new[] { "Mods/Change.dll", "Mods/Neuf.dll" }, plan.ATelecharger.Select(f => f.Chemin));
                Assert.Equal(new[] { Path.Combine(racine, "Mods", "Vieux.dll") }, plan.ASupprimer);
                Assert.DoesNotContain(plan.ASupprimer, s => s.Contains("UserData"));
                Assert.Equal(change.Length + 3, plan.OctetsATelecharger);
            }
            finally { Directory.Delete(racine, true); }
        }
    }
}

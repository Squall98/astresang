using System.Text;
using Astresang.Manifeste;
using Astresang.Publication;
using Astresang.Server.Securite;

namespace Astresang.Tests.Manifeste
{
    /// <summary>
    /// Un banc d'essai jetable (DL-03) : dossier temporaire, deux clés d'essai (principale, secours) faites
    /// pour le test et oubliées après, un coffre d'essai (dossier) avec un nom interdit planté, une liste de
    /// chemins interdits d'essai. Aucune vraie clé, aucun vrai nom.
    /// </summary>
    internal sealed class EssaiPublication : IDisposable
    {
        /// <summary>Le nom planté au coffre d'essai (inventé, il n'appartient à personne).</summary>
        public const string NomPlante = "Zorbulax";
        public const string CheminPlante = "\\dossier-piege\\";
        public const string MotDePasse = "mot-de-passe-d-essai-jetable";

        public string Racine { get; }
        public string Depot => Path.Combine(Racine, "depot");
        public string Coffre => Path.Combine(Racine, "coffre");
        public string FichierChemins => Path.Combine(Racine, "chemins.json");
        public Signataire Principale { get; }
        public Signataire Secours { get; }
        public ClePublique PubliquePrincipale { get; }
        public ClePublique PubliqueSecours { get; }
        public Trousseau Trousseau { get; }
        public ReglagesPublication Reglages { get; }

        public EssaiPublication(bool planterNom = true)
        {
            Racine = Path.Combine(Path.GetTempPath(), "astresang-dl03-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Racine);

            // Peu d'itérations : seulement pour que les tests aillent vite (la vraie clé en prend 600 000).
            var (pem1, pub1) = Signatures.FabriquerPaire(MotDePasse, "principale", 1000);
            var (pem2, pub2) = Signatures.FabriquerPaire(MotDePasse, "secours", 1000);
            Principale = Signataire.Ouvrir(pem1, MotDePasse);
            Secours = Signataire.Ouvrir(pem2, MotDePasse);
            PubliquePrincipale = pub1;
            PubliqueSecours = pub2;
            Trousseau = new Trousseau(new[] { pub1, pub2 });
            Reglages = new ReglagesPublication();

            if (planterNom)
                new FichierProtege(Coffre).Ecrire(Reglages.Coffre.SecretNoms,
                    "# coffre d'essai\nb64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(NomPlante)) + "\n");
            File.WriteAllText(FichierChemins, "{ \"chemins_interdits\": [\"\\\\dossier-piege\\\\\"] }");
        }

        public ContexteAnonymat Anonymat()
            => ContexteAnonymat.Charger(new FichierProtege(Coffre), Reglages, FichierChemins);

        /// <summary>Un dossier source de paquet, avec les fichiers donnés (chemin relatif → contenu).</summary>
        public string Source(string nom, params (string Chemin, byte[] Contenu)[] fichiers)
        {
            string d = Path.Combine(Racine, "sources", nom + "-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(d);
            foreach (var (chemin, contenu) in fichiers)
            {
                string f = Path.Combine(d, chemin.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllBytes(f, contenu);
            }
            return d;
        }

        public static byte[] Texte(string s) => Encoding.UTF8.GetBytes(s);

        public ResultatPublication Publier(DateTimeOffset quand, params PaquetAPublier[] paquets)
            => new Publieur(Reglages).Publier(Depot, paquets, Anonymat(), Principale, Trousseau, quand);

        public LecteurManifeste Lecteur() => new(Trousseau);

        public byte[] Lire(string relatif) => File.ReadAllBytes(Path.Combine(Depot, relatif.Replace('/', Path.DirectorySeparatorChar)));

        public void Dispose()
        {
            Principale.Dispose();
            Secours.Dispose();
            try { Directory.Delete(Racine, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

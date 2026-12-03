using System.Security.Cryptography;

namespace Astresang.Manifeste
{
    /// <summary>
    /// Signatures ECDSA P-256 / SHA-256 (choix DL-03 : dans .NET sans dépendance, sous Windows comme
    /// sous Linux, signatures de 64 octets). Les octets signés sont ceux du fichier, à l'octet près.
    /// </summary>
    public static class Signatures
    {
        public const string Algorithme = "ECDSA-P256-SHA256";
        private const string OidP256 = "1.2.840.10045.3.1.7";

        /// <summary>Identifiant d'une clé : 16 premiers caractères du SHA-256 de sa partie publique.</summary>
        public static string IdDe(ReadOnlySpan<byte> spki) => Empreinte.DeOctets(spki)[..16];

        internal static void ExigerP256(ECDsa cle)
        {
            ECParameters p = cle.ExportParameters(false);
            if (p.Curve.Oid?.Value != OidP256 && p.Curve.Oid?.FriendlyName is not ("nistP256" or "ECDSA_P256"))
                throw new ManifesteException(Motifs.Cle, "courbe");
        }

        /// <summary>
        /// Fabrique une paire neuve : la partie privée chiffrée par le mot de passe (PKCS#8, AES-256,
        /// PBKDF2-SHA256), la partie publique à donner au launcher. Le mot de passe n'est gardé nulle part.
        /// </summary>
        public static (string PemChiffre, ClePublique Publique) FabriquerPaire(ReadOnlySpan<char> motDePasse, string role, int iterations)
        {
            using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, iterations);
            string pem = cle.ExportEncryptedPkcs8PrivateKeyPem(motDePasse, pbe);
            byte[] spki = cle.ExportSubjectPublicKeyInfo();
            return (pem, new ClePublique { Id = IdDe(spki), Role = role, Publique = Convert.ToBase64String(spki) });
        }
    }

    /// <summary>La clé privée ouverte avec son mot de passe, le temps d'une publication.</summary>
    public sealed class Signataire : IDisposable
    {
        private readonly ECDsa _cle;
        public string Id { get; }

        private Signataire(ECDsa cle)
        {
            _cle = cle;
            Id = Signatures.IdDe(cle.ExportSubjectPublicKeyInfo());
        }

        /// <summary>Ouvre une clé chiffrée. Mauvais mot de passe ou autre courbe : <see cref="Motifs.Cle"/>.</summary>
        public static Signataire Ouvrir(string pemChiffre, ReadOnlySpan<char> motDePasse)
        {
            var cle = ECDsa.Create();
            try
            {
                cle.ImportFromEncryptedPem(pemChiffre, motDePasse);
                Signatures.ExigerP256(cle);
                return new Signataire(cle);
            }
            catch (CryptographicException)
            {
                cle.Dispose();
                throw new ManifesteException(Motifs.Cle, "ouverture");
            }
            catch
            {
                cle.Dispose();
                throw;
            }
        }

        /// <summary>La signature d'un fichier, prête à écrire en <c>.sig</c>.</summary>
        public FichierSignature Signer(ReadOnlySpan<byte> donnees)
        {
            byte[] sig = _cle.SignData(donnees, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new FichierSignature { Signatures = { new SignatureCle { Cle = Id, Valeur = Convert.ToBase64String(sig) } } };
        }

        public byte[] SignerEnOctets(ReadOnlySpan<byte> donnees) => Json.Ecrire(Signer(donnees));

        public void Dispose() => _cle.Dispose();
    }

    /// <summary>
    /// Les clés de confiance (principale et secours) [S8.3]. Une signature vaut si l'une d'elles la
    /// vérifie ; une clé dont l'identifiant ne correspond pas à sa partie publique est refusée au chargement.
    /// </summary>
    public sealed class Trousseau
    {
        private readonly Dictionary<string, (ClePublique Info, byte[] Spki)> _cles = new(StringComparer.Ordinal);

        public IReadOnlyCollection<ClePublique> Cles => _cles.Values.Select(v => v.Info).ToList();

        public Trousseau(IEnumerable<ClePublique> cles)
        {
            foreach (ClePublique c in cles)
            {
                byte[] spki;
                try { spki = Convert.FromBase64String(c.Publique); }
                catch (FormatException) { throw new ManifesteException(Motifs.Cle, c.Id); }
                if (Signatures.IdDe(spki) != c.Id) throw new ManifesteException(Motifs.Cle, "id : " + c.Id);
                using (var ec = ECDsa.Create())
                {
                    try { ec.ImportSubjectPublicKeyInfo(spki, out _); }
                    catch (CryptographicException) { throw new ManifesteException(Motifs.Cle, c.Id); }
                    Signatures.ExigerP256(ec);
                }
                _cles[c.Id] = (c, spki);
            }
            if (_cles.Count == 0) throw new ManifesteException(Motifs.Cle, "vide");
        }

        public static Trousseau Charger(ReadOnlySpan<byte> json) => new(Json.Lire<FichierTrousseau>(json).Cles);

        public static Trousseau ChargerFichier(string chemin) => Charger(File.ReadAllBytes(chemin));

        /// <summary>La clé qui a signé, ou null si aucune clé de confiance ne vérifie la signature.</summary>
        public ClePublique? Verifier(ReadOnlySpan<byte> donnees, ReadOnlySpan<byte> fichierSig)
        {
            FichierSignature sig;
            try { sig = Json.Lire<FichierSignature>(fichierSig); }
            catch (ManifesteException) { return null; }
            if (sig.Algorithme != Signatures.Algorithme) return null;

            foreach (SignatureCle s in sig.Signatures)
            {
                if (!_cles.TryGetValue(s.Cle, out var cle)) continue;
                byte[] valeur;
                try { valeur = Convert.FromBase64String(s.Valeur); }
                catch (FormatException) { continue; }
                using var ec = ECDsa.Create();
                ec.ImportSubjectPublicKeyInfo(cle.Spki, out _);
                if (ec.VerifyData(donnees, valeur, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    return cle.Info;
            }
            return null;
        }

        public ClePublique Exiger(ReadOnlySpan<byte> donnees, ReadOnlySpan<byte> fichierSig, string quoi)
            => Verifier(donnees, fichierSig) ?? throw new ManifesteException(Motifs.Signature, quoi);

        public bool Connait(string id) => _cles.ContainsKey(id);
    }
}

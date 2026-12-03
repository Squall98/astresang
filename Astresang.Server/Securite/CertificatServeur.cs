using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Astresang.Launcher;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Securite
{
    /// <summary>
    /// Le certificat du serveur, le même pour le terminal TLS et pour le chat (étape D1a-28, S9.15).
    /// </summary>
    /// <remarks>
    /// Sur le Legion : un certificat local, refait à chaque démarrage à partir d'une clé gardée dans
    /// les secrets (coffre Windows, fichier protégé sur le VPS, RF.18). C'est la clé qui compte : le
    /// launcher et le mod n'acceptent que son empreinte (<see cref="LienTls"/>), le certificat autour
    /// peut changer sans rien casser. Avant, le chat fabriquait une clé neuve à chaque démarrage :
    /// impossible à vérifier.
    ///
    /// À la mise en ligne : un vrai certificat gratuit, deux fichiers PEM donnés par les réglages
    /// <c>tls.certificat_pem</c> et <c>tls.cle_pem</c> (à renouveler en gardant la même clé).
    ///
    /// ECDSA P-256 et pas RSA : sa clé tient dans une entrée du coffre Windows (2 560 octets au plus,
    /// une clé RSA 2048 en base 64 et en UTF-16 n'y tient pas).
    /// </remarks>
    public static class CertificatServeur
    {
        /// <summary>L'entrée de la clé dans les secrets ; le numéro permet d'en préparer une autre.</summary>
        public const string NomDuSecret = "tls-cle-1";

        private static readonly object Verrou = new();
        private static X509Certificate2? _actuel;

        /// <summary>Le certificat de ce serveur, chargé à la première demande.</summary>
        public static X509Certificate2 Actuel
        {
            get
            {
                lock (Verrou) return _actuel ??= Charger();
            }
        }

        /// <summary>Pour les tests : oublie le certificat chargé.</summary>
        internal static void Oublier()
        {
            lock (Verrou)
            {
                _actuel?.Dispose();
                _actuel = null;
            }
        }

        private static X509Certificate2 Charger()
        {
            string fichierCertificat = ReglagesServeur.Valeur(ReglagesTls.CertificatPem).Trim();
            string fichierCle = ReglagesServeur.Valeur(ReglagesTls.ClePem).Trim();

            X509Certificate2 certificat;
            if (fichierCertificat.Length > 0 || fichierCle.Length > 0)
            {
                certificat = DepuisPem(fichierCertificat, fichierCle);
                Console.WriteLine($"[TLS] Certificat lu dans {fichierCertificat}.");
            }
            else
            {
                bool developpement = ReglagesServeur.Actuel.Profil == Profil.Developpement;
                string cle = Secrets.LireOuCreer(NomDuSecret, developpement, out bool cree, NouvelleCle);
                certificat = DepuisCle(cle);
                Console.WriteLine(cree
                    ? $"[TLS] Clé du certificat local créée dans {Secrets.Source.Nom}."
                    : $"[TLS] Clé du certificat local lue dans {Secrets.Source.Nom}.");
            }

            string empreinte = LienTls.EmpreinteDe(certificat);
            LienTls.EcrireEmpreinte(empreinte);
            Console.WriteLine($"[TLS] Empreinte de la clé publique : {empreinte}");
            return certificat;
        }

        /// <summary>Une clé ECDSA P-256 neuve (PKCS#8 en base 64).</summary>
        internal static string NouvelleCle()
        {
            using ECDsa cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return Convert.ToBase64String(cle.ExportPkcs8PrivateKey());
        }

        /// <summary>Le certificat local : auto-signé, autour de cette clé.</summary>
        internal static X509Certificate2 DepuisCle(string clePkcs8Base64)
        {
            using ECDsa cle = ECDsa.Create();
            cle.ImportPkcs8PrivateKey(Convert.FromBase64String(clePkcs8Base64), out _);

            var demande = new CertificateRequest("CN=127.0.0.1", cle, HashAlgorithmName.SHA256);
            var noms = new SubjectAlternativeNameBuilder();
            noms.AddIpAddress(IPAddress.Loopback);
            noms.AddDnsName("localhost");
            demande.CertificateExtensions.Add(noms.Build());
            demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
            demande.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

            using X509Certificate2 fait = demande.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            return Utilisable(fait);
        }

        /// <summary>Le vrai certificat : ses deux fichiers PEM, tous les deux obligatoires.</summary>
        internal static X509Certificate2 DepuisPem(string fichierCertificat, string fichierCle)
        {
            if (fichierCertificat.Length == 0 || fichierCle.Length == 0)
                throw new InvalidOperationException(
                    $"« {ReglagesTls.CertificatPem} » et « {ReglagesTls.ClePem} » vont ensemble : il manque l'un des deux.");
            if (!File.Exists(fichierCertificat)) throw new FileNotFoundException("Certificat introuvable.", fichierCertificat);
            if (!File.Exists(fichierCle)) throw new FileNotFoundException("Clé du certificat introuvable.", fichierCle);

            using X509Certificate2 lu = X509Certificate2.CreateFromPemFile(fichierCertificat, fichierCle);
            return Utilisable(lu);
        }

        // Sous Windows, le TLS du système ne sait pas se servir d'une clé restée en mémoire : le
        // passage par un PFX la range le temps que l'objet vit.
        private static X509Certificate2 Utilisable(X509Certificate2 certificat)
            => X509CertificateLoader.LoadPkcs12(certificat.Export(X509ContentType.Pfx), "", X509KeyStorageFlags.UserKeySet);
    }

    /// <summary>Au démarrage, avant l'ouverture du réseau : la clé doit être là (production) ou se créer (développement).</summary>
    internal sealed class ModuleCertificatServeur : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("CertificatServeur", "le certificat du terminal TLS et du chat", () => _ = CertificatServeur.Actuel)
            {
                Essentiel = true,
                Apres = new[] { "Secrets" },
            };
        }
    }
}

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : le jeu ne fait plus confiance à n'importe quel certificat pour le chat.
    /// </summary>
    /// <remarks>
    /// Étape D1a-28 (S9.15). Le chat est le seul lien TLS du jeu (Zéro Ankama : plus rien d'autre ne
    /// sort). Le mod acceptait tout certificat ; il n'accepte plus que la clé publique du serveur,
    /// dont le launcher lui passe l'empreinte (SHA-256 du SubjectPublicKeyInfo, base 64) dans
    /// ASTRESANG_TLS_PIN, plusieurs séparées par des virgules, comme le relais du launcher. Sans
    /// empreinte (jeu lancé sans le launcher), rien n'est accepté : le chat ne se connecte pas et le
    /// reste du jeu continue.
    ///
    /// Le nom et l'autorité du certificat ne comptent pas, c'est voulu : avec le relais, le jeu croit
    /// parler à 127.0.0.1, et le certificat local n'a pas d'autorité. C'est la clé qui fait foi.
    ///
    /// Journal : « [Astresang] Certificat : … », une ligne par décision.
    /// </remarks>
    internal static class CertificatChat
    {
        private static string[] _empreintes = Array.Empty<string>();

        public static void Charger(MelonLogger.Instance log)
        {
            _empreintes = (Environment.GetEnvironmentVariable("ASTRESANG_TLS_PIN") ?? "")
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            log.Msg(_empreintes.Length == 0
                ? "Certificat : aucune empreinte reçue du launcher, tout lien TLS sera refusé."
                : $"Certificat : {_empreintes.Length} empreinte(s) de clé acceptée(s).");
        }

        /// <summary>Le certificat que le client reçoit (objet du jeu, IL2CPP).</summary>
        internal static bool Accepte(Il2CppSystem.Security.Cryptography.X509Certificates.X509Certificate certificat)
        {
            try
            {
                return certificat != null && Accepte(certificat.GetRawCertData());
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"Certificat : illisible, refusé ({ex.Message}).");
                return false;
            }
        }

        internal static bool Accepte(byte[] certificatDer)
        {
            if (certificatDer == null || certificatDer.Length == 0) return Decision(false, "vide");
            using var certificat = new X509Certificate2(certificatDer);
            byte[] empreinte = SHA256.HashData(certificat.PublicKey.ExportSubjectPublicKeyInfo());
            string vue = Convert.ToBase64String(empreinte);
            return Decision(_empreintes.Contains(vue, StringComparer.Ordinal), vue);
        }

        private static bool Decision(bool acceptee, string vue)
        {
            if (acceptee) MelonLogger.Msg("Certificat : clé du serveur reconnue.");
            else MelonLogger.Error($"Certificat : clé inconnue, connexion refusée ({vue}).");
            return acceptee;
        }
    }
}

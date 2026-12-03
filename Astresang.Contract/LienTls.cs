using System;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Astresang.Launcher
{
    /// <summary>
    /// Ce que le terminal TLS du serveur et le relais du launcher doivent savoir tous les deux
    /// (étape D1a-28, S9.15, B3).
    ///
    /// Le relais ouvre UNE liaison TLS vers UN seul port du serveur, et dit quel service il veut par
    /// ALPN, le champ standard de TLS prévu pour ça : pas de format maison à lire après la poignée
    /// de main, et un service inconnu ne passe jamais.
    ///
    /// Ce qu'on vérifie, c'est l'empreinte de la CLÉ PUBLIQUE (SHA-256 du SubjectPublicKeyInfo, en
    /// base 64) : elle survit au renouvellement d'un certificat tant que la clé reste la même,
    /// contrairement à l'empreinte du certificat lui-même. Une liste, pour pouvoir annoncer la clé de
    /// remplacement avant d'en changer. Aucune autorité n'entre en jeu : seule la liste décide.
    /// </summary>
    public static class LienTls
    {
        public const string Jeu = "jeu/1";
        public const string Chat = "chat/1";
        public const string Haapi = "haapi/1";
        public const string Zaap = "zaap/1";

        /// <summary>Le port de jeu du monde de test (D1b-04), que le relais ouvre en plus (DL-10) ; servi seulement monde de test allumé.</summary>
        public const string JeuTest = "jeu-test/1";

        /// <summary>Les protocoles acceptés : TLS 1.2 et 1.3, rien de plus ancien.</summary>
        public const System.Security.Authentication.SslProtocols Protocoles =
            System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;

        /// <summary>Le temps laissé à l'autre sens pour finir, une fois qu'un sens est fermé.</summary>
        private static readonly TimeSpan AttenteDeFermeture = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Où le serveur écrit l'empreinte de sa clé, pour le launcher de ce PC : dans le profil, à
        /// côté du secret du canal de commande. Elle n'a rien de secret.
        /// </summary>
        public static string FichierEmpreinte => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Astresang", Instancia.Actual.FicheroDelPerfil("tls.empreinte"));

        /// <summary>L'empreinte de la clé publique de ce certificat.</summary>
        public static string EmpreinteDe(X509Certificate certificat)
        {
            using var c = new X509Certificate2(certificat);
            return Convert.ToBase64String(SHA256.HashData(c.PublicKey.ExportSubjectPublicKeyInfo()));
        }

        /// <summary>« a, b ; c » : les empreintes d'une liste écrite, sans les vides.</summary>
        public static string[] LireListe(string? texte)
            => (texte ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Vrai si la clé de ce certificat est dans la liste. Pas de liste, pas de confiance.</summary>
        public static bool Accepte(X509Certificate? certificat, string[] empreintes)
        {
            if (certificat == null || empreintes.Length == 0) return false;
            try
            {
                string vue = EmpreinteDe(certificat);
                return empreintes.Any(e => string.Equals(e, vue, StringComparison.Ordinal));
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        public static void EcrireEmpreinte(string empreinte)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FichierEmpreinte)!);
                File.WriteAllText(FichierEmpreinte, empreinte);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TLS] Empreinte non écrite dans le profil : {ex.Message}");
            }
        }

        /// <summary>L'empreinte laissée par le serveur de ce PC, ou vide.</summary>
        public static string LireEmpreinte()
        {
            try
            {
                return File.Exists(FichierEmpreinte) ? File.ReadAllText(FichierEmpreinte).Trim() : "";
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        /// <summary>
        /// Fait passer les octets dans les deux sens, jusqu'à ce que les deux soient fermés. Quand un
        /// côté a fini d'écrire, l'autre le sait (fermeture TLS ou TCP en écriture seulement), sans
        /// couper ce qui revient encore ; au bout de 30 s, on rend la main quoi qu'il arrive.
        /// </summary>
        public static async Task Relier(Stream a, Stream b, CancellationToken stop)
        {
            Task versB = Sens(a, b, stop);
            Task versA = Sens(b, a, stop);
            await Task.WhenAny(versB, versA).ConfigureAwait(false);
            try
            {
                await Task.WhenAny(Task.WhenAll(versB, versA), Task.Delay(AttenteDeFermeture, stop)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }

        private static async Task Sens(Stream depuis, Stream vers, CancellationToken stop)
        {
            try
            {
                await depuis.CopyToAsync(vers, 16 * 1024, stop).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }

            try
            {
                if (vers is SslStream ssl) await ssl.ShutdownAsync().ConfigureAwait(false);
                else if (vers is NetworkStream reseau) reseau.Socket.Shutdown(SocketShutdown.Send);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Securite
{
    /// <summary>
    /// Où le serveur range ses secrets. Une seule façon de les lire, deux rangements [RF.18] :
    /// le coffre Windows sur le PC de développement, un fichier protégé sur le VPS.
    /// </summary>
    /// <remarks>
    /// Le reste du code ne sait pas lequel est derrière : il demande <see cref="Secrets.Lire"/> ou
    /// <see cref="Secrets.Exiger"/> avec un nom (<see cref="Secrets.Poivre"/>…). Un secret n'est
    /// jamais écrit dans un fichier en clair du projet, jamais dans une base, jamais dans le journal
    /// (on dit qu'il est là, jamais ce qu'il vaut) [E3, S9.17, S9.42].
    /// </remarks>
    public interface ISourceSecrets
    {
        /// <summary>Le rangement, en mots simples (dit dans le journal du démarrage).</summary>
        string Nom { get; }

        /// <summary>Le secret, ou null s'il n'existe pas. Une source illisible lève une exception.</summary>
        string? Lire(string nom);

        /// <summary>Range un secret (crée ou remplace).</summary>
        void Ecrire(string nom, string valeur);
    }

    /// <summary>
    /// Le point d'entrée : tout le serveur lit ses secrets ici, et nulle part ailleurs.
    /// </summary>
    public static class Secrets
    {
        /// <summary>
        /// Le poivre des mots de passe [A2] : une clé ajoutée à chaque mot de passe avant Argon2id,
        /// rangée hors de la base. Le numéro permet d'en changer un jour sans casser les anciens
        /// mots de passe (chacun dit avec quel poivre il a été fait).
        /// </summary>
        public const string Poivre = "poivre-1";

        /// <summary>
        /// La clé de service de l'API d'administration (DP-06) : ce que le panel et le site
        /// présentent au serveur. Seule, elle ne donne aucun droit de staff.
        /// </summary>
        public const string ApiAdmin = "api-admin";

        /// <summary>La clé des comptes (DP-07) : codes, jetons et secrets de double authentification en dépendent.</summary>
        public const string Comptes = "comptes-cle";

        /// <summary>La clé des archives de journaux (DP-09). La perdre rend ces archives illisibles.</summary>
        public const string ArchivesJournaux = "journaux-archives";

        /// <summary>Les adresses d'envoi du Discord fermé (DP-02). Jamais affichées ni journalisées.</summary>
        public const string DiscordAlertes = "discord-alertes";
        public const string DiscordChat = "discord-chat";
        public const string DiscordAnnonces = "discord-annonces";
        public const string DiscordChatPublic = "discord-chat-public";

        private static readonly object Verrou = new();
        private static ISourceSecrets? _source;
        private static readonly ConcurrentDictionary<string, string> _lus = new(StringComparer.Ordinal);

        /// <summary>Le rangement de cette machine : coffre Windows sous Windows, fichier protégé ailleurs.</summary>
        public static ISourceSecrets Source
        {
            get
            {
                if (_source != null) return _source;
                lock (Verrou)
                {
                    return _source ??= OperatingSystem.IsWindows()
                        ? new CoffreWindows()
                        : new FichierProtege(FichierProtege.DossierParDefaut());
                }
            }
        }

        /// <summary>Pour les tests : une autre source (null = revenir à celle de la machine).</summary>
        internal static void Remplacer(ISourceSecrets? source)
        {
            lock (Verrou)
            {
                _source = source;
                _lus.Clear();
            }
        }

        /// <summary>Le secret, ou null s'il n'est pas rangé. Gardé en mémoire après la première lecture.</summary>
        public static string? Lire(string nom)
        {
            if (_lus.TryGetValue(nom, out string? deja)) return deja;
            string? valeur = Source.Lire(nom);
            if (!string.IsNullOrEmpty(valeur)) _lus[nom] = valeur;
            return string.IsNullOrEmpty(valeur) ? null : valeur;
        }

        /// <summary>Le secret, ou une erreur claire qui dit où le ranger (sans jamais dire sa valeur).</summary>
        public static string Exiger(string nom)
            => Lire(nom) ?? throw new InvalidOperationException(
                   $"Le secret « {nom} » n'est pas rangé dans {Source.Nom}.");

        /// <summary>
        /// Le secret ; s'il manque et que <paramref name="peutCreer"/> le permet, en fabrique un
        /// (32 octets au hasard) et le range. Vrai dans <paramref name="cree"/> s'il vient d'être fait.
        /// </summary>
        /// <remarks>
        /// Le serveur de développement crée lui-même son poivre : personne n'a à le taper, et donc
        /// personne ne le voit, Claude compris. En production il doit déjà être là : un poivre
        /// neuf rendrait tous les mots de passe faux, c'est une erreur, pas une réparation.
        /// </remarks>
        public static string LireOuCreer(string nom, bool peutCreer, out bool cree, Func<string>? fabriquer = null)
        {
            cree = false;
            string? valeur = Lire(nom);
            if (valeur != null) return valeur;
            if (!peutCreer)
                throw new InvalidOperationException(
                    $"Le secret « {nom} » n'est pas rangé dans {Source.Nom}, et ce serveur ne le crée pas lui-même (production).");

            lock (Verrou)
            {
                valeur = Source.Lire(nom);
                if (string.IsNullOrEmpty(valeur))
                {
                    valeur = fabriquer?.Invoke() ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    Source.Ecrire(nom, valeur);
                    cree = true;
                }
                _lus[nom] = valeur;
                return valeur;
            }
        }
    }

    /// <summary>
    /// Le coffre Windows (Gestionnaire d'identifiants, « Informations d'identification Windows »).
    /// </summary>
    /// <remarks>
    /// Chaque secret est un identifiant générique « astresang/&lt;nom&gt; », gardé par Windows pour
    /// le compte qui lance le serveur : un autre compte (celui du bac à sable de Codex) ne le lit
    /// pas, et le disque copié ailleurs non plus [RF.18, S9.42]. On le voit et on le recopie dans
    /// le Gestionnaire d'identifiants de Windows, rien de maison [S9.17].
    /// </remarks>
    public sealed class CoffreWindows : ISourceSecrets
    {
        /// <summary>Le préfixe de chaque entrée du coffre.</summary>
        public const string Prefixe = "astresang/";

        public string Nom => "le coffre Windows (Gestionnaire d'identifiants)";

        public static string Cible(string nom) => Prefixe + nom;

        public string? Lire(string nom)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Le coffre Windows n'existe que sous Windows.");

            if (!Natif.CredReadW(Cible(nom), Natif.CRED_TYPE_GENERIC, 0, out IntPtr pointeur))
            {
                int erreur = Marshal.GetLastWin32Error();
                if (erreur == Natif.ERROR_NOT_FOUND) return null;
                throw new Win32Exception(erreur, $"Lecture du coffre Windows impossible pour « {Cible(nom)} »");
            }

            try
            {
                var cred = Marshal.PtrToStructure<Natif.CREDENTIAL>(pointeur);
                if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == IntPtr.Zero) return null;
                byte[] octets = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, octets, 0, octets.Length);
                try
                {
                    return Encoding.Unicode.GetString(octets);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(octets);
                }
            }
            finally
            {
                Natif.CredFree(pointeur);
            }
        }

        public void Ecrire(string nom, string valeur)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Le coffre Windows n'existe que sous Windows.");

            byte[] octets = Encoding.Unicode.GetBytes(valeur);
            IntPtr blob = Marshal.AllocHGlobal(octets.Length);
            try
            {
                Marshal.Copy(octets, 0, blob, octets.Length);
                var cred = new Natif.CREDENTIAL
                {
                    Type = Natif.CRED_TYPE_GENERIC,
                    TargetName = Cible(nom),
                    Comment = "Astresang : secret du serveur (ne pas supprimer)",
                    CredentialBlobSize = (uint)octets.Length,
                    CredentialBlob = blob,
                    Persist = Natif.CRED_PERSIST_LOCAL_MACHINE,
                    UserName = "serveur",
                };
                if (!Natif.CredWriteW(ref cred, 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Écriture dans le coffre Windows impossible pour « {Cible(nom)} »");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(octets);
                Marshal.FreeHGlobal(blob);
            }
        }

        /// <summary>Retire une entrée (tests seulement). Faux si elle n'existait pas.</summary>
        internal static bool Retirer(string nom)
            => OperatingSystem.IsWindows() && Natif.CredDeleteW(Cible(nom), Natif.CRED_TYPE_GENERIC, 0);

        private static class Natif
        {
            public const uint CRED_TYPE_GENERIC = 1;
            public const uint CRED_PERSIST_LOCAL_MACHINE = 2;
            public const int ERROR_NOT_FOUND = 1168;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct CREDENTIAL
            {
                public uint Flags;
                public uint Type;
                public string TargetName;
                public string Comment;
                public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
                public uint CredentialBlobSize;
                public IntPtr CredentialBlob;
                public uint Persist;
                public uint AttributeCount;
                public IntPtr Attributes;
                public string TargetAlias;
                public string UserName;
            }

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CredWriteW(ref CREDENTIAL credential, uint flags);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CredDeleteW(string target, uint type, uint flags);

            [DllImport("advapi32.dll")]
            public static extern void CredFree(IntPtr buffer);
        }
    }

    /// <summary>
    /// Le fichier protégé du VPS : un fichier par secret dans un dossier que seul le compte du
    /// serveur peut lire [RF.18]. L'installation du VPS le prépare (étape D4-06).
    /// </summary>
    /// <remarks>
    /// Le dossier vient de la variable <c>ASTRESANG_SECRETS</c>, sinon <c>/etc/astresang/secrets</c>.
    /// Un fichier que d'autres comptes peuvent lire est refusé (le serveur ne démarre pas) plutôt
    /// que lu : un secret lisible par tous n'en est plus un.
    /// </remarks>
    public sealed class FichierProtege : ISourceSecrets
    {
        public const string Variable = "ASTRESANG_SECRETS";
        public const string DossierLinux = "/etc/astresang/secrets";

        /// <summary>Ce que les autres comptes ne doivent pas pouvoir faire.</summary>
        private const UnixFileMode Interdit =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        public string Dossier { get; }

        public FichierProtege(string dossier) => Dossier = dossier;

        public static string DossierParDefaut()
        {
            string? choisi = Environment.GetEnvironmentVariable(Variable);
            return string.IsNullOrWhiteSpace(choisi) ? DossierLinux : choisi.Trim();
        }

        public string Nom => $"le dossier protégé {Dossier}";

        private string Chemin(string nom)
        {
            if (nom.Length == 0 || nom.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || nom.Contains(".."))
                throw new ArgumentException($"Nom de secret refusé : « {nom} ».", nameof(nom));
            return Path.Combine(Dossier, nom);
        }

        public string? Lire(string nom)
        {
            string chemin = Chemin(nom);
            if (!File.Exists(chemin)) return null;

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(chemin);
                if ((mode & Interdit) != 0)
                    throw new UnauthorizedAccessException(
                        $"Le secret {chemin} est lisible par d'autres comptes ({mode}) : il doit être en 600 ou 400, au compte du serveur.");
            }

            string valeur = File.ReadAllText(chemin, Encoding.UTF8).Trim();
            return valeur.Length == 0 ? null : valeur;
        }

        public void Ecrire(string nom, string valeur)
        {
            string chemin = Chemin(nom);
            Directory.CreateDirectory(Dossier);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Dossier, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                // Créé vide et fermé à tous avant d'y écrire quoi que ce soit.
                using (File.Create(chemin)) { }
                File.SetUnixFileMode(chemin, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            File.WriteAllText(chemin, valeur, new UTF8Encoding(false));
        }
    }

    /// <summary>Une source en mémoire, pour les tests.</summary>
    internal sealed class SecretsEnMemoire : ISourceSecrets
    {
        private readonly Dictionary<string, string> _valeurs = new(StringComparer.Ordinal);
        public int Ecritures { get; private set; }
        public string Nom => "la mémoire (tests)";
        public string? Lire(string nom) { lock (_valeurs) return _valeurs.TryGetValue(nom, out var v) ? v : null; }
        public void Ecrire(string nom, string valeur) { lock (_valeurs) { _valeurs[nom] = valeur; Ecritures++; } }
    }

    /// <summary>
    /// Au démarrage, avec les autres modules (donc avant que le réseau n'ouvre) : le poivre doit être là. Le serveur de développement le crée
    /// lui-même s'il manque ; un serveur de production refuse de démarrer sans lui [A2, S9.16].
    /// </summary>
    public sealed class SecretsAuDemarrage : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("Secrets", "les secrets du serveur (poivre des mots de passe)", Verifier)
            {
                // Pas d'« Avant » : rien ne lit le poivre avant l'ouverture du réseau, qui vient
                // après tous les modules, et un « Avant » sur le premier module réordonne tout.
                Essentiel = true,
            };
        }

        /// <summary>Vérifie (et en développement, crée) les secrets dont le serveur a besoin.</summary>
        public static void Verifier()
        {
            bool developpement = ReglagesServeur.Actuel.Profil == Profil.Developpement;
            Secrets.LireOuCreer(Secrets.Poivre, developpement, out bool cree);
            Console.WriteLine(cree
                ? $"[Secrets] Poivre des mots de passe créé dans {Secrets.Source.Nom} (à recopier en lieu sûr)."
                : $"[Secrets] Poivre des mots de passe lu dans {Secrets.Source.Nom}.");
        }
    }
}

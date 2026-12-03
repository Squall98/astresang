using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Astresang.Launcher.Appareil
{
    /// <summary>
    /// Le matériel d'un PC Windows, sans droits d'administrateur et sans paquet en plus : la table SMBIOS du
    /// micrologiciel (<c>GetSystemFirmwareTable</c> : fabricant, modèle, numéros de série, UUID, BIOS), le registre
    /// (processeur, <c>MachineGuid</c> de l'installation) et le disque du système (<c>IOCTL_STORAGE_QUERY_PROPERTY</c>,
    /// ouvert sans droit de lecture). Une lecture qui rate laisse son champ vide, jamais d'exception.
    /// </summary>
    public sealed class SourceMaterielWindows : ISourceMateriel
    {
        public MaterielLu Lire()
        {
            if (!OperatingSystem.IsWindows()) return new MaterielLu();
            var smbios = Essayer(LireSmbios) ?? new Dictionary<string, string>();
            string V(string cle) => smbios.TryGetValue(cle, out var v) ? v : "";
            var (disqueModele, disqueSerie) = Essayer(LireDisqueSysteme);
            return new MaterielLu
            {
                Systeme = "win",
                SystemeFabricant = V("systemeFabricant"),
                SystemeModele = V("systemeModele"),
                SystemeSerie = V("systemeSerie"),
                SystemeUuid = V("systemeUuid"),
                BiosFabricant = V("biosFabricant"),
                BiosVersion = V("biosVersion"),
                CarteMereFabricant = V("carteMereFabricant"),
                CarteMereModele = V("carteMereModele"),
                CarteMereSerie = V("carteMereSerie"),
                ProcesseurId = V("processeurId"),
                ProcesseurNom = Essayer(() => Registre(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")) ?? "",
                ProcesseurCoeurs = Environment.ProcessorCount,
                DisqueModele = disqueModele ?? "",
                DisqueSerie = disqueSerie ?? "",
                Installation = Essayer(() => Registre(@"SOFTWARE\Microsoft\Cryptography", "MachineGuid")) ?? "",
            };
        }

        private static T? Essayer<T>(Func<T> lire)
        {
            try { return lire(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.WriteLine($"[Launcher] Empreinte du PC : une lecture a échoué ({ex.GetType().Name}).");
                return default;
            }
        }

        [SupportedOSPlatform("windows")]
        private static string Registre(string chemin, string valeur)
        {
            using var cle = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(chemin);
            return (cle?.GetValue(valeur) as string ?? "").Trim();
        }

        // ─── SMBIOS ───────────────────────────────────────────────────────────────────────

        private const uint Rsmb = 0x52534D42; // « RSMB »

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint signature, uint id, byte[]? tampon, uint taille);

        private static Dictionary<string, string> LireSmbios()
        {
            uint taille = GetSystemFirmwareTable(Rsmb, 0, null, 0);
            if (taille == 0) return new();
            var brut = new byte[taille];
            if (GetSystemFirmwareTable(Rsmb, 0, brut, taille) == 0) return new();
            return AnalyserSmbios(brut);
        }

        /// <summary>
        /// Lit la table brute (en-tête <c>RawSMBIOSData</c> de 8 octets puis les structures) : types 0 (BIOS), 1 (système),
        /// 2 (carte mère) et 4 (processeur). Public pour les tests (une table fabriquée à la main).
        /// </summary>
        public static Dictionary<string, string> AnalyserSmbios(byte[] brut)
        {
            var sortie = new Dictionary<string, string>(StringComparer.Ordinal);
            if (brut.Length < 8) return sortie;
            int longueur = (int)Math.Min(BitConverter.ToUInt32(brut, 4), (uint)(brut.Length - 8));
            int i = 8, fin = 8 + longueur;
            while (i + 4 <= fin)
            {
                byte type = brut[i];
                int lg = brut[i + 1];
                if (lg < 4 || i + lg > fin) break;
                var chaines = Chaines(brut, i + lg, fin, out int suivant);
                string S(int decalage) => decalage < lg && brut[i + decalage] is > 0 and var n && n <= chaines.Count ? chaines[n - 1].Trim() : "";
                switch (type)
                {
                    case 0:
                        Mettre(sortie, "biosFabricant", S(4));
                        Mettre(sortie, "biosVersion", S(5));
                        break;
                    case 1:
                        Mettre(sortie, "systemeFabricant", S(4));
                        Mettre(sortie, "systemeModele", S(5));
                        Mettre(sortie, "systemeSerie", S(7));
                        if (lg >= 0x19) Mettre(sortie, "systemeUuid", Uuid(brut, i + 8));
                        break;
                    case 2:
                        Mettre(sortie, "carteMereFabricant", S(4));
                        Mettre(sortie, "carteMereModele", S(5));
                        Mettre(sortie, "carteMereSerie", S(7));
                        break;
                    case 4:
                        if (lg >= 0x10) Mettre(sortie, "processeurId", Convert.ToHexString(brut, i + 8, 8));
                        break;
                }
                if (type == 127) break;
                i = suivant;
            }
            return sortie;
        }

        private static void Mettre(Dictionary<string, string> d, string cle, string valeur)
        {
            if (!d.ContainsKey(cle) && valeur.Length > 0) d[cle] = valeur;
        }

        /// <summary>Les chaînes qui suivent une structure (terminées par un double zéro) ; <paramref name="suivant"/> : la structure d'après.</summary>
        private static List<string> Chaines(byte[] b, int debut, int fin, out int suivant)
        {
            var liste = new List<string>();
            int j = debut;
            if (j + 1 < fin && b[j] == 0 && b[j + 1] == 0) { suivant = j + 2; return liste; }
            while (j < fin)
            {
                int k = j;
                while (k < fin && b[k] != 0) k++;
                liste.Add(Encoding.ASCII.GetString(b, j, k - j));
                j = k + 1;
                if (j >= fin || b[j] == 0) { suivant = j + 1; return liste; }
            }
            suivant = fin;
            return liste;
        }

        /// <summary>L'UUID SMBIOS (les trois premiers champs en petit-boutiste, depuis SMBIOS 2.6).</summary>
        private static string Uuid(byte[] b, int o)
        {
            var g = new Guid(new ReadOnlySpan<byte>(b, o, 16));
            return g.ToString("D");
        }

        // ─── Le disque du système ──────────────────────────────────────────────────────────

        private const uint IoctlDisquesDuVolume = 0x00560000;   // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS
        private const uint IoctlProprieteStockage = 0x002D1400; // IOCTL_STORAGE_QUERY_PROPERTY

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string nom, uint acces, uint partage, IntPtr securite, uint creation, uint attributs, IntPtr modele);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? entree, int tailleEntree, byte[] sortie, int tailleSortie,
                                                   out int rendus, IntPtr recouvrement);

        private static SafeFileHandle Ouvrir(string nom) => CreateFileW(nom, 0, 3 /* lecture | écriture partagées */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);

        /// <summary>Le modèle et le numéro de série du disque qui porte Windows (repli : le numéro du volume).</summary>
        private static (string Modele, string Serie) LireDisqueSysteme()
        {
            string lecteur = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
            int numero = 0;
            using (var vol = Ouvrir(@"\\.\" + lecteur))
            {
                if (!vol.IsInvalid)
                {
                    var etendues = new byte[256];
                    if (DeviceIoControl(vol, IoctlDisquesDuVolume, null, 0, etendues, etendues.Length, out _, IntPtr.Zero)
                        && BitConverter.ToUInt32(etendues, 0) > 0)
                        numero = (int)BitConverter.ToUInt32(etendues, 8);
                }
            }

            using var disque = Ouvrir(@"\\.\PhysicalDrive" + numero);
            if (disque.IsInvalid) return ("", "");
            var question = new byte[12]; // STORAGE_PROPERTY_QUERY : StorageDeviceProperty, PropertyStandardQuery
            var reponse = new byte[1024];
            if (!DeviceIoControl(disque, IoctlProprieteStockage, question, question.Length, reponse, reponse.Length, out int rendus, IntPtr.Zero) || rendus < 32)
                return ("", "");
            string Chaine(int champ)
            {
                int o = (int)BitConverter.ToUInt32(reponse, champ);
                if (o <= 0 || o >= rendus) return "";
                int k = o;
                while (k < rendus && reponse[k] != 0) k++;
                return Encoding.ASCII.GetString(reponse, o, k - o).Trim();
            }
            string modele = (Chaine(12) + " " + Chaine(16)).Trim();
            return (modele, Chaine(24));
        }
    }
}

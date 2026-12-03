using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Astresang.Launcher.Installation
{
    /// <summary>L'entrée de « Applications installées » (Paramètres de Windows), pour ce joueur seulement.</summary>
    public sealed record InscriptionDesinstallation(string Cle, string Nom, string Editeur, string Version,
                                                    string Dossier, string Icone, string CommandeDesinstaller);

    public enum DossierRaccourci { MenuDemarrer, Bureau }

    /// <summary>Ce que l'installation écrit dans Windows (à part pour les tests, qui ne touchent pas au vrai profil).</summary>
    public interface IInscriptionWindows
    {
        void Inscrire(InscriptionDesinstallation i);
        void Desinscrire(string cle);
        string? LireCommande(string cle);
        void PoserRaccourci(DossierRaccourci ou, string nom, string cible, string dossierTravail);
        void RetirerRaccourci(DossierRaccourci ou, string nom);
    }

    /// <summary>
    /// Astresang (étape DL-11) : l'inscription réelle, sans droits administrateur : clé
    /// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\&lt;clé&gt;</c> et raccourcis <c>.lnk</c> dans le menu
    /// Démarrer et sur le bureau de ce joueur. Hors de Windows : rien (le launcher Linux n'a pas d'installateur).
    /// </summary>
    public sealed class InscriptionWindows : IInscriptionWindows
    {
        private const string Racine = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

        /// <summary>
        /// L'inscription de ces réglages : aucune si <c>installation.inscrire_windows</c> est coupé, pour que ni
        /// l'installation ni la désinstallation d'un essai ne touche la vraie entrée de Windows.
        /// </summary>
        public static IInscriptionWindows Pour(ReglagesInstallation r) => r.InscrireWindows ? PourCeSysteme() : new AucuneInscription();

        public static IInscriptionWindows PourCeSysteme() => OperatingSystem.IsWindows() ? new InscriptionWindows() : new AucuneInscription();

        public void Inscrire(InscriptionDesinstallation i)
        {
            if (!OperatingSystem.IsWindows()) return;
            using RegistryKey k = Registry.CurrentUser.CreateSubKey(Racine + i.Cle, writable: true);
            k.SetValue("DisplayName", i.Nom);
            k.SetValue("Publisher", i.Editeur);
            k.SetValue("DisplayVersion", i.Version);
            k.SetValue("InstallLocation", i.Dossier);
            k.SetValue("DisplayIcon", i.Icone);
            k.SetValue("UninstallString", i.CommandeDesinstaller);
            k.SetValue("QuietUninstallString", i.CommandeDesinstaller + " --oui");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        public void Desinscrire(string cle)
        {
            if (!OperatingSystem.IsWindows()) return;
            Registry.CurrentUser.DeleteSubKeyTree(Racine + cle, throwOnMissingSubKey: false);
        }

        public string? LireCommande(string cle)
        {
            if (!OperatingSystem.IsWindows()) return null;
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Racine + cle);
            return k?.GetValue("UninstallString") as string;
        }

        public static string CheminRaccourci(DossierRaccourci ou, string nom)
        {
            string dossier = ou == DossierRaccourci.Bureau
                ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            return Path.Combine(dossier, nom + ".lnk");
        }

        public void PoserRaccourci(DossierRaccourci ou, string nom, string cible, string dossierTravail)
        {
            if (!OperatingSystem.IsWindows()) return;
            Lnk.Ecrire(CheminRaccourci(ou, nom), cible, dossierTravail);
        }

        public void RetirerRaccourci(DossierRaccourci ou, string nom)
        {
            string f = CheminRaccourci(ou, nom);
            if (File.Exists(f)) File.Delete(f);
        }

        private sealed class AucuneInscription : IInscriptionWindows
        {
            public void Inscrire(InscriptionDesinstallation i) { }
            public void Desinscrire(string cle) { }
            public string? LireCommande(string cle) => null;
            public void PoserRaccourci(DossierRaccourci ou, string nom, string cible, string dossierTravail) { }
            public void RetirerRaccourci(DossierRaccourci ou, string nom) { }
        }
    }

    /// <summary>Un raccourci <c>.lnk</c> par l'objet ShellLink de Windows (COM, sans droits ni script).</summary>
    [SupportedOSPlatform("windows")]
    internal static class Lnk
    {
        public static void Ecrire(string chemin, string cible, string dossierTravail)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            var lien = (IShellLinkW)new ShellLink();
            try
            {
                lien.SetPath(cible);
                lien.SetWorkingDirectory(dossierTravail);
                lien.SetIconLocation(cible, 0);
                ((IPersistFile)lien).Save(chemin, true);
            }
            finally { Marshal.FinalReleaseComObject(lien); }
        }

        /// <summary>La cible d'un raccourci (pour les essais).</summary>
        public static string Cible(string chemin)
        {
            var lien = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)lien).Load(chemin, 0);
                var sb = new char[1024];
                lien.GetPath(sb, sb.Length, IntPtr.Zero, 0);
                return new string(sb).TrimEnd('\0');
            }
            finally { Marshal.FinalReleaseComObject(lien); }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszFile, int cch, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }
    }
}

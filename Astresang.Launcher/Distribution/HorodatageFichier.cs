using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Astresang.Launcher.Distribution
{
    /// <summary>
    /// L'heure de dernier changement d'un fichier tenue par le système de fichiers (NTFS, ReFS), à part de la date de
    /// modification (lot L01, INV-154). Réécrire un fichier à la même taille puis lui remettre sa date la fait bouger
    /// quand même : c'est ce qui fait relire son empreinte. Elle se lit sans ouvrir le contenu (attributs seulement).
    /// </summary>
    public static class HorodatageFichier
    {
        /// <summary>L'heure de changement, ou 0 si elle ne se lit pas (fichier absent, autre système).</summary>
        public static long Changement(string chemin)
        {
            if (!OperatingSystem.IsWindows()) return 0;
            string complet = Path.GetFullPath(chemin);
            if (complet.Length >= LongueurCourteMax && !complet.StartsWith(@"\\", StringComparison.Ordinal)) complet = @"\\?\" + complet;
            using SafeFileHandle h = CreateFileW(complet, LireAttributs, PartageTout, IntPtr.Zero, OuvrirExistant, 0, IntPtr.Zero);
            if (h.IsInvalid) return 0;
            return GetFileInformationByHandleEx(h, InfoDeBase, out InfoBase info, (uint)Marshal.SizeOf<InfoBase>()) ? info.Changement : 0;
        }

        private const int LongueurCourteMax = 248;
        private const uint LireAttributs = 0x80;   // FILE_READ_ATTRIBUTES
        private const uint PartageTout = 7;        // lecture, écriture, suppression
        private const uint OuvrirExistant = 3;     // OPEN_EXISTING
        private const int InfoDeBase = 0;          // FileBasicInfo

        [StructLayout(LayoutKind.Sequential)]
        private struct InfoBase
        {
            public long Creation, Acces, Ecriture, Changement;
            public uint Attributs;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string nom, uint acces, uint partage, IntPtr securite, uint creation, uint drapeaux, IntPtr modele);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle fichier, int classe, out InfoBase info, uint taille);
    }
}

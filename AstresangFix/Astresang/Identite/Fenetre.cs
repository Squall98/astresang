using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using MelonLoader;
using MelonLoader.Utils;

namespace AstresangFix.Astresang.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : le titre et l'icône de la fenêtre du jeu, servis par le serveur [S3.8].
    /// </summary>
    /// <remarks>
    /// Par Windows (SetWindowText, WM_SETICON) sur la fenêtre Unity du processus : le jeu ne change
    /// plus son titre ensuite, mais on revérifie toutes les 2 s au cas où. L'icône est téléchargée
    /// dans <c>UserData\Astresang\icone.ico</c> (Windows ne charge une icône que depuis un fichier).
    ///
    /// Journal : « [Astresang] Fenêtre : titre « … », icône … ».
    /// </remarks>
    internal static class Fenetre
    {
        private static float _prochain;
        private static IntPtr _iconeMise;
        private static string _fichierIcone;
        private static bool _journalise;

        internal static void TelechargerIcone(HttpClient http, MelonLogger.Instance log)
        {
            if (string.IsNullOrEmpty(Identite.CheminIcone)) return;
            try
            {
                byte[] octets = http.GetByteArrayAsync(Ports.HaapiUrl + Identite.CheminIcone).GetAwaiter().GetResult();
                string dossier = Path.Combine(MelonEnvironment.UserDataDirectory, "Astresang");
                Directory.CreateDirectory(dossier);
                _fichierIcone = Path.Combine(dossier, "icone.ico");
                File.WriteAllBytes(_fichierIcone, octets);
            }
            catch (Exception ex)
            {
                _fichierIcone = null;
                log.Msg($"Fenêtre : pas d'icône servie ({ex.Message}) ; celle du jeu reste.");
            }
        }

        internal static void TryApply()
        {
            if (UnityEngine.Time.realtimeSinceStartup < _prochain) return;
            _prochain = UnityEngine.Time.realtimeSinceStartup + 2f;
            try
            {
                IntPtr fenetre = FenetreDuJeu();
                if (fenetre == IntPtr.Zero) return;

                string voulu = ServeurCourant.Titre(Identite.Titre); // étape D1b-04 : « · bêta test » sur le monde de test
                voulu = EtatFenetresTitre.Marquer(voulu);           // étape D1a-79 : nom de la copie lancée par le bot
                if (!string.IsNullOrEmpty(voulu) && TitreDe(fenetre) != voulu)
                {
                    SetWindowTextW(fenetre, voulu);
                    if (_journalise) MelonLogger.Msg($"Fenêtre : titre « {voulu} ».");
                }

                bool icone = false;
                if (_fichierIcone != null && _iconeMise != fenetre)
                {
                    IntPtr grande = LoadImageW(IntPtr.Zero, _fichierIcone, ImageIcon, 32, 32, LoadFromFile);
                    IntPtr petite = LoadImageW(IntPtr.Zero, _fichierIcone, ImageIcon, 16, 16, LoadFromFile);
                    if (grande != IntPtr.Zero) SendMessageW(fenetre, WmSetIcon, (IntPtr)1, grande);
                    if (petite != IntPtr.Zero) SendMessageW(fenetre, WmSetIcon, IntPtr.Zero, petite);
                    _iconeMise = fenetre;
                    icone = grande != IntPtr.Zero;
                }

                if (!_journalise)
                {
                    _journalise = true;
                    MelonLogger.Msg($"Fenêtre : titre « {TitreDe(fenetre)} », icône {(icone ? "posée" : "celle du jeu")}.");
                }
            }
            catch (Exception ex)
            {
                if (!_journalise) { _journalise = true; MelonLogger.Warning($"Fenêtre : {ex.Message}"); }
            }
        }

        /// <summary>La fenêtre principale du jeu : celle de classe « UnityWndClass » de ce processus.</summary>
        private static IntPtr FenetreDuJeu()
        {
            uint moi = (uint)Process.GetCurrentProcess().Id;
            IntPtr trouvee = IntPtr.Zero;
            var classe = new StringBuilder(64);
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != moi) return true;
                classe.Clear();
                GetClassNameW(h, classe, classe.Capacity);
                if (classe.ToString() != "UnityWndClass") return true;
                trouvee = h;
                return false;
            }, IntPtr.Zero);
            return trouvee;
        }

        private static string TitreDe(IntPtr fenetre)
        {
            var titre = new StringBuilder(256);
            GetWindowTextW(fenetre, titre, titre.Capacity);
            return titre.ToString();
        }

        private const uint ImageIcon = 1, LoadFromFile = 0x10, WmSetIcon = 0x80;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr hWnd, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}

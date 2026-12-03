using System;
using System.Runtime.InteropServices;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : le jeu se ferme d'un coup quand on le quitte.
    /// </summary>
    /// <remarks>
    /// Recopié à la main de l'essai F2 (branche launcher-rapide, enregistrement f3042a2), sans la
    /// condition « serveur local actif ». Mesuré le 16/10/2026 (mission 7, cahier 11.2) : le jeu
    /// écrit ses options (RELEASE\Shared\dofus.json…) au début de la sortie ; venaient ensuite ~2 s
    /// de Sentry, ~1,3 s de MelonLoader qui retire ses patchs un à un, puis le nettoyage d'Unity, qui
    /// plante (PlatformAccessibilityManager) et laissait le jeu figé. À OnApplicationDefiniteQuit,
    /// tout est déjà enregistré : on enregistre les préférences de MelonLoader (ce qu'il ferait juste
    /// après) et on termine le processus, sans nettoyage. Stasis se ferme en 0,5 s.
    ///
    /// Journal : « [Astresang] Sortie immédiate : fermeture demandée à … » puis « … : le processus
    /// se termine à … » ; l'écart entre les deux, c'est la fermeture (essai 7).
    /// </remarks>
    internal static class SortieImmediate
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr processus, uint code);

        private static MelonLogger.Instance _log;

        public static void Brancher(MelonLogger.Instance log)
        {
            _log = log;
            // Tout à la fin : après que le jeu a enregistré ses options, avant que MelonLoader retire
            // ses patchs et avant le nettoyage d'Unity. Priorité maximale = passe après les autres.
            MelonEvents.OnApplicationDefiniteQuit.Subscribe(Sortir, int.MaxValue);
        }

        /// <summary>L'heure où le jeu commence à se fermer (appelé par OnApplicationQuit du mod).</summary>
        public static void NoterDemande()
            => _log?.Msg($"Sortie immédiate : fermeture demandée à {DateTime.Now:HH:mm:ss.fff}.");

        private static void Sortir()
        {
            try { MelonPreferences.Save(); } catch { }
            _log?.Msg($"Sortie immédiate : options enregistrées, le processus se termine à {DateTime.Now:HH:mm:ss.fff}.");
            try { if (TerminateProcess(GetCurrentProcess(), 0)) return; } catch { }
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }
    }
}

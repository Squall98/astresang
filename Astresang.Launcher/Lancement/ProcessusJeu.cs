using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Astresang.Launcher.Lancement
{
    /// <summary>Le jeu une fois lancé : de quoi savoir quand il se ferme.</summary>
    public interface IProcessusJeu
    {
        int Id { get; }

        /// <summary>Se termine à la fermeture du jeu.</summary>
        Task Fin { get; }
    }

    /// <summary>Ce qui démarre le jeu (le vrai <see cref="Process"/> ; un faux dans les tests).</summary>
    public interface IDemarreurJeu
    {
        IProcessusJeu? Demarrer(string exe, string arguments, string dossier, IReadOnlyDictionary<string, string> environnement);
    }

    /// <summary>
    /// Démarre <c>Dofus.exe</c> comme l'ancienne fenêtre : sans shell, avec les variables du Zaap et de cette copie,
    /// puis agrandit la fenêtre du jeu une fois que Unity l'a dimensionnée (sinon une partie de l'interface sort de
    /// l'écran).
    /// </summary>
    public sealed class DemarreurWindows : IDemarreurJeu
    {
        private readonly TimeSpan _maximiserApres;
        private readonly TimeSpan _attenteMax;
        private readonly TimeSpan _sonde;

        public DemarreurWindows(TimeSpan maximiserApres, TimeSpan attenteMax, TimeSpan sonde)
        {
            _maximiserApres = maximiserApres;
            _attenteMax = attenteMax;
            _sonde = sonde;
        }

        public IProcessusJeu? Demarrer(string exe, string arguments, string dossier, IReadOnlyDictionary<string, string> environnement)
        {
            var info = new ProcessStartInfo { FileName = exe, Arguments = arguments, WorkingDirectory = dossier, UseShellExecute = false };
            foreach (var (cle, valeur) in environnement) info.Environment[cle] = valeur;

            var p = Process.Start(info);
            if (p == null) return null;
            var fin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => fin.TrySetResult();
            if (p.HasExited) fin.TrySetResult();
            if (OperatingSystem.IsWindows()) _ = Maximiser(p);
            return new Processus(p.Id, fin.Task);
        }

        private sealed record Processus(int Id, Task Fin) : IProcessusJeu;

        private async Task Maximiser(Process p)
        {
            try
            {
                var limite = DateTime.UtcNow + _attenteMax;
                while (DateTime.UtcNow < limite)
                {
                    if (p.HasExited) return;
                    p.Refresh();
                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        // La fenêtre paraît avant que Unity la dimensionne : trop tôt, c'est défait.
                        await Task.Delay(_maximiserApres).ConfigureAwait(false);
                        p.Refresh();
                        if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero) ShowWindow(p.MainWindowHandle, 3);
                        return;
                    }
                    await Task.Delay(_sonde).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Launcher] Fenêtre du jeu non agrandie : {ex.Message}"); }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr fenetre, int commande);
    }
}

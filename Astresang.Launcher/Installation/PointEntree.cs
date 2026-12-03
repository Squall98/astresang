using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Astresang.Launcher.Distribution;

namespace Astresang.Launcher.Installation
{
    /// <summary>
    /// Astresang (étape DL-11) : les arguments de l'installation, à traiter au tout début de <c>Main</c> (une ligne :
    /// <c>if (PointEntree.Traiter(args, …) is int code) return code;</c>).
    /// <list type="bullet">
    /// <item><c>--installer [dossier] [--oui]</c> : installe l'exe qui tourne (dossier proposé par défaut), puis lance le
    /// launcher installé, qui se met à jour puis télécharge le jeu.</item>
    /// <item><c>--desinstaller [--oui]</c> : depuis le launcher installé ; se recopie dans %TEMP% et la copie désinstalle.</item>
    /// <item><c>--desinstaller-suite &lt;dossier&gt; &lt;pid&gt; [--oui]</c> : la copie ; attend la fin du launcher, puis retire.</item>
    /// </list>
    /// <c>--oui</c> : sans question (désinstallation silencieuse de Windows) ; sinon <paramref name="confirmer"/> décide.
    /// </summary>
    public static class PointEntree
    {
        public const string ArgumentInstaller = "--installer";
        public const string SansQuestion = "--oui";

        /// <summary>Vrai si cet exe est un launcher installé (son repère est à côté).</summary>
        public static bool EstInstalle(string? dossier = null)
        {
            dossier ??= AppContext.BaseDirectory;
            return RepereInstallation.Lire(dossier, ReglagesInstallation.Charger(dossier)) != null;
        }

        public static int? Traiter(string[] args, Func<PlanDesinstallation, bool>? confirmer = null, Action<string>? noter = null,
                                   ReglagesInstallation? reglages = null, IInscriptionWindows? windows = null, string? dossierEtat = null)
        {
            noter ??= Console.WriteLine;
            var r = reglages ?? ReglagesInstallation.Charger();
            bool oui = args.Contains(SansQuestion);
            int i;

            if ((i = Array.IndexOf(args, ArgumentInstaller)) >= 0)
            {
                string dossier = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : r.DossierParDefaut;
                var res = new Installateur(r, windows).Installer(dossier);
                noter($"installation={res.Motif};dossier={res.DossierLauncher}");
                if (!res.Reussie) return 2;
                ChargeurMods.Preparer(res.DossierJeu, r);   // rien tant que le chargeur n'est pas téléchargé : refait avant chaque lancement
                Process.Start(new ProcessStartInfo(res.Exe) { UseShellExecute = false, WorkingDirectory = res.DossierLauncher });
                return 0;
            }

            if ((i = Array.IndexOf(args, r.ArgumentSuite)) >= 0 && i + 2 < args.Length)
            {
                string dossier = args[i + 1];
                if (int.TryParse(args[i + 2], out int pid)) AttendreFin(pid, r.AttenteAncien);
                // La copie tourne dans %TEMP% : les réglages qui comptent sont ceux posés à côté du launcher installé
                // (nom de l'inscription, des raccourcis, dossier de l'état des mises à jour).
                var ri = reglages ?? ReglagesInstallation.Charger(dossier);
                var d = new Desinstallateur(ri, ReglagesDistribution.Charger(dossier), windows, dossierEtat);
                PlanDesinstallation plan = d.Planifier(dossier);
                if (!plan.Installe) { noter("desinstallation=pas-installe"); return 2; }
                if (!oui && confirmer != null && !confirmer(plan)) { noter("desinstallation=annulee"); return 1; }
                var res = d.Executer(plan);
                noter($"desinstallation=fait;retires={res.Retires};echecs={res.Echecs};gardes={res.Gardes.Count}");
                return res.Echecs == 0 ? 0 : 3;
            }

            if (args.Contains(r.ArgumentDesinstaller))
            {
                string dossier = AppContext.BaseDirectory;
                var d = new Desinstallateur(r, ReglagesDistribution.Charger(dossier), windows, dossierEtat);
                PlanDesinstallation plan = d.Planifier(dossier);
                if (!plan.Installe) { noter("desinstallation=pas-installe"); return 2; }
                if (!oui && confirmer != null && !confirmer(plan)) { noter("desinstallation=annulee"); return 1; }
                d.RelancerDepuisTemp(dossier, Environment.ProcessPath!, sansQuestion: true);
                return 0;
            }
            return null;
        }

        private static void AttendreFin(int pid, TimeSpan attente)
        {
            if (pid <= 0 || pid == Environment.ProcessId) return;
            try { using var p = Process.GetProcessById(pid); p.WaitForExit(attente); }
            catch (System.ComponentModel.Win32Exception) { }   // pas le droit de l'attendre : on n'attend pas
            catch (ArgumentException) { }   // déjà fini
            catch (InvalidOperationException) { }
        }
    }
}

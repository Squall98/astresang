using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Astresang.Manifeste;
using Astresang.Launcher.Distribution;

namespace Astresang.Launcher.Installation
{
    /// <summary>Ce que la désinstallation va retirer, et ce qu'elle garde (les fichiers du joueur).</summary>
    public sealed record PlanDesinstallation(string DossierLauncher, string DossierJeu, IReadOnlyList<string> ARetirer,
                                             IReadOnlyList<string> Gardes, bool Installe);

    public sealed record ResultatDesinstallation(int Retires, int Echecs, IReadOnlyList<string> Gardes, bool DossierVide);

    /// <summary>
    /// Astresang (étape DL-11) : le désinstalleur [S8.5]. Il ne retire <b>que</b> ce que l'installation a posé : le
    /// launcher et ses fichiers d'à côté, chaque fichier écrit d'après une liste signée (l'état des mises à jour de
    /// DL-08), les fichiers que le jeu et le chargeur fabriquent (réglage), le repère, l'inscription de Windows et les
    /// raccourcis. Tout autre fichier (captures, réglages du joueur, ce qu'il a ajouté) reste, et il le sait.
    /// L'exe qui tourne ne peut pas s'effacer : il se recopie dans %TEMP% et la copie finit le travail.
    /// </summary>
    public sealed class Desinstallateur
    {
        private readonly ReglagesInstallation _r;
        private readonly ReglagesDistribution _d;
        private readonly IInscriptionWindows _windows;
        private readonly string _dossierEtat;

        public Desinstallateur(ReglagesInstallation? r = null, ReglagesDistribution? d = null, IInscriptionWindows? windows = null, string? dossierEtat = null)
        {
            _r = r ?? ReglagesInstallation.Charger();
            _d = d ?? ReglagesDistribution.Charger();
            _windows = windows ?? InscriptionWindows.Pour(_r);
            _dossierEtat = dossierEtat ?? _d.DossierEtat;
        }

        public PlanDesinstallation Planifier(string dossierLauncher)
        {
            string lanceur = Path.GetFullPath(dossierLauncher);
            RepereInstallation? repere = RepereInstallation.Lire(lanceur, _r);
            string jeu = repere?.DossierJeu(lanceur) ?? Path.Combine(lanceur, _r.SousDossierJeu);
            var retirer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Ce que les listes signées ont écrit (jeu et launcher), d'après l'état gardé par DL-08.
            foreach (string racine in new[] { jeu, lanceur })
                foreach (string cle in EtatInstallation.Charger(_dossierEtat, racine).Fichiers.Keys)
                    if (CheminSur.EstValide(cle, out _)) Ajouter(retirer, racine, cle);

            // 2. Ce que le jeu et le chargeur fabriquent, et ce qui accompagne le launcher.
            AjouterMotifs(retirer, jeu, _r.Fabriques);
            AjouterMotifs(retirer, lanceur, _r.ACoteDuLauncher);
            Ajouter(retirer, lanceur, repere?.Exe ?? _r.Exe);
            Ajouter(retirer, lanceur, Bascule.ExeDemarrage);
            Ajouter(retirer, lanceur, Bascule.FichierPlan);
            Ajouter(retirer, lanceur, Bascule.FichierActif);
            Ajouter(retirer, lanceur, _r.Repere);

            // 3. Le reste est au joueur : gardé.
            var gardes = new List<string>();
            foreach (string racine in new[] { lanceur, jeu }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(racine)) continue;
                foreach (string f in Directory.EnumerateFiles(racine, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                {
                    string complet = Path.GetFullPath(f);
                    if (retirer.Contains(complet)) continue;
                    if (racine.Equals(lanceur, StringComparison.OrdinalIgnoreCase) && Dans(complet, jeu)) continue;   // compté avec le jeu
                    gardes.Add(complet);
                }
            }
            return new PlanDesinstallation(lanceur, jeu, retirer.Where(File.Exists).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                                           gardes.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), repere != null);
        }

        /// <summary>Retire ce que le plan dit, puis les dossiers devenus vides, l'inscription, les raccourcis et l'état.</summary>
        public ResultatDesinstallation Executer(PlanDesinstallation plan)
        {
            int retires = 0, echecs = 0;
            foreach (string f in plan.ARetirer)
            {
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); retires++; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { echecs++; }
            }
            RetirerDossiersVides(plan.DossierJeu);
            RetirerDossiersVides(plan.DossierLauncher);

            try { _windows.Desinscrire(_r.CleDesinstallation); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { echecs++; }
            foreach (DossierRaccourci ou in Enum.GetValues<DossierRaccourci>())
                try { _windows.RetirerRaccourci(ou, _r.NomRaccourci); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { echecs++; }
            // L'état de l'auto-mise à jour (DL-08) est rangé sous le dossier de préparation du launcher.
            foreach (string racine in new[] { plan.DossierJeu, plan.DossierLauncher, Path.Combine(plan.DossierLauncher, _d.DossierPreparation) })
            {
                string etat = EtatInstallation.CheminPour(_dossierEtat, racine);
                try { if (File.Exists(etat)) File.Delete(etat); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { echecs++; }
            }
            return new ResultatDesinstallation(retires, echecs, plan.Gardes, !Directory.Exists(plan.DossierLauncher));
        }

        /// <summary>
        /// Lancé depuis le launcher installé : se recopie dans %TEMP% et relance la copie avec
        /// <c>--desinstaller-suite &lt;dossier&gt; &lt;pid&gt;</c> (elle attend la fin de celui-ci, puis efface).
        /// </summary>
        public Process? RelancerDepuisTemp(string dossierLauncher, string exe, bool sansQuestion)
        {
            string copie = Path.Combine(Path.GetTempPath(), "astresang-desinstaller-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
            File.Copy(exe, copie, overwrite: true);
            var psi = new ProcessStartInfo(copie) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
            psi.ArgumentList.Add(_r.ArgumentSuite);
            psi.ArgumentList.Add(Path.GetFullPath(dossierLauncher));
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            if (sansQuestion) psi.ArgumentList.Add("--oui");
            return Process.Start(psi);
        }

        private static void Ajouter(HashSet<string> l, string racine, string relatif)
            => l.Add(Path.GetFullPath(Path.Combine(racine, relatif.Replace('/', Path.DirectorySeparatorChar))));

        private static void AjouterMotifs(HashSet<string> l, string racine, IEnumerable<string> motifs)
        {
            if (!Directory.Exists(racine)) return;
            var regex = motifs.Select(Compiler).ToList();
            foreach (string f in Directory.EnumerateFiles(racine, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                string rel = Path.GetRelativePath(racine, f).Replace('\\', '/');
                if (regex.Any(r => r.IsMatch(rel))) l.Add(Path.GetFullPath(f));
            }
        }

        private static bool Dans(string fichier, string dossier)
            => fichier.StartsWith(Path.GetFullPath(dossier).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private static void RetirerDossiersVides(string dossier)
        {
            if (!Directory.Exists(dossier)) return;
            foreach (string d in Directory.EnumerateDirectories(dossier, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { if (!Directory.EnumerateFileSystemEntries(dossier).Any()) Directory.Delete(dossier); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>Motifs « / » : <c>**</c> n'importe quels dossiers, <c>*</c> et <c>?</c> dans un nom, sans casse.</summary>
        internal static Regex Compiler(string motif)
        {
            var sb = new System.Text.StringBuilder("^");
            string m = motif.Replace('\\', '/');
            for (int i = 0; i < m.Length; i++)
            {
                char c = m[i];
                if (c == '*' && i + 1 < m.Length && m[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < m.Length && m[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }
                    else sb.Append(".*");
                }
                else if (c == '*') sb.Append("[^/]*");
                else if (c == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(c.ToString()));
            }
            return new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}

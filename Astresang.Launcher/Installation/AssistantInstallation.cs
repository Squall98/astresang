using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Installation
{
    /// <summary>
    /// Ce que fait l'écran « Où installer Astresang ? » (lot L01, INV-005), sans Avalonia : le dossier proposé, le
    /// jugement d'un dossier, la place, l'installation. Testable sans écran.
    /// </summary>
    public sealed class AssistantInstallation
    {
        private readonly Installateur _installateur;
        private readonly ReglagesInstallation _r;
        private readonly TextesLanceur _t;
        private readonly Func<string, long?> _libre;
        private readonly string? _exeSource;

        public AssistantInstallation(Installateur? installateur = null, TextesLanceur? textes = null, Func<string, long?>? libre = null,
                                     string? exeSource = null)
        {
            _installateur = installateur ?? new Installateur();
            _r = _installateur.Reglages;
            _t = textes ?? TextesLanceur.Actuels;
            _libre = libre ?? PlaceDisque.Libre;
            _exeSource = exeSource;
        }

        public TextesLanceur Textes => _t;

        /// <summary>L'installation réussie, sinon null.</summary>
        public ResultatInstallation? Faite { get; private set; }

        /// <summary>
        /// L'écran se montre pour un launcher pas encore installé : le paquet joueur par défaut, selon
        /// <c>installation.proposer</c> (« paquet-joueur », « toujours », « jamais »).
        /// </summary>
        public static bool AProposer(string dossierExe, bool paquetJoueur, ReglagesInstallation r)
        {
            if (PointEntree.EstInstalle(dossierExe)) return false;
            return r.Proposer switch
            {
                "toujours" => true,
                "jamais" => false,
                _ => paquetJoueur,
            };
        }

        /// <summary>L'installation déjà là (on la refait au même endroit), sinon le dossier par défaut.</summary>
        public string DossierPropose => _installateur.DossierInstalle() ?? _r.DossierParDefaut;

        /// <summary>
        /// « Parcourir » donne souvent un dossier qui sert déjà (D:\Jeux) ou une racine (D:\) : Astresang va alors dans
        /// son propre sous-dossier.
        /// </summary>
        public string DepuisLeChoix(string choisi)
        {
            try
            {
                string complet = Path.GetFullPath(choisi);
                bool racine = string.Equals(Path.GetPathRoot(complet), complet, StringComparison.OrdinalIgnoreCase);
                bool occupe = Directory.Exists(complet) && Directory.EnumerateFileSystemEntries(complet).Any()
                              && RepereInstallation.Lire(complet, _r) == null;
                return racine || occupe ? Path.Combine(complet, _r.SousDossierChoisi) : complet;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return choisi;
            }
        }

        /// <summary>La phrase sous le champ, et si « Installer » est permis.</summary>
        public (bool Permis, string Phrase) Juger(string dossier)
        {
            if (string.IsNullOrWhiteSpace(dossier)) return (false, _t.T("ouInstaller.motif.vide"));
            string d = dossier.Trim();
            string motif = _installateur.Juger(d);
            if (motif != MotifsInstallation.Fait) return (false, _t.T("ouInstaller.motif." + motif));

            string complet = Path.GetFullPath(Environment.ExpandEnvironmentVariables(d));
            if (RepereInstallation.Lire(complet, _r) != null) return (true, _t.T("ouInstaller.dejaLa"));

            const double UnGo = 1024d * 1024 * 1024;
            long? libre = _libre(complet);
            double besoin = _r.PlaceJeuGo;
            if (libre is not long octets) return (true, _t.T("ouInstaller.place", besoin));
            return octets / UnGo < besoin
                ? (false, _t.T("ouInstaller.placeManque", besoin, octets / UnGo))
                : (true, _t.T("ouInstaller.placeLibre", besoin, octets / UnGo));
        }

        /// <summary>Installe hors du fil de l'interface. Rend la phrase d'échec, ou vide si c'est fait.</summary>
        public async Task<string> InstallerAsync(string dossier)
        {
            try
            {
                ResultatInstallation res = await Task.Run(() => _installateur.Installer(dossier.Trim(), _exeSource)).ConfigureAwait(false);
                Console.WriteLine($"[Launcher] installation={res.Motif}");
                if (!res.Reussie) return _t.T("ouInstaller.motif." + res.Motif);
                Faite = res;
                return "";
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Launcher] Installation impossible : {e.GetType().Name} : {e.Message}");
                return _t.T("ouInstaller.motif." + MotifsInstallation.Disque);
            }
        }
    }
}

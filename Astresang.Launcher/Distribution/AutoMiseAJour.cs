using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Manifeste;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Ce que l'auto-mise à jour a trouvé.</summary>
    public sealed record EtatAutoMiseAJour(bool AJour, string Version, string? Preparation, ListeFichiers? Liste)
    {
        /// <summary>La version publiée a été refusée sur ce PC (elle n'y démarrait pas) : on garde celle qui tourne.</summary>
        public bool Refusee { get; init; }
        internal PreuveBascule? Preuve { get; init; }
    }

    /// <summary>
    /// La mise à jour du launcher par lui-même [11.5, B1] : la nouvelle version est téléchargée <b>à côté</b> (dossier de
    /// préparation), chaque fichier vérifié par son empreinte (liste signée). Le plan et les sauvegardes sont écrits
    /// avant le remplacement. Le gardien attend l'arrêt du lanceur et pose les nouveaux fichiers.
    /// La version précédente reste à côté pour le retour arrière (S8.17, étape DL-15).
    /// </summary>
    public sealed class AutoMiseAJour
    {
        private readonly ServiceDistribution _service;

        public AutoMiseAJour(ServiceDistribution service, string? dossierLauncher = null, string? exeActuel = null)
        {
            _service = service;
            ExeActuel = exeActuel ?? Environment.ProcessPath ?? "";
            DossierLauncher = dossierLauncher ?? Path.GetDirectoryName(ExeActuel) ?? AppContext.BaseDirectory;
        }

        public string DossierLauncher { get; }
        public string ExeActuel { get; }

        /// <summary>Démarre un processus (remplaçable pour les tests).</summary>
        public Func<ProcessStartInfo, Process?> Demarrer { get; init; } = Process.Start;

        /// <summary>
        /// Vrai si la bascule change le programme lui-même. Sinon (les licences qu'une installation neuve n'a pas encore),
        /// rien à relancer ni à garder : le passage continue. Trouvé à l'essai du lot L01 : le premier « Jouer » d'un
        /// joueur neuf redémarrait le launcher au lieu de télécharger le jeu.
        /// </summary>
        public bool ExeABouge { get; private set; }

        /// <summary>Le suivi de la bascule (retour arrière du launcher, lot L01).</summary>
        public Bascule Bascule => new(DossierLauncher, _service.Reglages, _service.Trousseau,
            _service.DossierEtatExplicite, _service.DossierEtat);

        private string Preparation => Path.Combine(DossierLauncher, _service.Reglages.DossierPreparation);

        /// <summary>
        /// Lit la liste du paquet « launcher » ; si un fichier diffère de ce qui tourne, prépare la nouvelle version dans
        /// le dossier de préparation (téléchargée, vérifiée, rien de remplacé encore).
        /// </summary>
        public async Task<EtatAutoMiseAJour> PreparerAsync(IProgress<ProgresDistribution>? progres, CancellationToken cancel)
        {
            string paquet = _service.Reglages.PaquetLauncher;
            var source = _service.NouvelleSource();
            var c = await _service.LireCatalogueAsync(source, new[] { paquet }, cancel).ConfigureAwait(false);
            if (!c.Listes.TryGetValue(paquet, out ListeFichiers? liste))
                throw new DistributionException(MotifsDistribution.PaquetAbsent, paquet);

            bool aJour = liste.Fichiers.All(f =>
            {
                string chemin = CheminSur.Resoudre(DossierLauncher, f.Chemin);
                var info = new FileInfo(chemin);
                return info.Exists && info.Length == f.Taille && Empreinte.DeFichier(chemin) == f.Empreinte;
            });
            if (aJour) return new EtatAutoMiseAJour(true, liste.Version, null, liste);
            // Lot L01 : une version qui n'a pas démarré sur ce PC ne se réinstalle pas d'elle-même (un autre contenu, oui).
            if (Bascule.EstRefusee(liste)) return new EtatAutoMiseAJour(true, liste.Version, null, liste) { Refusee = true };

            // Les fichiers déjà bons du launcher servent de copies locales : seul ce qui change se télécharge.
            Directory.CreateDirectory(Preparation);
            foreach (EntreeFichier f in liste.Fichiers)
            {
                string actuel = CheminSur.Resoudre(DossierLauncher, f.Chemin);
                string prepare = CheminSur.Resoudre(Preparation, f.Chemin);
                if (!File.Exists(prepare) && File.Exists(actuel) && new FileInfo(actuel).Length == f.Taille && Empreinte.DeFichier(actuel) == f.Empreinte)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(prepare)!);
                    File.Copy(actuel, prepare);
                }
            }
            var unique = new Catalogue { Paquets = c.Paquets, Listes = new Dictionary<string, ListeFichiers> { [paquet] = liste }, Absents = Array.Empty<string>() };
            await _service.AppliquerCatalogueAsync(source, Preparation, unique, reparer: true, progres, cancel).ConfigureAwait(false);
            return new EtatAutoMiseAJour(false, liste.Version, Preparation, liste)
            {
                Preuve = new(c.Octets, c.Signature, c.ListesBrutes[paquet]),
            };
        }

        /// <summary>
        /// Prépare la bascule après vérification des fichiers. Les fichiers d'accompagnement seuls peuvent
        /// être posés sur place. Si un exécutable change, le gardien applique le plan.
        /// </summary>
        public string Basculer(EtatAutoMiseAJour etat)
        {
            if (etat.AJour || etat.Preparation == null || etat.Liste == null) return ExeActuel;
            var bascule = Bascule;
            ExeABouge = etat.Liste.Fichiers.Any(ExeDifferent);
            try
            {
                if (bascule.EnAttente() != null)
                    throw new IOException("Une bascule du launcher est déjà en attente.");

                var changements = new List<FichierBascule>();
                foreach (EntreeFichier f in etat.Liste.Fichiers)
                {
                    string prepare = CheminSur.Resoudre(etat.Preparation, f.Chemin);
                    if (Empreinte.DeFichier(prepare) != f.Empreinte)
                        throw new DistributionException(MotifsDistribution.Empreinte, f.Chemin);
                    string cible = CheminSur.Resoudre(DossierLauncher, f.Chemin);
                    bool existe = File.Exists(cible);
                    if (existe && Empreinte.DeFichier(cible) == f.Empreinte) continue;
                    changements.Add(new FichierBascule { Chemin = f.Chemin, AvaitUnPrecedent = existe, Empreinte = f.Empreinte });
                }

                if (changements.Count == 0) return ExeActuel;
                var plan = new TemoinBascule
                {
                    VersionDe = VersionMinimale.DuLauncher(),
                    VersionVers = etat.Version,
                    Contenu = Bascule.ContenuDe(etat.Liste),
                    ExeAvant = Relatif(ExeActuel),
                    ExeApres = Relatif(ExeAApres(etat.Liste)),
                    Preparation = Relatif(etat.Preparation),
                    EnCours = true,
                    Fichiers = changements,
                };
                if (ExeABouge && Installation.PaquetJoueur.Est && Installation.PointEntree.EstInstalle(DossierLauncher))
                    new Installation.Installateur(Installation.ReglagesInstallation.Charger(DossierLauncher))
                        .MigrerRaccourcis(DossierLauncher, ExeActuel);
                bascule.Preparer(plan, etat.Preuve ?? throw new IOException("Preuve de publication manquante."), ExeABouge);
                if (!ExeABouge)
                {
                    bascule.Installer(plan);
                    bascule.Confirmer();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DistributionException or ManifesteException
                                      or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
            {
                throw new DistributionException(MotifsDistribution.Bascule, e.Message, e);
            }
            return ExeAApres(etat.Liste);
        }

        /// <summary>
        /// L'exe à relancer : celui qui tourne s'il est dans la liste ; sinon (le launcher a changé de nom, DL-11) le
        /// premier <c>.exe</c> de la liste.
        /// </summary>
        public string ExeAApres(ListeFichiers liste)
            => CheminSur.Resoudre(DossierLauncher, ChoisirExe(liste, Relatif(ExeActuel)));

        internal static string ChoisirExe(ListeFichiers liste, string exeActuel)
        {
            string nom = Path.GetFileName(exeActuel);
            EntreeFichier? meme = liste.Fichiers.FirstOrDefault(f => string.Equals(Path.GetFileName(f.Chemin), nom, StringComparison.OrdinalIgnoreCase));
            EntreeFichier? exe = meme ?? liste.Fichiers.FirstOrDefault(f => f.Chemin.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            return exe?.Chemin ?? exeActuel;
        }

        /// <summary>Relance le launcher basculé (il attend la fin de celui-ci grâce au pid).</summary>
        public Process? Relancer(string exe, IEnumerable<string>? arguments = null)
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = DossierLauncher };
            info.ArgumentList.Add(_service.Reglages.ArgumentApresMaj);
            info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (string a in arguments ?? Array.Empty<string>()) info.ArgumentList.Add(a);
            return Demarrer(info);
        }

        /// <summary>Confie la bascule et la relance au gardien préparé avant tout remplacement.</summary>
        public Process RelancerGarde()
        {
            var bascule = new Bascule(DossierLauncher, _service.Reglages, _service.Trousseau,
                _service.DossierEtatExplicite, _service.DossierEtat) { Demarrer = Demarrer };
            try { return bascule.DemarrerGardien() ?? throw new DistributionException(MotifsDistribution.Bascule); }
            catch (ManifesteException e) { throw new DistributionException(MotifsDistribution.Bascule, e.Message, e); }
        }

        private bool ExeDifferent(EntreeFichier f)
        {
            if (!f.Chemin.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            string chemin = CheminSur.Resoudre(DossierLauncher, f.Chemin);
            return !File.Exists(chemin) || Empreinte.DeFichier(chemin) != f.Empreinte;
        }

        private string Relatif(string chemin) => Path.GetRelativePath(DossierLauncher, chemin).Replace('\\', '/');

        /// <summary>Au démarrage après une bascule : attend que l'ancien launcher soit fermé (au plus <paramref name="attente"/>).</summary>
        public static void AttendreAncien(string[] args, string argument, TimeSpan attente)
        {
            int i = Array.IndexOf(args, argument);
            if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid)) return;
            try
            {
                using var p = Process.GetProcessById(pid);
                p.WaitForExit((int)attente.TotalMilliseconds);
            }
            catch (ArgumentException) { /* déjà fermé */ }
        }

        /// <summary>
        /// Le retour arrière (S8.17, branché par DL-15) : remet chaque <c>.precedent</c> à sa place. Rend le nombre de
        /// fichiers remis.
        /// </summary>
        public int Revenir(ListeFichiers liste)
        {
            int n = 0;
            foreach (EntreeFichier f in liste.Fichiers)
            {
                string cible = CheminSur.Resoudre(DossierLauncher, f.Chemin);
                string precedent = cible + _service.Reglages.SuffixePrecedent;
                if (!File.Exists(precedent)) continue;
                if (File.Exists(cible)) Bascule.CopierDurablement(cible, cible + _service.Reglages.SuffixeAnnule);
                Bascule.CopierDurablement(precedent, cible);
                n++;
            }
            return n;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Lancement;

namespace Astresang.Launcher.Distribution
{
    /// <summary>Comment s'est fini le passage des mises à jour au lancement.</summary>
    public static class IssuesMiseAJour
    {
        /// <summary>Tout est à la version publiée (ou rien n'était à faire).</summary>
        public const string AJour = "a-jour";
        /// <summary>Le launcher s'est mis à jour : il faut relancer <see cref="IssueMiseAJour.ExeARelancer"/> et quitter.</summary>
        public const string Relancer = "relancer";
        /// <summary>Pas de clé ou pas d'adresse (avant DL-06 et la mise en ligne) : rien n'est vérifié, le jeu se lance.</summary>
        public const string NonConfiguree = "non-configuree";
        /// <summary>Dépôt injoignable et rien d'exigé par le serveur : on joue avec ce qu'on a.</summary>
        public const string HorsLigne = "hors-ligne";
        /// <summary>Le serveur exige une version qu'on n'a pas pu poser : « mise à jour en panne, l'équipe est prévenue ».</summary>
        public const string Panne = "panne";
    }

    public sealed record IssueMiseAJour(string Issue, string Motif = "", ResultatDistribution? Resultat = null, string? ExeARelancer = null)
    {
        public bool PeutJouer => Issue is IssuesMiseAJour.AJour or IssuesMiseAJour.NonConfiguree or IssuesMiseAJour.HorsLigne;

        /// <summary>Pour le motif « place » : octets demandés et libres.</summary>
        public long Besoin { get; init; }
        public long Libre { get; init; }

        /// <summary>L'auto-mise à jour qui vient de basculer (issue « relancer ») : elle connaît le gardien.</summary>
        public AutoMiseAJour? Auto { get; init; }

        /// <summary>DL-08b : le fichier en cause (chemin relatif au jeu), vide si la panne n'en vise pas un.</summary>
        public string Detail { get; init; } = "";

        /// <summary>DL-08b : les fichiers restés manquants, chacun avec sa cause (vide si ce n'est pas un téléchargement).</summary>
        public IReadOnlyList<EchecFichier> Echecs { get; init; } = Array.Empty<EchecFichier>();
    }

    /// <summary>
    /// Le passage complet « comme tout launcher de MMO » [1.7] : exigences du serveur [B5], le launcher d'abord (il se
    /// met à jour puis se relance), puis le chargeur de mods, le client, le mod et les packs choisis (HD, 4K).
    /// </summary>
    public sealed class MiseAJourAuLancement
    {
        private readonly ServiceDistribution? _service;

        public MiseAJourAuLancement(ServiceDistribution? service) => _service = service;

        public string? DossierLauncher { get; init; }
        public string? ExeLauncher { get; init; }
        public string VersionLauncher { get; init; } = VersionMinimale.DuLauncher();
        public ExigencesServeur Exigences { get; init; } = ExigencesServeur.Aucune;
        public bool AvecLauncher { get; init; } = true;

        /// <summary>
        /// DL-08b : le journal du launcher (une ligne par essai raté : fichier, cause, essai, détail technique), par défaut la
        /// console recopiée dans <c>launcher.log</c>. Les phrases viennent de <c>textes-installation.fr.json</c>.
        /// </summary>
        public Action<string> Journal { get; init; } = Console.WriteLine;

        /// <summary>Les phrases (journal et explication de la panne).</summary>
        public UI.Installation.SuiviMiseAJour Textes { get; init; } = new();

        public IEnumerable<string> Paquets(bool hd, bool k4)
        {
            if (_service == null) yield break;
            var r = _service.Reglages;
            foreach (string p in r.PaquetsDeBase) yield return p;
            if (hd) yield return r.PaquetHd;
            if (k4) yield return r.Paquet4k;
        }

        public async Task<IssueMiseAJour> FaireAsync(string racineJeu, bool hd, bool k4, IProgress<ProgresDistribution>? progres, CancellationToken cancel)
        {
            if (_service == null) return new IssueMiseAJour(IssuesMiseAJour.NonConfiguree);
            _service.SurEchec ??= echec => Journal(Textes.LigneJournal(echec));
            try
            {
                if (AvecLauncher)
                {
                    var auto = new AutoMiseAJour(_service, DossierLauncher, ExeLauncher);
                    EtatAutoMiseAJour etat;
                    try { etat = await auto.PreparerAsync(progres, cancel).ConfigureAwait(false); }
                    catch (DistributionException e) when (e.Motif == MotifsDistribution.PaquetAbsent) { etat = new EtatAutoMiseAJour(true, "", null, null); }
                    if (!etat.AJour)
                    {
                        string exe = auto.Basculer(etat);
                        // Seuls des fichiers d'à côté ont changé : rien à relancer, on continue (téléchargement du jeu…).
                        if (auto.ExeABouge) return new IssueMiseAJour(IssuesMiseAJour.Relancer, "", null, exe) { Auto = auto };
                    }
                    if (etat.Refusee) Journal($"[Launcher] Version {etat.Version} du launcher refusée sur ce PC (elle n'y démarrait pas) : celle-ci reste.");
                }

                ResultatDistribution res = await _service.AppliquerAsync(racineJeu, Paquets(hd, k4).ToList(), reparer: false, progres, cancel).ConfigureAwait(false);
                Packs.PaquetsTextures.PoserReperes(racineJeu, _service.Reglages, res.Listes);
                var verdict = VersionMinimale.Juger(Exigences, VersionLauncher, res.Serie, res.Versions);
                return verdict.Permis
                    ? new IssueMiseAJour(IssuesMiseAJour.AJour, "", res)
                    : new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.VersionMinimale + ":" + string.Join(",", verdict.Manques), res);
            }
            catch (DistributionException e) when (e.Motif is MotifsDistribution.Injoignable)
            {
                var etat = EtatInstallation.Charger(_service.DossierEtat, racineJeu);
                var verdict = VersionMinimale.Juger(Exigences, VersionLauncher, etat.Serie, etat.Paquets);
                return verdict.Permis
                    ? new IssueMiseAJour(IssuesMiseAJour.HorsLigne, e.Motif)
                    : new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.VersionMinimale + ":" + string.Join(",", verdict.Manques));
            }
            catch (DistributionException e)
            {
                var issue = new IssueMiseAJour(IssuesMiseAJour.Panne, e.Motif) { Detail = e.Detail, Echecs = e.Echecs, Besoin = e.Besoin, Libre = e.Libre };
                if (e.Echecs.Count > 0) Journal(Textes.LigneJournalPanne(issue));
                return issue;
            }
            catch (Astresang.Manifeste.ManifesteException e)
            {
                return new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.Liste + ":" + e.Motif);
            }
        }
    }

    /// <summary>
    /// L'étape « mise-a-jour » de la chaîne de lancement (à brancher par <c>InsererAvant("client", …)</c>, hors de la zone
    /// DL-08 : noté pour le plan). Elle refuse de lancer le jeu si une mise à jour exigée est en panne ; hors ligne ou non
    /// configurée, elle laisse passer.
    /// </summary>
    public sealed class EtapeMiseAJour : IEtapeLancement
    {
        public const string NomEtape = "mise-a-jour";
        private readonly Func<ContexteLancement, CancellationToken, Task<IssueMiseAJour>> _faire;

        public EtapeMiseAJour(Func<ContexteLancement, CancellationToken, Task<IssueMiseAJour>> faire) => _faire = faire;

        public string Nom => NomEtape;

        public async Task<ResultatEtape> Executer(ContexteLancement contexte, CancellationToken annuler)
        {
            IssueMiseAJour issue = await _faire(contexte, annuler).ConfigureAwait(false);
            contexte.Extra[NomEtape] = issue;
            if (issue.PeutJouer) return ResultatEtape.Suite();
            return ResultatEtape.Refus(issue.Issue == IssuesMiseAJour.Relancer ? IssuesMiseAJour.Relancer : "mise-a-jour-en-panne");
        }
    }
}

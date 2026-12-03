using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Installation;
using Astresang.Launcher.Rapports;

namespace Astresang.Launcher.Lancement
{
    /// <summary>
    /// Les étapes prêtes des chantiers DL-08, DL-11 et DL-15, branchées dans la chaîne de la nouvelle fenêtre
    /// (recette DL-17, branche d'essai) :
    /// <list type="bullet">
    /// <item>« premier-telechargement », avant « client » : launcher installé (repère de DL-11) mais jeu absent ; la
    /// première fois, la liste signée pose chargeur, client et mod dans <c>jeu\</c>. Rien d'autre (aucun fichier à
    /// contrôler : il n'y en a pas encore).</item>
    /// <item>« mise-a-jour », <b>après « controle »</b> (DL-12 : sinon une mise à jour réparerait en silence un fichier
    /// trafiqué avant son signal), sinon après « client » ; puis <c>ChargeurMods.Preparer</c> (Loader.cfg, DL-11).</item>
    /// <item>« rapports », après « surveillance » (DL-15) : fiche « Plantage » et retour arrière à la fermeture du jeu.</item>
    /// </list>
    /// Sans clé ni dépôt (avant DL-06), la mise à jour dit « non configurée » et le jeu se lance comme avant.
    /// </summary>
    public static class BranchementsLanceur
    {
        public const string PremierTelechargement = "premier-telechargement";

        public static ChaineLancement Brancher(ChaineLancement chaine, Action<string>? annonce = null, string? dossierLauncher = null,
                                               Reseau.ITransportLanceur? transport = null)
        {
            string dossier = dossierLauncher ?? AppContext.BaseDirectory;
            var faire = Faire(dossier, transport);

            if (chaine.Noms.Contains(EtapesParDefaut.Client))
                chaine.InsererAvant(EtapesParDefaut.Client, new EtapePremierTelechargement(dossier, faire));

            string apres = chaine.Noms.Contains(Controle.EtapeControle.NomEtape) ? Controle.EtapeControle.NomEtape : EtapesParDefaut.Client;
            if (chaine.Noms.Contains(apres))
                chaine.InsererApres(apres, new EtapeAvecExplication(new EtapeMiseAJour((c, annuler) => faire(RacineDe(c.CheminClient), c, annuler)), dossier));

            if (chaine.Noms.Contains(EtapesParDefaut.Surveillance))
            {
                var rapports = new EtapeRapports();
                if (annonce != null) rapports.Annonce += annonce;
                chaine.InsererApres(EtapesParDefaut.Surveillance, rapports);
            }
            return chaine;
        }

        internal static string RacineDe(string cheminClient) => Path.GetDirectoryName(cheminClient) ?? cheminClient;

        /// <summary>
        /// DL-18 (défaut n° 10 de la recette DL-17) : les versions des paquets posés dans ce dossier de jeu (état noté par la
        /// mise à jour), données au jeu par la variable <c>jeu.variable_versions</c> (« chargeur=…;client=…;mod=1.5.0 ») :
        /// le mod dit la version du paquet publié. Rien de connu (copie de développement, jamais mise à jour) : rien posé.
        /// </summary>
        public static void PoserVersions(ContexteLancement c, ReglagesDistribution r, string? dossierEtat = null)
        {
            string variable = r.VariableVersions.Trim();
            if (variable.Length == 0 || c.CheminClient.Length == 0) return;
            try
            {
                var etat = EtatInstallation.Charger(dossierEtat ?? r.DossierEtat, RacineDe(c.CheminClient));
                if (etat.Paquets.Count == 0) return;
                c.Environnement[variable] = string.Join(";", etat.Paquets.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Console.WriteLine($"[Launcher] Versions des paquets non lues : {ex.Message}");
            }
        }

        /// <summary>DL-18 (défaut n° 3) : la progression de la mise à jour vers la barre du bas, si quelqu'un écoute.</summary>
        internal static IProgress<ProgresDistribution>? ProgresPour(ContexteLancement? c, string dossierLauncher)
            => c?.Avancement is { } dire
                ? new ProgresAvancement(dire, new UI.Installation.SuiviMiseAJour(), ReglagesDistribution.Charger(dossierLauncher).IntervalleProgression)
                : null;

        /// <summary>
        /// Correctif DL-08b : une panne de téléchargement dit au joueur le fichier et la cause (phrases de
        /// <c>textes-installation.fr.json</c>), par la phrase propre du refus (<see cref="UI.Controle.MessageRefus"/>).
        /// </summary>
        internal static void Expliquer(ContexteLancement c, IssueMiseAJour issue)
        {
            if (issue.Issue != IssuesMiseAJour.Panne) return;
            var textes = new UI.Installation.SuiviMiseAJour();
            if (issue.Echecs.Count > 0)
            {
                UI.Controle.MessageRefus.Poser(c, textes.Issue(issue) + " " + textes.Explication(issue));
                return;
            }
            // Lot L01 : ce que le joueur peut régler lui-même (place, jeu ouvert, disque…) se dit, au lieu de « en panne ».
            string motif = issue.Motif.Split(':')[0];
            if (motif == MotifsDistribution.Place) UI.Controle.MessageRefus.Poser(c, textes.Place(issue.Besoin, issue.Libre));
            else if (motif.Length > 0 && textes.T.A("maj.motif." + motif)) UI.Controle.MessageRefus.Poser(c, textes.T.T("maj.motif." + motif));
        }

        /// <summary>Le passage complet de DL-08 sur ce dossier de jeu, puis le chargeur de mods de DL-11.</summary>
        private static Func<string, ContexteLancement?, CancellationToken, Task<IssueMiseAJour>> Faire(
            string dossierLauncher, Reseau.ITransportLanceur? transport) => async (racine, contexte, annuler) =>
        {
            var service = ServiceDistribution.SiConfiguree(dossierLauncher);
            // L01 [B5] : ce que le serveur exige, par le même fil que le reste (relais compris).
            var exigences = ExigencesServeur.Aucune;
            if (service != null)
            {
                var fil = transport ?? new Reseau.TransportHttp();
                string relais = fil is Reseau.TransportHttp http ? http.Base + "|" + UI.LauncherPreferences.ServerHost : "";
                string cle = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(dossierLauncher)).ToUpperInvariant() + "\n" + relais)));
                string cache = Path.Combine(service.DossierEtat, "exigences", cle + ".json");
                var lues = await VersionMinimale.LireAvecCacheAsync(fil, cache,
                    Socle.ReglagesLanceur.Actuels.DelaiRequete, annuler).ConfigureAwait(false);
                if (lues == null) return new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.VersionMinimale);
                exigences = lues;
            }
            var passage = new MiseAJourAuLancement(service)
            {
                Exigences = exigences,
                DossierLauncher = dossierLauncher,
                ExeLauncher = Environment.ProcessPath,
                // Le launcher ne se remplace que s'il est installé (sinon : une copie de développement, laissée telle quelle).
                AvecLauncher = PointEntree.EstInstalle(dossierLauncher),
            };
            var issue = await passage.FaireAsync(racine, UI.LauncherPreferences.PackHd, UI.LauncherPreferences.Pack4k, ProgresPour(contexte, dossierLauncher), annuler).ConfigureAwait(false);
            Console.WriteLine($"[Launcher] Mise à jour : {issue.Issue} {issue.Motif} {issue.Detail}".TrimEnd());

            if (issue.Issue == IssuesMiseAJour.Relancer && issue.Auto is { } auto)
            {
                try
                {
                    using var gardien = auto.RelancerGarde();
                    Console.WriteLine("[Launcher] Le gardien prend en charge la mise à jour.");
                    Environment.Exit(0);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                          or System.ComponentModel.Win32Exception or DistributionException)
                {
                    return new IssueMiseAJour(IssuesMiseAJour.Panne, MotifsDistribution.Bascule) { Detail = e.Message };
                }
            }

            if (issue.PeutJouer && Directory.Exists(racine))
            {
                var ch = ChargeurMods.Preparer(racine);
                Console.WriteLine($"[Launcher] Chargeur de mods : {ch.Motif}");
            }
            return issue;
        };
    }

    /// <summary>
    /// La première fois seulement : launcher installé, jeu pas encore là. Le dossier du jeu est celui du repère
    /// d'installation (<c>jeu\</c> à côté du launcher).
    /// </summary>
    public sealed class EtapePremierTelechargement : IEtapeLancement
    {
        private readonly string _dossier;
        private readonly Func<string, ContexteLancement?, CancellationToken, Task<IssueMiseAJour>> _faire;

        public EtapePremierTelechargement(string dossierLauncher, Func<string, CancellationToken, Task<IssueMiseAJour>> faire)
            : this(dossierLauncher, (racine, _, annuler) => faire(racine, annuler)) { }

        /// <summary>DL-18 : <paramref name="faire"/> reçoit aussi le contexte (la progression part vers la barre du bas).</summary>
        public EtapePremierTelechargement(string dossierLauncher, Func<string, ContexteLancement?, CancellationToken, Task<IssueMiseAJour>> faire)
        {
            _dossier = dossierLauncher;
            _faire = faire;
        }

        public string Nom => BranchementsLanceur.PremierTelechargement;

        public async Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            if (!PointEntree.EstInstalle(_dossier)) return ResultatEtape.Suite();
            var r = ReglagesInstallation.Charger(_dossier);
            string jeu = RepereInstallation.JeuACote(_dossier, r);
            // L01 : l'exe arrive avant son dossier de données ; coupé entre les deux, le premier téléchargement doit reprendre
            // (sinon « jeu introuvable » pour toujours).
            var lanceur = Socle.ReglagesLanceur.Actuels;
            if (File.Exists(Path.Combine(jeu, ReglagesDistribution.Charger(_dossier).ExeDuJeu))
                && (!lanceur.ExigerDossierDonnees || Directory.Exists(Path.Combine(jeu, lanceur.DossierDonneesDuJeu))))
                return ResultatEtape.Suite();

            Directory.CreateDirectory(jeu);
            var issue = await _faire(jeu, c, annuler).ConfigureAwait(false);
            c.Extra[Nom] = issue;
            BranchementsLanceur.Expliquer(c, issue);
            // Rien téléchargé (pas de clé, hors ligne) : l'étape « client » dira « jeu introuvable », comme avant.
            return issue.Issue == IssuesMiseAJour.Panne ? ResultatEtape.Refus("mise-a-jour-en-panne") : ResultatEtape.Suite();
        }
    }

    /// <summary>
    /// Correctif DL-08b : l'étape « mise-a-jour » de DL-08, plus la phrase qui dit le fichier et la cause d'une panne ;
    /// DL-18 : puis, si le jeu peut partir, les versions des paquets posés données au jeu (<see cref="BranchementsLanceur.PoserVersions"/>).
    /// </summary>
    public sealed class EtapeAvecExplication : IEtapeLancement
    {
        private readonly EtapeMiseAJour _etape;
        private readonly string? _dossierLauncher;

        public EtapeAvecExplication(EtapeMiseAJour etape, string? dossierLauncher = null)
        {
            _etape = etape;
            _dossierLauncher = dossierLauncher;
        }

        public string Nom => _etape.Nom;

        public async Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            var r = await _etape.Executer(c, annuler).ConfigureAwait(false);
            if (!r.Ok && c.Extra.TryGetValue(EtapeMiseAJour.NomEtape, out var i) && i is IssueMiseAJour issue) BranchementsLanceur.Expliquer(c, issue);
            if (r.Ok && _dossierLauncher != null) BranchementsLanceur.PoserVersions(c, ReglagesDistribution.Charger(_dossierLauncher));
            return r;
        }
    }

    /// <summary>
    /// DL-18 (défaut n° 3 de la recette DL-17) : la progression d'une mise à jour redite en phrase (« Téléchargement… 1,2 Go
    /// sur 13 Go (9 %) ») et en fraction pour la barre du bas. Le téléchargement en donne des milliers par seconde, de
    /// plusieurs fils : on n'en redit qu'un par <c>progression.intervalle_ms</c>, plus chaque changement de phase et la fin.
    /// </summary>
    public sealed class ProgresAvancement : IProgress<ProgresDistribution>
    {
        private readonly Action<string, double?> _dire;
        private readonly UI.Installation.SuiviMiseAJour _textes;
        private readonly long _intervalleMs;
        private readonly Func<long> _horlogeMs;
        private readonly object _verrou = new();
        private PhaseDistribution? _phase;
        private long? _dernier;

        public ProgresAvancement(Action<string, double?> dire, UI.Installation.SuiviMiseAJour textes, TimeSpan intervalle, Func<long>? horlogeMs = null)
        {
            _dire = dire;
            _textes = textes;
            _intervalleMs = (long)intervalle.TotalMilliseconds;
            _horlogeMs = horlogeMs ?? (() => Environment.TickCount64);
        }

        public void Report(ProgresDistribution p)
        {
            lock (_verrou)
            {
                long maintenant = _horlogeMs();
                bool autrePhase = _phase != p.Phase;
                if (!autrePhase && p.Phase != PhaseDistribution.Fini && _dernier is long d && maintenant - d < _intervalleMs) return;
                _phase = p.Phase;
                _dernier = maintenant;
                // Une fraction seulement quand elle veut dire quelque chose (octets téléchargés ou vérifiés) ; sinon barre « en cours ».
                double? fraction = p.Phase is PhaseDistribution.Telechargement or PhaseDistribution.Verification && p.Total > 0 ? p.Fraction
                    : p.Phase == PhaseDistribution.Fini ? 1 : null;
                _dire(_textes.Phase(p), fraction);
            }
        }
    }
}

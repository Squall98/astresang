using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Distribution;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Rapports
{
    /// <summary>Ce dont l'étape « rapports » a besoin (remplaçable pièce par pièce dans les tests).</summary>
    public sealed class ServicesRapports
    {
        public ReglagesRapports Reglages { get; init; } = ReglagesRapports.Charger();
        public TextesLanceur Textes { get; init; } = ReglagesRapports.Textes();
        public EnvoiRapports? Envoi { get; init; }
        public NettoyageRapport Nettoyage { get; init; } = new();
        public JournalLanceur Journal { get; init; } = JournalLanceur.Actuel;

        /// <summary>Le suivi des lancements et le retour arrière (mêmes réglages et même dossier d'état que les mises à jour).</summary>
        public RetourArriere RetourArriere { get; init; } = DuLauncher();

        /// <summary>Le dossier d'installation du jeu (celui des mises à jour) à partir du chemin de <c>Dofus.exe</c>.</summary>
        public Func<string, string> RacineDuJeu { get; init; } = exe => Path.GetDirectoryName(exe) ?? exe;

        public Func<DateTime> Maintenant { get; init; } = () => DateTime.Now;
        public Func<DateTimeOffset> Horloge { get; init; } = () => DateTimeOffset.Now;
        public string VersionLauncher { get; init; } = VersionMinimale.DuLauncher();

        public EnvoiRapports EnvoiOuDefaut => Envoi ?? new EnvoiRapports(null, Reglages);

        private static RetourArriere DuLauncher()
        {
            var r = ReglagesDistribution.Charger();
            return new RetourArriere(r.DossierEtat, r);
        }
    }

    /// <summary>Ce que l'étape a fait à la fermeture du jeu (pour l'écran, les tests et le journal du launcher).</summary>
    public sealed record ResultatRapports(
        VerdictFin Verdict, ReponseLanceur? Plantage, bool PlantageGarde, IssueLancement? Lancement, ReponseLanceur? Alerte, string? Annonce);

    /// <summary>
    /// Après « surveillance », attend la fermeture du jeu en fond, lit le journal et note le résultat du lancement
    /// pour le retour arrière local. Avec l'envoi automatique activé, reprend aussi la file d'attente au démarrage
    /// et transmet les fiches « Plantage » et les alertes de retour arrière.
    /// </summary>
    public sealed class EtapeRapports : IEtapeLancement
    {
        public const string NomEtape = "rapports";
        public const string CleSuivi = "rapports.suivi";

        private readonly ServicesRapports _s;

        public EtapeRapports(ServicesRapports? s = null) => _s = s ?? new ServicesRapports();

        public string Nom => NomEtape;

        /// <summary>Une phrase pour le joueur (plantage signalé, retour arrière fait), levée hors du fil de l'interface.</summary>
        public event Action<string>? Annonce;

        public Task<ResultatEtape> Executer(ContexteLancement c, CancellationToken annuler)
        {
            if (c.Processus is not { } jeu) return Task.FromResult(ResultatEtape.Suite());
            DateTime depart = _s.Maintenant();
            var chrono = Stopwatch.StartNew();
            var suivi = Task.Run(async () =>
            {
                try
                {
                    if (_s.Reglages.EnvoiAutomatique)
                        await _s.EnvoiOuDefaut.RenvoyerEnAttenteAsync(c.Jeton, c.Appareil).ConfigureAwait(false);
                    await jeu.Fin.ConfigureAwait(false);
                    chrono.Stop();
                    return await ApresLeJeuAsync(c, depart, chrono.Elapsed).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _s.Journal.Noter($"[Rapports] Suivi du jeu interrompu : {ex.GetType().Name} : {ex.Message}");
                    return null;
                }
            });
            c.Extra[CleSuivi] = suivi;
            return Task.FromResult(ResultatEtape.Suite());
        }

        /// <summary>Ce qui se passe une fois le jeu fermé (public pour les tests et pour un lancement par l'ancienne fenêtre).</summary>
        public async Task<ResultatRapports> ApresLeJeuAsync(ContexteLancement c, DateTime depart, TimeSpan duree)
        {
            var r = _s.Reglages;
            string dossier = LecteurJournal.Dossier(c.CheminClient, r);
            int pid = c.Processus?.Id ?? 0;

            // Le mod peut finir d'écrire son résumé juste après la fermeture : quelques relectures courtes.
            SessionJeu? session = null;
            for (int i = 0; i < r.Relectures && session == null; i++)
            {
                if (i > 0) await Task.Delay(r.Relecture).ConfigureAwait(false);
                session = LecteurJournal.Trouver(dossier, pid, depart - r.MargeDebut);
            }
            var lecture = LecteurJournal.Lire(session, r);
            var verdict = FichePlantage.Juger(lecture, duree, r);
            _s.Journal.Noter($"[Rapports] Jeu fermé après {duree.TotalSeconds:0} s : {verdict.Motif}" +
                             (session != null ? $" (session {session.Nom})" : "") + (verdict.LancementRate ? ", lancement raté" : ""));

            var envoi = _s.EnvoiOuDefaut;
            ReponseLanceur? plantage = null;
            bool garde = false;
            string? annonce = null;
            if (verdict.Plantage && r.EnvoiAutomatique)
            {
                var corps = FichePlantage.Corps(lecture, verdict, duree, r, _s.Textes, _s.Nettoyage, _s.VersionLauncher, c.Idioma, _s.Horloge());
                (plantage, garde) = await envoi.EnvoyerOuGarderAsync(r.RoutePlantage, corps, c.Jeton, c.Appareil).ConfigureAwait(false);
                annonce = _s.Textes.T(plantage.Ok ? "rapports.plantage.envoye" : "rapports.plantage.garde");
                _s.Journal.Noter($"[Rapports] Fiche « Plantage » {(plantage.Ok ? "envoyée (n° " + plantage.Nombre("id") + ", x" + plantage.Nombre("occurrences") + ")" : garde ? "gardée pour plus tard" : "refusée (" + plantage.Motif + ")")}.");
            }

            // Le suivi des lancements et le retour arrière (S8.17).
            IssueLancement? issue = null;
            ReponseLanceur? alerte = null;
            try
            {
                string racine = _s.RacineDuJeu(c.CheminClient);
                issue = _s.RetourArriere.Noter(racine, verdict.LancementRate, verdict.Motif);
                if (issue.Retour is { } fait)
                {
                    string de = fait.Paquet + " " + fait.VersionDe, vers = fait.Paquet + " " + fait.VersionVers;
                    _s.Journal.Noter($"[Rapports] Retour arrière : {de} → {vers} ({fait.Remis} fichier(s) remis, {fait.Retires} retiré(s)).");
                    if (r.EnvoiAutomatique)
                    {
                        var corps = new Dictionary<string, object?>
                        {
                            ["versionDe"] = de,
                            ["versionVers"] = vers,
                            ["motif"] = _s.Textes.T("rapports.retour.motif", _s.RetourArriere.Reglages.LancementsRates, de),
                            ["journal"] = FichePlantage.Journal(lecture, r, _s.Textes, _s.Nettoyage),
                            ["versionLauncher"] = _s.VersionLauncher,
                            ["versionClient"] = session?.VersionClient ?? "",
                            ["versionMod"] = session?.VersionMod() ?? "",
                            ["langue"] = c.Idioma,
                        };
                        (alerte, _) = await envoi.EnvoyerOuGarderAsync(r.RouteRetourArriere, corps, c.Jeton, c.Appareil).ConfigureAwait(false);
                        _s.Journal.Noter($"[Rapports] Alerte du retour arrière {(alerte.Ok ? "envoyée (n° " + alerte.Nombre("id") + ")" : "gardée pour plus tard")}.");
                    }
                    annonce = _s.Textes.T("rapports.retour.fait", de, fait.VersionVers);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _s.Journal.Noter($"[Rapports] Retour arrière impossible : {ex.Message}");
            }

            if (annonce != null) Annonce?.Invoke(annonce);
            return new ResultatRapports(verdict, plantage, garde, issue, alerte, annonce);
        }
    }
}

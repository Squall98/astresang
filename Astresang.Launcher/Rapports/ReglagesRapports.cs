using System;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.Rapports
{
    /// <summary>
    /// Les réglages des rapports du launcher (étape DL-15) : <c>Rapports/rapports.json</c> embarqué, recouvert par le
    /// fichier du même nom à côté de l'exe (clé par clé, comme <see cref="ReglagesLanceur"/>). Chaque lecture garde sa
    /// valeur de repli dans le code.
    /// </summary>
    public sealed class ReglagesRapports
    {
        public const string Fichier = "rapports.json";
        public const string FichierTextes = "textes-rapports.fr.json";

        private readonly ReglagesLanceur _r;

        public ReglagesRapports(ReglagesLanceur r) => _r = r;

        public static ReglagesRapports Charger(string? dossier = null) => new(new ReglagesLanceur(FichierJson.Charger(Fichier, dossier)));

        public static TextesLanceur Textes(string? dossier = null) => new(FichierJson.Charger(FichierTextes, dossier), "fr");

        public string RoutePlantage => _r.Texte("routes.plantage", "v1/rapports/plantage");
        public string RouteRetourArriere => _r.Texte("routes.retour_arriere", "v1/rapports/retour-arriere");
        public string RouteBrouillon => _r.Texte("routes.brouillon", "v1/bugs/brouillon");

        public string DossierJournal => _r.Texte("journal.dossier", "UserData\\Journal");
        public int LignesJournal => Math.Clamp(_r.Entier("journal.lignes", 250), 10, 5000);
        public int LignesUnity => Math.Clamp(_r.Entier("journal.lignes_unity", 60), 0, 2000);
        public long OctetsMax => (long)Math.Clamp(_r.Nombre("journal.octets_max", 4 * 1024 * 1024), 64 * 1024, 256L * 1024 * 1024);
        public int Fonctions => Math.Clamp(_r.Entier("journal.fonctions", 12), 1, 50);
        public TimeSpan FenetreException => _r.Secondes("journal.fenetre_exception_secondes", 15);

        public string JalonReussite => _r.Texte("lancement.jalon_reussite", "ecran_selection");
        public TimeSpan SansJournal => _r.Secondes("lancement.secondes_sans_journal", 120);
        public TimeSpan MargeDebut => _r.Secondes("lancement.marge_debut_secondes", 10);
        public int Relectures => Math.Clamp(_r.Entier("lancement.relectures", 3), 1, 20);
        public TimeSpan Relecture => TimeSpan.FromMilliseconds(Math.Clamp(_r.Nombre("lancement.relecture_ms", 400), 0, 10_000));

        public bool EnvoiAutomatique => _r.Oui("envoi.automatique", false);
        public TimeSpan DelaiEnvoi => _r.Secondes("envoi.delai_secondes", 20);
        public string DossierAttente => Environment.ExpandEnvironmentVariables(_r.Texte("envoi.dossier_attente", "%LOCALAPPDATA%\\Astresang\\rapports\\attente"));
        public int AttenteMax => Math.Clamp(_r.Entier("envoi.attente_max", 20), 0, 500);

        public string JournalLanceur => Environment.ExpandEnvironmentVariables(_r.Texte("launcher.journal", "%LOCALAPPDATA%\\Astresang\\rapports\\launcher.log"));
        public int LignesLanceurGardees => Math.Clamp(_r.Entier("launcher.lignes_gardees", 400), 10, 10_000);
        public int LignesLanceurEnvoyees => Math.Clamp(_r.Entier("launcher.lignes_envoyees", 150), 0, 5000);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Astresang.Launcher.Socle
{
    /// <summary>
    /// Les réglages du nouveau launcher (<c>Donnees/reglages-lanceur.json</c>, recouvert par le fichier du même
    /// nom à côté de l'exe) : délais, taille de la fenêtre, endroits où chercher le jeu, liens, couleurs.
    /// Chaque lecture a sa valeur de repli dans le code, au cas où la clé manque.
    /// </summary>
    public sealed class ReglagesLanceur
    {
        public const string Fichier = "reglages-lanceur.json";

        private readonly JsonObject _racine;

        public ReglagesLanceur(JsonObject racine) => _racine = racine;

        /// <summary>Les réglages en cours (chargés une fois ; remplaçables par les tests).</summary>
        public static ReglagesLanceur Actuels { get; set; } = Charger();

        public static ReglagesLanceur Charger(string? dossier = null) => new(FichierJson.Charger(Fichier, dossier));

        public string Texte(string cle, string repli)
            => FichierJson.Lire(_racine, cle) is JsonValue v && v.TryGetValue(out string? s) ? s : repli;

        public double Nombre(string cle, double repli)
        {
            if (FichierJson.Lire(_racine, cle) is not JsonValue v) return repli;
            if (v.TryGetValue(out double d)) return d;
            if (v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return repli;
        }

        public int Entier(string cle, int repli) => (int)Math.Round(Nombre(cle, repli));

        public bool Oui(string cle, bool repli)
            => FichierJson.Lire(_racine, cle) is JsonValue v && v.TryGetValue(out bool b) ? b : repli;

        public TimeSpan Secondes(string cle, double repli) => TimeSpan.FromSeconds(Nombre(cle, repli));

        public IReadOnlyList<string> Liste(string cle)
        {
            var sortie = new List<string>();
            if (FichierJson.Lire(_racine, cle) is JsonArray tableau)
                foreach (var n in tableau)
                    if (n is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s)) sortie.Add(s);
            return sortie;
        }

        // ─── Les réglages nommés (une seule place pour la clé et le repli) ──────────────────

        /// <summary>« nouvelle » ou « ancienne » : la fenêtre ouverte sans argument.</summary>
        public string FenetreParDefaut => Texte("fenetre.par_defaut", "nouvelle");
        /// <summary>Lot L01 : la fenêtre du paquet joueur (mises à jour, contrôle et réparation n'y vivent que dans la nouvelle).</summary>
        public string FenetrePaquetJoueur => Texte("fenetre.paquet_joueur", "nouvelle");
        public int LargeurInstallation => Entier("fenetre.installation_largeur", 720);
        public int HauteurInstallation => Entier("fenetre.installation_hauteur", 420);
        /// <summary>Le dossier du profil du launcher ; vide : <c>%APPDATA%\Astresang</c>.</summary>
        public string DossierProfil => Environment.ExpandEnvironmentVariables(Texte("profil.dossier", ""));
        public int Largeur => Entier("fenetre.largeur", 1280);
        public int Hauteur => Entier("fenetre.hauteur", 720);
        public int LargeurMin => Entier("fenetre.largeur_min", 1100);
        public int HauteurMin => Entier("fenetre.hauteur_min", 640);

        public TimeSpan DelaiSonde => Secondes("reseau.delai_sonde_secondes", 2);
        public TimeSpan DelaiRequete => Secondes("reseau.delai_requete_secondes", 15);
        public TimeSpan IntervalleEtat => Secondes("reseau.intervalle_etat_secondes", 5);
        public TimeSpan AttenteServeur => Secondes("reseau.attente_serveur_secondes", 90);

        public string Langue => Texte("lancement.langue", "fr");
        public TimeSpan MaximiserApres => Secondes("lancement.maximiser_apres_secondes", 2.5);
        public TimeSpan MaximiserAttenteMax => Secondes("lancement.maximiser_attente_max_secondes", 90);
        public TimeSpan SondeFenetreJeu => Secondes("lancement.sonde_fenetre_secondes", 0.5);
        public int LargeurEcranRepli => Entier("lancement.ecran_repli_largeur", 1920);
        public int HauteurEcranRepli => Entier("lancement.ecran_repli_hauteur", 1080);

        public string ExeDuJeu => Texte("installation.exe_jeu", "Dofus.exe");
        public string DossierDonneesDuJeu => Texte("installation.dossier_donnees", "Dofus_Data");
        public bool ExigerDossierDonnees => Oui("installation.exiger_dossier_donnees", true);
        public IReadOnlyList<string> DossiersDuJeu => Liste("installation.dossiers");

        /// <summary>
        /// Un lien du launcher (D1b-224, L1) : <c>liens.&lt;nom&gt;</c> s'il est posé ; sinon ce que le serveur a dit
        /// (<see cref="LiensAppris"/>, sa vitrine) ; sinon, pour le site et seulement avec le serveur de ce PC, le site
        /// local (<c>liens.site_local</c>, https://127.0.0.1:8891). Vide : bouton caché. L'adresse publique viendra
        /// d'un seul réglage, <c>comptes.adresse_site</c> du serveur (ou <c>liens.site</c> ici).
        /// </summary>
        public string Lien(string nom)
        {
            string regle = Texte("liens." + nom, "").Trim();
            if (regle.Length > 0) return regle;
            string appris = LiensAppris.Lien(nom);
            if (appris.Length > 0) return appris;
            if (nom == "site" && ServeurDeCePc()) return Texte("liens.site_local", "https://127.0.0.1:8891").Trim();
            return "";
        }

        /// <summary>Le serveur choisi tourne-t-il sur ce PC ? (le site local n'a de sens qu'alors) ; remplaçable par les tests.</summary>
        public static Func<bool> ServeurDeCePc { get; set; } = () =>
        {
            try { return UI.LauncherPreferences.ServerIsLocal; }
            catch (Exception) { return false; }
        };

        /// <summary>
        /// « Mot de passe oublié ? » (D1b-224, L1) : <c>liens.mot_de_passe_oublie</c> ; sinon, si le site n'est pas réglé
        /// ici, celui que dit le serveur ; sinon le site (<see cref="Lien"/>) suivi de <c>connexion.chemin_aide</c>.
        /// Vide sans site.
        /// </summary>
        public string LienMotDePasseOublie
        {
            get
            {
                string direct = Texte("liens.mot_de_passe_oublie", "").Trim();
                if (direct.Length > 0) return direct;
                if (Texte("liens.site", "").Trim().Length == 0 && LiensAppris.Lien("mot_de_passe_oublie") is { Length: > 0 } dit) return dit;
                string site = Lien("site");
                if (site.Length == 0) return "";
                return site.TrimEnd('/') + "/" + Texte("connexion.chemin_aide", "compte/mot-de-passe-oublie").TrimStart('/');
            }
        }

        /// <summary>D1b-224 (L3) : le nom du monde (celui que dit le serveur, sinon <c>accueil.nom_du_monde</c>, « Astresang »).</summary>
        public string NomDuMonde
        {
            get
            {
                string serveur = LiensAppris.Monde;
                if (serveur.Length > 0) return serveur;
                string regle = Texte("accueil.nom_du_monde", "").Trim();
                return regle.Length > 0 ? regle : "Astresang";
            }
        }

        public string Couleur(string nom, string repli) => Texte("theme." + nom, repli);
        public string ImageDeFond => Texte("theme.image_fond", "eclipse.webp");
        public string PoliceTitre => Texte("theme.police_titre", "Georgia, serif");
        public string PoliceTexte => Texte("theme.police_texte", "Segoe UI, sans-serif");
    }
}

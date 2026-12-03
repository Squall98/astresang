using System;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1a-79) : le titre de la fenêtre d'une copie du jeu lancée par le bot testeur porte le nom de
    /// cette copie (« Astresang · D1a-79 », « Astresang · D1a-79-b »…) : plusieurs jeux ouverts dans le bureau séparé se
    /// distinguent par leur titre (avant, tous s'appelaient « Astresang »).
    /// </summary>
    /// <remarks>
    /// Le bot donne le nom par une variable d'environnement au lancement (<c>ASTRESANG_TITRE_COPIE</c>, réglable : clé
    /// <c>jeu.titre</c> de <c>outils\bot-testeur\reglages.json</c>). Sans elle (jeu d'un joueur, lancé par le launcher),
    /// le titre ne change pas. Le titre servi par le serveur reste la base (<see cref="Identite.Fenetre"/> l'applique) ;
    /// ce patch n'y ajoute que la marque de la copie.
    ///
    /// Réglages : <c>UserData\MelonPreferences.cfg</c>, catégorie <c>[EtatFenetres]</c> : <c>TitreVariable</c> (nom de la
    /// variable), <c>TitreFormat</c> (<c>{titre}</c>, <c>{copie}</c>, <c>{pid}</c>).
    ///
    /// Journal : « [Astresang] EtatFenetres : titre de la copie « Astresang · D1a-79 » (variable ASTRESANG_TITRE_COPIE). »
    /// </remarks>
    internal static class EtatFenetresTitre
    {
        // Valeurs de repli (les vraies sont dans MelonPreferences.cfg).
        private const string VariableParDefaut = "ASTRESANG_TITRE_COPIE";
        private const string FormatParDefaut = "{titre} · {copie}";

        private static bool _lu;
        private static string _copie;
        private static string _format;
        private static string _variable;
        private static string _dernier;

        /// <summary>Le nom de la copie donné par le bot (null sans lui) ; sert aussi au dossier des demandes
        /// (<see cref="EtatFenetres"/> : un sous-dossier par jeu quand plusieurs jeux partent de la même copie).</summary>
        internal static string Copie
        {
            get
            {
                try { if (!_lu) Lire(); } catch { _lu = true; }
                return string.IsNullOrEmpty(_copie) ? null : _copie;
            }
        }

        /// <summary>Le titre voulu, marqué du nom de la copie si le bot l'a donné ; sinon tel quel.</summary>
        internal static string Marquer(string titre)
        {
            if (string.IsNullOrEmpty(titre)) return titre;
            try
            {
                if (!_lu) Lire();
                if (string.IsNullOrEmpty(_copie)) return titre;
                string t = (string.IsNullOrEmpty(_format) ? FormatParDefaut : _format)
                    .Replace("{titre}", titre)
                    .Replace("{copie}", _copie)
                    .Replace("{pid}", Environment.ProcessId.ToString());
                if (t != _dernier)
                {
                    _dernier = t;
                    MelonLogger.Msg($"EtatFenetres : titre de la copie « {t} » (variable {_variable}).");
                }
                return t;
            }
            catch (Exception ex)
            {
                if (_dernier == null) { _dernier = titre; MelonLogger.Warning($"EtatFenetres : titre de la copie : {ex.Message}"); }
                return titre;
            }
        }

        private static void Lire()
        {
            _lu = true;
            var c = MelonPreferences.CreateCategory("EtatFenetres", "Astresang : état des fenêtres pour le bot testeur");
            _variable = c.CreateEntry("TitreVariable", VariableParDefaut,
                "Variable d'environnement où le bot testeur met le nom de la copie du jeu (vide = jamais de marque).").Value;
            _format = c.CreateEntry("TitreFormat", FormatParDefaut,
                "Titre d'une copie lancée par le bot : {titre} (celui du serveur), {copie} (nom donné par le bot), {pid}.").Value;
            if (!string.IsNullOrWhiteSpace(_variable))
                _copie = Environment.GetEnvironmentVariable(_variable.Trim())?.Trim();
        }
    }
}

using System;
using System.Globalization;
using Astresang.Launcher.Reseau;
using Astresang.Launcher.Socle;

namespace Astresang.Launcher.UI.Options
{
    /// <summary>Ce que fait le launcher pendant que le jeu est ouvert.</summary>
    public enum PendantLeJeu { Reduire, Rester }

    /// <summary>La qualité des décors (packs HD/4K, quand ils sont installés).</summary>
    public enum QualiteDecors { Standard, Hd, QuatreK }

    /// <summary>
    /// Les options du joueur (étape DL-07) : son du launcher, fond animé ou fixe, launcher pendant le jeu, HD/4K,
    /// entrée directe avec le dernier personnage [RF.6]. Gardées dans le profil (<see cref="IMagasinPreferences"/>,
    /// une copie a le sien) ; tant que le joueur n'a rien choisi, la valeur de départ vient de
    /// <c>reglages-lanceur.json</c> (<c>options.*</c>), puis du repli du code.
    ///
    /// HD/4K reprend les clés de l'ancienne fenêtre (<c>packHd</c>, <c>pack4k</c>) : le lancement les lit déjà
    /// (<see cref="Lancement.ServicesLancement.DrapeauxPacks"/>) et ne passe un drapeau au jeu que si le pack est
    /// installé et vérifié.
    /// </summary>
    public sealed class OptionsJoueur
    {
        public const string CleMusique = "options.musique";
        public const string CleFond = "options.fond";
        public const string ClePendantJeu = "options.pendantJeu";
        public const string CleEntreeDirecte = "options.entreeDirecte";
        public const string CleDernierPersonnage = "options.dernierPersonnage";
        public const string ClePackHd = "packHd";
        public const string ClePack4k = "pack4k";

        private readonly IMagasinPreferences _m;
        private readonly ReglagesLanceur _r;

        public OptionsJoueur(IMagasinPreferences? magasin = null, ReglagesLanceur? reglages = null)
        {
            _m = magasin ?? new PreferencesDuProfil();
            _r = reglages ?? ReglagesLanceur.Actuels;
        }

        /// <summary>Prévient quand une option change (l'écran et la fenêtre se remettent à jour).</summary>
        public event Action? Change;

        /// <summary>Musique du launcher. Coupée au départ (réglage <c>options.musique</c>).</summary>
        public bool Musique
        {
            get => Oui(CleMusique, _r.Oui("options.musique", false));
            set => Ecrire(CleMusique, value ? "1" : "0");
        }

        /// <summary>Fond animé (lent mouvement de l'illustration) ou fixe.</summary>
        public bool FondAnime
        {
            get => Lire(CleFond, _r.Texte("options.fond", "anime")) != "fixe";
            set => Ecrire(CleFond, value ? "anime" : "fixe");
        }

        public PendantLeJeu PendantJeu
        {
            get => Lire(ClePendantJeu, _r.Texte("options.pendant_jeu", "reduire")) == "rester" ? PendantLeJeu.Rester : PendantLeJeu.Reduire;
            set => Ecrire(ClePendantJeu, value == PendantLeJeu.Rester ? "rester" : "reduire");
        }

        /// <summary>Entrer directement avec le dernier personnage joué, ou passer par le choix du personnage [RF.6].</summary>
        public bool EntreeDirecte
        {
            get => Oui(CleEntreeDirecte, _r.Oui("options.entree_directe", false));
            set => Ecrire(CleEntreeDirecte, value ? "1" : "0");
        }

        /// <summary>Le dernier personnage lancé, ou null.</summary>
        public long? DernierPersonnage
        {
            get => long.TryParse(_m.Lire(CleDernierPersonnage), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) && id > 0 ? id : null;
            // Sans prévenir : posé par le lancement, hors du fil de l'interface (les écrans le relisent à leur tour).
            set => _m.Ecrire(CleDernierPersonnage, value is long id && id > 0 ? id.ToString(CultureInfo.InvariantCulture) : "");
        }

        /// <summary>
        /// D1b-224 (L5) : le dernier personnage joué est oublié quand la liste du compte (lue sans erreur) ne l'a plus
        /// (supprimé, ou personnage d'un autre compte). Vrai s'il a été oublié.
        /// </summary>
        public bool OublierDernierSiAbsent(System.Collections.Generic.IEnumerable<long> personnagesDuCompte)
        {
            if (DernierPersonnage is not long dernier) return false;
            foreach (long id in personnagesDuCompte) if (id == dernier) return false;
            DernierPersonnage = null;
            return true;
        }

        /// <summary>HD/4K : un seul choix à la fois (le 4K remplace le HD).</summary>
        public QualiteDecors Qualite
        {
            get => _m.Lire(ClePack4k).Trim() == "1" ? QualiteDecors.QuatreK : _m.Lire(ClePackHd).Trim() == "1" ? QualiteDecors.Hd : QualiteDecors.Standard;
            set
            {
                _m.Ecrire(ClePackHd, value == QualiteDecors.Hd ? "1" : "0");
                _m.Ecrire(ClePack4k, value == QualiteDecors.QuatreK ? "1" : "0");
                Change?.Invoke();
            }
        }

        private string Lire(string cle, string repli)
        {
            string v = _m.Lire(cle).Trim();
            return v.Length > 0 ? v : repli;
        }

        private bool Oui(string cle, bool repli)
        {
            string v = _m.Lire(cle).Trim();
            return v.Length == 0 ? repli : v == "1";
        }

        private void Ecrire(string cle, string valeur)
        {
            _m.Ecrire(cle, valeur);
            Change?.Invoke();
        }
    }
}

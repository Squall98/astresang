using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Staff
{
    /// <summary>
    /// Les réglages du mode essai (étape D1a-83) : la commande du staff qui rend son propre personnage très
    /// résistant mais peu dangereux, pour que le bot testeur voie les mécaniques des boss. Coupée par défaut
    /// (et refusée en production) ; les copies d'atelier du bot l'ouvrent par <c>.reglage</c> ou leur base.
    /// </summary>
    internal sealed class ReglagesModeEssai : IDeclareReglages
    {
        public const string Module = "Mode essai du staff";

        public const string Ouvert = "essai.ouvert";
        public const string Pv = "essai.pv";
        public const string DegatsPourcent = "essai.degats_pourcent";
        public const string CritiqueForce = "essai.critique_force";

        /// <summary>Valeurs de départ (prudentes : ~50 fois la vie d'un personnage admin, 1 % des dégâts).</summary>
        public const long PvDeDepart = 100_000;
        public const long DegatsDeDepart = 1;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Ouvert, Module,
                "Le staff peut se mettre en « mode essai » (.essai) : son personnage entre en combat avec beaucoup de PV et " +
                "ne fait presque pas de dégâts (pour voir les mécaniques des boss). Coupé par défaut ; à ouvrir seulement " +
                "dans les copies d'essai.", false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "en production, aucun personnage ne doit pouvoir devenir presque immortel",
            };
            yield return Reglage.Nombre(Pv, Module,
                "Les PV (vie maximale et vie de départ) du personnage en mode essai, à chaque combat.",
                PvDeDepart, 1, 100_000_000);
            yield return Reglage.Nombre(DegatsPourcent, Module,
                "Les dégâts que fait le personnage en mode essai, en pourcentage de ses dégâts normaux (0 : aucun).",
                DegatsDeDepart, 0, 100);
            // Étape D1a-87 : le bot prouve les effets critiques (poison critique retiré au désenvoûtement…) sans
            // attendre le hasard du critique. Ne vaut que pour un personnage en mode essai, réglage essai.ouvert compris.
            yield return Reglage.OuiNon(CritiqueForce, Module,
                "Tous les sorts lancés par un personnage en mode essai (.essai) sortent en coup critique, pour essayer les " +
                "effets critiques sans attendre le hasard. Coupé par défaut ; à ouvrir seulement dans les copies d'essai.",
                false) with
            {
                Dangereux = v => v == "true",
                PourquoiDangereux = "en production, aucun personnage ne doit faire des coups critiques à chaque sort",
            };
        }
    }
}

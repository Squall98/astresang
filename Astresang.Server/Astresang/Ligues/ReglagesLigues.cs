using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Ligues
{
    internal sealed class ReglagesLigues : IDeclareReglages
    {
        internal const string Actif = "ligues.actif";
        internal const string Depart = "ligues.cote_depart";
        internal const string FacteurK = "ligues.facteur_k";
        internal const string Plancher = "ligues.cote_plancher";
        internal const string Saison = "ligues.saison";
        internal const string Avertir = "ligues.avertir_fin_combat";
        internal const string DureeSaison = "ligues.duree_saison_jours";
        internal const string RecompenseObjet = "ligues.recompense_objet";
        internal const string RecompenseParPalier = "ligues.recompense_par_palier";
        internal const string RecompenseOrnement = "ligues.recompense_ornement";
        internal const string EcartDepart = "ligues.ecart_depart";
        internal const string EcartParMinute = "ligues.ecart_par_minute";
        internal const string AttenteMax = "ligues.attente_max_secondes";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, "Ligues",
                "La cote du Kolizéum bouge en fin de combat (gagnant monte, perdant baisse).", true);
            yield return Reglage.Nombre(Depart, "Ligues",
                "Cote d’un personnage qui n’a jamais joué ce mode dans la saison. Valeur supposée.", 1000, 0, 5000);
            yield return Reglage.Nombre(FacteurK, "Ligues",
                "Facteur K de la formule Elo : l’écart maximal d’un combat. Valeur supposée.", 32, 1, 400);
            yield return Reglage.Nombre(Plancher, "Ligues",
                "Cote en dessous de laquelle on ne descend pas.", 0, 0, 5000);
            yield return Reglage.Nombre(Saison, "Ligues",
                "Saison imposée (numéro du client, 28 à 71). 0 : celle du calendrier, la dernière connue continue après sa fin.", 0, 0, 1000);
            yield return Reglage.OuiNon(Avertir, "Ligues",
                "Une ligne d’information dit à chaque joueur sa nouvelle cote en fin de combat.", true);
            yield return Reglage.Nombre(DureeSaison, "Ligues",
                "Durée d’une saison du serveur (après la dernière saison du client, ou après une fin forcée), en jours. Valeur supposée.", 90, 1, 3650);
            yield return Reglage.Nombre(RecompenseObjet, "Ligues",
                "Objet donné en fin de saison (12736 : Kolizeton).", 12736, 1, 1000000);
            yield return Reglage.Nombre(RecompenseParPalier, "Ligues",
                "Fin de saison : nombre d’objets par palier de la meilleure ligue (Bronze 1, Argent 2… Légende). Valeur supposée.", 100, 0, 100000);
            yield return Reglage.OuiNon(RecompenseOrnement, "Ligues",
                "Fin de saison : l’ornement de la meilleure ligue atteinte est donné.", true);
            yield return Reglage.Nombre(EcartDepart, "Ligues",
                "Appariement : écart de cote permis au départ entre le plus ancien inscrit et les autres. Valeur supposée.", 200, 0, 10000);
            yield return Reglage.Nombre(EcartParMinute, "Ligues",
                "Appariement : ce que l’écart permis gagne par minute d’attente. Valeur supposée.", 100, 0, 10000);
            yield return Reglage.Nombre(AttenteMax, "Ligues",
                "Appariement : après tant de secondes d’attente, plus de limite d’écart (0 : jamais). Valeur supposée.", 600, 0, 86400);
        }
    }
}

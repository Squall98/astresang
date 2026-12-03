using System.Collections.Generic;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Les clefs de donjon, le trousseau et la reprise après une défaite (étape D1a-23, décisions
    /// S4.10, S4.12, S4.13, RF.43, MA.16, MA.17).
    /// </summary>
    internal sealed class ReglagesClefs : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre("clefs.chance_base", "Clefs",
                "Chance de clef d'un combat, en dixièmes de % (20 = 2 %). Un tirage par joueur et par combat, hors taux de butin et bonus.",
                20, 0, 1000);

            yield return Reglage.Nombre("clefs.chance_par_monstre", "Clefs",
                "Ce que chaque monstre du groupe ajoute à la chance de clef, en dixièmes de % (5 = 0,5 %).",
                5, 0, 1000);

            yield return Reglage.Nombre("clefs.chance_max", "Clefs",
                "Plafond de la chance de clef d'un combat, en dixièmes de % (50 = 5 %).",
                50, 0, 1000);

            yield return Reglage.OuiNon("trousseau.recharge_le_mardi", "Clefs",
                "Le trousseau rouvre chaque donjon le mardi, comme l'officiel (non : après le nombre d'heures ci-dessous).", true);

            yield return Reglage.Nombre("trousseau.mardi_heure", "Clefs",
                "Heure du mardi où le trousseau rouvre (7 : début de la maintenance officielle, valeur supposée).", 7, 0, 23);

            yield return Reglage.Nombre("trousseau.recharge_heures", "Clefs",
                "Heures avant que le trousseau rouvre un même donjon, si la recharge du mardi est à non.", 48, 0, 24 * 30);

            yield return Reglage.Nombre("trousseau.recharge_vip_heures", "Clefs",
                "Les mêmes heures pour un joueur VIP.", 24, 0, 24 * 30);

            yield return Reglage.Nombre("donjon.reprise_heures", "Clefs",
                "Heures pendant lesquelles la salle atteinte reste gardée après une défaite ou une sortie (0 = sans limite, comme l'officiel).",
                0, 0, 24 * 365);

            yield return Reglage.OuiNon("donjon.appel_groupe", "Clefs",
                "Le gardien d'un donjon peut faire venir les membres du groupe devant l'entrée (comme l'officiel ; chacun entre ensuite avec sa clef).",
                true);

            yield return Reglage.Nombre("donjon.appel_groupe_minutes", "Clefs",
                "Minutes avant qu'un même joueur puisse être de nouveau amené devant une entrée.", 5, 0, 24 * 60);
        }
    }
}

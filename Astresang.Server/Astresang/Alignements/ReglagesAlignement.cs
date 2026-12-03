using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Alignements
{
    internal sealed class ReglagesAlignement : IDeclareReglages
    {
        internal const string Delai = "alignements.delai_jours";
        internal const string CampMinoritaire = "alignements.camp_minoritaire";
        internal const string PhraseDuCamp = "alignements.phrase_du_donneur";
        internal const string PerteAiles = "alignements.perte_ailes_pourcent";
        internal const string GainDuel = "alignements.honneur_duel";
        internal const string EcartDuel = "alignements.ecart_duel";
        internal const string DelaiHonneur = "alignements.delai_honneur_minutes";
        internal const string AttenteTour = "alignements.attente_tour_secondes";
        internal const string Agression = "alignements.agression";
        internal const string EcartAgression = "alignements.ecart_agression";
        internal const string HonneurAgression = "alignements.honneur_agression";
        internal const string PerteAgression = "alignements.perte_agression_pourcent";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(Delai, "Alignements",
                "Jours entre deux changements d'allégeance. Morrie Gane annonce quatorze jours.", 14, 0, 365);
            yield return Reglage.Nombre(CampMinoritaire, "Alignements",
                "Camp minoritaire pouvant recevoir gratuitement un membre de l'autre cité. 0 ferme ce passage, 1 Bonta, 2 Brâkmar.", 0, 0, 2);
            yield return Reglage.OuiNon(PhraseDuCamp, "Alignements",
                "Le donneur du catalogue peut proposer la phrase de sa quête de cité si aucun PNJ ne la déclare. Repli supposé, réservé au bon camp.", true);
            yield return Reglage.Nombre(PerteAiles, "Alignements",
                "Pourcentage d’honneur perdu quand les ailes sont repliées, barème supposé.", 5, 0, 100);
            yield return Reglage.Nombre(GainDuel, "Alignements",
                "Honneur gagné lors d’un défi local équilibré entre cités opposées, ailes déployées. Valeur supposée, 0 désactive ce gain.", 0, 0, 20000);
            yield return Reglage.Nombre(EcartDuel, "Alignements",
                "Écart maximal de niveaux pour qu’un défi local soit considéré équilibré, seuil supposé.", 10, 0, 200);
            yield return Reglage.Nombre(DelaiHonneur, "Alignements",
                "Minutes entre deux gains d’honneur par personnage dans les défis locaux, délai supposé.", 1440, 0, 10080);
            yield return Reglage.Nombre(AttenteTour, "Alignements",
                "Secondes laissées à une sauvegarde en cours du personnage pour finir avant qu’un changement de camp soit refusé.", 10, 1, 60);
            yield return Reglage.OuiNon(Agression, "Alignements",
                "Agression entre joueurs de camps opposés, ailes déployées, sur les cartes où le client la permet (étape D1b-276).", true);
            yield return Reglage.Nombre(EcartAgression, "Alignements",
                "Écart maximal de niveaux entre l’agresseur et l’agressé, seuil supposé ; 200 revient à ne rien limiter.", 30, 0, 200);
            yield return Reglage.Nombre(HonneurAgression, "Alignements",
                "Honneur de base gagné par chaque vainqueur d’une agression (étape D1b-277), pondéré par le niveau du vaincu " +
                "sur le sien (entre la moitié et une fois et demie). Barème supposé ; 0 coupe gains et pertes.", 100, 0, 20000);
            yield return Reglage.Nombre(PerteAgression, "Alignements",
                "Honneur perdu par chaque vaincu d’une agression, en pourcentage de ce qu’aurait gagné son vainqueur. Barème supposé.", 100, 0, 1000);
        }
    }
}

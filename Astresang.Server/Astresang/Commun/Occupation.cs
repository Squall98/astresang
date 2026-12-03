using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Ajouts.Commun
{
    /// <summary>
    /// Étape D1b-212 (défaut n° 8, famille) : le seul « occupé » du serveur. Avant, il y en avait quatre,
    /// chacun avec sa liste (<c>Echange.Occupe</c>, <c>Guetteur.Occupe</c>, <c>AttaquesPercepteurs.Occupe</c>,
    /// <c>ServiceRechercheDonjon.EstOccupe</c>) ; aucun ne comptait le coffre de guilde, le coffre de maison,
    /// l'atelier ni le zaap.
    /// </summary>
    /// <remarks>
    /// Deux niveaux : <see cref="EnCombat"/> (ce qui empêche d'être appelé dans un combat : percepteur,
    /// recherche de donjon) et <see cref="Occupe"/> (combat ou une fenêtre ouverte : échange, agression,
    /// marche). <see cref="Fenetre"/> dit laquelle, pour le journal.
    /// </remarks>
    public static class Occupation
    {
        /// <summary>Le personnage est en combat (ou en train d'y entrer).</summary>
        public static bool EnCombat(GameSession s)
            => s.State.IsInFight || s.State.FightId != 0 || (s.CharacterId != 0 && FightHandler.FightOf(s.CharacterId) != null);

        /// <summary>En combat, ou une fenêtre ouverte (<see cref="Fenetre"/>).</summary>
        public static bool Occupe(GameSession s) => EnCombat(s) || Fenetre(s) != null;

        /// <summary>Une fenêtre ouverte côté serveur.</summary>
        public static bool FenetreOuverte(GameSession s) => Fenetre(s) != null;

        /// <summary>
        /// La fenêtre que le serveur croit ouverte (son nom, pour le journal), ou null : dialogue de PNJ,
        /// boutique, échange, commande d'artisan, banque, HDV, coffre de guilde, coffre et plaque de maison,
        /// coffre du havre-sac, poubelle, récolte de percepteur, atelier, zaap ou zaapi.
        /// </summary>
        public static string? Fenetre(GameSession s)
        {
            var e = s.State;
            if (e.OpenDialogueNpcId != 0) return "dialogue";
            if (e.OpenNpcShopId != 0) return "boutique";
            if (Echange.Echanges.EnCours(s)) return "échange";
            if (e.Commission != null) return "commande d'artisan";
            if (Banque.Banque.EstOuverte(s)) return "banque";
            if (Hdv.ServiceHdv.EstOuvert(s)) return "HDV";
            if (CoffreGuilde.CoffreGuilde.EstOuvert(s)) return "coffre de guilde";
            if (Maisons.Maisons.CoffreOuvert(s)) return "coffre de maison";
            if (Maisons.Maisons.DialogueOuvert(s)) return "maison";
            if (e.IsChestOpen) return "coffre du havre-sac";
            if (e.IsBinOpen) return "poubelle";
            if (Percepteurs.ServicePercepteurs.FenetreOuverte(s)) return "percepteur";
            if (e.Workshop != null) return "atelier";
            if (e.OpenZaapMapId != 0) return "zaap";
            return null;
        }
    }
}

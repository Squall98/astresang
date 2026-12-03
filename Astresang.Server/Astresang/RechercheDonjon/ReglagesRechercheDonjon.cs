using System;
using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.RechercheDonjon
{
    /// <summary>
    /// Les réglages de la recherche de donjon (étape D1b-21) : règles de Stasis (V.7, MA.22) et
    /// bonus de groupe +10 % à deux, +20 % à quatre, dans le plafond des bonus personnels (RF.42).
    /// </summary>
    internal sealed class ReglagesRechercheDonjon : IDeclareReglages
    {
        internal const string Module = "Recherche de donjon";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon("recherche_donjon.active", Module,
                "La recherche de donjon est ouverte (.recherche, et la fenêtre « Recherche de groupe »).", true);
            yield return Reglage.Nombre("recherche_donjon.secondes_reponse", Module,
                "Secondes pour accepter le groupe trouvé.", 60, 10, 600);
            yield return Reglage.Nombre("recherche_donjon.minutes_blocage", Module,
                "Minutes de blocage après un refus ou sans réponse.", 10, 0, 24 * 60);
            yield return Reglage.Nombre("recherche_donjon.ecart_niveau", Module,
                "Pour chercher un groupe : au plus ce nombre de niveaux sous le niveau du donjon (aucune limite vers le haut).", 20, 0, 200);
            yield return Reglage.Nombre("recherche_donjon.bonus_duo", Module,
                "Bonus d'XP et de butin à deux dans un donjon, en % (compté dans le plafond des bonus personnels ; 0 : coupé, comme l'officiel, D1b-237).", 0, 0, 100);
            yield return Reglage.Nombre("recherche_donjon.bonus_trois", Module,
                "Le même bonus à trois, en % (rien, comme Stasis : la file complète un groupe de 3 à 4).", 0, 0, 100);
            yield return Reglage.Nombre("recherche_donjon.bonus_equipe", Module,
                "Le même bonus à quatre, en % (0 : coupé, comme l'officiel, D1b-237).", 0, 0, 100);
            yield return Reglage.OuiNon("recherche_donjon.bonus_amis", Module,
                "Le bonus vaut aussi pour un groupe d'amis entré par le gardien (non : seulement pour un groupe venu par la file).", true);
            yield return Reglage.OuiNon("recherche_donjon.fenetre", Module,
                "Montrer aussi le groupe trouvé dans le popup officiel « Prêt à entrer / Quitter la file » (fermé à l'entrée et à l'annulation depuis D1b-56, pas encore revu à l'écran ; non : seulement le chat).", false);
            yield return Reglage.Nombre("recherche_donjon.raison_annulation", Module,
                "Raison envoyée au popup quand le groupe trouvé ne part pas (0 à 7, message kjv ; 0 : sans phrase du client, le chat du serveur dit pourquoi).", 0, 0, 7);
        }

        public static bool Active => ReglagesServeur.Booleen("recherche_donjon.active");
        public static TimeSpan DelaiReponse => TimeSpan.FromSeconds(ReglagesServeur.Entier("recherche_donjon.secondes_reponse"));
        public static TimeSpan Blocage => TimeSpan.FromMinutes(ReglagesServeur.Entier("recherche_donjon.minutes_blocage"));
        public static int EcartNiveau => (int)ReglagesServeur.Entier("recherche_donjon.ecart_niveau");
        public static bool Fenetre => ReglagesServeur.Booleen("recherche_donjon.fenetre");
        public static int RaisonAnnulation => (int)ReglagesServeur.Entier("recherche_donjon.raison_annulation");
    }
}

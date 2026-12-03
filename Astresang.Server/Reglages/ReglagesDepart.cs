using System.Collections.Generic;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Le départ du joueur, le retour après une défaite et le niveau maximum (étape D1a-20,
    /// décisions S4.6, S4.7, S4.8, 3.7).
    /// </summary>
    internal sealed class ReglagesDepart : IDeclareReglages
    {
        /// <summary>Le kit d'Altérya : le trousseau et les 8 pièces de la Panoplie de l'intrépide.</summary>
        public const string KitAlterya = "10207,10784,10785,10794,10797,10798,10799,10800,10801";

        /// <summary>D1b-237 : le trousseau seul (départ jusqu'à D1b-261a ; depuis DV.199, le départ est <see cref="KitAlterya"/>).</summary>
        public const string KitOfficiel = "10207";

        /// <summary>La Route des âmes, à Incarnam : la carte de son zaap, le n° 49.</summary>
        public const long CarteIncarnam = 154010371L;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Texte("depart.kit", "Départ",
                "Objets donnés dans le sac à la création : leurs numéros, séparés par des virgules (départ, DV.199 : le kit d'Altérya 10207,10784,10785,10794,10797,10798,10799,10800,10801, le trousseau et la Panoplie de l'intrépide ; trousseau seul : 10207).",
                KitAlterya);

            yield return Reglage.Nombre("depart.carte", "Départ",
                "Carte où naît un personnage, qui lui sert aussi de point de sauvegarde tant qu'il n'en a pas enregistré (Incarnam, sans tutoriel).",
                CarteIncarnam, 1, long.MaxValue);

            yield return Reglage.Nombre("defaite.pv_pourcent", "Défaite",
                "Pourcentage de ses PV que garde un joueur vaincu par des monstres.", 50, 1, 100);

            yield return Reglage.UnParmi("defaite.retour", "Défaite",
                "Retour après une défaite hors donjon : son point de sauvegarde, la carte de départ, ou sur place.",
                "sauvegarde", "sauvegarde", "depart", "sur_place");

            yield return Reglage.UnParmi("defaite.retour_donjon", "Défaite",
                "Retour après une défaite en donjon : l'entrée du donjon, son point de sauvegarde, ou sur place.",
                "entree", "entree", "sauvegarde", "sur_place");

            // D1b-216 (DV.166) : les niveaux Oméga sont ouverts, comme sur l'officiel. Départ au dernier
            // niveau de la table du client (1 889, Oméga 1 689) ; ce qu'ils donnent : Managers/NiveauxOmega.cs.
            yield return Reglage.Nombre("niveau.maximum", "Progression",
                "Niveau maximum d'un personnage. Au-delà de 200, ce sont les niveaux Oméga (officiel : sans fin ; ici jusqu'au dernier niveau de la table du client, 1889) : ni capital ni vie en plus, seulement des pods et des places à l'HDV.",
                Managers.NiveauxOmega.NiveauMaximumOfficiel, 1, Managers.NiveauxOmega.NiveauMaximumOfficiel);
        }
    }
}

using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Les réglages de l'HDV (étape D1b-12). Valeurs de départ = l'officiel (Dofus 3, taxes de la
    /// mise à jour 3.1 ; source recherche web : dofuswiki « Market », forum officiel) : 2 % à la mise
    /// en vente, 1 % pour changer un prix, 2 places par niveau et par HDV (partagées par le
    /// compte), 672 h (28 jours) avant le retour des invendus, objets jusqu'au niveau 200.
    /// Le serveur les envoie au jeu dans le descripteur de l'HDV ; D1b-13 s'en sert pour vendre.
    /// </summary>
    internal sealed class ReglagesHdv : IDeclareReglages
    {
        public const string Module = "Hôtel de vente";
        public const string Actif = "hdv.actif";
        public const string Taxe = "hdv.taxe_pourcent";
        public const string TaxeModification = "hdv.taxe_modification_pourcent";
        public const string PlacesParNiveau = "hdv.places_par_niveau";
        public const string DelaiInvendu = "hdv.delai_invendu_heures";
        public const string NiveauMax = "hdv.niveau_max_objet";
        // D1b-66 : historique des ventes, prix moyens, résumé au retour.
        public const string PrixMoyenVentes = "hdv.prix_moyen_ventes";
        public const string HistoriqueJours = "hdv.historique_jours";
        public const string HistoriqueLignes = "hdv.historique_lignes";
        public const string ResumeAbsence = "hdv.resume_absence";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module, "Ouvrir les hôtels de vente (non = le clic sur un HDV ne fait rien).", true);
            yield return Reglage.Nombre(Taxe, Module, "Taxe de mise en vente, en % du prix du lot (officiel : 2).", 2, 0, 50);
            yield return Reglage.Nombre(TaxeModification, Module, "Taxe pour changer le prix d'une offre, en % (officiel : 1).", 1, 0, 50);
            yield return Reglage.Nombre(PlacesParNiveau, Module, "Places de vente par niveau du personnage (jusqu'au 200 ; les niveaux Oméga ont leur réglage) et par HDV, partagées par le compte (officiel : 2).", 2, 1, 100);
            yield return Reglage.Nombre(DelaiInvendu, Module, "Heures avant qu'un objet invendu revienne en banque (officiel : 672, 28 jours).", 672, 1, 8760);
            yield return Reglage.Nombre(NiveauMax, Module, "Niveau maximum des objets vendus (officiel : 200).", 200, 1, 1000);
            yield return Reglage.Nombre(PrixMoyenVentes, Module, "Prix moyen d'un objet : moyenne par unité de ses N dernières ventes (colonne « Prix moyen » de l'onglet Acheter).", 20, 1, 1000);
            yield return Reglage.Nombre(HistoriqueJours, Module, "Historique des ventes : jours gardés à l'affichage (ventes et invendus).", 30, 1, 365);
            yield return Reglage.Nombre(HistoriqueLignes, Module, "Historique des ventes : lignes envoyées au plus.", 500, 10, 5000);
            yield return Reglage.OuiNon(ResumeAbsence, Module, "À l'entrée en jeu, une ligne résume les ventes faites pendant l'absence.", true);
        }

        internal static bool EstActif() => Lire(() => ReglagesServeur.Booleen(Actif), true);
        internal static bool OuiNon(string cle, bool defaut) => Lire(() => ReglagesServeur.Booleen(cle), defaut);
        internal static long Entier(string cle, long defaut) => Lire(() => ReglagesServeur.Entier(cle), defaut);

        /// <summary>Sans service de réglages (tests, outil), la valeur de départ.</summary>
        private static T Lire<T>(System.Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }
}

using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Boites
{
    /// <summary>
    /// Les réglages des boîtes de rangement (onglets d'inventaire créés par le joueur, étape D1b-27).
    /// Valeurs de départ = l'officiel : 8 boîtes par personnage (devblog « customization » d'Ankama,
    /// source recherche web), nom de 25 caractères au plus (limite écrite dans le client 3.6.10.11,
    /// TagEditorUi.HardcodedMaxLength).
    /// </summary>
    internal sealed class ReglagesBoites : IDeclareReglages
    {
        public const string Module = "Boîtes de rangement";
        public const string Actives = "boites.actives";
        public const string Maximum = "boites.maximum";
        public const string LongueurNom = "boites.longueur_nom";

        /// <summary>Valeurs de repli (sans service de réglages : tests, outils).</summary>
        internal const int MaximumDepart = 8;
        internal const int LongueurNomDepart = 25;
        internal const int IconeDepart = 1;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actives, Module, "Le joueur peut créer ses propres onglets d'inventaire (boîtes de rangement) ; non = le serveur ne répond plus aux boîtes.", true);
            yield return Reglage.Nombre(Maximum, Module, "Boîtes de rangement par personnage (officiel : 8 ; le client n'a que 8 onglets, Box1 à Box8).", MaximumDepart, 1, 8);
            yield return Reglage.Nombre(LongueurNom, Module, "Longueur maximum du nom d'une boîte (client : 25).", LongueurNomDepart, 1, 25);
        }

        internal static bool EstActif() => Lire(() => ReglagesServeur.Booleen(Actives), true);
        internal static int MaximumActuel() => (int)System.Math.Clamp(Lire(() => ReglagesServeur.Entier(Maximum), (long)MaximumDepart), 1, MaximumDepart);
        internal static int LongueurNomActuelle() => (int)System.Math.Clamp(Lire(() => ReglagesServeur.Entier(LongueurNom), (long)LongueurNomDepart), 1, LongueurNomDepart);

        private static T Lire<T>(System.Func<T> lire, T defaut)
        {
            try { return lire(); }
            catch { return defaut; }
        }
    }
}

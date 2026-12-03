using System;
using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Poubelles
{
    /// <summary>Les réglages des poubelles publiques (étape D1b-129).</summary>
    internal sealed class ReglagesPoubelles : IDeclareReglages
    {
        public const string Module = "Poubelles";
        public const string Actif = "poubelles.jeter_actif";
        public const string Places = "poubelles.places";

        /// <summary>Le nombre de places que le serveur officiel annonce à l'ouverture (kci f1, capture de Bonta).</summary>
        public const int PlacesDefaut = 100;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module,
                "Jeter dans une poubelle publique et y reprendre ce que les autres ont jeté (non = elle s'ouvre, mais rien n'y bouge).", true);
            yield return Reglage.Nombre(Places, Module,
                "Places d'une poubelle : une fois pleine, il faut qu'un joueur en reprenne pour pouvoir y jeter (le jeu en affiche 100).",
                PlacesDefaut, 1, PlacesDefaut);
        }

        internal static bool EstActif()
        {
            try { return ReglagesServeur.Booleen(Actif); }
            catch { return true; }
        }

        internal static int NombreDePlaces()
        {
            try { return (int)Math.Clamp(ReglagesServeur.Entier(Places), 1, PlacesDefaut); }
            catch { return PlacesDefaut; }
        }
    }
}

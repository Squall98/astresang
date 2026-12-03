using System;
using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-216 (DV.166) : les niveaux Oméga, au-delà du niveau 200, comme sur l'officiel Dofus 3.
    ///
    /// Ce que l'officiel donne (billet « Niveaux Oméga » d'Ankama, recoupé par recherche web le 25/11/2026) :
    /// des niveaux sans fin, le premier à 50 000 000 d'XP au-delà du 200, chacun 1 % plus cher que le
    /// précédent (c'est exactement la table du client : 5 605 424 000 au 201, 5 655 924 000 au 202) ; par
    /// niveau Oméga, <b>+5 pods, +1 place à l'HDV, +1 place en mode marchand</b>, et des ornements et
    /// auras à certains paliers. <b>Rien d'autre</b> : ni capital, ni point de sort, ni vie, ni puissance.
    /// Le « +500 » de la fenêtre de passage Oméga au niveau 300 (Oméga 100) est donc 100 × 5 pods, pas du
    /// capital : le jeu le calcule lui-même, le serveur doit le donner pour de vrai (le maximum de pods).
    ///
    /// Pour tout ce qui se règle sur le niveau (vie, capital, partage d'XP, écart de guilde, tranches de
    /// taux), un niveau Oméga compte comme le dernier niveau classique (<see cref="NiveauDeJeu"/>).
    /// </summary>
    public static class NiveauxOmega
    {
        public const string Module = "Progression";
        public const string ReglagePods = "omega.pods_par_niveau";
        public const string ReglagePlacesHdv = "omega.places_hdv_par_niveau";

        /// <summary>Valeurs officielles, et repli si les réglages ne se lisent pas.</summary>
        public const long PodsOfficiels = 5;
        public const long PlacesHdvOfficielles = 1;

        /// <summary>
        /// Le dernier niveau de la table du client (3.6.10.11) : Oméga 1 689. L'officiel n'a pas de fin,
        /// mais au-delà de la table le serveur ne sait plus ce que vaut un niveau : c'est le maximum
        /// permis et la valeur de départ du réglage <c>niveau.maximum</c>.
        /// </summary>
        public const int NiveauMaximumOfficiel = 1889;

        /// <summary>Le dernier niveau classique (200) : au-delà, c'est l'Oméga.</summary>
        public static int DernierNiveauClassique => Experiencia.UltimoNivelConPuntos;

        /// <summary>Le niveau Oméga d'un personnage de ce niveau (0 jusqu'au 200 ; le 300 est Oméga 100).</summary>
        public static int Omega(int niveau) => Math.Max(0, niveau - DernierNiveauClassique);

        /// <summary>Le niveau qui compte pour les règles du jeu : un Oméga compte comme un 200 ; jamais sous 1.</summary>
        public static int NiveauDeJeu(int niveau) => Math.Clamp(niveau, 1, DernierNiveauClassique);

        /// <summary>Les pods donnés par les niveaux Oméga de ce niveau (Oméga 100 : 500).</summary>
        public static long Pods(int niveau) => Omega(niveau) * Lire(ReglagePods, PodsOfficiels);

        /// <summary>Les places de vente à l'HDV données par les niveaux Oméga de ce niveau (Oméga 100 : 100).</summary>
        public static long PlacesHdv(int niveau) => Omega(niveau) * Lire(ReglagePlacesHdv, PlacesHdvOfficielles);

        private static long Lire(string cle, long repli)
        {
            try { return Math.Max(0, ReglagesServeur.Entier(cle)); }
            catch { return repli; }
        }
    }

    /// <summary>Les réglages des niveaux Oméga (étape D1b-216).</summary>
    internal sealed class ReglagesNiveauxOmega : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(NiveauxOmega.ReglagePods, NiveauxOmega.Module,
                "Pods gagnés par niveau Oméga, au-delà du niveau 200 (officiel : 5).",
                NiveauxOmega.PodsOfficiels, 0, 1000);
            yield return Reglage.Nombre(NiveauxOmega.ReglagePlacesHdv, NiveauxOmega.Module,
                "Places de vente à l'HDV gagnées par niveau Oméga, au-delà du niveau 200 (officiel : 1).",
                NiveauxOmega.PlacesHdvOfficielles, 0, 100);
        }
    }
}

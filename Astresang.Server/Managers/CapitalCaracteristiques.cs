using System;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-208 (défaut n° 13) : LE calcul du capital de caractéristiques, le seul.
    ///
    /// Cinq points par niveau à partir du deuxième, figés au dernier niveau qui en donne
    /// (<see cref="Experiencia.UltimoNivelConPuntos"/>) : au-delà, c'est l'Oméga, qui ne
    /// donne pas de capital. Avant, la fiche (StatsHandler, CharacteristicsHandler) comptait
    /// sans plafond et <c>.level</c> avec : un Iop niveau 300 voyait « 3 / 995 » dans la
    /// fenêtre de Force et « Points restants 503 » en bas de sa fiche.
    ///
    /// Étape D1b-216 (DV.166) : c'est bien l'officiel, un niveau Oméga ne donne aucun capital
    /// (ce qu'il donne : <see cref="NiveauxOmega"/>).
    /// </summary>
    public static class CapitalCaracteristiques
    {
        /// <summary>Points de capital donnés par chaque niveau à partir du deuxième.</summary>
        public const int PointsParNiveau = 5;

        /// <summary>Tout le capital qu'un personnage de ce niveau a à répartir.</summary>
        public static int DuNiveau(int niveau)
            => Math.Max(0, (Math.Min(niveau, Experiencia.UltimoNivelConPuntos) - 1) * PointsParNiveau);

        /// <summary>Le capital gagné (ou perdu, s'il est négatif) en passant d'un niveau à l'autre.</summary>
        public static int Gagne(int de, int a) => DuNiveau(a) - DuNiveau(de);
    }
}

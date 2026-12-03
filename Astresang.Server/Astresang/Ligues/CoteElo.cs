using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.Ligues
{
    /// <summary>
    /// La formule de cote du Kolizéum (étape D1b-278). Le client 3.6 n'en dit rien : c'est un Elo
    /// classique, SUPPOSÉ, réglable (facteur K, cote de départ, plancher) par <see cref="ReglagesLigues"/>.
    /// </summary>
    /// <remarks>
    /// Chaque combattant est comparé à la moyenne des cotes du camp d'en face : attendu
    /// <c>E = 1 / (1 + 10^((Rface − Rmoi) / 400))</c>, puis <c>Rmoi + K × (S − E)</c> avec S = 1 gagné,
    /// 0 perdu, arrondi à l'entier. En 2 contre 2 et 3 contre 3, chacun bouge selon sa propre cote.
    /// </remarks>
    internal static class CoteElo
    {
        internal static double Attendu(double moi, double face) => 1.0 / (1.0 + Math.Pow(10, (face - moi) / 400.0));

        internal static int Apres(int moi, double face, bool gagne, int k, int plancher = 0)
        {
            double s = gagne ? 1.0 : 0.0;
            int nouvelle = (int)Math.Round(moi + k * (s - Attendu(moi, face)), MidpointRounding.AwayFromZero);
            // Un gagnant ne perd jamais, un perdant ne gagne jamais (arrondis, grands écarts).
            if (gagne) nouvelle = Math.Max(nouvelle, moi);
            else nouvelle = Math.Min(nouvelle, moi);
            return Math.Max(plancher, nouvelle);
        }

        internal static double Moyenne(IEnumerable<int> cotes)
        {
            var liste = cotes.ToList();
            return liste.Count == 0 ? 0 : liste.Average();
        }
    }
}

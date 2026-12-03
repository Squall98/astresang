using System.Collections.Generic;
using Astresang.Server.Reglages;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Réglages des monstres ajoutés par l'étape D1a-44 (déclarés ici, à côté de leur module,
    /// comme le veut le socle des réglages de D1a-11).
    /// </summary>
    internal sealed class ReglagesMonstres : IDeclareReglages
    {
        public const string Reaparicion = "monstres.reapparition_minutes";
        /// <summary>D1b-214 : cases laissées libres autour d'un PNJ quand on pose un groupe (0 : seulement sa case).</summary>
        public const string EcartPnj = "monstres.ecart_pnj";
        public const int EcartPnjDeRepli = 1;

        public IEnumerable<Reglage> Declarer()
        {
            // Officiel Dofus 3 (mise à jour 3.1) : un groupe vaincu est remplacé au bout de 3 h
            // environ. L'émulateur le remettait aussitôt.
            yield return Reglage.Nombre(Reaparicion, "Monstres",
                "Minutes avant qu'un nouveau groupe remplace celui qu'on vient de battre, hors donjon " +
                "(officiel : 180 ; 0 = aussitôt, comme l'émulateur d'origine).", 180, 0, 24 * 60) with
            {
                Dangereux = v => long.Parse(v) == 0,
                PourquoiDangereux = "un groupe qui revient aussitôt se farme à l'infini sur la même carte",
            };
            yield return Reglage.Nombre(EcartPnj, "Monstres",
                "Cases laissées libres autour de chaque PNJ quand un groupe de monstres est posé ou se déplace " +
                "(0 = seulement la case du PNJ ; abandonné sur une carte trop petite pour le respecter).",
                EcartPnjDeRepli, 0, 3);
        }
    }
}

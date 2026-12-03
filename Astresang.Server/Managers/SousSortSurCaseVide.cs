namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-248 : quand le 2960 d'un sort de joueur part sur la case visée même vide.
    /// </summary>
    /// <remarks>
    /// Le 2960 fait lancer au lanceur un sort enchaîné sur la case du parent. Pour un sort de
    /// joueur, le moteur ne le faisait partir que sur une case occupée (D1a-25), sauf les
    /// branches « case vide » des scripts du client (<see cref="InvocationsEnZone"/>).
    ///
    /// Le Forgelance écrit tout son kit ainsi : les coups affichés sur la fiche portent le bit
    /// « client seulement » ou le masque « F50000 » (aucun modèle de monstre ne porte ce numéro),
    /// et les vrais sont dans un sort enchaîné par « 2960 a,A,*E3360 » (lanceur Armé) ou
    /// « a,A,*E3589 », zone P1. Les fiches du client disent « occasionne des dommages aux ennemis
    /// en zone » : la zone se pose sur la case visée, qu'il y ait quelqu'un dessus ou non. Sans
    /// ça, Moulin à Vent (anneau sans son centre) ne touchait jamais rien, et les autres ne
    /// touchaient que si la case visée était occupée.
    ///
    /// La règle lue dans les données : un 2960 dont le masque pose une condition d'état sur le
    /// LANCEUR (« *E ») est une branche choisie par l'état du lanceur, pas par la cible ; il part
    /// sur la case visée. Recensement du client 3.6.10.11 : parmi les sorts de classe, seuls les
    /// 12 sorts du Forgelance ont un tel 2960 en « a,A » ; le Pandawa a des « C,*E4029 » et
    /// « C,*E4030 », dont le candidat est toujours le lanceur, que cette règle ne change pas.
    /// </remarks>
    internal static class SousSortSurCaseVide
    {
        internal static bool BrancheParEtatDuLanceur(SpellEffect efecto)
            => efecto.EffectId == 2960 && (efecto.TargetMask ?? "").Contains("*E");
    }
}

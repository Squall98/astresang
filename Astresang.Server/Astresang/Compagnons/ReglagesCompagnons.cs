using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Compagnons;

/// <summary>Réglages des compagnons (étapes D1b-289, D1b-290).</summary>
internal sealed class ReglagesCompagnons : IDeclareReglages
{
    internal const string Combat = "compagnons.combat";
    internal const string CartesInterdites = "compagnons.cartes_interdites";
    internal const string MeurtAvecSonMaitre = "compagnons.meurt_avec_son_maitre";

    public IEnumerable<Reglage> Declarer()
    {
        yield return Reglage.OuiNon(Combat, "Compagnons",
            "Le compagnon équipé (emplacement 28) entre dans les combats contre les monstres, du côté de son maître (étape D1b-289).", true);
        yield return Reglage.Texte(CartesInterdites, "Compagnons",
            "Cartes (ids séparés par des virgules) où les compagnons n'entrent pas en combat, par exemple une salle de donjon " +
            "(étape D1b-290 ; le client 3.6 n'en donne aucune liste : vide au départ).", "");
        yield return Reglage.OuiNon(MeurtAvecSonMaitre, "Compagnons",
            "Le compagnon tombe quand son maître meurt ou abandonne, comme sur l'officiel (étape D1b-290).", true);
    }
}

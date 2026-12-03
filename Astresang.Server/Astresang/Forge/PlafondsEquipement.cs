namespace Astresang.Server.Ajouts.Forge;

public static class PlafondsEquipement
{
    public const int MaxPa = 12, MaxPm = 6, MaxPo = 6;

    public static IReadOnlyDictionary<string, int> ExosQuiComptent(IEnumerable<string?> exosParObjet)
    {
        var resultat = new Dictionary<string, int> { ["PA"] = 0, ["PM"] = 0, ["Portée"] = 0 };
        foreach (var nom in exosParObjet)
            if (nom is not null && resultat.ContainsKey(nom)) resultat[nom] = 1;
        return resultat;
    }

    public static int Plafonner(string carac, int total) => carac switch
    {
        "PA" => Math.Min(total, MaxPa), "PM" => Math.Min(total, MaxPm),
        "Portée" => Math.Min(total, MaxPo), _ => total
    };

    /// <summary>
    /// D1b-25 : ce que l'équipement donne vraiment à une caractéristique (« PA », « PM », « Portée ») :
    /// une seule exo de chaque type compte (la plus forte), puis base + équipement plafonné à
    /// 12 PA, 6 PM, 6 PO (règle officielle, cahier 6.6). Un bonus qui ne dépasse pas reste tel quel.
    /// </summary>
    /// <param name="bonus">Tout ce que l'équipement donne, exos comprises.</param>
    /// <param name="baseDuPerso">Ce que le personnage a sans équipement (6 ou 7 PA, 3 PM, 0 PO).</param>
    /// <param name="exos">La valeur de chaque exo de ce type, objet par objet.</param>
    public static int BonusPlafonne(string carac, int bonus, int baseDuPerso, IEnumerable<int> exos)
    {
        var liste = exos.Where(v => v > 0).ToList();
        if (liste.Count > 1) bonus -= liste.Sum() - liste.Max();
        return Math.Min(bonus, Plafonner(carac, baseDuPerso + bonus) - baseDuPerso);
    }
}

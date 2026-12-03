using Astresang.Server.Managers;
using ItemEffect = Astresang.Server.Managers.Equipment.ItemEffect;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// D1b-25 : les plafonds de l'équipement (12 PA, 6 PM, 6 PO) et « une seule exo de chaque type
/// compte », appliqués aux deux fiches du serveur : celle que le jeu affiche (<c>Equipment.Bonuses</c>,
/// caractéristiques 1, 23, 19) et celle du combat (<c>StatsHandler.GetEquipBonus</c>).
/// </summary>
public static class PlafondsServeur
{
    private static readonly (int Carac, int Effet, string Nom)[] Lignes = { (1, 111, "PA"), (23, 128, "PM"), (19, 117, "Portée") };

    /// <summary>Ce que le personnage a sans équipement (PA de naissance, 3 PM, 0 PO).</summary>
    public static int BaseDe(int carac) => carac switch
    {
        1 => Handlers.StatsHandler.PlayerInnateAp(),
        23 => Handlers.StatsHandler.PlayerBaseMp,
        _ => 0,
    };

    /// <summary>Les exos de cette caractéristique sur les objets portés : leur valeur, objet par objet.</summary>
    public static List<int> Exos(int effet, IEnumerable<(int Modele, IReadOnlyList<ItemEffect> Effets)> portes)
    {
        var exos = new List<int>();
        foreach (var (modele, effets) in portes)
        {
            long v = effets.Where(e => e.Effect == effet && e.Text == null && e.DiceNum == 0 && e.DiceSide == 0).Sum(e => e.Value);
            if (v <= 0) continue;
            var t = Forgemagic.TemplateOf(modele);
            if (t != null && (t.MaxOf(effet) ?? 0) <= 0) exos.Add((int)v);
        }
        return exos;
    }

    /// <summary>Le bonus d'une caractéristique (1, 23 ou 19) une fois les règles appliquées.</summary>
    public static int Bonus(int carac, int bonus, IEnumerable<(int Modele, IReadOnlyList<ItemEffect> Effets)> portes)
    {
        if (!ReglagesForge.AvecPlafonds()) return bonus;
        var l = Lignes.FirstOrDefault(x => x.Carac == carac);
        if (l.Nom == null) return bonus;
        return PlafondsEquipement.BonusPlafonne(l.Nom, bonus, BaseDe(carac), Exos(l.Effet, portes));
    }

    /// <summary>Applique les règles au total d'une fiche (caractéristique → bonus).</summary>
    public static void Appliquer(Dictionary<int, long> total, IEnumerable<(int Modele, IReadOnlyList<ItemEffect> Effets)> portes)
    {
        if (!ReglagesForge.AvecPlafonds()) return;
        var liste = portes.ToList();
        foreach (var l in Lignes)
        {
            if (!total.TryGetValue(l.Carac, out long b)) continue;
            total[l.Carac] = Bonus(l.Carac, (int)b, liste);
        }
    }
}

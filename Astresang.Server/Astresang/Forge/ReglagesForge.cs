using System.Collections.Frozen;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// Les réglages de la forge lisible (étape D1b-25), tous dans le panel. Valeurs de départ : celles de
/// l'atelier de test validé avec les amis (cahier 6.6, <c>var DEF</c>), copiées dans <see cref="ReglesForge"/>.
/// </summary>
internal sealed class ReglagesForge : IDeclareReglages
{
    public const string Module = "Forge";
    public const string Lisible = "forge.lisible";
    public const string Messages = "forge.messages";
    public const string Plafonds = "forge.plafonds_equipement";
    public const string SansChaleur = "forge.objets_sans_chaleur";
    public const string StabilisantObjet = "forge.stabilisant_objet";
    public const string StabilisantRecette = "forge.stabilisant_recette";
    public const string FusionToutMaxCle = "forge.fusion_tout_max";
    public const string FusionToutArretMaxCle = "forge.fusion_tout_arret_max";

    /// <summary>« Fusionner tout » : runes posées au plus d'un coup (départ : 100).</summary>
    public const int FusionToutMaxParDefaut = 100;

    /// <summary>« Estabilizador temporal » : un objet du client sans recette ni butin, repris pour le stabilisant.</summary>
    public const int StabilisantParDefaut = 14239;

    /// <summary>10 edelweiss (fleur de niveau 100), 10 bois d'if (bois de niveau 100), 5 viscères de tanuki (butin de niveau 125).</summary>
    public const string RecetteParDefaut = "594:10,461:10,10284:5";

    private static readonly (string Cle, string Libelle, Func<ReglesForge, int> Lire, long Min, long Max)[] Nombres =
    {
        ("forge.chance_loin", "Chance d'une rune loin du maximum de la ligne, en % (atelier : 90).", r => r.Cmax, 1, 100),
        ("forge.chance_dernier_cran", "Chance d'une rune au dernier cran avant le maximum, en % (atelier : 50).", r => r.Cmin, 1, 100),
        ("forge.malus_pa", "Points de chance retirés à une rune Pa (atelier : 10).", r => r.MalusPa, 0, 100),
        ("forge.malus_ra", "Points de chance retirés à une rune Ra (atelier : 20).", r => r.MalusRa, 0, 100),
        ("forge.perte", "Chance qu'une rune ratée fasse baisser une autre ligne, en % (atelier : 100).", r => r.Perte, 0, 100),
        ("forge.reliquat_max", "Plafond du reliquat, en poids (atelier : 101).", r => r.ReliquatMax, 0, 1000),
        ("forge.exo_chance", "Chance d'une exo PA, PM ou Portée, en % (atelier : 10).", r => r.ExoBase, 0, 100),
        ("forge.exo_garantie", "Essai d'exo qui réussit à coup sûr (atelier : 30e).", r => r.Garantie, 1, 1000),
        ("forge.exo_perte", "Poids perdu par une ligne quand une exo rate, en % du poids de l'exo (atelier : 30).", r => r.PerteExo, 0, 100),
        ("forge.exo_reliquat_rendu", "Part du poids de l'exo rendue au reliquat quand elle saute, en % (atelier : 100).", r => r.ReliquatExo, 0, 100),
        ("forge.over_division", "Division de la chance au-dessus du maximum (atelier : 2).", r => r.OverDiv, 1, 100),
        ("forge.limite", "Poids d'over au plus par ligne, et d'over et d'exo ensemble par objet (atelier : 101).", r => r.Limite, 0, 1000),
        ("forge.chauffe", "Chaleur ajoutée par un essai d'exo ou d'over (atelier : 10).", r => r.Chauffe, 0, 100),
        ("forge.tranche", "Tranche de chaleur qui retire un point de chance (atelier : 10 ; 0 = la chaleur ne retire rien).", r => r.Tranche, 0, 100),
        ("forge.refroidissement", "Chaleur retirée par une rune posée sous le maximum (atelier : 5).", r => r.Refroid, 0, 100),
        ("forge.stabilisant_bonus", "Points de chance donnés par le stabilisant au prochain essai d'exo ou d'over (atelier : 5).", r => r.StabBonus, 0, 100),
        ("forge.plancher", "Chance la plus basse d'une exo ou d'un over, en % (atelier : 2).", r => r.Plancher, 0, 100),
        ("forge.niveau_ra", "Niveau du métier pour les runes Ra (atelier : 60).", r => r.NivRa, 1, 200),
        ("forge.niveau_exo", "Niveau du métier pour exo, over et stabilisant (atelier : 100).", r => r.NivExo, 1, 200),
    };

    public IEnumerable<Reglage> Declarer()
    {
        var d = new ReglesForge();
        yield return Reglage.OuiNon(Lisible, Module, "La forge lisible : chances affichées, ligne annoncée, reliquat, chaleur, exos PA/PM/Portée seulement (non = l'ancienne forge du serveur d'origine).", true);
        yield return Reglage.OuiNon(Messages, Module, "Après chaque rune, une ligne dans le chat : la chance, ce qui a baissé, le reliquat et la ligne qui baissera si la suivante rate.", true);
        yield return Reglage.OuiNon(Plafonds, Module, "Équipement plafonné à 12 PA, 6 PM et 6 PO, et une seule exo de chaque type compte (règle officielle).", true);
        yield return Reglage.Nombre(FusionToutMaxCle, Module, "« Fusionner tout » : runes posées au plus d'un coup (départ : 100).", FusionToutMaxParDefaut, 1, 10000);
        yield return Reglage.OuiNon(FusionToutArretMaxCle, Module, "« Fusionner tout » s'arrête quand la ligne atteint son maximum, si elle partait en dessous (comme l'atelier ; non = continue en over).", true);
        yield return Reglage.OuiNon("forge.overs", Module, "Les overs (au-dessus du maximum d'une ligne) sont permis (atelier : oui).", d.Overs);
        foreach (var n in Nombres) yield return Reglage.Nombre(n.Cle, Module, n.Libelle, n.Lire(d), n.Min, n.Max);
        yield return Reglage.Texte(SansChaleur, Module, "Objets sans chaleur, qui n'ont presque rien à remonter (numéros séparés par des virgules ; atelier : 2469, le Gélano).", string.Join(",", d.ObjetsSansChaleur.Order()));
        yield return Reglage.Nombre(StabilisantObjet, Module, "Numéro de l'objet qui sert de stabilisant (départ : 14239, « Stabilisateur temporel », sans autre usage).", StabilisantParDefaut, 1, int.MaxValue);
        yield return Reglage.Texte(StabilisantRecette, Module, "Recette du stabilisant, fabriqué par un forgemage de niveau 100 à sa table (.forge stabilisant) : objet:quantité séparés par des virgules (départ : 10 edelweiss, 10 bois d'if, 5 viscères de tanuki).", RecetteParDefaut);
    }

    /// <summary>Les règles du moment ; sans service de réglages (tests, outils), celles de l'atelier.</summary>
    internal static ReglesForge Regles()
    {
        var d = new ReglesForge();
        int N(int i) => (int)Entier(Nombres[i].Cle, Nombres[i].Lire(d));
        return new ReglesForge
        {
            Cmax = N(0), Cmin = N(1), MalusPa = N(2), MalusRa = N(3), Perte = N(4), ReliquatMax = N(5),
            ExoBase = N(6), Garantie = N(7), PerteExo = N(8), ReliquatExo = N(9), OverDiv = N(10), Limite = N(11),
            Chauffe = N(12), Tranche = N(13), Refroid = N(14), StabBonus = N(15), Plancher = N(16), NivRa = N(17), NivExo = N(18),
            Overs = OuiNon("forge.overs", d.Overs),
            ObjetsSansChaleur = Liste(Lire(() => ReglagesServeur.Valeur(SansChaleur), "2469")).ToFrozenSet(),
        }.Corriger();
    }

    internal static bool EstLisible() => OuiNon(Lisible, true);
    internal static bool AvecMessages() => OuiNon(Messages, true);
    internal static bool AvecPlafonds() => OuiNon(Plafonds, true);
    internal static int FusionToutMax() => (int)Entier(FusionToutMaxCle, FusionToutMaxParDefaut);
    internal static bool FusionToutArretMax() => OuiNon(FusionToutArretMaxCle, true);
    internal static int Stabilisant() => (int)Entier(StabilisantObjet, StabilisantParDefaut);

    /// <summary>La recette du stabilisant : (objet, quantité). Un morceau illisible est ignoré.</summary>
    internal static IReadOnlyList<(int Objet, int Quantite)> Recette() => LireRecette(Lire(() => ReglagesServeur.Valeur(StabilisantRecette), RecetteParDefaut));

    internal static IReadOnlyList<(int Objet, int Quantite)> LireRecette(string? texte)
    {
        var recette = new List<(int, int)>();
        foreach (var morceau in (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = morceau.Split(':', StringSplitOptions.TrimEntries);
            if (p.Length == 2 && int.TryParse(p[0], out int objet) && int.TryParse(p[1], out int n) && objet > 0 && n > 0)
                recette.Add((objet, n));
        }
        return recette;
    }

    private static IEnumerable<int> Liste(string? texte)
    {
        foreach (var morceau in (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(morceau, out int n)) yield return n;
    }

    private static long Entier(string cle, long defaut) => Lire(() => ReglagesServeur.Entier(cle), defaut);
    private static bool OuiNon(string cle, bool defaut) => Lire(() => ReglagesServeur.Booleen(cle), defaut);

    private static T Lire<T>(Func<T> lire, T defaut)
    {
        try { return lire(); }
        catch { return defaut; }
    }
}

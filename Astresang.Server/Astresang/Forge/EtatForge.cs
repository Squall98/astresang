namespace Astresang.Server.Ajouts.Forge;

/// <summary>État persistant : U conserve la victime annoncée entre deux fusions.</summary>
public sealed class EtatForge
{
    public int[] Jet { get; set; } = [];
    public int[] Valeurs { get; set; } = [];
    public double Reliquat { get; set; }
    public int Chaleur { get; set; }
    public ExoForge? Exo { get; set; }
    public string ExoVia { get; set; } = "";
    public int EssaisExo { get; set; }
    public int Bonus { get; set; }
    public double U { get; set; }

    public EtatForge Copier() => new()
    {
        Jet = (int[])Jet.Clone(), Valeurs = (int[])Valeurs.Clone(), Reliquat = Reliquat,
        Chaleur = Chaleur, Exo = Exo, ExoVia = ExoVia, EssaisExo = EssaisExo, Bonus = Bonus, U = U
    };
}

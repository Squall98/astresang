using System.Collections.Frozen;

namespace Astresang.Server.Ajouts.Forge;

public sealed record ReglesForge
{
    public int Cmax { get; init; } = 90;
    public int Cmin { get; init; } = 50;
    public int MalusPa { get; init; } = 10;
    public int MalusRa { get; init; } = 20;
    public int Perte { get; init; } = 100;
    public int ReliquatMax { get; init; } = 101;
    public int ExoBase { get; init; } = 10;
    public int Garantie { get; init; } = 30;
    public int PerteExo { get; init; } = 30;
    public int ReliquatExo { get; init; } = 100;
    public bool Overs { get; init; } = true;
    public int OverDiv { get; init; } = 2;
    public int Limite { get; init; } = 101;
    public int Chauffe { get; init; } = 10;
    public int Tranche { get; init; } = 10;
    public int Refroid { get; init; } = 5;
    public int StabBonus { get; init; } = 5;
    public int Plancher { get; init; } = 2;
    public int NivRa { get; init; } = 60;
    public int NivExo { get; init; } = 100;
    public IReadOnlySet<int> ObjetsSansChaleur { get; init; } = new[] { 2469 }.ToFrozenSet();

    public ReglesForge Corriger() => Cmin > Cmax ? this with { Cmin = Cmax } : this;
}

namespace Astresang.Server.Ajouts.Forge;

public sealed record OptionsForge
{
    public int NiveauMetier { get; init; } = 200;
    public bool UtiliserReliquat { get; init; } = true;
    public bool ArretSiBaisse { get; init; } = true;
    public Func<int, TypeRune, bool>? RuneDisponible { get; init; }
}

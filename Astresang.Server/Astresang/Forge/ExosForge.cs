namespace Astresang.Server.Ajouts.Forge;

public static class ExosForge
{
    public static ExoForge PA { get; } = new(111, "PA", 100);
    public static ExoForge PM { get; } = new(128, "PM", 90);
    public static ExoForge Portee { get; } = new(117, "Portée", 51);
    public static IReadOnlyList<ExoForge> Toutes { get; } = Array.AsReadOnly(new[] { PA, PM, Portee });
}

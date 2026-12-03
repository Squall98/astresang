namespace Astresang.Server.Ajouts.Forge;

public sealed class HasardSysteme : IHasard
{
    public double Suivant() => Random.Shared.NextDouble();
}

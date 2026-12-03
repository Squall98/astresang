namespace Astresang.Server.Ajouts.Forge;

/// <summary>Le hasard du serveur (celui de l'atelier de forgemagie) vu par le moteur de la forge.</summary>
public sealed class HasardDe : IHasard
{
    private readonly Random de;
    public HasardDe(Random de) => this.de = de;
    public double Suivant() => de.NextDouble();
}

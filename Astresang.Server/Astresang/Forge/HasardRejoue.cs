namespace Astresang.Server.Ajouts.Forge;

/// <summary>Copie puis consomme une suite de tirages, sans retour au début.</summary>
public sealed class HasardRejoue : IHasard
{
    private readonly double[] nombres;
    private int position;

    public HasardRejoue(IEnumerable<double> nombres) => this.nombres = nombres.ToArray();
    public int Restants => nombres.Length - position;
    public double Suivant() => Restants > 0
        ? nombres[position++]
        : throw new InvalidOperationException("La suite de hasard est épuisée.");
}

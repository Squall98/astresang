namespace Astresang.Server.Ajouts.Forge;

/// <summary>Fournit un nombre dans [0, 1), comme Math.random().</summary>
public interface IHasard
{
    double Suivant();
}

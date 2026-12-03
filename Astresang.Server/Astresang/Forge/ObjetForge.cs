namespace Astresang.Server.Ajouts.Forge;

public sealed record ObjetForge(int Id, string Nom, int Niveau, IReadOnlyList<LigneForge> Lignes, bool SansChaleur = false);

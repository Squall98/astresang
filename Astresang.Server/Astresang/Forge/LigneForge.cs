namespace Astresang.Server.Ajouts.Forge;

public sealed record LigneForge(int Effet, string Nom, int Min, int Max, double PoidsPoint, IReadOnlyList<int> Gains);

namespace Astresang.Server.Ajouts.Forge;

public sealed record ResultatFusion(bool Reussi, string Via, int Chance, int Gain, LigneQuiBaisse? Baisse, double EntreReliquat, int ChaleurAvant, int ChaleurApres);

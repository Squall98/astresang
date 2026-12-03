namespace Astresang.Server.Securite.Controles;

/// <summary>La réponse d'un contrôle : accepté, ou refusé avec le motif écrit dans le journal.</summary>
public readonly record struct Verdict(bool Accepte, string? Motif)
{
    public static Verdict Oui => new(true, null);
    public static Verdict Non(string motif) => new(false, motif);
}

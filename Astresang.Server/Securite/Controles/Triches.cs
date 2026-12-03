using System.Collections.Concurrent;
using Astresang.Server.Network;

namespace Astresang.Server.Securite.Controles;

/// <summary>
/// Ce que le serveur refuse de croire. Chaque refus laisse une ligne « [Triche] … » dans la console
/// et un événement <c>triche.refusee</c> dans le journal d'activité : c'est là qu'une future
/// modération (sanctions, panel) ira lire. Rien n'est sanctionné ici : on refuse, on note.
/// </summary>
public static class Triches
{
    private static readonly ConcurrentQueue<string> dernieres = new();
    private static long total;

    /// <summary>Les derniers refus (200 au plus), pour les tests et le dépannage.</summary>
    public static IReadOnlyCollection<string> Dernieres => dernieres;
    public static long Total => Interlocked.Read(ref total);

    /// <summary>Note le refus et renvoie toujours false, pour s'écrire <c>return Triches.Refuser(…)</c>.</summary>
    public static bool Refuser(string controle, string motif)
    {
        var session = SessionContext.Current;
        string ligne = $"[Triche] {controle} refusé pour {session.State.CharacterName} " +
                       $"({session.State.CharacterId}) sur la carte {session.State.MapId} : {motif}";
        Console.WriteLine(ligne);

        Interlocked.Increment(ref total);
        dernieres.Enqueue(ligne);
        while (dernieres.Count > 200) dernieres.TryDequeue(out _);
        PaquetsImpossibles.NoterRefus(session, controle);   // couper si ça insiste (étape D1a-30)

        try
        {
            ActivityJournal.Current.Write("triche.refusee", session.AccountId, session.State.CharacterId,
                                          new { controle, motif, carte = session.State.MapId });
        }
        catch (Exception) { }   // le journal ne doit jamais faire tomber un message du jeu
        return false;
    }

    /// <summary>Un verdict : true s'il est accepté, sinon le refus est noté.</summary>
    public static bool Juger(string controle, Verdict verdict)
        => verdict.Accepte || Refuser(controle, verdict.Motif ?? "sans motif");
}

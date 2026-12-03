using System.Runtime.CompilerServices;
using Astresang.Protocol;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Securite;

/// <summary>
/// Les paquets impossibles : refuser, noter, et couper la connexion si ça insiste.
///
/// Les refus eux-mêmes viennent des contrôles (<c>Securite\Controles</c>, tous passent par
/// <c>Triches.Refuser</c>) ; ici on les compte, connexion par connexion, avec le rythme des messages
/// reçus. Couper n'est pas une sanction : le joueur peut se reconnecter, le compteur repart de zéro,
/// et la décision de sanctionner reste humaine (elle se lit dans le journal d'activité :
/// <c>paquets.coupure</c>, <c>triche.refusee</c>). Un compte de test est épargné : ses refus restent
/// refusés et notés, seule la coupure lui est retirée.
/// </summary>
public static class PaquetsImpossibles
{
    public const string SeuilRefus = "paquets.refus_par_minute";
    public const string SeuilMessages = "paquets.messages_par_seconde";
    public const string AlertePanel = "alertes.panel";
    public const string AlerteDiscord = "alertes.discord";

    private static readonly ConditionalWeakTable<GameSession, CompteurPaquets> compteurs = new();
    private static long coupures;

    /// <summary>Les connexions coupées depuis le démarrage, pour les tests et le dépannage.</summary>
    public static long Coupures => Interlocked.Read(ref coupures);

    /// <summary>Dit si un compte est étiqueté « compte de test » ; remplacé dans les tests.</summary>
    internal static Func<long, bool> EstCompteTest { get; set; } = DatabaseManager.IsTestAccount;

    /// <summary>Le journal où vont coupures et alertes ; remplacé dans les tests, qui n'y écrivent rien de faux.</summary>
    internal static ActivityJournal Journal { get; set; } = ActivityJournal.Current;

    /// <summary>
    /// Les ordres qui n'ont de sens qu'avec un personnage dans le monde. Pas ceux que le jeu envoie
    /// tout seul pendant un chargement (battement, demande des acteurs…) : ceux-là, un jeu honnête
    /// peut les envoyer à contretemps.
    /// </summary>
    private static readonly string[] OrdresDuMonde =
    {
        Op.Uri(Op.Jrw), Op.Uri(Op.Jqk), Op.Uri(Op.Hqa), Op.Uri(Op.Iwo), Op.Uri(Op.Iov), Op.Uri(Op.Ioy),
        Op.Uri(Op.Kea), Op.Uri(Op.Iuk), Op.Uri(Op.Iuw), Op.Uri(Op.Kum), Op.Uri(Op.Hjc),
    };

    /// <summary>Appelé par <c>Triches.Refuser</c> : un ordre impossible de plus pour cette connexion.</summary>
    public static void NoterRefus(GameSession session, string controle)
        => compteurs.GetOrCreateValue(session).Refus(controle, DateTime.UtcNow, ReglagesServeur.Entier(SeuilRefus));

    /// <summary>Un message reçu de cette connexion. Vrai s'il faut la couper sans le traiter.</summary>
    public static bool MessageRecu(GameSession session)
    {
        var compteur = compteurs.GetOrCreateValue(session);
        compteur.Message(DateTime.UtcNow, ReglagesServeur.Entier(SeuilMessages));
        return Decider(session, compteur);
    }

    /// <summary>Après le traitement d'un message : les refus qu'il a provoqués suffisent-ils à couper ?</summary>
    public static bool ACouper(GameSession session)
        => Decider(session, compteurs.GetOrCreateValue(session));

    /// <summary>
    /// Un ordre du monde sans personnage dans le monde : refusé et noté. Sans ce refus, il s'exécutait
    /// sur un état vide (marcher avant d'avoir choisi un personnage, par exemple).
    /// </summary>
    public static bool OrdreSansPersonnage(GameSession session, string payloadStr)
    {
        if (session.IsInWorld) return false;
        string? ordre = OrdreDuMonde(payloadStr);
        if (ordre == null) return false;
        Controles.Triches.Refuser("Ordre", $"{ordre} sans personnage dans le monde");
        return true;
    }

    /// <summary>Le code de l'ordre du monde que porte ce message, ou null.</summary>
    internal static string? OrdreDuMonde(string payloadStr)
    {
        foreach (string ordre in OrdresDuMonde)
        {
            if (payloadStr.Contains(ordre)) return ordre.Substring(ordre.LastIndexOf('/') + 1);
        }
        return null;
    }

    private static bool Decider(GameSession session, CompteurPaquets compteur)
    {
        string? motif = compteur.Motif;
        if (motif == null) return false;

        var etat = session.State;
        if (EstCompteTest(session.AccountId))
        {
            compteur.Repartir();
            Console.WriteLine($"[Paquets] Compte de test {session.AccountId} épargné : {motif}");
            Ecrire("paquets.epargne", session, new { motif });
            return false;
        }

        Interlocked.Increment(ref coupures);
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"[Paquets] Connexion coupée pour {etat.CharacterName} ({etat.CharacterId}), " +
                          $"compte {session.AccountId} : {motif}");
        Console.ResetColor();
        Ecrire("paquets.coupure", session, new { motif, carte = etat.MapId, ip = etat.ClientIp });

        Admin.JournauxDuServeur.AlertesDuStaff.Alerter("paquets.coupure",
            $"Connexion coupée pour {etat.CharacterName} : {motif}", session.AccountId, etat.CharacterId, Journal);
        return true;
    }

    // Le journal ne doit jamais faire tomber un message du jeu, ni empêcher une coupure.
    private static void Ecrire(string evenement, GameSession session, object details)
    {
        try { Journal.Write(evenement, session.AccountId, session.State.CharacterId, details); }
        catch (Exception) { }
    }
}

/// <summary>
/// Le compteur d'une connexion, sans rien d'autre que des dates : deux fenêtres glissantes, une
/// minute pour les ordres refusés et une seconde pour les messages reçus. Un seuil à 0 ne coupe jamais.
/// </summary>
public sealed class CompteurPaquets
{
    private static readonly TimeSpan UneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UneSeconde = TimeSpan.FromSeconds(1);
    private static readonly char[] ChiffresDuNom = "0123456789".ToCharArray();

    private readonly object verrou = new();
    private readonly Queue<(DateTime Quand, string Controle)> refus = new();
    private readonly Queue<DateTime> messages = new();
    private string? motif;

    /// <summary>Pourquoi il faut couper, ou null tant que rien ne l'exige.</summary>
    public string? Motif
    {
        get { lock (verrou) return motif; }
    }

    public void Refus(string controle, DateTime maintenant, long seuil)
    {
        lock (verrou)
        {
            if (seuil <= 0) { refus.Clear(); return; }

            refus.Enqueue((maintenant, controle));
            while (refus.Peek().Quand <= maintenant - UneMinute) refus.Dequeue();
            if (refus.Count < seuil || motif != null) return;

            // Les noms sans leur numéro (« Sort 123 » → « Sort ») : c'est le debug qui s'en sert.
            var parControle = refus
                .GroupBy(r => r.Controle.Split(ChiffresDuNom, 2)[0].Trim())
                .OrderByDescending(g => g.Count())
                .Select(g => $"{g.Key} ×{g.Count()}");
            motif = $"{refus.Count} ordres impossibles en moins d'une minute ({string.Join(", ", parControle)})";
        }
    }

    public void Message(DateTime maintenant, long seuil)
    {
        lock (verrou)
        {
            if (seuil <= 0) { messages.Clear(); return; }

            messages.Enqueue(maintenant);
            while (messages.Peek() <= maintenant - UneSeconde) messages.Dequeue();
            if (messages.Count >= seuil && motif == null)
                motif = $"{messages.Count} messages en moins d'une seconde";
        }
    }

    /// <summary>Tout repart de zéro (compte de test épargné).</summary>
    public void Repartir()
    {
        lock (verrou)
        {
            refus.Clear();
            messages.Clear();
            motif = null;
        }
    }
}

/// <summary>Les seuils de la coupure (S9.18) et les interrupteurs des alertes du staff (MA.25).</summary>
internal sealed class ReglagesPaquetsImpossibles : IDeclareReglages
{
    public IEnumerable<Reglage> Declarer()
    {
        yield return Reglage.Nombre(PaquetsImpossibles.SeuilRefus, "Contrôles",
            "Ordres impossibles en une minute avant de couper la connexion (0 = ne jamais couper). Le joueur peut se reconnecter.",
            20, 0, 1000) with
        {
            Dangereux = v => long.Parse(v) == 0,
            PourquoiDangereux = "sans ce seuil, un jeu modifié peut essayer des ordres impossibles sans fin",
        };
        yield return Reglage.Nombre(PaquetsImpossibles.SeuilMessages, "Contrôles",
            "Messages reçus en une seconde avant de couper la connexion (0 = ne jamais couper). Le joueur peut se reconnecter.",
            100, 0, 100000) with
        {
            Dangereux = v => long.Parse(v) == 0,
            PourquoiDangereux = "sans ce seuil, un seul jeu modifié peut noyer le serveur de messages",
        };
        yield return Reglage.OuiNon(PaquetsImpossibles.AlertePanel, "Contrôles",
            "Alertes du staff dans le panel (onglet Alertes des journaux).", true);
        yield return Reglage.OuiNon(PaquetsImpossibles.AlerteDiscord, "Contrôles",
            "Alertes du staff sur le Discord du staff (salon #alertes, par l'adresse du salon en attendant le bot).", true);
    }
}

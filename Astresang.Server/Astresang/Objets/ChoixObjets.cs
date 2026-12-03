using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.Objets;

/// <summary>Usage en deux temps de l'effet 3008. Le client affiche les options de sa table Choices.</summary>
/// <remarks>
/// Étape D1b-305 : en plus des options « objet » (rewardType 4), les options « téléportation » (rewardType 6, la valeur
/// est une référence de carte MapReferences, comme l'effet 826 : les Ankres des dimensions divines, choix 28 à 32) et
/// « altération » (rewardType 2 : la Compensation exceptionnelle, choix 22, altérations 779 à 781). Lu dans la table
/// Choices du client 3.6.10.11. Une ligne de objets_choix.json a 3 nombres (objet) ou 4 (le 4e est le rewardType).
/// Les conditions du modèle (critères) sont lues comme pour les autres objets (PL lu, OA et PZ laissés passer).
/// </remarks>
internal sealed class ChoixObjets : IDeclareMessages
{
    internal const int Effet = 3008;
    internal const string Ouvre = "kss";
    internal const string Valide = "kso";
    internal const string Annule = "ksh";

    internal const int GenreObjet = 4, GenreTeleportation = 6, GenreAlteration = 2;

    /// <summary>Une option : Modele est l'objet (genre 4), la référence de carte (6) ou l'altération (2).</summary>
    internal sealed record Option(int Id, int Modele, int Quantite, int Genre = GenreObjet);
    private sealed record Demande(long Personnage, long Carte, long Uid, int Modele, int Choix);

    // L'aiguillage traite les requêtes d'une session une à la fois. À la déconnexion, le choix disparaît.
    private static readonly ConditionalWeakTable<GameSession, Demande> Attentes = new();
    private static readonly Lazy<IReadOnlyDictionary<int, Option[]>> Catalogue = new(() =>
        Lire(Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_choix.json")));

    internal static IReadOnlyDictionary<int, Option[]> Lire(string fichier)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            var choix = new Dictionary<int, Option[]>();
            foreach (var ligne in doc.RootElement.EnumerateObject())
            {
                if (!int.TryParse(ligne.Name, out int id) || id <= 0) continue;
                var valeurs = ligne.Value.EnumerateArray().ToArray();
                if (valeurs.Any(o => o.GetArrayLength() is not (3 or 4))) continue;
                var options = valeurs
                    .Select(o => new Option(o[0].GetInt32(), o[1].GetInt32(), o[2].GetInt32(),
                                            o.GetArrayLength() == 4 ? o[3].GetInt32() : GenreObjet)).ToArray();
                if (options.Length > 0 && options.All(o => o.Id > 0 && o.Modele > 0 && o.Quantite > 0
                                                           && o.Genre is GenreObjet or GenreTeleportation or GenreAlteration)
                    && options.Select(o => o.Id).Distinct().Count() == options.Length)
                    choix.Add(id, options);
            }
            return choix;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or InvalidOperationException or ArgumentException or FormatException)
        {
            Console.WriteLine($"[Objets] objets_choix.json illisible : {ex.Message}");
            return new Dictionary<int, Option[]>();
        }
    }

    internal static int ChoixDuModele(IReadOnlyList<Equipment.ItemEffect> effets, string criteres,
                                      Func<string, bool>? criteresRemplis = null)
    {
        // Le catalogue couvre uniquement les boîtes dont le choix est le seul effet d'usage. Une condition du client
        // (Ankres : OA=…&PL>49&PZ=1) se lit par criteresRemplis (D1b-305) ; sans lecteur, l'objet reste fermé.
        if (!string.IsNullOrWhiteSpace(criteres) && criteresRemplis?.Invoke(criteres) != true) return 0;
        var usage = effets.Where(e => !UsageObjets.Descriptifs.Contains(e.Effect)).Take(2).ToArray();
        return usage.Length == 1 && usage[0].Effect == Effet && usage[0].Value is > 0 and <= int.MaxValue
            ? (int)usage[0].Value : 0;
    }

    internal static async Task OuvrirAsync(GameSession session, NetworkStream? stream, Equipment.Item objet,
                                           IReadOnlyList<Equipment.ItemEffect> effets, string criteres)
    {
        var etat = session.State;
        if (etat.IsInFight)
        {
            await EnvoyerAsync(session, stream, Info(MessageJeu.ImpossibleEnCombat));
            return;
        }

        int id = ChoixDuModele(effets, criteres, c => Criteres.Refus(c,
            new EtatUsage(etat.CharacterLevel, 0, new Dictionary<int, int>(), 0, Modele: objet.Template)) == null);
        if (objet.Position != Equipment.Bag || !Catalogue.Value.TryGetValue(id, out var options))
        {
            await EnvoyerAsync(session, stream, Info(MessageJeu.PasLesConditions));
            return;
        }
        if (stream == null && !session.TieneCliente) return;

        Attentes.AddOrUpdate(session, new Demande(etat.CharacterId, etat.MapId, objet.Uid, objet.Template, id));
        await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Ouvre, Ouverture(id, options)));
    }

    // epd::bant(kss) ouvre SpellPickerUI en mode individuel. Le client lit l'id du choix en f3
    // en f3, l'autorisation d'annuler en f2, et chaque option par sa position (ksw.f1) et son id (ksw.f2).
    internal static byte[] Ouverture(int id, IReadOnlyList<Option> options)
    {
        var pb = Pb.New();
        for (int position = 0; position < options.Count; position++)
            pb.Msg(1, Pb.New().VarIfNotZero(1, position).Var(2, options[position].Id));
        return pb.Var(2, 1).Var(3, id).Build();
    }

    public IEnumerable<RouteMessage> Messages()
    {
        yield return new RouteMessage(Valide, "objets : valider le choix individuel", ValiderAsync)
        { Prend = c => Attentes.TryGetValue(c.Session, out _) };
        yield return new RouteMessage(Annule, "objets : annuler le choix individuel", c =>
        {
            Attentes.Remove(c.Session);
            return Task.CompletedTask;
        })
        { Prend = c => Attentes.TryGetValue(c.Session, out _) };
    }

    private static async Task ValiderAsync(ContexteMessage c)
    {
        if (!Attentes.TryGetValue(c.Session, out var demande)) return;
        Attentes.Remove(c.Session);
        var etat = c.Session.State;
        var objet = Equipment.ByUid(demande.Uid);
        var options = Catalogue.Value[demande.Choix];
        var option = LireOption(c.Payload, options);
        var stream = c.Stream ?? c.Session.Stream;
        if (etat.CharacterId != demande.Personnage || etat.MapId != demande.Carte || etat.IsInFight
            || objet == null || objet.Template != demande.Modele || objet.Position != Equipment.Bag || objet.Quantity <= 0
            || option == null || stream == null || !ReglagesServeur.Booleen(ItemUseHandler.ReglageActif)
            || !await DonnerOptionAsync(c.Session, stream, objet, option))
        {
            var kso = ConnectionProtocol.ReadPayload(c.Payload, Valide);
            Console.WriteLine($"[Objets] Choix {demande.Choix} refusé pour {demande.Modele} : réponse {(kso == null ? "absente" : Convert.ToHexString(kso))}, "
                + $"option {(option == null ? "inconnue" : option.Id.ToString())}, objet {(objet == null ? "absent" : objet.Template + " en " + objet.Position)}.");
            await c.EnvoyerAsync(Info(MessageJeu.PasLesConditions));
            return;
        }

        if (option.Genre == GenreObjet)
        {
            await c.EnvoyerAsync(Info(MessageJeu.ObjetObtenu(option.Quantite, option.Modele)));
            Console.WriteLine($"[Objets] {etat.CharacterName} utilise {demande.Modele} : option {option.Id}, objet {option.Modele} x{option.Quantite}.");
        }
    }

    /// <summary>
    /// Ce que donne l'option. Objet : l'échange complet comme avant. Téléportation et altération (D1b-305) : le choix
    /// est vérifié d'abord (carte du monde, altération du catalogue), l'objet part ensuite, puis l'effet.
    /// </summary>
    private static async Task<bool> DonnerOptionAsync(GameSession session, NetworkStream stream, Equipment.Item objet, Option option)
    {
        var etat = session.State;
        switch (option.Genre)
        {
            case GenreObjet:
                return await WorkshopHandler.EchangerObjetAsync(session, stream, objet, option.Modele, option.Quantite);

            case GenreTeleportation:
            {
                if (DonneesUsage.Reference(option.Modele) is not (long carte, int cellule) || MapManager.GetMapInfo(carte) == null)
                {
                    Console.WriteLine($"[Objets] Choix : la référence de carte {option.Modele} n'est pas dans le monde.");
                    return false;
                }
                if (!await RetirerUnAsync(session, stream, objet)) return false;
                int arrivee = MapManager.GetNearestWalkableCell(carte, cellule);
                Console.WriteLine($"[Objets] {etat.CharacterName} utilise {objet.Template} : option {option.Id}, téléporte (référence {option.Modele}) vers la carte {carte}, case {arrivee}.");
                await TeleportHandler.ToMapAsync(stream, carte, arrivee);
                return true;
            }

            case GenreAlteration:
            {
                if (!Alterations.ServiceAlterations.Actif || Alterations.CatalogueAlterations.De(option.Modele) == null) return false;
                if (!await RetirerUnAsync(session, stream, objet)) return false;
                var r = Alterations.ServiceAlterations.Donner(etat.CharacterId, option.Modele, source: Alterations.UsageAlterations.SourceObjet);
                Console.WriteLine($"[Alterations] Objet {objet.Template} utilisé par {etat.CharacterId} : altération {option.Modele} "
                                  + (r.Ok ? "posée." : $"refusée ({r.Raison})."));
                Console.WriteLine($"[Objets] {etat.CharacterName} utilise {objet.Template} : option {option.Id}, altération {option.Modele}.");
                return true;
            }
        }
        return false;
    }

    /// <summary>Retire un exemplaire du sac (base, mémoire, jeu), comme un usage ordinaire.</summary>
    private static async Task<bool> RetirerUnAsync(GameSession session, NetworkStream stream, Equipment.Item objet)
    {
        long uid = objet.Uid;
        bool entier = objet.Quantity <= 1;
        if (!DatabaseManager.DestroyCharacterItem(session.State.CharacterId, uid, 1)) return false;
        Equipment.Remove(uid, 1);
        DatabaseManager.SaveCurrentCharacter();
        if (entier)
            await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Ium, ConnectionProtocol.BuildItemGone(uid)));
        else if (Equipment.ByUid(uid) is { } reste)
            await EnvoyerAsync(session, stream, ConnectionProtocol.Push(Op.Ivj, ConnectionProtocol.BuildItemQuantity(uid, reste.Quantity)));
        return true;
    }

    internal static Option? LireOption(byte[] payload, IReadOnlyList<Option> options)
    {
        // Le client renvoie la POSITION de l'option (ksw.f1 de l'ouverture, à partir de zéro, absente pour la
        // première), pas son identifiant : vu en jeu le 23/11/2026, la troisième option donne kso = 08 02 (D1b-187).
        var kso = ConnectionProtocol.ReadPayload(payload, Valide);
        if (kso == null) return null;
        long position = 0;
        bool vu = false;
        foreach (var champ in ProtoMessage.Parse(kso).Fields)
        {
            if (champ.FieldNumber != 1) continue;
            if (champ.WireType != 0 || vu) return null;
            vu = true;
            position = (long)champ.VarIntValue;
        }
        return position >= 0 && position < options.Count ? options[(int)position] : null;
    }

    private static byte[] Info(MessageJeu m)
        => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildInfoMessage(m.Type, m.Id, m.Parametres));

    private static Task EnvoyerAsync(GameSession session, NetworkStream? stream, byte[] trame)
        => stream != null ? Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream, trame) : session.SendAsync(trame);
}

using System.Text.Json;
using Astresang.Launcher;

namespace Astresang.Server.Ajouts.Guilde;

/// <summary>
/// Étape D1b-194 : les autels du Temple des Guildes qui ouvrent l'éditeur de création, lus dans
/// <c>content/world/autels-guilde.json</c>. Avant, un seul autel écrit dans le code (480310 sur
/// 106169344), sur une carte où aucune porte du client ne mène : un joueur ne pouvait pas créer de
/// guilde. Le code ne garde que la valeur de repli (l'autel de la capture).
/// </summary>
internal sealed class AutelsGuilde
{
    internal const string Fichier = "world/autels-guilde.json";
    private static readonly Lazy<AutelsGuilde> Config = new(Charger);

    internal static AutelsGuilde Actuels => Config.Value;

    public int Competence { get; init; } = Handlers.GuildHandler.FoundingSkill;
    public Autel[] Autels { get; init; } = [];

    internal sealed record Autel(long Carte, int Element);

    /// <summary>Le repli : l'autel de la capture de fondation, seul.</summary>
    internal static AutelsGuilde Repli() => new()
    {
        Autels = [new Autel(Handlers.GuildHandler.FoundingMap, Handlers.GuildHandler.FoundingAltar)],
    };

    private static AutelsGuilde Charger()
    {
        try { return Lire(Paths.ContentFile(Fichier)); }
        catch (Exception ex)
        {
            Console.WriteLine($"[Guilde] {Fichier} : {ex.Message} ; autel de repli seulement.");
            return Repli();
        }
    }

    internal static AutelsGuilde Lire(string fichier)
    {
        using var flux = File.OpenRead(fichier);
        var autels = JsonSerializer.Deserialize<AutelsGuilde>(flux,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (autels == null || autels.Competence <= 0 || autels.Autels.Length == 0
            || autels.Autels.Any(a => a.Carte <= 0 || a.Element <= 0))
            throw new InvalidDataException("Liste d'autels incomplète.");
        return autels;
    }
}

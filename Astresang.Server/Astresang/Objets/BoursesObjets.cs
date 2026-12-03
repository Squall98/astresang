using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Objets;

/// <summary>Lots d'objets déterminés par le texte des bourses (effet 2882).</summary>
internal static class BoursesObjets
{
    private const int EffetBourse = 2882;
    internal sealed record Lot(int Reference, int Modele, int Quantite);

    private static readonly Lazy<IReadOnlyDictionary<int, Lot>> Lots =
        new(() => Lire(Path.Combine(Astresang.Launcher.Paths.Root, "datos", "objets_bourses.json")));

    internal static IReadOnlyDictionary<int, Lot> Lire(string fichier)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<int, Lot>>(File.ReadAllText(fichier)) ?? new Dictionary<int, Lot>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[Objets] objets_bourses.json illisible : {ex.Message}");
            return new Dictionary<int, Lot>();
        }
    }

    internal static Lot? LotDuModele(int modele, IReadOnlyList<Equipment.ItemEffect> effets, string criteres)
    {
        if (!string.IsNullOrWhiteSpace(criteres) || !Lots.Value.TryGetValue(modele, out var lot)
            || lot is not { Reference: > 0, Modele: > 0, Quantite: > 0 }) return null;

        // D'autres objets portent 2882 (popoches de havre-sac et bourse de Fidélitons avec critère Sc).
        var usage = effets.Where(e => !UsageObjets.Descriptifs.Contains(e.Effect)).Take(2).ToArray();
        return usage.Length == 1 && usage[0].Effect == EffetBourse && usage[0].Value == lot.Reference ? lot : null;
    }
}

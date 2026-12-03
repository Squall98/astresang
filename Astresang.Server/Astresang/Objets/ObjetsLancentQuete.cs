using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Objets
{
    /// <summary>
    /// Étape D1b-235 (DV.214) : un objet que le client décrit « à double-cliquer » pour lancer sa quête, mais sans effet
    /// 34 dans ses données (Carte Rongée 17727, quête 1713), reçoit l'effet 34 au moment de l'usage, comme le kit de
    /// départ reçoit le sien (<see cref="KitDepart.EffetsDuKit"/>). Liste : datos/objets_lancent_quete.json.
    /// </summary>
    internal static class ObjetsLancentQuete
    {
        internal const string Fichier = "objets_lancent_quete.json";

        private static IReadOnlyDictionary<int, int>? _lus;

        internal static IReadOnlyDictionary<int, int> Lus
        {
            get => _lus ??= Charger(Astresang.Launcher.Paths.Resolve(Fichier));
            set => _lus = value;
        }

        internal static IReadOnlyDictionary<int, int> Charger(string chemin)
        {
            try
            {
                if (!System.IO.File.Exists(chemin)) return new Dictionary<int, int>();
                return Lire(System.IO.File.ReadAllText(chemin));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Objets] {Fichier} illisible : {ex.Message}");
                return new Dictionary<int, int>();
            }
        }

        internal static IReadOnlyDictionary<int, int> Lire(string json)
        {
            var d = new Dictionary<int, int>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("objets", out var objets)) return d;
            foreach (var o in objets.EnumerateArray())
                d[o.GetProperty("objet").GetInt32()] = o.GetProperty("quete").GetInt32();
            return d;
        }

        /// <summary>Les effets de l'objet, avec « débute la quête » en plus s'il est de la liste et ne l'a pas déjà.</summary>
        internal static IReadOnlyList<Equipment.ItemEffect> Completer(int modele, IReadOnlyList<Equipment.ItemEffect> effets)
        {
            if (!Lus.TryGetValue(modele, out int quete) || effets.Any(e => e.Effect == EffetsLecture.DebuteQuete)) return effets;
            return effets.Append(new Equipment.ItemEffect(EffetsLecture.DebuteQuete, quete, 0, 0)).ToList();
        }
    }
}

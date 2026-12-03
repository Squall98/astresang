using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Poubelles
{
    /// <summary>
    /// Les phrases des poubelles (étape D1b-129) : <c>datos/textes_poubelles.json</c>, une langue par objet,
    /// relu quand il change ; ce qui manque prend le français du fichier, puis la phrase de repli.
    /// </summary>
    public static class TextesPoubelles
    {
        public const string Fichier = "textes_poubelles.json";
        public const string Pleine = "pleine";
        public const string DejaPris = "deja_pris";

        private static readonly Dictionary<string, string> Repli = new()
        {
            [Pleine] = "Cette poubelle est pleine.",
            [DejaPris] = "Quelqu'un a déjà pris cet objet.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static DateTime _date;

        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string? langue, string cle)
        {
            var lus = Lire();
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            foreach (string qui in new[] { l, "fr" })
                if (lus != null && lus.TryGetValue(qui, out var phrases) && phrases.TryGetValue(cle, out var phrase)) return phrase;
            return Repli.TryGetValue(cle, out var repli) ? repli : cle;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>();
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.GetString() is { Length: > 0 } texte) phrases[p.Name] = texte;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _date) = (lus, date);
                    return lus;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Poubelles] {Fichier} illisible : {ex.Message} (phrases de repli).");
                return null;
            }
        }
    }
}

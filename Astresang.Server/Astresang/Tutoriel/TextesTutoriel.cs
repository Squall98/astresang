using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Tutoriel
{
    /// <summary>
    /// Les phrases du tutoriel (étape D1b-217), dans <c>datos/textes_tutoriel.json</c> (« rien en dur ») : une langue
    /// par objet, une phrase par clé, relu quand il change ; ce qui manque prend le français du fichier, puis le repli
    /// d'ici, puis la clé. L'objet <c>dialogue</c> porte les numéros de la question de Ganymède (phrase et réponses du
    /// client).
    /// </summary>
    public static class TextesTutoriel
    {
        public const string Fichier = "textes_tutoriel.json";

        private static readonly Dictionary<string, string> Repli = new()
        {
            ["bienvenue"] = "Bienvenue sur Astresang ! Tu commences dans le tutoriel. Ganymède, dans la salle suivante, te demandera si tu veux le suivre ou aller directement à Incarnam. Tu peux aussi le quitter à tout moment : .tutoriel passer (tu reçois alors le trousseau de clefs et la Panoplie de l'intrépide).",
            ["rappel"] = "Tu es dans le tutoriel. Pour le quitter et aller directement à Incarnam : .tutoriel passer.",
            ["reste"] = "Bonne leçon ! Tu peux quitter le tutoriel à tout moment avec .tutoriel passer.",
            ["quitte"] = "Te voici à Incarnam. Le trousseau de clefs et la Panoplie de l'intrépide sont dans ton sac.",
            ["fini"] = "Tutoriel terminé, bravo ! Te voici à Incarnam. Le trousseau de clefs et la Panoplie de l'intrépide sont dans ton sac.",
            ["vers_le_temple"] = "Maître Darm t'envoie au Temple Céleste : Ganymède t'y attend pour conclure ton apprentissage.",
            ["pas_dans_le_tutoriel"] = "Tu n'es pas dans le tutoriel.",
            ["en_combat"] = "Impossible de quitter le tutoriel en combat.",
            ["echec"] = "Le départ vers Incarnam a échoué : réessaie dans un instant.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, JsonElement>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        public static string Get(string? langue, string cle, params object[] args)
        {
            string l = (langue ?? "fr").ToLowerInvariant();
            string modele = Chaine(l, cle) ?? Chaine("fr", cle) ?? (Repli.TryGetValue(cle, out var r) ? r : cle);
            try { return args.Length == 0 ? modele : string.Format(modele, args); }
            catch (FormatException) { return modele; }
        }

        /// <summary>Un numéro de l'objet <c>dialogue</c>, ou le repli.</summary>
        public static long Nombre(string cle, long repli)
        {
            var lus = Lire();
            if (lus != null && lus.TryGetValue("dialogue", out var d) && d.TryGetValue(cle, out var v)
                && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n > 0) return n;
            return repli;
        }

        private static string? Chaine(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var p)
                   && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
                ? p.GetString()
                : null;
        }

        private static Dictionary<string, Dictionary<string, JsonElement>>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var groupe in doc.RootElement.EnumerateObject())
                    {
                        if (groupe.Value.ValueKind != JsonValueKind.Object) continue;
                        var valeurs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                        foreach (var p in groupe.Value.EnumerateObject()) valeurs[p.Name] = p.Value.Clone();
                        lus[groupe.Name] = valeurs;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Tenues
{
    /// <summary>
    /// Les phrases que le joueur lit quand une tenue est refusée (étape D1b-105), lues dans
    /// <c>datos/textes_tenues.json</c> (une langue par objet : « fr », « es », « en » ; une phrase par
    /// clé ; relu quand il change). Une langue ou une clé qui manque prend le français du fichier,
    /// puis la phrase de repli ci-dessous (modèle de <c>TextesAvis</c>).
    /// </summary>
    public static class TextesTenues
    {
        public const string Fichier = "textes_tenues.json";

        public const string Maximum = "maximum_atteint";
        public const string SourceInconnue = "source_inconnue";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            [Maximum] = ("Vous avez déjà {0} tenue(s) : le nombre maximum est atteint. Supprimez-en une pour en créer une autre.",
                         "Ya tienes {0} atuendo(s): se ha alcanzado el máximo. Elimina uno para crear otro.",
                         "You already have {0} outfit(s): the maximum is reached. Delete one to create another."),
            [SourceInconnue] = ("Cette tenue n'existe pas (ou plus) : impossible de la dupliquer.",
                                "Este atuendo no existe (o ya no existe): no se puede duplicar.",
                                "This outfit does not exist (any more): it cannot be duplicated."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (un test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        /// <summary>La phrase dans la langue du joueur (fr, es, en ; le français sinon), avec ses valeurs.</summary>
        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null)
            {
                if (!Repli.TryGetValue(cle, out var t)) return cle;
                modele = l switch { "es" => t.Es, "en" => t.En, _ => t.Fr };
            }
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase)
                ? phrase
                : null;
        }

        private static Dictionary<string, Dictionary<string, string>>? Lire()
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!System.IO.File.Exists(chemin)) return null;
                var date = System.IO.File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lus != null && _chemin == chemin && _date == date) return _lus;
                    var lus = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == JsonValueKind.String) phrases[p.Name] = p.Value.GetString()!;
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}

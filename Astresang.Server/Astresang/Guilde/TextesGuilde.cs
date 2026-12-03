using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Guilde
{
    /// <summary>
    /// Les phrases de la guilde (étape D1b-122), lues dans <c>datos/textes_guilde.json</c> (« fr », « es »,
    /// « en »), relu quand il change ; ce qui manque prend le français du fichier, puis le repli ci-dessous
    /// (même modèle que le coffre de guilde et la banque).
    /// </summary>
    public static class TextesGuilde
    {
        public const string Fichier = "textes_guilde.json";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            ["sans_droit"] = "Votre rang ne vous permet pas de faire cela.",
            ["pas_membre"] = "Ce personnage ne fait pas partie de votre guilde.",
            ["sans_guilde"] = "Vous n'avez pas de guilde.",
            ["deja_une_guilde"] = "Vous avez déjà une guilde.",
            ["cible_deja_en_guilde"] = "{0} a déjà une guilde.",
            ["cible_absente"] = "Ce personnage n'est pas connecté.",
            ["invitation_en_cours"] = "Une invitation de guilde est déjà en attente pour ce joueur ou pour vous.",
            ["invitation_perimee"] = "Cette invitation de guilde n'est plus valable.",
            ["guilde_pleine"] = "La guilde est complète ({0} membres).",
            ["meneur_reste"] = "Vous êtes le maître de guilde : donnez d'abord votre rang à un autre membre.",
            ["vous_etes_exclu"] = "Vous avez été exclu de la guilde {0}.",
            ["membre_exclu"] = "{0} a été exclu de la guilde.",
            ["nouveau_meneur"] = "{0} est maintenant le maître de la guilde {1}.",
            ["rang_refuse"] = "Ce nom ou ce rang n'est pas accepté.",
            ["guilde_introuvable"] = "Cette guilde n'existe plus.",
            ["candidature_envoyee"] = "Votre candidature est envoyée à la guilde {0}.",
            ["sans_guildalogemme"] = "Il vous faut une guildalogemme pour fonder une guilde.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string modele = DuFichier(l, cle) ?? DuFichier("fr", cle) ?? (Repli.TryGetValue(cle, out var r) ? r : cle);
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
            catch (Exception ex)
            {
                Console.WriteLine($"[Guilde] {Fichier} illisible : {ex.Message}");
                return null;
            }
        }
    }
}

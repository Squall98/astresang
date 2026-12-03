using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.Actualites
{
    /// <summary>
    /// Les phrases des actualités (étape DP-18) : lues dans <c>datos\textes_actualites.json</c>, une langue par objet, une phrase
    /// par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français du fichier, puis la phrase de repli
    /// ci-dessous (même modèle que <c>TextesSignalements</c>).
    /// </summary>
    public static class TextesActualites
    {
        public const string Fichier = "textes_actualites.json";

        public const string DiscordActualite = "discord.actualite";
        public const string DiscordNotes = "discord.notes";
        public const string DiscordLien = "discord.lien";
        public const string DiscordAnnonce = "discord.annonce";
        public const string TitreVide = "erreur.titre_vide";
        public const string TitreLong = "erreur.titre_long";
        public const string ResumeLong = "erreur.resume_long";
        public const string CorpsVide = "erreur.corps_vide";
        public const string CorpsLong = "erreur.corps_long";
        public const string VersionLongue = "erreur.version_longue";
        public const string Absente = "erreur.absente";
        public const string Ferme = "erreur.ferme";
        public const string RouteAbsente = "erreur.route_absente";
        public const string Suite = "resume.suite";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [DiscordActualite] = "📰 **{0}**\n{1}",
            [DiscordNotes] = "🛠️ **Notes de mise à jour {2}** · {0}\n{1}",
            [DiscordLien] = "\nÀ lire en entier sur le site : <{0}>",
            [DiscordAnnonce] = "📢 **Annonce** · {0}",
            [TitreVide] = "Donnez un titre.",
            [TitreLong] = "Le titre dépasse {0} caractères.",
            [ResumeLong] = "Le résumé dépasse {0} caractères.",
            [CorpsVide] = "Le texte est vide.",
            [CorpsLong] = "Le texte dépasse {0} caractères.",
            [VersionLongue] = "La version dépasse {0} caractères.",
            [Absente] = "Cette actualité n'existe pas.",
            [Ferme] = "Les actualités ne sont pas ouvertes sur ce serveur.",
            [RouteAbsente] = "Cette route n'existe pas.",
            [Suite] = "…",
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
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        public static string Fr(string cle, params object[] valeurs) => Get("fr", cle, valeurs);

        private static string? DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase) ? phrase : null;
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

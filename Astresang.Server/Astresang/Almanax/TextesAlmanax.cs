using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Almanax
{
    /// <summary>
    /// Les phrases de l'Almanax (étape D1b-36), lues dans <c>datos/textes_almanax.json</c> (une langue
    /// par objet, une phrase par clé ; relu quand il change). Ce qui manque prend le français du
    /// fichier, puis la phrase de repli ci-dessous (même modèle que l'XP de guilde). Premier jet, à
    /// valider. Le nom du jour, sa description et le nom de l'offrande viennent du client.
    /// </summary>
    public static class TextesAlmanax
    {
        public const string Fichier = "textes_almanax.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["titre"] = ("<color=#7fd4ff><b>Almanax du {0} : {1}</b></color>",
                         "<color=#7fd4ff><b>Almanax del {0}: {1}</b></color>",
                         "<color=#7fd4ff><b>Almanax for {0}: {1}</b></color>"),
            ["bonus"] = ("Bonus du jour : {0}", "Bonus del día: {0}", "Bonus of the day: {0}"),
            ["offrande"] = ("Offrande : {0} x {1}, à apporter à Théodoran Ax au temple de l'Almanax [-4,-24].",
                            "Ofrenda: {0} x {1}, para llevar a Théodoran Ax en el templo del Almanax [-4,-24].",
                            "Offering: {0} x {1}, to bring to Théodoran Ax at the Almanax temple [-4,-24]."),
            ["faite"] = ("Vous avez déjà fait votre offrande aujourd'hui.", "Ya has hecho tu ofrenda hoy.", "You have already made your offering today."),
            ["a_faire"] = ("Vous n'avez pas encore fait votre offrande aujourd'hui.", "Aún no has hecho tu ofrenda hoy.", "You have not made your offering yet today."),
            ["applique"] = ("Appliqué par ce serveur : {0}", "Aplicado por este servidor: {0}", "Applied by this server: {0}"),
            ["applique_rien"] = ("Ce bonus ne touche pas l'XP, le butin, l'XP des métiers ni les défis : il n'est pas encore appliqué par ce serveur.",
                                 "Este bonus no toca la experiencia, el botín, la experiencia de oficios ni los retos: este servidor aún no lo aplica.",
                                 "This bonus does not touch XP, loot, job XP or challenges: this server does not apply it yet."),
            ["gain.xp"] = ("XP +{0} %", "experiencia +{0} %", "XP +{0}%"),
            ["gain.butin"] = ("butin +{0} %", "botín +{0} %", "loot +{0}%"),
            ["gain.xp_metier"] = ("XP des métiers +{0} %", "experiencia de oficios +{0} %", "job XP +{0}%"),
            ["gain.defis"] = ("bonus des défis réussis +{0} %", "bonus de los retos cumplidos +{0} %", "bonus of completed challenges +{0}%"),
            ["condition"] = (" (seulement {0})", " (solo {0})", " (only {0})"),
            ["condition.lieu"] = ("dans certaines zones", "en ciertas zonas", "in some areas"),
            ["condition.monstre"] = ("sur certains monstres", "con ciertos monstruos", "on some monsters"),
            ["condition.metier"] = ("pour certains métiers", "para ciertos oficios", "for some jobs"),
            ["condition.autre"] = ("sous condition", "con condición", "under a condition"),
            ["quete_donnee"] = ("Théodoran Ax vous confie l'offrande du jour : {0} x {1}.",
                                "Théodoran Ax te confía la ofrenda del día: {0} x {1}.",
                                "Théodoran Ax gives you today's offering: {0} x {1}."),
            ["coupe"] = ("L'Almanax est désactivé sur ce serveur.", "El Almanax está desactivado en este servidor.", "The Almanax is disabled on this server."),
            ["inconnu"] = ("Aucun jour de l'Almanax pour aujourd'hui.", "Ningún día del Almanax para hoy.", "No Almanax day for today."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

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

        /// <summary>Les clés connues du code.</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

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
                return null;
            }
        }
    }
}

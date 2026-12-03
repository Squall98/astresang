using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.XpGuilde
{
    /// <summary>
    /// Les phrases de l'XP de guilde (étape D1b-73 : sorties du code de D1b-33). Elles se lisent dans
    /// <c>datos/textes_xp_guilde.json</c>, une langue par objet (« fr », « es », « en »), une phrase
    /// par clé ; le fichier est relu quand il change. Ce qui manque (fichier, langue, clé) prend le
    /// français du fichier, puis la phrase de repli ci-dessous (même modèle que la banque).
    /// </summary>
    public static class TextesXpGuilde
    {
        public const string Fichier = "textes_xp_guilde.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["niveau_gagne"] = ("Votre guilde {0} passe au niveau {1} !", "¡Tu gremio {0} pasa al nivel {1}!", "Your guild {0} reaches level {1}!"),
            ["sans_guilde"] = ("Vous n'êtes dans aucune guilde.", "No estás en ningún gremio.", "You are not in a guild."),
            ["etat_niveau"] = ("niveau {0}, {1} / {2} XP", "nivel {0}, {1} / {2} XP", "level {0}, {1} / {2} XP"),
            ["etat_niveau_max"] = ("niveau {0} (maximum), {1} XP", "nivel {0} (máximo), {1} XP", "level {0} (maximum), {1} XP"),
            ["etat_don"] = ("Vous donnez {0} % de votre XP de combat (0 à {1} : .xpguilde <pourcentage>).", "Das el {0} % de tu XP de combate (0 a {1}: .xpguilde <porcentaje>).", "You give {0}% of your combat XP (0 to {1}: .xpguilde <percent>)."),
            ["don_coupe"] = ("Le don d'XP à la guilde est coupé sur ce serveur.", "La donación de XP al gremio está desactivada en este servidor.", "Giving XP to the guild is disabled on this server."),
            ["etat"] = ("Guilde {0} : {1}. {2}", "Gremio {0}: {1}. {2}", "Guild {0}: {1}. {2}"),
            ["en_jeu_seulement"] = ("En jeu seulement.", "Solo en el juego.", "In game only."),
            ["nombre_attendu"] = ("Donnez un nombre entre 0 et {0} : .xpguilde 10", "Indica un número entre 0 y {0}: .xpguilde 10", "Give a number between 0 and {0}: .xpguilde 10"),
            ["don_fixe"] = ("Vous donnez maintenant {0} % de votre XP de combat à votre guilde.", "Ahora das el {0} % de tu XP de combate a tu gremio.", "You now give {0}% of your combat XP to your guild."),
            ["don_borne"] = ("Au plus {1} % : vous donnez maintenant {0} % de votre XP de combat à votre guilde.", "Como máximo {1} %: ahora das el {0} % de tu XP de combate a tu gremio.", "At most {1}%: you now give {0}% of your combat XP to your guild."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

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

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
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
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}

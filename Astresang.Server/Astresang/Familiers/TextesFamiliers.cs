using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// Les phrases de l'XP des familiers (étape D1b-63 : sorties du code de D1b-10). Elles se lisent
    /// dans <c>datos\textes_familiers.json</c>, une langue par objet (« fr », « es », « en »), une
    /// phrase par clé ; le fichier est relu quand il change. Ce qui manque (fichier, langue, clé)
    /// prend le français du fichier, puis la phrase de repli ci-dessous.
    /// </summary>
    public static class TextesFamiliers
    {
        public const string Fichier = "textes_familiers.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["gain.niveau"] = ("Votre familier gagne {0} XP et passe au niveau {1} !", "¡Tu mascota gana {0} PX y sube al nivel {1}!", "Your pet gains {0} XP and reaches level {1}!"),
            ["gain"] = ("Votre familier gagne {0} XP (niveau {1}).", "Tu mascota gana {0} PX (nivel {1}).", "Your pet gains {0} XP (level {1})."),
            ["coupe"] = ("Le don d'XP aux familiers est coupé sur ce serveur.", "La experiencia para mascotas está desactivada en este servidor.", "Pet experience is turned off on this server."),
            ["aucun"] = ("Vous ne portez pas de familier qui monte de niveau.", "No llevas ninguna mascota que suba de nivel.", "You are not wearing a pet that can level up."),
            ["etat.max"] = ("Votre familier est au niveau {0} (maximum).", "Tu mascota está en el nivel {0} (máximo).", "Your pet is level {0} (maximum)."),
            ["etat.niveau"] = ("Votre familier est au niveau {0} : {1} / {2} XP.", "Tu mascota está en el nivel {0}: {1} / {2} PX.", "Your pet is level {0}: {1} / {2} XP."),
            ["etat.part"] = ("{0} Vous lui donnez {1} % de votre XP de combat (0 à {2} : .xpfamilier <pourcentage>).", "{0} Le das el {1} % de tu experiencia de combate (0 a {2}: .xpfamilier <porcentaje>).", "{0} You give it {1}% of your combat XP (0 to {2}: .xpfamilier <percent>)."),
            ["en.jeu"] = ("En jeu seulement.", "Solo en el juego.", "In game only."),
            ["nombre"] = ("Donnez un nombre entre 0 et {0} : .xpfamilier 30", "Indica un número entre 0 y {0}: .xpfamilier 30", "Give a number between 0 and {0}: .xpfamilier 30"),
            ["part.fixee"] = ("Vous donnez maintenant {0} % de votre XP de combat à votre familier.", "Ahora das el {0} % de tu experiencia de combate a tu mascota.", "You now give {0}% of your combat XP to your pet."),
            ["part.bornee"] = ("Au plus {0} % : vous donnez maintenant {1} % de votre XP de combat à votre familier.", "Como máximo {0} %: ahora das el {1} % de tu experiencia de combate a tu mascota.", "At most {0}%: you now give {1}% of your combat XP to your pet."),
            ["mj.syntaxe"] = (".familiermj <niveau> (0 à 100)", ".familiermj <nivel> (0 a 100)", ".familiermj <level> (0 to 100)"),
            ["mj.echec"] = ("Le familier n'a pas pu être réécrit.", "No se ha podido reescribir la mascota.", "The pet could not be rewritten."),
            ["mj.fait"] = ("Familier mis au niveau {0}.", "Mascota puesta al nivel {0}.", "Pet set to level {0}."),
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

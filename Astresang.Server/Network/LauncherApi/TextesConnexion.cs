using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Les phrases du lien du launcher et de l'attente après trop d'essais (étape DP-38 : sorties du code
    /// de DP-15 et de <c>LoginThrottle</c>, qui parlait anglais). Elles se lisent dans
    /// <c>datos\textes_connexion.json</c>, une langue par objet (« fr », « es », « en »), une phrase par
    /// clé ; le fichier est relu quand il change. Ce qui manque (fichier, langue, clé) prend le français
    /// du fichier, puis la phrase de repli ci-dessous (même modèle que la banque et les familiers).
    ///
    /// Le launcher, lui, met sa propre phrase sur le <b>motif</b> (<c>code</c> de la réponse) : ces
    /// phrases sont celles du serveur, pour l'ancien launcher, le site et les journaux.
    /// </summary>
    public static class TextesConnexion
    {
        public const string Fichier = "textes_connexion.json";

        // Les clés.
        public const string AttenteMinutes = "attente.minutes";
        public const string AttenteSecondes = "attente.secondes";
        public const string Methode = "lanceur.methode";
        public const string Service = "lanceur.service";
        public const string Session = "lanceur.session";
        public const string Route = "lanceur.route";
        public const string CompteDejaOuvert = "lanceur.compte_deja_ouvert";
        public const string TropDeJeux = "lanceur.trop_de_jeux";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            [AttenteMinutes] = ("Trop d'essais. Réessayez dans {0} min.",
                                "Demasiados intentos. Vuelve a intentarlo dentro de {0} min.",
                                "Too many attempts. Try again in {0} min."),
            [AttenteSecondes] = ("Trop d'essais. Réessayez dans {0} s.",
                                 "Demasiados intentos. Vuelve a intentarlo dentro de {0} s.",
                                 "Too many attempts. Try again in {0} s."),
            [Methode] = ("Cette route se demande en POST.", "Esta ruta se pide por POST.", "This route only accepts POST."),
            [Service] = ("Les comptes ne sont pas prêts sur ce serveur.", "Las cuentas no están listas en este servidor.",
                         "Accounts are not ready on this server."),
            [Session] = ("Reconnectez-vous.", "Vuelve a conectarte.", "Please log in again."),
            [Route] = ("Cette route n'existe pas.", "Esta ruta no existe.", "This route does not exist."),
            [CompteDejaOuvert] = ("Ce compte a déjà un jeu ouvert.", "Esta cuenta ya tiene un juego abierto.",
                                  "This account already has a game open."),
            [TropDeJeux] = ("Trop de jeux ouverts depuis cette adresse.", "Demasiados juegos abiertos desde esta dirección.",
                            "Too many games open from this address."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        /// <summary>La phrase dans la langue demandée (fr, es, en ; le français sinon), avec ses valeurs.</summary>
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

        /// <summary>
        /// « Trop d'essais. Réessayez dans N min » (ou N s sous la minute), arrondi au-dessus : la phrase
        /// de l'attente après trop d'essais [A3].
        /// </summary>
        public static string Attente(TimeSpan attente, string? langue = null)
        {
            double secondes = Math.Max(1, Math.Ceiling(attente.TotalSeconds));
            return secondes >= 60
                ? Get(langue, AttenteMinutes, (long)Math.Ceiling(secondes / 60))
                : Get(langue, AttenteSecondes, (long)secondes);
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

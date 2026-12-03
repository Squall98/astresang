using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Comptes
{
    /// <summary>
    /// Les phrases des restrictions de compte (étape DP-34) : lues dans <c>datos\comptes\textes_restrictions.json</c>,
    /// une langue par objet, une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend la
    /// phrase de repli de cette langue ci-dessous, puis le français (même modèle que <c>TextesActualites</c>).
    /// {0} : le temps qui reste ; {1} : le motif du staff.
    /// </summary>
    public static class TextesRestrictions
    {
        public const string Fichier = "textes_restrictions.json";

        public const string Generique = "restriction.generique";
        public const string DelaiSensible = "restriction.delai_sensible";
        public const string GelRisque = "restriction.gel_risque";
        public const string CompteGele = "restriction.compte_gele";
        public const string MuetPublic = "restriction.muet_public";
        public const string Muet = "restriction.muet";
        public const string DoublonGele = "restriction.doublon_gele";
        public const string EntreeMotif = "entree.motif";

        private static readonly Dictionary<string, Dictionary<string, string>> Repli = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fr"] = new(StringComparer.Ordinal)
            {
                [Generique] = "Cette action n'est pas disponible pour le moment. Réessayez plus tard.",
                [DelaiSensible] = "Par sécurité, ni échange ni HDV pendant encore {0} après le changement de votre email ou de votre mot de passe.",
                [GelRisque] = "Actions à risque bloquées pendant encore {0} après plusieurs codes faux. Vous pouvez continuer à jouer.",
                [CompteGele] = "Votre compte est gelé : ni parler, ni échanger, ni vendre. Motif : {1}",
                [MuetPublic] = "Vous ne pouvez pas parler dans les canaux publics pendant encore {0}. Messages privés, guilde et groupe restent ouverts.",
                [Muet] = "Vous ne pouvez pas parler pendant encore {0}.",
                [DoublonGele] = "Ni vente ni échange pour le moment : un objet de votre compte existe en double et le staff vérifie. Motif : {1}",
                [EntreeMotif] = "Tapez .motif pour revoir ce qui bloque votre compte.",
            },
            ["en"] = new(StringComparer.Ordinal)
            {
                [Generique] = "This action is not available right now. Please try again later.",
                [DelaiSensible] = "For your safety, no trades or marketplace for {0} after changing your email or password.",
                [GelRisque] = "Risky actions are locked for {0} after several wrong codes. You can keep playing.",
                [CompteGele] = "Your account is frozen: no chat, trades or sales. Reason: {1}",
                [MuetPublic] = "You cannot chat in public channels for {0}. Private messages, guild and group stay open.",
                [Muet] = "You cannot chat for {0}.",
                [DoublonGele] = "No sales or trades for now: an item of your account exists twice and the staff is checking. Reason: {1}",
                [EntreeMotif] = "Type .motif to see again what is blocking your account.",
            },
            ["es"] = new(StringComparer.Ordinal)
            {
                [Generique] = "Esta acción no está disponible en este momento. Inténtalo más tarde.",
                [DelaiSensible] = "Por seguridad, ni intercambios ni mercadillo durante {0} tras cambiar el correo o la contraseña.",
                [GelRisque] = "Acciones de riesgo bloqueadas durante {0} tras varios códigos erróneos. Puedes seguir jugando.",
                [CompteGele] = "Tu cuenta está congelada: ni hablar, ni intercambiar, ni vender. Motivo: {1}",
                [MuetPublic] = "No puedes hablar en los canales públicos durante {0}. Los mensajes privados, el gremio y el grupo siguen abiertos.",
                [Muet] = "No puedes hablar durante {0}.",
                [DoublonGele] = "Ni ventas ni intercambios por ahora: un objeto de tu cuenta existe por duplicado y el staff lo revisa. Motivo: {1}",
                [EntreeMotif] = "Escribe .motif para volver a ver lo que bloquea tu cuenta.",
            },
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos\comptes</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli["fr"].Keys;

        /// <summary>Les langues de repli.</summary>
        internal static IEnumerable<string> Langues => Repli.Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuRepli(l, cle) ?? DuFichier("fr", cle) ?? DuRepli("fr", cle);
            if (modele == null) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static string? DuRepli(string langue, string cle)
            => Repli.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var p) ? p : null;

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
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(System.IO.Path.Combine("comptes", Fichier));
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

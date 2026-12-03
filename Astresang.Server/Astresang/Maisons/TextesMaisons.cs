using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Maisons
{
    /// <summary>
    /// Les phrases des maisons (étape D1b-37), lues dans <c>datos\textes_maisons.json</c> (une langue par
    /// objet, une phrase par clé ; relu quand il change). Ce qui manque prend le français du fichier,
    /// puis la phrase de repli ci-dessous (même modèle que la banque).
    /// </summary>
    public static class TextesMaisons
    {
        public const string Fichier = "textes_maisons.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["inactif"] = ("Les maisons ne s'achètent pas sur ce serveur pour l'instant.", "Las casas no se compran en este servidor por ahora.", "Houses cannot be bought on this server for now."),
            ["deja_a_vous"] = ("Cette maison est déjà à vous.", "Esta casa ya es tuya.", "This house is already yours."),
            ["pas_a_vendre"] = ("Cette maison n'est pas à vendre.", "Esta casa no está en venta.", "This house is not for sale."),
            ["prix_change"] = ("Le prix de cette maison a changé : {0} kamas. Recommencez.", "El precio de esta casa ha cambiado: {0} kamas. Vuelve a intentarlo.", "The price of this house has changed: {0} kamas. Try again."),
            ["pas_assez"] = ("Cette maison coûte {0} kamas et vous n'en avez pas assez.", "Esta casa cuesta {0} kamas y no tienes bastantes.", "This house costs {0} kamas and you do not have enough."),
            ["achetee"] = ("Vous avez acheté « {0} » pour {1} kamas.", "Has comprado «{0}» por {1} kamas.", "You bought \"{0}\" for {1} kamas."),
            ["vendue"] = ("Votre maison « {0} » a été vendue {1} kamas : l'argent et le contenu du coffre sont dans votre banque.", "Tu casa «{0}» se ha vendido por {1} kamas: el dinero y el cofre están en tu banco.", "Your house \"{0}\" was sold for {1} kamas: the money and the chest are in your bank."),
            ["en_vente"] = ("Votre maison est en vente à {0} kamas.", "Tu casa está en venta por {0} kamas.", "Your house is for sale at {0} kamas."),
            ["vente_retiree"] = ("Votre maison n'est plus en vente.", "Tu casa ya no está en venta.", "Your house is no longer for sale."),
            ["prix_refuse"] = ("Ce prix n'est pas accepté (entre 1 et {0} kamas).", "Ese precio no se acepta (entre 1 y {0} kamas).", "That price is not accepted (between 1 and {0} kamas)."),
            ["pas_proprietaire"] = ("Seul le propriétaire de cette maison peut faire cela.", "Solo el dueño de esta casa puede hacerlo.", "Only the owner of this house can do that."),
            ["code_change"] = ("Le code de la maison est changé.", "El código de la casa ha cambiado.", "The house code has been changed."),
            ["code_enleve"] = ("La maison n'a plus de code.", "La casa ya no tiene código.", "The house no longer has a code."),
            ["code_faux"] = ("Ce n'est pas le bon code.", "No es el código correcto.", "That is not the right code."),
            ["code_invalide"] = ("Le code doit faire de 1 à {0} chiffres.", "El código debe tener de 1 a {0} cifras.", "The code must be 1 to {0} digits."),
            ["coffre_refuse"] = ("Ce coffre n'est pas à vous.", "Este cofre no es tuyo.", "This chest is not yours."),
            ["coffre_libre"] = ("Cette maison n'a pas de propriétaire : son coffre ne s'ouvre pas.", "Esta casa no tiene dueño: su cofre no se abre.", "This house has no owner: its chest does not open."),
            ["guilde_partagee"] = ("La maison est partagée avec votre guilde.", "La casa se comparte con tu gremio.", "The house is shared with your guild."),
            ["guilde_retiree"] = ("La maison n'est plus partagée avec votre guilde.", "La casa ya no se comparte con tu gremio.", "The house is no longer shared with your guild."),
            ["sans_guilde"] = ("Vous n'êtes dans aucune guilde.", "No estás en ningún gremio.", "You are not in a guild."),
            ["en_jeu_seulement"] = ("Cette commande se tape dans le jeu.", "Este comando se escribe en el juego.", "This command is typed in game."),
            ["aucune"] = ("Vous n'avez aucune maison.", "No tienes ninguna casa.", "You have no house."),
            ["ligne"] = ("Maison n° {0} « {1} » (carte {2}) : {3}{4}{5}", "Casa n.º {0} «{1}» (mapa {2}): {3}{4}{5}", "House #{0} \"{1}\" (map {2}): {3}{4}{5}"),
            ["ligne_en_vente"] = ("en vente à {0} kamas", "en venta por {0} kamas", "for sale at {0} kamas"),
            ["ligne_pas_en_vente"] = ("pas en vente", "no está en venta", "not for sale"),
            ["ligne_code"] = (", fermée par un code", ", cerrada con código", ", locked by a code"),
            ["ligne_guilde"] = (", partagée avec la guilde", ", compartida con el gremio", ", shared with the guild"),
            ["pas_dans_une_maison"] = ("Entrez dans votre maison pour la partager avec votre guilde.", "Entra en tu casa para compartirla con tu gremio.", "Go inside your house to share it with your guild."),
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

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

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
                return null;
            }
        }
    }
}

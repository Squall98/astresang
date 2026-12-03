using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Les phrases que le joueur lit à l'HDV (étape D1b-66 : sorties du code de D1b-13). Elles se lisent
    /// dans <c>datos\textes_hdv.json</c>, une langue par objet (« fr », « es », « en »), une phrase par
    /// clé ; le fichier est relu quand il change. Ce qui manque (fichier, langue, clé) prend le français
    /// du fichier, puis la phrase de repli ci-dessous.
    /// </summary>
    public static class TextesHdv
    {
        public const string Fichier = "textes_hdv.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["refus.kamas"] = ("Hôtel de vente : vous n'avez pas assez de kamas.", "Mercadillo: no tienes suficientes kamas.", "Auction house: you do not have enough kamas."),
            ["refus.place"] = ("Hôtel de vente : vous n'avez plus de place de vente ici.", "Mercadillo: no te quedan huecos de venta aquí.", "Auction house: you have no free selling slot left here."),
            ["refus.prix"] = ("Hôtel de vente : ce lot n'est plus en vente à ce prix.", "Mercadillo: este lote ya no está en venta a ese precio.", "Auction house: this lot is no longer for sale at this price."),
            ["refus.niveau"] = ("Hôtel de vente : cet hôtel ne prend pas les objets au-dessus du niveau {0}.", "Mercadillo: este mercadillo no acepta objetos de nivel superior a {0}.", "Auction house: this one does not take items above level {0}."),
            ["refus.son_lot"] = ("Hôtel de vente : vous ne pouvez pas acheter un lot que vous avez mis en vente.", "Mercadillo: no puedes comprar un lote que has puesto a la venta.", "Auction house: you cannot buy a lot you put up for sale."),
            ["impossible"] = ("Hôtel de vente : cette action n'est pas possible.", "Mercadillo: esta acción no es posible.", "Auction house: this action is not possible."),
            ["vendu"] = ("Hôtel de vente : un lot de {0} vendu {1} kamas, versés à votre banque.", "Mercadillo: un lote de {0} vendido por {1} kamas, ingresados en tu banco.", "Auction house: a lot of {0} sold for {1} kamas, paid into your bank."),
            ["absence"] = ("Hôtel de vente : pendant votre absence, {0} lot(s) vendu(s) pour {1} kamas, versés à votre banque.", "Mercadillo: durante tu ausencia, {0} lote(s) vendido(s) por {1} kamas, ingresados en tu banco.", "Auction house: while you were away, {0} lot(s) sold for {1} kamas, paid into your bank."),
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
                    _lus = lus; _chemin = chemin; _date = date;
                    return lus;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[HDV] {Fichier} illisible : {ex.Message} (phrases de repli).");
                return null;
            }
        }
    }
}

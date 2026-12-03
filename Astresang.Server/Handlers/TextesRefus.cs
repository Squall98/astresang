using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Étape D1b-208 (suggestion n° 6) : un refus dit toujours pourquoi. Les phrases des refus des PNJ,
    /// des zaaps et des éléments interactifs, qui ne partaient qu'à la console. Elles se lisent dans
    /// <c>datos\textes_refus.json</c>, une langue par objet (« fr », « es », « en »), une phrase par clé ;
    /// le fichier est relu quand il change. Ce qui manque prend le français du fichier, puis la phrase
    /// de repli ci-dessous (même modèle que la banque).
    /// </summary>
    public static class TextesRefus
    {
        public const string Fichier = "textes_refus.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["pnj.achat.pas_assez_kamas"] = ("Cet objet coûte {0} kamas et vous n'en avez pas assez.",
                                             "Este objeto cuesta {0} kamas y no tienes bastantes.",
                                             "This item costs {0} kamas and you do not have enough."),
            ["pnj.achat.pas_assez_jetons"] = ("Cet objet coûte {0} jeton(s) et vous n'en avez pas assez.",
                                              "Este objeto cuesta {0} ficha(s) y no tienes bastantes.",
                                              "This item costs {0} token(s) and you do not have enough."),
            ["pnj.achat.non_vendu"] = ("Ce marchand ne vend pas cet objet.",
                                       "Este mercader no vende ese objeto.",
                                       "This merchant does not sell that item."),
            ["pnj.echange.remise_impossible"] = ("L'objet n'a pas pu vous être remis (inventaire plein ?) : vos kamas vous sont rendus.",
                                                 "No se ha podido darte el objeto (¿inventario lleno?): se te devuelven los kamas.",
                                                 "The item could not be given to you (full inventory?): your kamas are returned."),
            ["interactif.passage_ferme"] = ("Ce passage est encore fermé.",
                                            "Este paso sigue cerrado.",
                                            "This passage is still closed."),
            ["zaap.non_decouvert"] = ("Vous n'avez pas encore découvert ce zaap.",
                                      "Todavía no has descubierto ese zaap.",
                                      "You have not discovered this zaap yet."),
            ["zaap.pas_assez_kamas"] = ("Ce voyage coûte {0} kamas et vous n'en avez pas assez.",
                                        "Este viaje cuesta {0} kamas y no tienes bastantes.",
                                        "This trip costs {0} kamas and you do not have enough."),
            ["zaap.indisponible"] = ("Cette destination n'est pas disponible.",
                                     "Ese destino no está disponible.",
                                     "This destination is not available."),
        };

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

        /// <summary>La phrase pour le joueur de la session en cours.</summary>
        public static string Session(string cle, params object[] valeurs)
            => Get(Network.SessionContext.State.Language, cle, valeurs);

        /// <summary>Le dire au chat (ligne d'information), là où rien d'autre ne l'affiche.</summary>
        public static System.Threading.Tasks.Task DireAsync(System.Net.Sockets.NetworkStream stream, string cle, params object[] valeurs)
            => Astresang.Protocol.NetworkMessage.WriteFrameAsync(stream,
                Network.ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn, Network.ConnectionProtocol.BuildNotice(Session(cle, valeurs))));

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

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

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

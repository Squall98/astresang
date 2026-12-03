using System.Collections.Generic;
using System.Globalization;

namespace Astresang.Server.Ajouts.ZonesQuetes
{
    /// <summary>
    /// Ce que voit le joueur quand une zone fermée le refuse (étape D1b-09), dans les trois langues du
    /// serveur. Premier jet : le client n'a pas de phrase officielle pour ça (ses refus d'accès nomment
    /// chacun un objet précis).
    /// </summary>
    public static class TextesZones
    {
        private static readonly Dictionary<string, string> Fr = new()
        {
            ["ferme"] = "Cette zone est fermée pour vous.",
            ["ferme.zone"] = "« {0} » est fermée pour vous.",
            ["manque.quete"] = "Terminez d'abord la quête « {0} ».",
            ["manque.niveau"] = "Il faut être niveau {0} au moins.",
            ["manque.autre"] = "Une condition n'est pas encore remplie.",
            ["sep"] = " », « ",
        };

        private static readonly Dictionary<string, string> Es = new()
        {
            ["ferme"] = "Esta zona está cerrada para ti.",
            ["ferme.zone"] = "«{0}» está cerrada para ti.",
            ["manque.quete"] = "Termina antes la misión «{0}».",
            ["manque.niveau"] = "Hay que ser al menos de nivel {0}.",
            ["manque.autre"] = "Todavía no cumples una condición.",
            ["sep"] = "», «",
        };

        private static readonly Dictionary<string, string> En = new()
        {
            ["ferme"] = "This area is closed to you.",
            ["ferme.zone"] = "\"{0}\" is closed to you.",
            ["manque.quete"] = "Finish the quest \"{0}\" first.",
            ["manque.niveau"] = "You need to be at least level {0}.",
            ["manque.autre"] = "A requirement is not met yet.",
            ["sep"] = "\", \"",
        };

        /// <summary>Le texte dans une langue (fr, es, en ; le français sinon).</summary>
        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            var catalogue = (langue ?? "").Trim().ToLowerInvariant() switch
            {
                "es" => Es,
                "en" => En,
                _ => Fr,
            };
            string format = catalogue.TryGetValue(cle, out string? f) ? f : Fr[cle];
            return valeurs.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, valeurs);
        }
    }
}

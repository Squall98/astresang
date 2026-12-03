using System;
using System.Collections.Generic;
using System.Globalization;

namespace Astresang.Server.Reglages
{
    /// <summary>
    /// Les textes que voient les joueurs (annonces de redémarrage), dans les trois langues du
    /// serveur. Premier jet, à faire valider ; ils iront dans le catalogue des textes
    /// à l'univers quand l'étape D1a-21 le branchera.
    /// </summary>
    public static class TextesReglages
    {
        private static readonly Dictionary<string, string> Fr = new()
        {
            ["redemarrage.planifie"] = "Le serveur redémarrera dans {0}{1}. Pensez à finir vos combats avant.",
            ["redemarrage.rappel"] = "Redémarrage du serveur dans {0}. Terminez vos combats et mettez-vous à l'abri.",
            ["redemarrage.maintenant"] = "Le serveur redémarre maintenant. À tout de suite !",
            ["redemarrage.annule"] = "Le redémarrage prévu est annulé. Bon jeu !",
            ["remise.pas_assez"] = "Il vous faut {0} kamas pour remettre vos caractéristiques à zéro.",
            ["motif"] = " ({0})",
            ["duree.heures"] = "{0} h",
            ["duree.heures_minutes"] = "{0} h {1} min",
            ["duree.minute"] = "1 minute",
            ["duree.minutes"] = "{0} minutes",
            ["duree.secondes"] = "{0} secondes",
            // Le refus de démarrer en production (journal du serveur, relecture D1b-184).
            ["refus.titre"] = "Le serveur est en PRODUCTION et refuse de démarrer : {0}",
            ["refus.un"] = "un réglage est dangereux.",
            ["refus.plusieurs"] = "{0} réglages sont dangereux.",
            ["refus.marche"] = "Pour démarrer, relance le serveur une fois avec la valeur sûre (elle est enregistrée, avec son historique, avant le contrôle) :",
            ["refus.commande"] = "\"{0}\" {1} {2}={3}",
            ["refus.autres"] = "Ou change-les sur un serveur de développement (panel, .reglage <clé> <valeur>), ou repasse cette copie en développement ({0}).",
            ["argument.applique"] = "[Réglages] {0} : {1} = {2} ({3}).",
            ["argument.refus"] = "[Réglages] {0} : refusé, {1}.",
            ["argument.forme"] = "[Réglages] {0} : refusé, la forme est {0} <clé>=<valeur> (« {1} »).",
        };

        private static readonly Dictionary<string, string> Es = new()
        {
            ["redemarrage.planifie"] = "El servidor se reiniciará dentro de {0}{1}. Acabad vuestros combates antes.",
            ["redemarrage.rappel"] = "Reinicio del servidor dentro de {0}. Terminad vuestros combates y poneos a salvo.",
            ["redemarrage.maintenant"] = "El servidor se reinicia ahora. ¡Hasta ahora!",
            ["redemarrage.annule"] = "El reinicio previsto se ha anulado. ¡Buen juego!",
            ["remise.pas_assez"] = "Necesitas {0} kamas para reiniciar tus características.",
            ["motif"] = " ({0})",
            ["duree.heures"] = "{0} h",
            ["duree.heures_minutes"] = "{0} h {1} min",
            ["duree.minute"] = "1 minuto",
            ["duree.minutes"] = "{0} minutos",
            ["duree.secondes"] = "{0} segundos",
            ["refus.titre"] = "El servidor está en PRODUCCIÓN y se niega a arrancar: {0}",
            ["refus.un"] = "un ajuste es peligroso.",
            ["refus.plusieurs"] = "{0} ajustes son peligrosos.",
            ["refus.marche"] = "Para arrancar, vuelve a lanzar el servidor una vez con el valor seguro (se guarda, con su historial, antes del control):",
            ["refus.commande"] = "\"{0}\" {1} {2}={3}",
            ["refus.autres"] = "O cámbialos en un servidor de desarrollo (panel, .reglage <clave> <valor>), o vuelve a poner esta copia en desarrollo ({0}).",
            ["argument.applique"] = "[Ajustes] {0}: {1} = {2} ({3}).",
            ["argument.refus"] = "[Ajustes] {0}: rechazado, {1}.",
            ["argument.forme"] = "[Ajustes] {0}: rechazado, la forma es {0} <clave>=<valor> («{1}»).",
        };

        private static readonly Dictionary<string, string> En = new()
        {
            ["redemarrage.planifie"] = "The server will restart in {0}{1}. Please finish your fights before then.",
            ["redemarrage.rappel"] = "Server restart in {0}. Finish your fights and get to safety.",
            ["redemarrage.maintenant"] = "The server is restarting now. See you in a moment!",
            ["redemarrage.annule"] = "The planned restart has been cancelled. Have fun!",
            ["remise.pas_assez"] = "You need {0} kamas to reset your characteristics.",
            ["motif"] = " ({0})",
            ["duree.heures"] = "{0} h",
            ["duree.heures_minutes"] = "{0} h {1} min",
            ["duree.minute"] = "1 minute",
            ["duree.minutes"] = "{0} minutes",
            ["duree.secondes"] = "{0} seconds",
            ["refus.titre"] = "The server is in PRODUCTION and refuses to start: {0}",
            ["refus.un"] = "one setting is dangerous.",
            ["refus.plusieurs"] = "{0} settings are dangerous.",
            ["refus.marche"] = "To start, run the server once with the safe value (it is saved, with its history, before the check):",
            ["refus.commande"] = "\"{0}\" {1} {2}={3}",
            ["refus.autres"] = "Or change them on a development server (panel, .reglage <key> <value>), or switch this copy back to development ({0}).",
            ["argument.applique"] = "[Settings] {0}: {1} = {2} ({3}).",
            ["argument.refus"] = "[Settings] {0}: refused, {1}.",
            ["argument.forme"] = "[Settings] {0}: refused, the form is {0} <key>=<value> (\"{1}\").",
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

        /// <summary>Une durée lisible, arrondie comme on la dit : « 1 h », « 10 minutes », « 30 secondes ».</summary>
        public static string Duree(string? langue, TimeSpan duree)
        {
            int secondes = (int)Math.Round(Math.Max(0, duree.TotalSeconds));
            if (secondes < 60) return Get(langue, "duree.secondes", secondes);
            int minutes = (int)Math.Round(secondes / 60.0);
            if (minutes < 60) return minutes == 1 ? Get(langue, "duree.minute") : Get(langue, "duree.minutes", minutes);
            int heures = minutes / 60, reste = minutes % 60;
            return reste == 0 ? Get(langue, "duree.heures", heures) : Get(langue, "duree.heures_minutes", heures, reste);
        }

        internal static IEnumerable<string> Langues => new[] { "fr", "es", "en" };

        internal static IReadOnlyDictionary<string, string> Catalogue(string langue)
            => langue == "es" ? Es : langue == "en" ? En : Fr;
    }
}

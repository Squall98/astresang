using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.MissionsGuilde
{
    /// <summary>
    /// Les phrases des missions de guilde (étape D1b-280), lues dans <c>datos/textes_missions_guilde.json</c> (« fr »,
    /// « es », « en ») ; ce qui manque prend le français du fichier, puis la phrase de repli ci-dessous.
    /// </summary>
    public static class TextesMissionsGuilde
    {
        public const string Fichier = "textes_missions_guilde.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["en_jeu_seulement"] = ("En jeu seulement.", "Solo en el juego.", "In game only."),
            ["coupe"] = ("Les missions de guilde sont coupées sur ce serveur.", "Las misiones de gremio están desactivadas en este servidor.", "Guild missions are disabled on this server."),
            ["sans_guilde"] = ("Vous n'êtes dans aucune guilde.", "No estás en ningún gremio.", "You are not in a guild."),
            ["sans_droit"] = ("Votre rang n'a pas le droit de faire cela.", "Tu rango no tiene derecho a hacer eso.", "Your rank is not allowed to do that."),
            ["rangs_invalides"] = ("Cochez au moins {0} rangs, de 1 à 5 : .missions rangs 1,2,3", "Marca al menos {0} rangos, de 1 a 5: .missions rangs 1,2,3", "Tick at least {0} ranks, 1 to 5: .missions rangs 1,2,3"),
            ["categories_invalides"] = ("Cochez au moins {0} catégories parmi {1} : .missions categories 1,2,5", "Marca al menos {0} categorías entre {1}: .missions categories 1,2,5", "Tick at least {0} categories among {1}: .missions categories 1,2,5"),
            ["palier_invalide"] = ("Palier de 1 à 5 : .missions palier 2", "Nivel de 1 a 5: .missions palier 2", "Tier 1 to 5: .missions palier 2"),
            ["place_invalide"] = ("Pas de mission à cette place : .missions relancer 1 à {0}", "No hay misión en ese puesto: .missions relancer 1 a {0}", "No mission at that place: .missions relancer 1 to {0}"),
            ["plus_de_mission"] = ("Plus aucune autre mission de ce rang et de cette catégorie cette semaine.", "No queda ninguna otra misión de ese rango y categoría esta semana.", "No other mission of that rank and category left this week."),
            ["kamas_insuffisants"] = ("Pas assez de kamas de guilde : la relance en coûte {0}.", "No hay suficientes kamas de gremio: el cambio cuesta {0}.", "Not enough guild kamas: a reroll costs {0}."),
            ["entete"] = ("Missions de la semaine du {0} : palier {1}, jauge {2} / {3}, relance {4} kamas de guilde, remise à zéro le {5}.", "Misiones de la semana del {0}: nivel {1}, barra {2} / {3}, cambio {4} kamas de gremio, reinicio el {5}.", "Missions for the week of {0}: tier {1}, gauge {2} / {3}, reroll {4} guild kamas, reset on {5}."),
            ["choix"] = ("Rangs {0}, catégories {1}{2}.", "Rangos {0}, categorías {1}{2}.", "Ranks {0}, categories {1}{2}."),
            ["palier_suivant"] = (", palier {0} la semaine prochaine", ", nivel {0} la semana próxima", ", tier {0} next week"),
            ["ligne"] = ("{0}. {1} (rang {2}, {3}, {4} points, {5} jetons){6}", "{0}. {1} (rango {2}, {3}, {4} puntos, {5} fichas){6}", "{0}. {1} (rank {2}, {3}, {4} points, {5} tokens){6}"),
            ["faite"] = (" : faite", ": hecha", ": done"),
            ["relancee"] = ("Place {0} relancée : {1}.", "Puesto {0} cambiado: {1}.", "Place {0} rerolled: {1}."),
            ["palier_choisi"] = ("Palier {0} pour la semaine prochaine.", "Nivel {0} para la semana próxima.", "Tier {0} for next week."),
            ["choix_retire"] = ("Choix enregistré, réserve de la semaine tirée de nouveau.", "Elección guardada, reserva de la semana sorteada de nuevo.", "Choice saved, this week's pool drawn again."),
            ["choix_suivant"] = ("Choix enregistré pour la semaine prochaine.", "Elección guardada para la semana próxima.", "Choice saved for next week."),
            ["ligne_evenement"] = ("Événement : {1} (n° {0}, rang {2}, {3} points, {4} jetons){5}", "Evento: {1} (n.º {0}, rango {2}, {3} puntos, {4} fichas){5}", "Event: {1} (no. {0}, rank {2}, {3} points, {4} tokens){5}"),
            ["guildatons"] = ("Vos guildatons cette semaine : {0} / {1} ; à réclamer (semaines passées) : {2} (.missions recompenses).", "Tus fichas de gremio esta semana: {0} / {1}; por reclamar (semanas pasadas): {2} (.missions recompenses).", "Your guild tokens this week: {0} / {1}; to claim (past weeks): {2} (.missions recompenses)."),
            ["recompenses_remises"] = ("Récompenses de la semaine : {0} guildaton(s) dans votre sac.", "Recompensas de la semana: {0} ficha(s) de gremio en tu bolsa.", "Weekly rewards: {0} guild token(s) in your bag."),
            ["recompenses_aucune"] = ("Aucune récompense de la semaine à réclamer.", "No hay recompensas de la semana por reclamar.", "No weekly rewards to claim."),
            ["inscrit"] = ("Inscrit à la mission {0}.", "Inscrito en la misión {0}.", "Subscribed to mission {0}."),
            ["desinscrit"] = ("Retiré de la mission {0}.", "Retirado de la misión {0}.", "Unsubscribed from mission {0}."),
            ["aide"] = (".missions [relancer <place> | palier <1-5> | rangs 1,2,3 | categories 1,2,5]", ".missions [relancer <puesto> | palier <1-5> | rangs 1,2,3 | categories 1,2,5]", ".missions [relancer <place> | palier <1-5> | rangs 1,2,3 | categories 1,2,5]"),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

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

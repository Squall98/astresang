using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.AvisRecherche
{
    /// <summary>
    /// Les phrases des avis de recherche (étape D1b-38), lues dans <c>datos/textes_avis_recherche.json</c>
    /// (une langue par objet : « fr », « es », « en » ; une phrase par clé ; relu quand il change).
    /// Ce qui manque prend le français du fichier, puis la phrase de repli ci-dessous (modèle de la banque).
    /// </summary>
    public static class TextesAvis
    {
        public const string Fichier = "textes_avis_recherche.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["coupe"] = ("Les avis de recherche sont désactivés sur ce serveur.", "Los avisos de busca están desactivados en este servidor.", "Wanted posters are turned off on this server."),
            ["en_jeu"] = ("En jeu seulement.", "Solo en el juego.", "In game only."),
            ["titre_en_cours"] = ("<b>Vos avis de recherche ({0})</b>", "<b>Tus avisos de busca ({0})</b>", "<b>Your wanted posters ({0})</b>"),
            ["a_capturer"] = ("• n° {0} {1} (niv. {2}) : à trouver et vaincre ({3}). {4}", "• n.º {0} {1} (niv. {2}): encuéntralo y véncelo ({3}). {4}", "• #{0} {1} (lvl {2}): find and defeat ({3}). {4}"),
            ["a_livrer"] = ("• n° {0} {1} : capturé ! Livrez-le à la milice en [{2},{3}].", "• n.º {0} {1}: ¡capturado! Llévalo a la milicia en [{2},{3}].", "• #{0} {1}: captured! Hand it to the militia at [{2},{3}]."),
            ["present"] = ("On l'a vu dans les parages.", "Lo han visto por la zona.", "It has been seen around."),
            ["present_position"] = ("On l'a vu en [{0},{1}].", "Lo han visto en [{0},{1}].", "It has been seen at [{0},{1}]."),
            ["cache"] = ("Il se cache : retour dans {0} min environ.", "Se esconde: vuelve en unos {0} min.", "It is hiding: back in about {0} min."),
            ["introuvable"] = ("Personne ne l'a vu sur ce serveur.", "Nadie lo ha visto en este servidor.", "Nobody has seen it on this server."),
            ["aucun_en_cours"] = ("Aucun avis de recherche en cours.", "No tienes ningún aviso de busca en curso.", "No wanted poster in progress."),
            ["aide"] = (".avis liste : les avis que vous pouvez prendre. Un avis se prend sur son affiche, dans la salle des recherchés de la milice.", ".avis liste: los avisos que puedes coger. Un aviso se coge en su cartel, en la sala de los buscados de la milicia.", ".avis liste: the posters you can take. A poster is taken from its board, in the militia's wanted room."),
            ["prendre_staff"] = ("Un avis se prend en cliquant son affiche, dans la salle des recherchés de la milice ({0}).", "Un aviso se coge pulsando su cartel, en la sala de los buscados de la milicia ({0}).", "A wanted poster is taken by clicking it, in the militia's wanted room ({0})."),
            ["titre_liste"] = ("<b>Avis de recherche que vous pouvez prendre ({0})</b>", "<b>Avisos de busca que puedes coger ({0})</b>", "<b>Wanted posters you can take ({0})</b>"),
            ["ligne_liste"] = ("• n° {0} : {1} (niv. {2}), {3}", "• n.º {0}: {1} (niv. {2}), {3}", "• #{0}: {1} (lvl {2}), {3}"),
            ["liste_plus"] = ("… et {0} autre(s) : .avis liste {1} pour la suite.", "… y {0} más: .avis liste {1} para seguir.", "… and {0} more: .avis liste {1} for the next ones."),
            ["liste_vide"] = ("Aucun avis de recherche à votre portée pour l'instant.", "Ningún aviso de busca a tu alcance por ahora.", "No wanted poster within your reach for now."),
            ["pris"] = ("Vous prenez l'avis : {0}. On l'a signalé ici : {1}.", "Coges el aviso: {0}. Lo han visto aquí: {1}.", "You take the poster: {0}. It was reported here: {1}."),
            ["pas_pris"] = ("Impossible de prendre cet avis (niveau, avis déjà pris ou fini, ou condition non remplie).", "No puedes coger este aviso (nivel, aviso ya cogido o terminado, o condición no cumplida).", "You cannot take this poster (level, already taken or done, or a condition not met)."),
            ["inconnu"] = ("Aucun avis de recherche n° {0}.", "No hay ningún aviso de busca n.º {0}.", "No wanted poster #{0}."),
            ["capture"] = ("{0} est neutralisé ! Livrez-le à la milice en [{1},{2}] pour toucher la prime.", "¡{0} está neutralizado! Llévalo a la milicia en [{1},{2}] para cobrar la recompensa.", "{0} is neutralised! Hand it to the militia at [{1},{2}] to collect the bounty."),
            ["capture_livre"] = ("{0} est neutralisé et remis à la milice : la prime est à vous !", "¡{0} está neutralizado y entregado a la milicia: la recompensa es tuya!", "{0} is neutralised and handed to the militia: the bounty is yours!"),
            ["livre"] = ("Vous livrez {0} à la milice : la prime est à vous !", "Entregas a {0} a la milicia: ¡la recompensa es tuya!", "You hand {0} to the militia: the bounty is yours!"),
            ["zone_inconnue"] = ("zone inconnue", "zona desconocida", "unknown area"),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (un test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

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

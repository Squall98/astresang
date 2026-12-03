using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.CoffreGuilde
{
    /// <summary>
    /// Les phrases du coffre de guilde (étape D1b-73 : sorties du code de D1b-17). Elles se lisent dans
    /// <c>datos/textes_coffre_guilde.json</c>, une langue par objet (« fr », « es », « en »), une phrase
    /// par clé ; le fichier est relu quand il change. Ce qui manque (fichier, langue, clé) prend le
    /// français du fichier, puis la phrase de repli ci-dessous (même modèle que la banque).
    /// </summary>
    public static class TextesCoffreGuilde
    {
        public const string Fichier = "textes_coffre_guilde.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["ferme"] = ("Le coffre de guilde est fermé sur ce serveur.", "El cofre del gremio está cerrado en este servidor.", "The guild chest is closed on this server."),
            ["sans_guilde"] = ("Vous n'avez pas de guilde.", "No tienes gremio.", "You are not in a guild."),
            ["occupe"] = ("Fermez d'abord la fenêtre ouverte (banque, échange).", "Cierra primero la ventana abierta (banco, intercambio).", "Close the open window first (bank, trade)."),
            ["pas_le_droit_de_voir"] = ("Votre rang ne vous permet pas de consulter ce coffre.", "Tu rango no permite consultar este cofre.", "Your rank cannot view this chest."),
            ["pas_le_droit_de_deposer"] = ("Votre rang ne vous permet pas de déposer dans cet onglet.", "Tu rango no permite depositar en esta pestaña.", "Your rank cannot deposit in this tab."),
            ["pas_le_droit_de_retirer"] = ("Votre rang ne vous permet pas de retirer de cet onglet.", "Tu rango no permite retirar de esta pestaña.", "Your rank cannot take from this tab."),
            ["pas_le_droit_de_gerer"] = ("Votre rang ne vous permet pas de modifier les onglets du coffre.", "Tu rango no permite modificar las pestañas del cofre.", "Your rank cannot edit the chest tabs."),
            ["plein"] = ("Cet onglet du coffre est plein.", "Esta pestaña del cofre está llena.", "This chest tab is full."),
            ["deja_pris"] = ("Un autre membre vient de déplacer cet objet.", "Otro miembro acaba de mover este objeto.", "Another member just moved this item."),
            ["type_refuse"] = ("Cet onglet n'accepte pas ce type d'objet.", "Esta pestaña no acepta este tipo de objeto.", "This tab does not accept this kind of item."),
            ["onglet_verrouille"] = ("Cet onglet s'ouvre au niveau {0} de la guilde : on peut seulement en retirer des objets.", "Esta pestaña se abre en el nivel {0} del gremio: solo se pueden sacar objetos.", "This tab opens at guild level {0}: items can only be taken out."),
            ["a_la_banque"] = ("Le coffre de guilde s'ouvre chez un banquier : parlez-lui d'abord.", "El cofre del gremio se abre en un banquero: habla primero con él.", "The guild chest opens at a banker: talk to one first."),
            ["nom_refuse"] = ("Ce nom d'onglet n'est pas accepté.", "Ese nombre de pestaña no se acepta.", "This tab name is not accepted."),
            ["onglet_renomme"] = ("Onglet {0} du coffre modifié.", "Pestaña {0} del cofre modificada.", "Chest tab {0} updated."),
            ["journal_vide"] = ("Aucun mouvement dans le coffre.", "Ningún movimiento en el cofre.", "No movement in the chest."),
            ["journal_ligne"] = ("{0} onglet {1} : {2}{3} {4} × objet {5}.", "{0} pestaña {1}: {2}{3} {4} × objeto {5}.", "{0} tab {1}: {2}{3} {4} × item {5}."),
            ["journal_depose"] = ("dépose", "deja", "deposits"),
            ["journal_retire"] = ("retire", "saca", "takes"),
            ["journal_deplace"] = ("déplace vers l'onglet {0}", "mueve a la pestaña {0}", "moves to tab {0}"),
            ["ressources_aucune"] = ("La guilde n'a encore aucune ressource.", "El gremio aún no tiene recursos.", "The guild has no resources yet."),
            ["ressources_liste"] = ("Ressources de la guilde : {0}.", "Recursos del gremio: {0}.", "Guild resources: {0}."),
            ["en_jeu_seulement"] = ("En jeu seulement.", "Solo en el juego.", "In game only."),
            ["nom_onglet"] = ("Coffre {0}", "Cofre {0}", "Chest {0}"),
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

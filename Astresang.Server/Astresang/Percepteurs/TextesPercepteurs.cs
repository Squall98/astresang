using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Ajouts.Percepteurs
{
    /// <summary>
    /// Les phrases des attaques de percepteurs (étape D1b-74 : sorties du code de D1b-19). Elles se
    /// lisent dans <c>datos/textes_percepteurs.json</c>, une langue par objet (« fr », « es », « en »),
    /// une phrase par clé ; le fichier est relu quand il change. Ce qui manque (fichier, langue, clé)
    /// prend le français du fichier, puis la phrase de repli ci-dessous (même modèle que le coffre).
    /// </summary>
    public static class TextesPercepteurs
    {
        public const string Fichier = "textes_percepteurs.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["aucune_attente"] = ("Aucun percepteur de votre guilde n'attend d'aide.", "Ningún recaudador de tu gremio espera ayuda.", "None of your guild's tax collectors is waiting for help."),
            ["pas_en_combat"] = ("Pas pendant un combat.", "No durante un combate.", "Not during a fight."),
            ["deja_defenseur"] = ("Vous le défendez déjà.", "Ya lo defiendes.", "You are already defending it."),
            ["attaquant"] = ("Vous l'attaquez.", "Lo estás atacando.", "You are attacking it."),
            ["defense_complete"] = ("La défense est complète.", "La defensa está completa.", "The defence is full."),
            ["defendra"] = ("Vous défendrez le percepteur : le combat commence dans {0} s.", "Defenderás al recaudador: el combate empieza en {0} s.", "You will defend the tax collector: the fight starts in {0} s."),
            ["defend_placement"] = ("Vous rejoignez la défense du percepteur : placez-vous, le combat n'a pas encore commencé.", "Te unes a la defensa del recaudador: colócate, el combate aún no ha empezado.", "You join the tax collector's defence: take your place, the fight has not started yet."),
            ["combat_commence"] = ("Le combat du percepteur a déjà commencé : trop tard pour le défendre.", "El combate del recaudador ya ha empezado: demasiado tarde para defenderlo.", "The tax collector's fight has already started: too late to defend it."),
            ["alerte"] = ("Le percepteur de votre guilde est attaqué à {0} ! Tapez .percepteur defendre dans les {1} s pour le défendre.", "¡Atacan al recaudador de tu gremio en {0}! Escribe .percepteur defendre en {1} s para defenderlo.", "Your guild's tax collector is under attack in {0}! Type .percepteur defendre within {1} s to defend it."),
            ["alerte_placement"] = ("Le combat du percepteur de votre guilde à {0} est en placement : tapez .percepteur defendre pour y entrer.", "El combate del recaudador de tu gremio en {0} está en colocación: escribe .percepteur defendre para entrar.", "Your guild's tax collector fight in {0} is in placement: type .percepteur defendre to join it."),
            ["attaque_lancee"] = ("Attaque lancée : le combat commence dans {0} s (sa guilde peut venir le défendre). Restez sur la carte.", "Ataque lanzado: el combate empieza en {0} s (su gremio puede venir a defenderlo). Quédate en el mapa.", "Attack launched: the fight starts in {0} s (its guild may come and defend it). Stay on the map."),
            ["attaque_lancee_sans_attente"] = ("Attaque lancée.", "Ataque lanzado.", "Attack launched."),
            ["fin_defendu"] = ("Le percepteur de votre guilde à {0} a été défendu.", "El recaudador de tu gremio en {0} ha sido defendido.", "Your guild's tax collector in {0} has been defended."),
            ["fin_vaincu"] = ("Le percepteur de votre guilde à {0} a été vaincu : ses attaquants se partagent ce qu'il portait.", "El recaudador de tu gremio en {0} ha sido vencido: sus atacantes se reparten lo que llevaba.", "Your guild's tax collector in {0} has been defeated: its attackers share what it carried."),
            ["annulee"] = ("L'attaque du percepteur est annulée.", "El ataque al recaudador se anula.", "The attack on the tax collector is cancelled."),
            ["pilote"] = ("Vous pilotez le percepteur : ses sorts sont à vous pendant son tour.", "Controlas al recaudador: sus hechizos son tuyos durante su turno.", "You control the tax collector: its spells are yours during its turn."),
            ["refus_inactif"] = ("Les attaques de percepteurs sont coupées.", "Los ataques a recaudadores están desactivados.", "Tax collector attacks are switched off."),
            ["refus_pas_de_percepteur"] = ("Aucun percepteur sur cette carte.", "No hay recaudador en este mapa.", "There is no tax collector on this map."),
            ["refus_sa_guilde"] = ("Vous ne pouvez pas attaquer le percepteur de votre guilde.", "No puedes atacar al recaudador de tu gremio.", "You cannot attack your own guild's tax collector."),
            ["refus_niveau"] = ("Il faut être niveau {0} pour attaquer un percepteur.", "Hace falta el nivel {0} para atacar a un recaudador.", "You must be level {0} to attack a tax collector."),
            ["refus_deja_attaque"] = ("Ce percepteur est déjà attaqué.", "Este recaudador ya está siendo atacado.", "This tax collector is already under attack."),
            ["refus_protege"] = ("Vous avez perdu contre ce percepteur il y a moins de {0} min.", "Perdiste contra este recaudador hace menos de {0} min.", "You lost against this tax collector less than {0} min ago."),
            ["refus_horaires"] = ("Les percepteurs ne s'attaquent pas à cette heure-ci.{0}", "Los recaudadores no se pueden atacar a esta hora.{0}", "Tax collectors cannot be attacked at this time.{0}"),
            ["prochaine"] = (" Prochaine ouverture : {0}.", " Próximo: {0}.", " Next: {0}."),
            ["recolte_attaque"] = ("Ce percepteur est attaqué : il ne se récolte pas maintenant. Tapez .percepteur defendre pour le défendre.", "Este recaudador está siendo atacado: no se puede recolectar ahora. Escribe .percepteur defendre para defenderlo.", "This tax collector is under attack: it cannot be collected now. Type .percepteur defendre to defend it."),
            ["recolte_faite"] = ("Percepteur récolté : {0} objet(s) et {1} kamas. Il quitte la carte.", "Recaudador recolectado: {0} objeto(s) y {1} kamas. Se va del mapa.", "Tax collector collected: {0} item(s) and {1} kamas. It leaves the map."),
            ["recolte_xp"] = (" La guilde reçoit {0} XP.", " El gremio recibe {0} XP.", " The guild receives {0} XP."),
            // L'onglet Percepteurs de la fenêtre de guilde (mod, D1b-221).
            ["vue_titre"] = ("Percepteurs de la guilde", "Recaudadores del gremio", "Guild tax collectors"),
            ["vue_onglet"] = ("Percepteurs", "Recaudadores", "Tax collectors"),
            ["vue_resume"] = ("{0}/{1} percepteur(s) · chacun porte {2} pods · prospection {3} · sagesse {4}", "{0}/{1} recaudador(es) · cada uno lleva {2} pods · prospección {3} · sabiduría {4}", "{0}/{1} tax collector(s) · each carries {2} pods · prospecting {3} · wisdom {4}"),
            ["vue_vide"] = ("Aucun percepteur posé. Utilisez une potion de percepteur pour en poser un.", "Ningún recaudador puesto. Usa una poción de recaudador para poner uno.", "No tax collector placed. Use a tax collector potion to place one."),
            ["vue_sans_guilde"] = ("Vous n'avez pas de guilde.", "No tienes gremio.", "You have no guild."),
            ["vue_ligne"] = ("{0} objet(s) · {1}/{2} pods · {3} kamas · {4} XP", "{0} objeto(s) · {1}/{2} pods · {3} kamas · {4} XP", "{0} item(s) · {1}/{2} pods · {3} kamas · {4} XP"),
            ["vue_calme"] = ("Au calme", "Tranquilo", "Idle"),
            ["vue_attente"] = ("ATTAQUÉ : {0} s pour venir le défendre", "ATACADO: {0} s para venir a defenderlo", "UNDER ATTACK: {0} s to come and defend it"),
            ["vue_combat"] = ("En combat", "En combate", "In a fight"),
            ["vue_defendre"] = ("Défendre", "Defender", "Defend"),
            ["vue_fermer"] = ("Fermer", "Cerrar", "Close"),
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

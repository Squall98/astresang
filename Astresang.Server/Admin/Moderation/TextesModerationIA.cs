using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>
    /// Les phrases de la MJ-IA côté serveur (étape D4-24) : lues dans <c>datos\textes_moderation_ia.json</c> s'il existe (une langue
    /// par objet, une phrase par clé, relu quand il change), sinon les phrases de repli ci-dessous (même modèle que
    /// <c>TextesDiscord</c>). Le motif que lit le joueur vient du moteur (<c>Astresang-IA\textes.json</c>) ; ici, les réponses
    /// de la porte, les alertes du staff et les comptes rendus.
    /// </summary>
    public static class TextesModerationIA
    {
        public const string Fichier = "textes_moderation_ia.json";

        public const string CleRefusee = "porte.cle_refusee";
        public const string RouteAbsente = "porte.route_absente";
        public const string Methode = "porte.methode";
        public const string Interne = "porte.interne";
        public const string Eteinte = "porte.eteinte";
        public const string Fermee = "porte.fermee";
        public const string MessageIntrouvable = "decision.message_introuvable";
        public const string DejaDecide = "decision.deja";
        public const string Enregistree = "decision.enregistree";
        public const string DecisionIntrouvable = "decision.introuvable";
        public const string VerdictInconnu = "decision.verdict_inconnu";
        public const string DejaLevee = "decision.deja_levee";
        public const string Levee = "decision.levee";
        public const string RestrictionAmbigue = "levee.restriction_ambigue";
        public const string RestrictionIndisponible = "levee.restriction_indisponible";
        public const string Jugee = "decision.jugee";
        public const string AlerteGrave = "alerte.grave";
        public const string AlerteUrgente = "alerte.urgente";
        public const string MasqueDejaFait = "action.masque_jeu";
        public const string DejaParti = "action.deja_parti";
        public const string DiscordAbsent = "discord.absent";
        public const string DiscordTexte = "discord.texte";
        public const string TacheIntrouvable = "discord.tache_introuvable";
        public const string MotifLevee = "levee.motif";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [CleRefusee] = "Clé absente ou fausse.",
            [RouteAbsente] = "Cette route n'existe pas.",
            [Methode] = "Pas avec cette méthode.",
            [Interne] = "Erreur du serveur.",
            [Eteinte] = "La MJ-IA est éteinte sur ce serveur : rien n'est appliqué.",
            [Fermee] = "La MJ-IA n'est pas ouverte sur ce serveur.",
            [MessageIntrouvable] = "Ce message n'existe pas dans la file de l'IA.",
            [DejaDecide] = "Ce message a déjà reçu une décision.",
            [Enregistree] = "Décision n° {0} enregistrée (niveau {1}).",
            [DecisionIntrouvable] = "Cette décision de l'IA n'existe pas.",
            [VerdictInconnu] = "Verdict inconnu : « raison » ou « erreur ».",
            [DejaLevee] = "Cette décision est déjà levée.",
            [Levee] = "Décision n° {0} levée : le joueur peut de nouveau parler et jouer.",
            [RestrictionAmbigue] = "Compte {0} : restriction {2} de source {1} à vérifier dans l’historique avant de réessayer la levée.",
            [RestrictionIndisponible] = "La vérification des restrictions est indisponible. Réessayez la levée.",
            [Jugee] = "Verdict enregistré pour la décision n° {0}.",
            [AlerteGrave] = "MJ-IA, niveau {0} ({1}) : {2} mis en attente. Message : « {3} ». À valider dans le panel (Décisions de l'IA, n° {4}).",
            [AlerteUrgente] = "URGENT · MJ-IA, niveau 3 ({0}) : {1} mis en attente et compte gelé. Message : « {2} ». À valider dans le panel (Décisions de l'IA, n° {3}).",
            [MasqueDejaFait] = "masqué par le filtre classique (déjà fait)",
            [DejaParti] = "ligne déjà partie dans le chat (le jeu ne retire pas une ligne envoyée)",
            [DiscordAbsent] = "pas de compte Discord lié",
            [DiscordTexte] = "MJ-IA d'Astresang : {0}",
            [TacheIntrouvable] = "Cette tâche Discord n'existe pas.",
            [MotifLevee] = "Levée par le staff (décision n° {0} de la MJ-IA)",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        internal static IEnumerable<string> Cles => Repli.Keys;

        public const string JoueurAttente = "joueur.attente";

        /// <summary>Ce que lit en jeu un joueur mis en attente (muet sans fin) : ces trois phrases de repli, ou le fichier.</summary>
        private static readonly Dictionary<string, string> AttenteRepli = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fr"] = "Vous ne pouvez plus parler jusqu'à la décision du staff (mise en attente). Motif : {0}",
            ["en"] = "You cannot chat until the staff decides (on hold). Reason: {0}",
            ["es"] = "No puedes hablar hasta que el staff decida (en espera). Motivo: {0}",
        };

        /// <summary>Le texte du joueur mis en attente, dans sa langue : le fichier d'abord, sinon le repli de sa langue, sinon le français.</summary>
        public static string Attente(string? langue, string motif)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string modele = DuFichier(l, JoueurAttente) ?? (AttenteRepli.TryGetValue(l, out var r) ? r : AttenteRepli["fr"]);
            try { return string.Format(CultureInfo.InvariantCulture, modele, motif); }
            catch (FormatException) { return modele; }
        }

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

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
                return null;   // un fichier abîmé ne coupe rien : les phrases de repli prennent le relais
            }
        }
    }
}

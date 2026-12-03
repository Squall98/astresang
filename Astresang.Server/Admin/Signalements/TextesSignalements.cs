using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.SignalementsDuJeu
{
    /// <summary>
    /// Les phrases des signalements (étape DP-44, reprise de DP-22) : lues dans <c>datos\textes_signalements.json</c>, une
    /// langue par objet, une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français du
    /// fichier, puis la phrase de repli ci-dessous (même modèle que <c>TextesControle</c>).
    /// </summary>
    public static class TextesSignalements
    {
        public const string Fichier = "textes_signalements.json";

        // Ce que lit le joueur.
        public const string Usage = "joueur.usage";
        public const string Ferme = "joueur.ferme";
        public const string RaisonManquante = "joueur.raison_manquante";
        public const string Inconnu = "joueur.inconnu";
        public const string Soi = "joueur.soi";
        public const string Deja = "joueur.deja";
        public const string Limite = "joueur.limite";
        public const string Envoye = "joueur.envoye";
        public const string LieuRefuse = "joueur.lieu_refuse";
        public const string AideCommande = "commande.aide";

        // Ce que lit le staff.
        public const string Alerte = "staff.alerte";
        public const string AlerteCompte = "staff.alerte_compte";
        public const string MotifParDefaut = "staff.motif_par_defaut";
        public const string JugerFerme = "staff.ferme";
        public const string JugerAbsent = "staff.absent";
        public const string JugerDeja = "staff.deja_juge";
        public const string JugerDecision = "staff.decision";
        public const string JugerSeulFonde = "staff.seul_fonde";
        public const string JugerConcurrent = "staff.juge_entre_temps";
        public const string JugerSanctionQuandMeme = "staff.sanction_quand_meme";
        public const string RouteAbsente = "staff.route_absente";

        /// <summary>La clé du nom d'un lieu (<see cref="LieuSignalement"/>).</summary>
        public static string NomLieu(string lieu) => "lieu." + lieu;

        /// <summary>La clé du nom d'un état (<see cref="EtatSignalement"/>).</summary>
        public static string NomEtat(string etat) => "etat." + etat;

        /// <summary>La clé du nom d'une source (<see cref="SourceSignalement"/>).</summary>
        public static string NomSource(string source) => "source." + source;

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [Usage] = "Usage : .signaler <personnage> <raison>. Les derniers messages du chat sont joints.",
            [Ferme] = "Les signalements ne sont pas ouverts pour l'instant.",
            [RaisonManquante] = "Dites en quelques mots ce qui s'est passé.",
            [Inconnu] = "Aucun personnage ne s'appelle « {0} ».",
            [Soi] = "Vous ne pouvez pas signaler vos propres personnages.",
            [Deja] = "Vous avez déjà signalé {0} (signalement n° {1}) : l'équipe va le regarder.",
            [Limite] = "Vous avez déjà envoyé {0} signalements ces dernières 24 heures : c'est le maximum. Réessayez plus tard.",
            [Envoye] = "Signalement n° {0} sur {1} envoyé à l'équipe, avec {2} message(s) du chat. Il vous en reste {3} aujourd'hui.",
            [LieuRefuse] = "Ce signalement ne vient pas d'un endroit connu du jeu.",
            [AideCommande] = "Signale un joueur à l'équipe (triche, insultes, comportement) ; les derniers messages du chat sont joints. 3 par jour au plus.",
            [Alerte] = "Signalement n° {0} ({1}) : {2} signale {3}. « {4} »",
            [AlerteCompte] = "compte {0}",
            [MotifParDefaut] = "Signalement n° {0} : comportement confirmé par l'équipe.",
            [JugerFerme] = "Les signalements ne sont pas ouverts sur ce serveur.",
            [JugerAbsent] = "Ce signalement n'existe pas.",
            [JugerDeja] = "Ce signalement est déjà jugé ({0}, par {1}).",
            [JugerDecision] = "Fondé, non fondé ou abusif ?",
            [JugerSeulFonde] = "Seul un signalement fondé se sanctionne.",
            [JugerConcurrent] = "Ce signalement vient d'être jugé par {0}.",
            [JugerSanctionQuandMeme] = " La sanction n° {0} a quand même été posée.",
            [RouteAbsente] = "Cette route n'existe pas.",
            ["lieu." + LieuSignalement.Commande] = "Commande .signaler",
            ["lieu." + LieuSignalement.Combat] = "Fin de combat",
            ["lieu." + LieuSignalement.Chat] = "Chat",
            ["lieu." + LieuSignalement.Monde] = "Dans le monde",
            ["lieu." + LieuSignalement.Autre] = "Autre",
            ["etat." + EtatSignalement.Nouveau] = "À traiter",
            ["etat." + EtatSignalement.Fonde] = "Fondé",
            ["etat." + EtatSignalement.NonFonde] = "Non fondé",
            ["etat." + EtatSignalement.Abusif] = "Abusif",
            ["source." + SourceSignalement.Jeu] = "jeu",
            ["source." + SourceSignalement.Site] = "site",
            ["source." + SourceSignalement.Discord] = "Discord",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.DiscordDuJeu
{
    /// <summary>
    /// Les phrases de la porte du bot (étape DP-24) : lues dans <c>datos\textes_discord.json</c> s'il existe (une langue par
    /// objet, une phrase par clé, relu quand il change), sinon les phrases de repli ci-dessous. Les phrases que lit le joueur
    /// sur Discord sont surtout celles du bot (<c>Astresang-Bot\Modules\Serveur\textes.json</c>) : ici, les réponses du serveur.
    /// </summary>
    public static class TextesDiscord
    {
        public const string Fichier = "textes_discord.json";

        public const string CleRefusee = "porte.cle_refusee";
        public const string RouteAbsente = "porte.route_absente";
        public const string Methode = "porte.methode";
        public const string Interne = "porte.interne";
        public const string DiscordManquant = "porte.discord_manquant";
        public const string TitreManquant = "bug.titre_manquant";
        public const string BugLimite = "bug.limite";
        public const string PanelAbsent = "bug.panel_absent";
        public const string PanelRefus = "bug.panel_refus";
        public const string BugJournal = "bug.journal";
        public const string NonLie = "lien.non_lie";
        public const string CodeFaux = "lien.code_faux";
        public const string Lie = "lien.lie";
        public const string Delie = "lien.delie";
        public const string LiensFermes = "lien.fermes";
        public const string ExtraitMessage = "signalement.extrait";
        public const string SiteAucunLien = "lien.site_aucun";
        public const string SanctionsFermees = "sanction.fermees";
        public const string SanctionGenre = "sanction.genre";
        public const string SanctionMotif = "sanction.motif";
        public const string SanctionSansLien = "sanction.sans_lien";
        public const string SanctionDuree = "sanction.duree";
        public const string SanctionDeja = "sanction.deja";
        public const string SanctionPosee = "sanction.posee";
        public const string SanctionIntrouvable = "sanction.introuvable";
        public const string SanctionPasLevable = "sanction.pas_levable";
        public const string SanctionLevee = "sanction.levee";
        public const string SanctionEtat = "sanction.etat";
        public const string DeuxCotes = "sanction.deux_cotes";
        public const string FinDuTemps = "sanction.fin_du_temps";
        public const string IdentiteInconnue = "porte.identite";
        public const string ActionInconnue = "porte.action";
        public const string ModulesFermes = "modules.fermes";
        public const string DemandeIntrouvable = "modules.demande_introuvable";
        public const string ModuleInconnu = "modules.inconnu";
        public const string ModuleLiaison = "modules.liaison";
        public const string ModuleDemande = "modules.demande";
        public const string StaffDelie = "lien.staff_delie";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [CleRefusee] = "Clé du bot absente ou fausse.",
            [RouteAbsente] = "Cette route n'existe pas.",
            [Methode] = "Pas avec cette méthode.",
            [Interne] = "Erreur interne du serveur.",
            [DiscordManquant] = "Identifiant Discord manquant ou illisible.",
            [TitreManquant] = "Donne un titre et une description au bug.",
            [BugLimite] = "Tu as déjà envoyé {0} bug(s) cette heure-ci : réessaie plus tard.",
            [PanelAbsent] = "Le panel ne répond pas : le bug n'a pas été enregistré, réessaie plus tard.",
            [PanelRefus] = "Le panel a refusé le bug ({0}).",
            [BugJournal] = "Bug déclaré depuis Discord par {0} (Discord {1}).\nTitre : {2}\nCatégorie : {3}\n\n{4}\n\nFil du forum : {5}",
            [NonLie] = "Ton compte Discord n'est pas lié à un compte de jeu : lie-le depuis ton espace joueur (code à taper avec /lier).",
            [CodeFaux] = "Ce code est faux ou périmé : demande-en un nouveau dans ton espace joueur.",
            [Lie] = "Ton compte Discord est lié à ton compte de jeu.",
            [Delie] = "Ton compte Discord n'est plus lié à ton compte de jeu.",
            [LiensFermes] = "Les liens avec Discord ne sont pas ouverts sur ce serveur.",
            [ExtraitMessage] = "Message Discord signalé : « {0} » ({1})",
            [SiteAucunLien] = "Aucun compte Discord n'est lié à ce compte.",
            [SanctionsFermees] = "Les sanctions Discord ne sont pas ouvertes sur ce serveur.",
            [SanctionGenre] = "Sanction Discord inconnue : ban, exclusion ou expulsion.",
            [SanctionMotif] = "Donne un motif (3 caractères au moins).",
            [SanctionSansLien] = "Le compte n° {0} n'a pas lié de compte Discord : rien à sanctionner sur Discord.",
            [SanctionDuree] = "Durée d'exclusion attendue : de 1 à {0} minutes.",
            [SanctionDeja] = "Ce compte Discord est déjà banni.",
            [SanctionPosee] = "Sanction Discord enregistrée : le bot l'applique à son prochain tour.",
            [SanctionIntrouvable] = "Cette sanction Discord n'existe pas.",
            [SanctionPasLevable] = "Cette sanction Discord ne se lève pas (déjà levée, finie, ratée, ou une expulsion).",
            [SanctionLevee] = "Levée enregistrée : le bot la défait à son prochain tour.",
            [SanctionEtat] = "Cette sanction Discord a déjà changé d'état.",
            [DeuxCotes] = "Sur Discord : {0} ban(s) posé(s), {1} compte(s) sans Discord lié.",
            [FinDuTemps] = "fin de la durée",
            [IdentiteInconnue] = "Bot inconnu : heraut ou sentinelle.",
            [ActionInconnue] = "Action attendue : appliquer ou lever.",
            [ModulesFermes] = "Les modules des bots ne se pilotent pas sur ce serveur.",
            [DemandeIntrouvable] = "Cette demande de module n'existe pas, ou elle est déjà faite.",
            [ModuleInconnu] = "Ce bot n'a pas dit avoir ce module (il passe toutes les quelques secondes : réessaie).",
            [ModuleLiaison] = "Ce module porte le lien avec le serveur : il s'allume ou s'éteint sur Discord, avec /modules.",
            [ModuleDemande] = "Demande enregistrée : le bot l'applique à son prochain tour.",
            [StaffDelie] = "Lien Discord retiré du compte.",
            ["sanction.etat.attente"] = "en attente du bot",
            ["sanction.etat.faite"] = "appliquée",
            ["sanction.etat.lever"] = "levée demandée, en attente du bot",
            ["sanction.etat.levee"] = "levée",
            ["sanction.etat.annulee"] = "annulée avant d'être appliquée",
            ["sanction.etat.echec"] = "le bot n'a pas pu",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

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

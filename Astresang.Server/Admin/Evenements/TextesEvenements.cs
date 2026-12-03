using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Astresang.Server.Admin.Evenements
{
    /// <summary>
    /// Les phrases des événements et des annonces programmées (étape DP-33) : lues dans <c>datos\textes_evenements.json</c>, une
    /// langue par objet, une phrase par clé, relu quand il change. Ce qui manque (fichier, langue, clé) prend le français du
    /// fichier, puis la phrase de repli ci-dessous (même modèle que <c>TextesActualites</c>).
    /// </summary>
    public static class TextesEvenements
    {
        public const string Fichier = "textes_evenements.json";

        public const string JeuProgramme = "jeu.programme";
        public const string JeuRebours = "jeu.rebours";
        public const string JeuDebut = "jeu.debut";
        public const string JeuDebutFinAutreJour = "jeu.debut_fin_autre_jour";
        public const string JeuFin = "jeu.fin";
        public const string JeuAnnule = "jeu.annule";
        public const string JeuLibre = "jeu.libre";
        public const string DiscordProgramme = "discord.programme";
        public const string DiscordRappel = "discord.rappel";
        public const string DiscordDebut = "discord.debut";
        public const string DiscordFin = "discord.fin";
        public const string DiscordAnnule = "discord.annule";
        public const string DiscordLibre = "discord.libre";
        public const string FormatDate = "format.date";
        public const string FormatHeure = "format.heure";
        public const string Culture = "format.culture";
        public const string Separateur = "resume.separateur";
        public const string ResumeVide = "resume.vide";
        public const string ErreurFerme = "erreur.ferme";
        public const string ErreurRoute = "erreur.route_absente";
        public const string ErreurModele = "erreur.modele_inconnu";
        public const string ErreurTitreVide = "erreur.titre_vide";
        public const string ErreurTitreLong = "erreur.titre_long";
        public const string ErreurDuree = "erreur.duree";
        public const string ErreurQuand = "erreur.quand";
        public const string ErreurPasse = "erreur.passe";
        public const string ErreurTropLoin = "erreur.trop_loin";
        public const string ErreurChevauche = "erreur.chevauche";
        public const string ErreurAbsent = "erreur.absent";
        public const string ErreurFini = "erreur.deja_fini";
        public const string ErreurTexteVide = "erreur.texte_vide";
        public const string ErreurTexteLong = "erreur.texte_long";
        public const string ErreurCanal = "erreur.canal";
        public const string ErreurAnnonceAbsente = "erreur.annonce_absente";
        public const string ErreurAnnoncePartie = "erreur.annonce_partie";
        public const string ErreurFacteur = "erreur.facteur";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            [JeuProgramme] = "📅 Événement « {0} » ({1}) : il commence dans {2}, {3}, pour {4}.",
            [JeuRebours] = "⏳ Événement « {0} » ({1}) : il commence dans {2} !",
            [JeuDebut] = "🎉 L'événement « {0} » commence : {1}, jusqu'à {2}.",
            [JeuDebutFinAutreJour] = "🎉 L'événement « {0} » commence : {1}, jusqu’au {2}.",
            [JeuFin] = "L'événement « {0} » est terminé. Merci à tous !",
            [JeuAnnule] = "L'événement « {0} » prévu {1} est annulé.",
            [JeuLibre] = "📢 {0}",
            [DiscordProgramme] = "📅 **{0}** · {1}\nCommence {2} ({3}), pour {4}.",
            [DiscordRappel] = "⏳ **{0}** · {1}\nCommence {2} !",
            [DiscordDebut] = "🎉 **{0}** commence ! {1}, jusqu'à {2}.",
            [DiscordFin] = "**{0}** est terminé. Merci à tous !",
            [DiscordAnnule] = "❌ **{0}**, prévu {1}, est annulé.",
            [DiscordLibre] = "📢 **Annonce** · {0}",
            [FormatDate] = "dddd d MMMM 'à' HH'h'mm",
            [FormatHeure] = "HH'h'mm",
            [Culture] = "fr-FR",
            [Separateur] = ", ",
            [ResumeVide] = "aucun bonus",
            [ErreurFerme] = "Les événements ne sont pas ouverts sur ce serveur.",
            [ErreurRoute] = "Cette route n'existe pas.",
            [ErreurModele] = "Ce modèle d'événement n'existe pas.",
            [ErreurTitreVide] = "Donnez un nom à l'événement.",
            [ErreurTitreLong] = "Le nom dépasse {0} caractères.",
            [ErreurDuree] = "La durée doit aller de 1 minute à {0} heures.",
            [ErreurQuand] = "Date illisible : il faut jour, mois, année, heure et minutes.",
            [ErreurPasse] = "Cette date est déjà passée.",
            [ErreurTropLoin] = "On ne programme pas à plus de {0} jours.",
            [ErreurChevauche] = "Un autre événement « {0} » tombe sur ces heures (n° {1}) : un seul à la fois.",
            [ErreurAbsent] = "Cet événement n'existe pas.",
            [ErreurFini] = "Cet événement est déjà terminé.",
            [ErreurTexteVide] = "L'annonce est vide.",
            [ErreurTexteLong] = "L'annonce dépasse {0} caractères.",
            [ErreurCanal] = "Choisissez au moins un endroit : en jeu ou Discord.",
            [ErreurAnnonceAbsente] = "Cette annonce n'existe pas.",
            [ErreurAnnoncePartie] = "Cette annonce est déjà partie ou annulée.",
            [ErreurFacteur] = "« {0} » : il faut un nombre de 1 à {1} (ex. 2 ou 1,5).",
            ["modele.bonus_taux.nom"] = "Bonus de taux",
            ["modele.bonus_taux.description"] = "Multiplie l'XP, le butin, les kamas ou l'XP des métiers de tout le serveur pendant l'événement (ex. week-end XP x2). Un seul à la fois.",
            ["modele.bonus_taux.titre"] = "Week-end XP x2",
            ["bonus_taux.champ.xp"] = "XP (multiplicateur)",
            ["bonus_taux.champ.butin"] = "Butin (multiplicateur)",
            ["bonus_taux.champ.kamas"] = "Kamas des monstres (multiplicateur)",
            ["bonus_taux.champ.xp_metier"] = "XP des métiers (multiplicateur)",
            ["bonus_taux.xp"] = "XP x{0}",
            ["bonus_taux.butin"] = "butin x{0}",
            ["bonus_taux.kamas"] = "kamas x{0}",
            ["bonus_taux.xp_metier"] = "XP des métiers x{0}",
            ["modele.evenement_jeu.nom"] = "Événement du jeu",
            ["modele.evenement_jeu.description"] = "Ouvre un événement du jeu (Vulkania, saisons d'Osavora…) pendant la durée choisie, en dehors de son calendrier ; à la fin, il revient à son calendrier.",
            ["modele.evenement_jeu.titre"] = "Vulkania",
            ["evenement_jeu.champ.evenement"] = "Événement (clé : vulkania, osavora_chasse…)",
            ["evenement_jeu.resume"] = "{0} ouvert",
            ["evenement_jeu.inconnu"] = "Événement du jeu inconnu : « {0} ». Connus : {1}.",
            ["evenement_jeu.ouvre"] = "🎉 {0} commence !",
            ["evenement_jeu.ferme"] = "{0} est terminé. À la prochaine !",
            ["evenement_jeu.renvoi"] = "{0} est fermé : vous êtes ramené(e) au port.",
            ["evenement_jeu.zone_fermee"] = "{0} est fermé en ce moment : revenez pendant l'événement.",
            ["evenement_jeu.cmd.aide"] = "Événements du jeu : .evenement [ouvrir|fermer|auto] <clé>. Ouvrir/fermer force l'état ; auto rend la main au calendrier.",
            ["evenement_jeu.cmd.ligne"] = "{0} ({1}) : {2}, {3}.",
            ["evenement_jeu.cmd.ouvert"] = "ouvert",
            ["evenement_jeu.cmd.ferme"] = "fermé",
            ["evenement_jeu.cmd.par_staff"] = "forcé par le staff",
            ["evenement_jeu.cmd.par_calendrier"] = "calendrier « {0} »",
            ["evenement_jeu.cmd.coupe"] = "Les événements du jeu sont coupés (réglage evenements.jeu.actif) : rien n'est fermé, WE et Sc laissés passer.",
            ["evenement_jeu.cmd.fait"] = "{0} : {1} ({2}).",
            ["evenement_jeu.cmd.refus"] = "Pas fait : {0}",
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

        public static string Fr(string cle, params object[] valeurs) => Get("fr", cle, valeurs);

        /// <summary>La culture d'une langue (noms des jours et des mois).</summary>
        public static CultureInfo CultureDe(string? langue)
        {
            try { return CultureInfo.GetCultureInfo(Get(langue, Culture)); }
            catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
        }

        /// <summary>« samedi 21 novembre à 21h00 » (heure déjà mise dans le bon fuseau).</summary>
        public static string Date(string? langue, DateTime local)
        {
            try { return local.ToString(Get(langue, FormatDate), CultureDe(langue)); }
            catch (FormatException) { return local.ToString("g", CultureDe(langue)); }
        }

        public static string Heure(string? langue, DateTime local)
        {
            try { return local.ToString(Get(langue, FormatHeure), CultureDe(langue)); }
            catch (FormatException) { return local.ToString("t", CultureDe(langue)); }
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

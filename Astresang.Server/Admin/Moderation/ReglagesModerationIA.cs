using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ModerationIA
{
    /// <summary>
    /// Les réglages de la MJ-IA côté serveur (étape D4-24, décisions RF.21, S7.26, S7.33, S7.35, S7.36), tous dans le panel
    /// (page « Décisions de l'IA »). <b>Éteinte au départ</b> : rien n'est donné à l'IA, rien de ce qu'elle renvoie n'est appliqué ;
    /// les filtres classiques du chat (mots, liens, anti-flood) restent actifs. Le contenu de chaque niveau se règle ici :
    /// le serveur l'envoie au moteur à chaque tour et recalcule lui-même le niveau d'une décision.
    /// </summary>
    internal sealed class ReglagesModerationIA : IDeclareReglages
    {
        public const string Module = "MJ-IA";

        public const string Actif = "moderation_ia.actif";
        public const string DecalagePort = "moderation_ia.decalage_port";
        public const string Niveau1 = "moderation_ia.niveau1";
        public const string Niveau2 = "moderation_ia.niveau2";
        public const string Niveau3 = "moderation_ia.niveau3";
        public const string Actions1 = "moderation_ia.actions1";
        public const string Actions2 = "moderation_ia.actions2";
        public const string Actions3 = "moderation_ia.actions3";
        public const string MuetMin = "moderation_ia.muet_min";
        public const string MuetMax = "moderation_ia.muet_max";
        public const string EtatsDouteux = "moderation_ia.etats_douteux";
        public const string MotsDouteux = "moderation_ia.mots_douteux";
        public const string PrivesSignales = "moderation_ia.prives_signales";
        public const string MessagesParTour = "moderation_ia.messages_par_tour";
        public const string DiscordAttenteMinutes = "moderation_ia.discord_attente_minutes";
        public const string DeuxCotesNiveau3 = "moderation_ia.deux_cotes_niveau3";
        public const string RedonnerMinutes = "moderation_ia.redonner_minutes";

        /// <summary>Le nom du secret (coffre <c>astresang/ia-serveur</c>) : la clé que le moteur de l'IA présente au serveur.</summary>
        public const string NomCle = "ia-serveur";

        public const string CategoriesNiveau1 = "insulte, spam, publicite";
        public const string CategoriesNiveau2 = "menace, harcelement, gros_flood, lien_arnaque";
        public const string CategoriesNiveau3 = "infos_personnelles, contenu_illegal, arnaque_en_cours";

        /// <summary>
        /// Des mots qui rendent douteuse une ligne que le filtre classique a laissé passer telle quelle (une menace sans gros mot,
        /// un numéro de téléphone) : seule cette ligne part à l'IA, qui décide. Sans accent ni majuscule.
        /// </summary>
        public const string MotsDouteuxDeDepart =
            "habite, adresse, mot de passe, mdp, ton code, tuer, buter, defoncer, je sais ou, gratuit, cadeau, drogue, pendre, " +
            "suicide, numero, telephone, harceler, pourrir, staff, rejoignez, serveur prive";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module,
                "MJ-IA allumée : l'IA lit les messages douteux (jeu, Discord, messages privés signalés) et applique ses trois niveaux (jamais de bannissement). Éteinte, les filtres classiques restent actifs.",
                false);
            yield return Reglage.Nombre(DecalagePort, Module,
                "Porte de l'IA : son port est celui de l'API d'administration plus ce décalage (127.0.0.1 seulement). Au redémarrage.",
                11, 1, 1000);
            yield return Reglage.Texte(Niveau1, Module,
                "Niveau 1 (léger : message masqué, muet court, rien à valider) : catégories, séparées par des virgules.", CategoriesNiveau1);
            yield return Reglage.Texte(Niveau2, Module,
                "Niveau 2 (grave : mise en attente, muet partout sans durée, alerte au staff) : catégories.", CategoriesNiveau2);
            yield return Reglage.Texte(Niveau3, Module,
                "Niveau 3 (très grave : mise en attente et compte gelé, alerte urgente) : catégories.", CategoriesNiveau3);
            yield return Reglage.Texte(Actions1, Module,
                "Ce que fait le niveau 1 (parmi : masquer, muet, mise_en_attente, gel_compte, alerte_staff, alerte_urgente).", "masquer, muet");
            yield return Reglage.Texte(Actions2, Module,
                "Ce que fait le niveau 2 (la mise en attente y est toujours).", "masquer, mise_en_attente, alerte_staff");
            yield return Reglage.Texte(Actions3, Module,
                "Ce que fait le niveau 3 (la mise en attente et le gel y sont toujours).", "masquer, mise_en_attente, gel_compte, alerte_urgente");
            yield return Reglage.Nombre(MuetMin, Module, "Niveau 1 : muet le plus court, en minutes.", 10, 1, 1440);
            yield return Reglage.Nombre(MuetMax, Module, "Niveau 1 : muet le plus long, en minutes (récidives).", 60, 1, 1440);
            yield return Reglage.Texte(EtatsDouteux, Module,
                "Les lignes du chat que l'IA lit d'après le filtre classique (masque, lien, mot, flood).", "masque, lien, mot, flood");
            yield return Reglage.Texte(MotsDouteux, Module,
                "Mots qui rendent douteuse une ligne que le filtre a laissé passer : elle part aussi à l'IA (séparés par des virgules).",
                MotsDouteuxDeDepart);
            yield return Reglage.OuiNon(PrivesSignales, Module,
                "L'IA lit les messages privés joints à un signalement (jamais un message privé qui n'est pas signalé).", true);
            yield return Reglage.Nombre(MessagesParTour, Module, "Combien de messages l'IA reçoit au plus à chaque tour.", 20, 1, 200);
            yield return Reglage.Nombre(DiscordAttenteMinutes, Module,
                "Discord : durée de l'exclusion d'une mise en attente, en minutes (Discord n'accepte pas plus de 28 jours ; le staff lève avant).",
                40320, 1, 40320);
            yield return Reglage.OuiNon(DeuxCotesNiveau3, Module,
                "Niveau 3 des deux côtés : une faute très grave bloque le jeu et Discord si le compte est lié (sinon chacun chez soi).", true);
            yield return Reglage.Nombre(RedonnerMinutes, Module,
                "Un message donné à l'IA sans réponse lui est redonné après … minutes.", 10, 1, 1440);
        }

        /// <summary>Une liste « a, b, c » du panel, sans vide, en minuscules.</summary>
        public static List<string> Liste(string? texte)
            => (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToLowerInvariant()).Where(s => s.Length > 0).Distinct().ToList();

        private static string Valeur(string cle, string repli)
        {
            try { return ReglagesServeur.Valeur(cle) ?? repli; }
            catch (Exception) { return repli; }
        }

        private static long Entier(string cle, long repli)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch (Exception) { return repli; }
        }

        public static bool EstActive()
        {
            try { return ReglagesServeur.Booleen(Actif); }
            catch (Exception) { return false; }
        }

        public static bool Oui(string cle, bool repli)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return repli; }
        }

        public static int Nombre(string cle, int repli) => (int)Entier(cle, repli);

        /// <summary>Les catégories de chaque niveau, comme le moteur les lit (« 1 » → [...]).</summary>
        public static Dictionary<string, List<string>> Niveaux() => new()
        {
            ["1"] = Liste(Valeur(Niveau1, CategoriesNiveau1)),
            ["2"] = Liste(Valeur(Niveau2, CategoriesNiveau2)),
            ["3"] = Liste(Valeur(Niveau3, CategoriesNiveau3)),
        };

        public static Dictionary<string, List<string>> Actions() => new()
        {
            ["1"] = Liste(Valeur(Actions1, "masquer, muet")),
            ["2"] = Liste(Valeur(Actions2, "masquer, mise_en_attente, alerte_staff")),
            ["3"] = Liste(Valeur(Actions3, "masquer, mise_en_attente, gel_compte, alerte_urgente")),
        };

        public static List<string> Etats() => Liste(Valeur(EtatsDouteux, "masque, lien, mot, flood"));

        public static List<string> Mots() => Liste(Valeur(MotsDouteux, MotsDouteuxDeDepart));
    }
}

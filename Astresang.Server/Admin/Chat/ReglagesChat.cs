using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.ChatDuJeu
{
    /// <summary>
    /// Les réglages du chat (cahier 3.5 et 5.7, décisions C6, C7, S7.26), tous dans le panel.
    /// Valeurs de départ : celles du cahier (5 messages en 10 s → 1, 5 puis 30 min), et une liste
    /// blanche réduite au site : l'invitation du Discord s'y ajoute le jour où il ouvre.
    /// </summary>
    internal sealed class ReglagesChat : IDeclareReglages
    {
        public const string Module = "Chat";

        public const string FloodMessages = "chat.antiflood_messages";
        public const string FloodSecondes = "chat.antiflood_secondes";
        public const string FloodPaliers = "chat.antiflood_paliers";
        public const string FloodOubliHeures = "chat.antiflood_oubli_heures";

        public const string LiensBloques = "chat.liens_bloques";
        public const string LiensAutorises = "chat.liens_autorises";
        public const string LiensStaff = "chat.liens_staff";

        public const string FiltreActif = "chat.filtre_actif";
        public const string FiltreAction = "chat.filtre_action";
        public const string FiltreMots = "chat.filtre_mots";

        public const string Alertes = "chat.alertes";
        public const string AlertesMinutes = "chat.alertes_minutes";

        public const string CanauxServeur = "chat.canaux_serveur";

        public const string DiscordCopie = "chat.discord_copie";
        public const string DiscordCanaux = "chat.discord_canaux";
        public const string DiscordSecondes = "chat.discord_secondes";

        /// <summary>
        /// Le filtre de départ : insultes, propos haineux et leurs abréviations courantes. Un mot
        /// entier seulement (« con » n'y est pas : trop de faux positifs) ; les accents et l'écriture
        /// en chiffres (« s4l0pe ») sont ramenés à la forme simple avant de comparer.
        /// </summary>
        public const string MotsDeDepart =
            "connard, connasse, conasse, salope, salopard, encule, enculer, enculee, pute, putes, batard, batarde, " +
            "fdp, ntm, nique, niquer, tg, pd, tapette, negre, bougnoule, youpin, bicot, sale juif, sale arabe, " +
            "sale noir, nique ta mere, fils de pute";

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.Nombre(FloodMessages, Module,
                "Anti-flood : combien de messages d'un coup rendent muet (le dernier n'est pas envoyé).", 5, 2, 100);
            yield return Reglage.Nombre(FloodSecondes, Module,
                "Anti-flood : en combien de secondes.", 10, 1, 600);
            yield return Reglage.Texte(FloodPaliers, Module,
                "Anti-flood : durées du muet en minutes, une par récidive, séparées par des virgules (la dernière se répète).", "1, 5, 30");
            yield return Reglage.Nombre(FloodOubliHeures, Module,
                "Anti-flood : après combien d'heures sans flood on repart du premier palier.", 24, 1, 720);

            yield return Reglage.OuiNon(LiensBloques, Module,
                "Bloquer les liens dans le chat, sauf ceux de la liste blanche.", true);
            yield return Reglage.Texte(LiensAutorises, Module,
                "Liste blanche des liens, séparés par des virgules : un domaine (ses sous-domaines aussi) ou un début d'adresse (discord.gg/abcd).",
                "");
            yield return Reglage.OuiNon(LiensStaff, Module,
                "Le staff qui peut diffuser une annonce peut aussi coller un lien hors liste.", true);

            yield return Reglage.OuiNon(FiltreActif, Module,
                "Filtre de mots classique, toujours actif même quand l'IA de modération est éteinte.", true);
            yield return Reglage.UnParmi(FiltreAction, Module,
                "Ce que fait le filtre : masquer le mot par des étoiles, ou bloquer tout le message.", "masquer", "masquer", "bloquer");
            yield return Reglage.Texte(FiltreMots, Module,
                "Mots et expressions du filtre, séparés par des virgules (sans accent ni majuscule, les variantes sont reconnues).",
                MotsDeDepart);

            yield return Reglage.OuiNon(Alertes, Module,
                "Alerter le staff (panel et Discord du staff) pour un lien bloqué, un mot interdit ou un muet anti-flood.", true);
            yield return Reglage.Nombre(AlertesMinutes, Module,
                "Une alerte du même genre pour le même compte au plus toutes les … minutes.", 10, 0, 1440);

            yield return Reglage.Texte(CanauxServeur, Module,
                "Canaux entendus par tout le serveur (les autres restent sur la carte ou dans leur groupe) : 5 commerce, 6 recrutement.", "5, 6");

            yield return Reglage.OuiNon(DiscordCopie, Module,
                "Recopier les canaux publics du jeu sur Discord (jamais les messages privés ni les canaux fermés). " +
                "Éteint au départ : à allumer ici une fois le salon rangé et la copie essayée.", false);
            yield return Reglage.Texte(DiscordCanaux, Module,
                "Pour chaque canal, où va la copie : staff (salon privé du staff), public (salon ouvert aux joueurs) ou non. " +
                "0 général, 5 commerce, 6 recrutement. Staff seulement tant que le Discord n'est pas ouvert.",
                "0=staff, 5=staff, 6=staff");
            yield return Reglage.Nombre(DiscordSecondes, Module,
                "Copie Discord : messages regroupés toutes les … secondes (Discord accepte environ 5 messages en 5 s).", 5, 2, 120);
        }

        // ─── Lire les valeurs ───────────────────────────────────────────────────────────────

        /// <summary>Une liste séparée par des virgules, des points-virgules ou des retours à la ligne.</summary>
        public static List<string> Liste(string? brute)
            => (brute ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(m => m.Trim())
                            .Where(m => m.Length > 0)
                            .ToList();

        /// <summary>Les paliers en minutes ; une valeur illisible est ignorée, une liste vide donne 1, 5, 30.</summary>
        public static List<int> Paliers(string? brute)
        {
            var paliers = Liste(brute)
                .Select(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) ? m : 0)
                .Where(m => m > 0)
                .ToList();
            return paliers.Count > 0 ? paliers : new List<int> { 1, 5, 30 };
        }

        public static HashSet<int> Canaux(string? brute)
            => Liste(brute).Select(c => int.TryParse(c, out int n) ? n : -1).Where(n => n >= 0).ToHashSet();

        /// <summary>« 0=staff, 5=public » → canal → destination. Un canal jamais public n'y entre pas, quoi qu'on écrive.</summary>
        public static Dictionary<int, DestinationCopie> Destinations(string? brute)
        {
            var d = new Dictionary<int, DestinationCopie>();
            foreach (string morceau in Liste(brute))
            {
                var kv = morceau.Split(new[] { '=', ':' }, 2);
                if (kv.Length != 2 || !int.TryParse(kv[0].Trim(), out int canal)) continue;
                if (!CanauxChat.Public(canal)) continue;
                var dest = kv[1].Trim().ToLowerInvariant() switch
                {
                    "staff" => DestinationCopie.Staff,
                    "public" => DestinationCopie.Public,
                    _ => DestinationCopie.Aucune,
                };
                d[canal] = dest;
            }
            return d;
        }
    }

    /// <summary>Où part la copie d'un canal.</summary>
    public enum DestinationCopie { Aucune, Staff, Public }

    /// <summary>
    /// Les canaux du chat, tels que le client les numérote (capture qui les parcourt tous, docs\opcodes.md › kti) :
    /// 0 général (la carte), 1 équipe, 2 guilde, 3 alliance, 4 groupe, 5 commerce, 6 recrutement, 9 privé,
    /// 10 information, 11 combat.
    /// </summary>
    public static class CanauxChat
    {
        public const int General = 0;
        public const int Commerce = 5;
        public const int Recrutement = 6;
        public const int Prive = 9;

        /// <summary>Ce qui ne part jamais sur Discord ni vers personne d'autre que ses membres : groupes fermés et privé.</summary>
        private static readonly HashSet<int> Fermes = new() { 1, 2, 3, 4, 9, 10, 11 };

        public static bool Public(int canal) => canal >= 0 && !Fermes.Contains(canal);

        public static string Nom(int canal) => canal switch
        {
            0 => "Général",
            1 => "Équipe",
            2 => "Guilde",
            3 => "Alliance",
            4 => "Groupe",
            5 => "Commerce",
            6 => "Recrutement",
            9 => "Privé",
            10 => "Information",
            11 => "Combat",
            _ => "Canal " + canal.ToString(CultureInfo.InvariantCulture),
        };
    }
}

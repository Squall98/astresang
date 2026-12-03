using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;

namespace Astresang.Server.Ajouts.CombatsGroupe
{
    /// <summary>
    /// Les combats à plusieurs contre des monstres (étape D1b-07, décisions S10.9, S4.16, S5.68).
    /// </summary>
    /// <remarks>
    /// Ce fichier ne parle pas au client : il dit QUI entre, et COMBIEN chacun gagne. Le moteur
    /// (FightHandler) fait le reste avec ce qu'il sait déjà faire pour le Kolizéum : construire
    /// chaque combattant depuis sa propre session et lui envoyer son entrée.
    ///
    /// Qui entre : quand un joueur attaque un groupe de monstres, les membres de son groupe qui
    /// sont sur la même carte, en jeu et pas déjà en combat entrent avec lui, dans l'ordre où ils
    /// sont entrés dans le groupe, jusqu'à 8 joueurs en tout (réglable). Depuis D1b-241 cette
    /// entrée automatique est coupée par défaut : à l'officiel on rejoint par l'épée sur la carte
    /// (<see cref="RejoindreCombat"/>), et seul un membre qui a activé « rejoindre automatiquement
    /// les combats du groupe » entre d'office (option FightAutoJoin : <see cref="RejoindreAutomatique"/>, D1b-246).
    ///
    /// L'XP : la formule officielle (Dofus 2, reprise par Dofus 3) : l'XP du groupe de monstres est
    /// multipliée par le coefficient de la taille du groupe (1 ; 1,1 ; 1,5 ; 2,3 ; 3,1 ; 3,6 ; 4,2 ;
    /// 4,7), puis partagée au prorata du niveau de chacun. Seuls comptent pour le coefficient les
    /// joueurs d'au moins le tiers du niveau du plus haut. Seul, le facteur vaut exactement 1 :
    /// rien ne change pour le jeu en solo. Source : wiki communautaire (page « Experience ») (via
    /// recherche web, 04/11/2026). Le butin et les kamas restent un tirage par joueur (comme
    /// l'officiel : chacun son jet, sa prospection).
    /// </remarks>
    public static class CombatsGroupe
    {
        public const string CleActif = "combats_groupe.actif";
        public const string CleMaxJoueurs = "combats_groupe.max_joueurs";
        public const string CleXpOfficielle = "combats_groupe.xp_officielle";

        /// <summary>Les coefficients de groupe officiels, pour 1 à 8 joueurs comptés.</summary>
        private static readonly double[] Coefficients = { 1.0, 1.1, 1.5, 2.3, 3.1, 3.6, 4.2, 4.7 };

        /// <summary>Ce qu'on sait d'un membre du groupe au moment où le chef attaque.</summary>
        public readonly record struct Membre(long Id, bool Connecte, bool EnJeu, long Carte, bool EnCombat);

        /// <summary>
        /// Les membres qui entrent avec le chef : du même groupe, connectés, en jeu, sur la même
        /// carte et pas en combat ; dans l'ordre du groupe ; au plus <paramref name="maxJoueurs"/>
        /// joueurs chef compris.
        /// </summary>
        public static List<long> QuiSuit(long chef, long carte, IEnumerable<Membre> membres, int maxJoueurs)
        {
            var suivent = new List<long>();
            int places = Math.Clamp(maxJoueurs, 1, 8) - 1;
            if (places <= 0 || membres == null) return suivent;

            foreach (var m in membres)
            {
                if (suivent.Count >= places) break;
                if (m.Id == chef || m.Id <= 0 || suivent.Contains(m.Id)) continue;
                if (!m.Connecte || !m.EnJeu || m.EnCombat || m.Carte != carte) continue;
                suivent.Add(m.Id);
            }
            return suivent;
        }

        /// <summary>Le coefficient officiel pour ce nombre de joueurs comptés (1 à 8, bornés).</summary>
        public static double Coefficient(int comptes)
            => Coefficients[Math.Clamp(comptes, 1, Coefficients.Length) - 1];

        /// <summary>
        /// Les joueurs qui comptent pour le coefficient : ceux d'au moins le tiers du niveau du plus
        /// haut (un niveau 40 à côté d'un 180 ne fait pas monter le bonus).
        /// </summary>
        public static int Comptes(IReadOnlyCollection<int> niveaux)
        {
            if (niveaux == null || niveaux.Count == 0) return 1;
            // D1b-216 : un niveau Oméga compte comme un 200 (un Oméga 1000 n'efface pas le reste du groupe).
            int haut = niveaux.Max(Managers.NiveauxOmega.NiveauDeJeu);
            return Math.Max(1, niveaux.Count(n => Managers.NiveauxOmega.NiveauDeJeu(n) * 3 >= haut));
        }

        /// <summary>
        /// La part de l'XP des monstres qui revient à un joueur de ce niveau, sur les niveaux de
        /// tous les gagnants de son camp (lui compris) : coefficient × son niveau ÷ la somme.
        /// Exactement 1 seul (aucun changement en solo).
        /// </summary>
        public static double PartDeXp(int niveau, IReadOnlyCollection<int> niveauxDuCamp)
        {
            if (niveauxDuCamp == null || niveauxDuCamp.Count <= 1) return 1.0;
            // D1b-216 : la part se règle sur le niveau de jeu (un Oméga compte comme un 200).
            long somme = niveauxDuCamp.Sum(n => (long)Managers.NiveauxOmega.NiveauDeJeu(n));
            if (somme <= 0) return 1.0;
            return Coefficient(Comptes(niveauxDuCamp)) * Managers.NiveauxOmega.NiveauDeJeu(niveau) / somme;
        }

        /// <summary>La part de l'XP d'un monstre (taux déjà appliqués) pour ce joueur : arrondie, jamais négative.</summary>
        public static long XpDeBase(long xpDuMonstre, double part)
            => xpDuMonstre <= 0 ? 0 : (long)Math.Round(xpDuMonstre * Math.Max(0, part), MidpointRounding.AwayFromZero);

        // ─── Réglages ───────────────────────────────────────────────────────────

        /// <summary>L'entrée automatique des membres du groupe (non par défaut depuis D1b-241).</summary>
        public static bool Actif => ReglagesServeur.Booleen(CleActif);
        public static int MaxJoueurs => (int)ReglagesServeur.Entier(CleMaxJoueurs);
        public static bool XpOfficielle => ReglagesServeur.Booleen(CleXpOfficielle);
    }

    /// <summary>Les réglages des combats à plusieurs (panel, module « Combats »).</summary>
    internal sealed class ReglagesCombatsGroupe : IDeclareReglages
    {
        public IEnumerable<Reglage> Declarer()
        {
            // D1b-241 : non par défaut. À l'officiel, un membre du groupe n'entre d'office que s'il a
            // lui-même activé « rejoindre automatiquement les combats du groupe » (FightAutoJoin,
            // RejoindreAutomatique, D1b-246) ; sinon il rejoint par l'épée (RejoindreCombat). À oui,
            // tout le groupe entre d'office, coché ou non.
            yield return Reglage.OuiNon(CombatsGroupe.CleActif, "Combats",
                "Entrée forcée : tous les membres du groupe sur la même carte entrent d'office dans le combat de celui qui attaque. Non (officiel) : seuls ceux qui ont coché « rejoindre automatiquement les combats du groupe » ; les autres par l'épée.",
                false);

            yield return Reglage.Nombre(CombatsGroupe.CleMaxJoueurs, "Combats",
                "Nombre de joueurs au plus dans un combat contre des monstres (officiel : 8, D1b-237 ; S10.9 disait 4).",
                8, 1, 8);

            yield return Reglage.OuiNon(CombatsGroupe.CleXpOfficielle, "Combats",
                "XP à plusieurs selon la formule officielle (bonus de groupe, partage selon le niveau). Non : chacun gagne toute l'XP des monstres.",
                true);
        }
    }

    /// <summary>Les phrases que les joueurs du combat lisent dans le chat.</summary>
    /// <remarks>
    /// Elles vivent dans <c>datos/textes_combats_groupe.json</c> (D1a-62, « rien en dur ») : une
    /// langue par objet (« fr », « es », « en »), une phrase par clé. Le fichier est relu quand il
    /// change. Ce qui manque (fichier, langue, clé) prend le français du fichier, puis la phrase de
    /// repli ci-dessous.
    /// </remarks>
    public static class TextesCombatsGroupe
    {
        public const string Fichier = "textes_combats_groupe.json";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            ["rejoint"] = ("{0} rejoint le combat.", "{0} se une al combate.", "{0} joins the fight."),
            ["quitte"] = ("{0} a quitté le combat.", "{0} ha abandonado el combate.", "{0} has left the fight."),
            ["rejoindre_coupe"] = ("Rejoindre un combat est désactivé sur ce serveur.", "Unirse a un combate está desactivado en este servidor.", "Joining fights is disabled on this server."),
            ["rejoindre_trop_tard"] = ("Ce combat a déjà commencé : impossible de le rejoindre.", "Este combate ya ha empezado: no puedes unirte.", "This fight has already started: you cannot join it."),
            ["rejoindre_autre_carte"] = ("Ce combat n'est pas sur ta carte.", "Este combate no está en tu mapa.", "This fight is not on your map."),
            ["rejoindre_occupe"] = ("Tu es déjà en combat.", "Ya estás en un combate.", "You are already in a fight."),
            ["rejoindre_camp"] = ("Tu ne peux rejoindre que le camp des joueurs.", "Solo puedes unirte al bando de los jugadores.", "You can only join the players' team."),
            ["rejoindre_complet"] = ("Ce combat est complet.", "Este combate está completo.", "This fight is full."),
            ["rejoindre_ferme"] = ("Ce combat est fermé.", "Este combate está cerrado.", "This fight is closed."),
            ["rejoindre_groupe"] = ("Ce combat est réservé au groupe de son chef.", "Este combate está reservado al grupo de su jefe.", "This fight is restricted to its leader's party."),
            ["rejoindre_quete"] = ("Ce combat est réservé à ceux qui ont la quête.", "Este combate está reservado a quienes tienen la misión.", "This fight is restricted to those on the quest."),
            ["rejoindre_expedition"] = ("Il te faut un contrat valide pour cette salle.", "Necesitas un contrato válido para esta sala.", "You need a valid contract for this room."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>> _lus;
        private static string _chemin;
        private static DateTime _date;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string CheminForce { get; set; }

        public static string Get(string langue, string cle, params object[] args)
        {
            string l = (langue ?? "fr").ToLowerInvariant();
            string modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null)
            {
                if (!Repli.TryGetValue(cle, out var t)) return cle;
                modele = l switch { "es" => t.Es, "en" => t.En, _ => t.Fr };
            }
            try { return string.Format(modele, args); }
            catch (FormatException) { return modele; }
        }

        private static string DuFichier(string langue, string cle)
        {
            var lus = Lire();
            return lus != null && lus.TryGetValue(langue, out var phrases) && phrases.TryGetValue(cle, out var phrase)
                   && !string.IsNullOrWhiteSpace(phrase)
                ? phrase
                : null;
        }

        private static Dictionary<string, Dictionary<string, string>> Lire()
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
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
                    foreach (var langue in doc.RootElement.EnumerateObject())
                    {
                        if (langue.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var p in langue.Value.EnumerateObject())
                            if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String) phrases[p.Name] = p.Value.GetString();
                        lus[langue.Name] = phrases;
                    }
                    (_lus, _chemin, _date) = (lus, chemin, date);
                    return lus;
                }
            }
            catch (Exception)
            {
                return null;   // un fichier abîmé ne coupe pas le chat : les phrases de repli prennent le relais
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Astresang.Server.Handlers
{
    /// <summary>
    /// Les phrases des commandes de déplacement du staff, de la double validation et de la console
    /// (étape D1b-123, INV-231) : lues dans <c>datos/textes_commandes_staff.json</c>, relu quand il
    /// change. Une clé qui manque, ou un fichier illisible, prend la phrase de repli d'ici. En
    /// français seulement, comme toutes les réponses des outils du staff.
    /// </summary>
    internal static class TextesCommandesStaff
    {
        public const string Fichier = "textes_commandes_staff.json";

        public const string RejoindreSyntaxe = "rejoindre.syntaxe";
        public const string RejoindreAide = "rejoindre.aide";
        public const string AmenerSyntaxe = "amener.syntaxe";
        public const string AmenerAide = "amener.aide";
        public const string CaseSyntaxe = "case.syntaxe";
        public const string CaseAide = "case.aide";
        public const string IncarnamSyntaxe = "incarnam.syntaxe";
        public const string IncarnamAide = "incarnam.aide";
        public const string RetourSyntaxe = "retour.syntaxe";
        public const string RetourAide = "retour.aide";
        public const string LieuSyntaxe = "lieu.syntaxe";
        public const string LieuAide = "lieu.aide";
        public const string IncarnamDroit = "incarnam.droit";
        public const string OuCarte = "ou.carte";
        public const string OuPosition = "ou.position";
        public const string JoueurUsage = "joueur.usage";
        public const string JoueurAbsent = "joueur.absent";
        public const string JoueurToi = "joueur.toi";
        public const string RejoindreCarte = "rejoindre.carte";
        public const string RejoindreEnCombat = "rejoindre.en_combat";
        public const string RejoindreFait = "rejoindre.fait";
        public const string AmenerParti = "amener.parti";
        public const string AmenerRefus = "amener.refus";
        public const string AmenerFait = "amener.fait";
        public const string CaseUsage = "case.usage";
        public const string CaseCarte = "case.carte";
        public const string CaseProche = "case.proche";
        public const string CaseFait = "case.fait";
        public const string IncarnamCarte = "incarnam.carte";
        public const string IncarnamFait = "incarnam.fait";
        public const string RetourRien = "retour.rien";
        public const string RetourCarte = "retour.carte";
        public const string RetourFait = "retour.fait";
        public const string LieuAucun = "lieu.aucun";
        public const string LieuListe = "lieu.liste";
        public const string LieuLigne = "lieu.ligne";
        public const string LieuUsage = "lieu.usage";
        public const string LieuNote = "lieu.note";
        public const string LieuOublie = "lieu.oublie";
        public const string LieuAbsent = "lieu.absent";
        public const string LieuInconnu = "lieu.inconnu";
        public const string LieuFait = "lieu.fait";
        public const string ValidationDemande = "validation.demande";
        public const string ConsoleInconnue = "console.inconnue";
        public const string ConsoleParti = "console.parti";
        public const string ConsoleOccupe = "console.occupe";
        public const string ConsoleEnCombat = "console.en_combat";
        public const string ConsoleCible = "console.cible";
        public const string ConsolePasIci = "console.pas_ici";
        public const string LotTrop = "lot.trop";
        public const string LotInconnue = "lot.inconnue";
        public const string NiveauTropHaut = "niveau.trop_haut";
        public const string CaracSyntaxe = "carac.syntaxe";
        public const string CaracAide = "carac.aide";
        public const string CaracUsage = "carac.usage";
        public const string CaracInconnue = "carac.inconnue";
        public const string CaracListe = "carac.liste";
        public const string CaracLigne = "carac.ligne";
        public const string CaracFait = "carac.fait";
        public const string CaracResistanceUsage = "carac.resistance.usage";
        public const string CaracResistanceFait = "carac.resistance.fait";
        public const string CapitalSyntaxe = "capital.syntaxe";
        public const string CapitalAide = "capital.aide";
        public const string CapitalUsage = "capital.usage";
        public const string CapitalRecalcule = "capital.recalcule";
        public const string CapitalFait = "capital.fait";
        /// <summary>Le nom affiché d'une caractéristique (suivi de son identifiant : vitalite, sagesse…).</summary>
        public const string CaracNom = "carac.nom.";
        /// <summary>Les noms acceptés d'une caractéristique, séparés par des virgules (français et d'origine).</summary>
        public const string CaracAlias = "carac.alias.";

        private static readonly Dictionary<string, string> Repli = new(StringComparer.Ordinal)
        {
            ["niveau.trop_haut"] = "Niveau {0} refusé : le niveau maximum est {1} (réglage « niveau.maximum »). Pour aller plus haut, change d'abord ce réglage.",
            ["carac.syntaxe"] = ".carac <caractéristique> <valeur>",
            ["carac.aide"] = "Met une caractéristique du personnage (points répartis) à cette valeur, sans toucher au capital ; sans rien, la liste.",
            ["carac.usage"] = "Usage : .carac <caractéristique> <valeur, 0 à {0}> (ex. .carac vitalité 500). Caractéristiques : {1}.",
            ["carac.inconnue"] = "Caractéristique « {0} » inconnue. Caractéristiques : {1}.",
            ["carac.liste"] = "Caractéristiques réparties : {0}. Capital restant : {1}.",
            ["carac.ligne"] = "{0} {1}",
            ["carac.fait"] = "{0} : {1} → {2}. Capital restant : {3} (inchangé ; .capital le recalcule).",
            ["carac.nom.vitalite"] = "vitalité",
            ["carac.nom.sagesse"] = "sagesse",
            ["carac.nom.force"] = "force",
            ["carac.nom.intelligence"] = "intelligence",
            ["carac.nom.chance"] = "chance",
            ["carac.nom.agilite"] = "agilité",
            ["carac.alias.vitalite"] = "vitalité, vitalite, vita, vi, vitality, vitalidad",
            ["carac.alias.sagesse"] = "sagesse, sage, sa, wisdom, sabiduría, sabiduria",
            ["carac.alias.force"] = "force, fo, strength, fuerza, terre",
            ["carac.alias.intelligence"] = "intelligence, intel, ine, inteligencia, feu",
            ["carac.alias.chance"] = "chance, cha, luck, suerte, eau",
            ["carac.alias.agilite"] = "agilité, agilite, agi, agility, agilidad, air",
            ["capital.syntaxe"] = ".capital [nombre]",
            ["capital.aide"] = "Sans nombre : remet le capital restant au juste compte du niveau (capital du niveau moins ce qui est réparti). Avec un nombre : donne autant de points de capital (négatif : en retire).",
            ["capital.usage"] = "Usage : .capital [nombre de points, négatif pour en retirer].",
            ["capital.recalcule"] = "Capital restant recalculé : {0} → {1} ({2} au niveau {3}, {4} déjà réparti).",
            ["capital.fait"] = "Capital restant : {0} → {1} ({2}).",
            [LotTrop] = "{0} commandes d'un coup : {1} au plus. Rien n'a été lancé.",
            [LotInconnue] = "{0} : commande inconnue, ignorée.",
            [RejoindreSyntaxe] = ".rejoindre <joueur>",
            [RejoindreAide] = "Va sur la carte et la case d'un joueur connecté.",
            [AmenerSyntaxe] = ".amener <joueur>",
            [AmenerAide] = "Amène un joueur connecté sur ta carte, sur ta case (pas s'il est en combat).",
            [CaseSyntaxe] = ".case <n° de case, 0 à 559>",
            [CaseAide] = "Va sur cette case de la carte (la plus proche où l'on peut marcher).",
            [IncarnamSyntaxe] = ".incarnam",
            [IncarnamAide] = "Va à Incarnam, le point de départ. Depuis la console, sur un autre joueur : téléporter un joueur.",
            [RetourSyntaxe] = ".retour",
            [RetourAide] = "Revient où tu étais avant ton dernier déplacement de staff (.teleport, .rejoindre, .case, .lieu, .incarnam).",
            [LieuSyntaxe] = ".lieu [nom] | noter <nom> | oublier <nom>",
            [LieuAide] = "Tes lieux favoris : sans rien, la liste ; « noter » enregistre où tu es ; un nom t'y emmène ; « oublier » le retire.",
            [IncarnamDroit] = "deplacements.soi (sur soi) ou deplacements.joueur (sur un autre, depuis la console)",
            [OuCarte] = "carte {0}",
            [OuPosition] = "[{0}, {1}] (carte {2})",
            [JoueurUsage] = "Usage : {0} <joueur>.",
            [JoueurAbsent] = "{0} n'est pas en jeu.",
            [JoueurToi] = "C'est toi.",
            [RejoindreCarte] = "La carte de {0} ({1}) ne se charge pas.",
            [RejoindreEnCombat] = " (il est en combat)",
            [RejoindreFait] = "Tu rejoins {0} : {1}, case {2}{3}.",
            [AmenerParti] = "{0} n'est plus en jeu.",
            [AmenerRefus] = "{0} n'a pas été amené : {1}",
            [AmenerFait] = "{0} est amené à toi : {1}.",
            [CaseUsage] = "Usage : .case <n° de case, 0 à 559>.",
            [CaseCarte] = "Cette carte ne se recharge pas.",
            [CaseProche] = "Case {0} (la plus proche de {1} où l'on peut marcher).",
            [CaseFait] = "Case {0}.",
            [IncarnamCarte] = "Incarnam ({0}) ne se charge pas.",
            [IncarnamFait] = "{0} est à Incarnam : {1}, case {2}.",
            [RetourRien] = "Aucun déplacement de staff à défaire depuis le démarrage du serveur.",
            [RetourCarte] = "La carte {0} ne se charge plus.",
            [RetourFait] = "De retour : {0}, case {1}.",
            [LieuAucun] = "Aucun lieu favori. Enregistre où tu es : .lieu noter <nom>.",
            [LieuListe] = "{0} lieu(x) favori(s) (.lieu <nom> pour y aller) :",
            [LieuLigne] = "{0} : {1}, case {2}",
            [LieuUsage] = "Usage : .lieu noter <nom, 40 caractères au plus>.",
            [LieuNote] = "Lieu « {0} » noté : {1}, case {2}.",
            [LieuOublie] = "Lieu « {0} » oublié.",
            [LieuAbsent] = "Aucun lieu « {0} ».",
            [LieuInconnu] = "Aucun lieu « {0} ». La liste : .lieu",
            [LieuFait] = "Lieu « {0} » : {1}, case {2}.",
            [ValidationDemande] = "Demande n°{0} envoyée : {1} attend la validation d'un autre membre du staff. Retape la commande une fois validée.",
            [ConsoleInconnue] = "Commande inconnue.",
            [ConsoleParti] = "{0} n'est plus en jeu.",
            [ConsoleOccupe] = "{0} est occupé : réessaie dans un instant.",
            [ConsoleEnCombat] = "{0} est en combat : .gagner ou .annuler d'abord.",
            [ConsoleCible] = "Choisis d'abord le joueur visé.",
            [ConsolePasIci] = "{0} : pas depuis la console.",
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, string> _lus = new();
        private static (string Chemin, DateTime Date) _lu;

        /// <summary>Pour les tests : lire un autre fichier (null : celui de <c>datos</c>).</summary>
        internal static string? CheminForce { get; set; }

        /// <summary>Les clés connues du code (le test vérifie que le fichier les a toutes).</summary>
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string cle, params object[] valeurs)
        {
            string? modele = DuFichier(cle);
            if (modele == null && !Repli.TryGetValue(cle, out modele)) return cle;
            if (valeurs.Length == 0) return modele;
            try { return string.Format(CultureInfo.InvariantCulture, modele, valeurs); }
            catch (FormatException) { return modele; }
        }

        private static string? DuFichier(string cle)
        {
            try
            {
                string chemin = CheminForce ?? Astresang.Launcher.Paths.Resolve(Fichier);
                if (!File.Exists(chemin)) return null;
                var date = File.GetLastWriteTimeUtc(chemin);
                lock (Verrou)
                {
                    if (_lu != (chemin, date))
                    {
                        _lu = (chemin, date);
                        _lus = new Dictionary<string, string>();
                        using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                        if (doc.RootElement.TryGetProperty("fr", out var fr))
                            foreach (var p in fr.EnumerateObject())
                                if (p.Value.ValueKind == JsonValueKind.String) _lus[p.Name] = p.Value.GetString()!;
                    }
                    return _lus.TryGetValue(cle, out var phrase) && !string.IsNullOrWhiteSpace(phrase) ? phrase : null;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                Console.WriteLine($"[Commandes] Textes du staff illisibles ({ex.Message}) : phrases de repli.");
                return null;
            }
        }
    }
}

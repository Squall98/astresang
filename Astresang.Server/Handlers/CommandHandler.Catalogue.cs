using System;
using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Handlers
{
    /// <summary>Une commande du catalogue : son nom affiché, son nom interne, ses autres noms, ce qu'elle fait.</summary>
    /// <param name="Nom">Le nom montré au staff et dans la documentation (le nom français quand il existe).</param>
    /// <param name="Interne">Le nom que le serveur aiguille (souvent le nom d'origine, en espagnol ou en anglais).</param>
    /// <param name="Alias">Tous les autres noms acceptés, le nom interne compris s'il diffère du nom affiché.</param>
    /// <param name="Console">Si la console du panel peut la lancer sur un joueur connecté.</param>
    /// <param name="DroitTexte">Le droit, dit pour un humain (les commandes à seuil en ont deux).</param>
    public sealed record CommandeCatalogue(string Nom, string Interne, string[] Alias, string Categorie, string Syntaxe,
                                           string Description, bool Console, string DroitTexte);

    /// <summary>
    /// Le catalogue des commandes (étape DP-13) : une seule liste, lue par le jeu (les noms français
    /// acceptés), par la console du panel (ce qu'on peut lancer, avec quel droit) et par la
    /// documentation (<c>docs/commandes-astresang.md</c>, qu'un test compare à cette liste).
    ///
    /// Le droit de chaque commande reste écrit dans <see cref="Admin.Droits.RegistreCommandes"/>, qui
    /// fait foi : le catalogue le lit, il ne le recopie pas. Ajouter une commande : voir la doc.
    /// </summary>
    public static partial class CommandHandler
    {
        public const string CategorieProgression = "Progression";
        public const string CategorieObjets = "Objets et monnaie";
        public const string CategorieDeplacements = "Déplacements";
        public const string CategorieApparence = "Apparence";
        public const string CategorieCombats = "Combats";
        public const string CategorieServeur = "Serveur";
        public const string CategorieJoueurs = "Pour tous les joueurs";
        public const string CategorieEssais = "Essais et diagnostic";

        /// <summary>
        /// Le catalogue, dans l'ordre de la documentation : les commandes d'ici, puis celles que les
        /// modules inscrivent au registre (<see cref="Astresang.Commun.RegistreCommandesJeu"/>, D1b-02).
        /// </summary>
        public static IReadOnlyList<CommandeCatalogue> Catalogue
            => CatalogueDeBase.Concat(Ajouts.Commun.RegistreCommandesJeu.Toutes().Select(c => c.Fiche)).ToList();

        /// <summary>Les commandes écrites ici, avant le registre.</summary>
        private static readonly IReadOnlyList<CommandeCatalogue> CatalogueDeBase = new List<CommandeCatalogue>
        {
            // ─── Progression ───
            new(".niveau", ".level", [".level"], CategorieProgression, ".niveau <niveau>",
                "Met le personnage à ce niveau : expérience, points de caractéristique et sorts suivent (les caractéristiques déjà réparties restent).", true, ""),
            new(".metier", ".oficio", [".oficio", ".métier"], CategorieProgression, ".metier <n° du métier> <niveau> | .metier tous <niveau>",
                "Met un métier (ou tous) à ce niveau.", true, ""),
            new(".metiers", ".oficios", [".oficios", ".métiers"], CategorieProgression, ".metiers [niveau]",
                "Met tous les métiers à ce niveau (200 si rien n'est dit).", true, ""),
            new(".recette", ".receta", [".receta"], CategorieProgression, ".recette <n° de l'objet> [fois, de 1 à 100]",
                "Met dans l'inventaire les ingrédients de la recette d'un objet.", true, ""),
            new(".reve", ".sueno", [".sueno", ".sueño", ".dream", ".rêve"], CategorieProgression, ".reve [rangée]",
                "Mène le Songe en cours jusqu'à une salle de cette rangée (ou à la salle finale) ; les salles du chemin comptent comme gagnées.", false, ""),

            // ─── Objets et monnaie ───
            new(".kamas", ".kamas", [], CategorieObjets, ".kamas <quantité>",
                "Ajoute des kamas (un nombre négatif en retire). Au-delà de la petite somme du jour, ou pour un retrait : grosse somme.", true,
                "monnaies.donner (petite somme) ou monnaies.grosse_somme"),
            new(".objet", ".item", [".item"], CategorieObjets, ".objet <n° de l'objet> [quantité]",
                "Donne un objet. Un objet de la liste des courants, en petite quantité : objet courant ; tout le reste : objet rare.", true,
                "objets.donner_courant (objet courant) ou objets.donner_rare"),
            new(".panoplie", ".itemset", [".itemset"], CategorieObjets, ".panoplie <n° de panoplie>",
                "Donne tous les objets d'une panoplie.", true, ""),
            new(".forgedieu", ".forjadios", [".forjadios", ".forgegod"], CategorieObjets, ".forgedieu on | off",
                "Mode forgedieu pour la session : aucune rune n'échoue, la forge n'a plus de limite.", false, ""),
            new(".boutique", ".shop", [".shop"], CategorieObjets, ".boutique",
                "Ouvre la boutique d'essai (libre sur les cartes de boutique, sinon réservée au staff).", false, ""),

            // ─── Déplacements ───
            new(".teleport", ".teleport", [".tp"], CategorieDeplacements, ".teleport [x,y] | .teleport <n° de carte>",
                "Téléporte aux coordonnées ou sur une carte. Depuis la console, sur un autre joueur : téléporter un joueur.", true,
                "deplacements.soi (sur soi) ou deplacements.joueur (sur un autre, depuis la console)"),
            new(".relative", ".relative", [], CategorieDeplacements, ".relative",
                "Passe à la carte suivante aux mêmes coordonnées.", true,
                "deplacements.soi (sur soi) ou deplacements.joueur (sur un autre, depuis la console)"),

            // ─── Apparence ───
            new(".taille", ".size", [".size"], CategorieApparence, ".taille <n>",
                "Change la taille du personnage (100 est la taille normale).", true, ""),

            // ─── Combats ───
            new(".gagner", ".gagner", [], CategorieCombats, ".gagner [joueur | n°] [bleu | rouge]",
                "Fait gagner un combat : ceux d'en face tombent, gains normaux. Depuis la console, le combat du joueur choisi.", true, ""),
            new(".annuler", ".annuler", [], CategorieCombats, ".annuler [joueur | n°]",
                "Annule un combat : ni gagnant ni gain, chacun rentre. Depuis la console, le combat du joueur choisi.", true, ""),
            new(".observer", ".observer", [], CategorieCombats, ".observer <joueur | n°> | .observer fin",
                "Regarde un combat en cours avec les yeux d'un joueur (en jeu seulement).", false, ""),
            new(".garder", ".garder", [], CategorieCombats, ".garder",
                "Garde le journal du combat en cours sans limite de durée.", false, ""),
            new(".combats", ".combats", [".combat"], CategorieCombats, ".combats [n° | purge]",
                "Liste les derniers combats notés, ou en montre un ; « purge » applique les durées de garde.", false,
                "combats.observer (purge : serveur.regler)"),

            // ─── Serveur ───
            new(".reglage", ".reglage", [".reglages", ".réglage", ".réglages"], CategorieServeur, ".reglage [clé] [valeur]",
                "Lit ou change un réglage du serveur (dans le panel : page des réglages).", false, ""),
            new(".redemarrage", ".redemarrage", [".redémarrage", ".reboot"], CategorieServeur, ".redemarrage <minutes> | .redemarrage annuler",
                "Annonce un redémarrage, ou l'annule (dans le panel : tableau de bord). Jamais depuis la console.", false, ""),

            // ─── Pour tous les joueurs ───
            new(".guilde", ".gremio", [".gremio"], CategorieJoueurs, ".guilde créer <nom> | inviter <personnage> | exclure <personnage> | rang <personnage> <n> | quitter | postuler <guilde> [message]",
                "Gère sa guilde.", false, ""),
            new(".raid", ".raid", [], CategorieJoueurs, ".raid | acheter <1|2> | lancer <1|2> | entrer | sortir | fin | classement [1|2]",
                "Les raids de guilde.", false, ""),
            new(".taux", ".taux", [".tasas", ".rates"], CategorieJoueurs, ".taux [niveau]",
                "Le vrai total de chaque gain (expérience, butin, kamas), couche par couche.", false, ""),

            // ─── Essais et diagnostic ───
            new(".paquets", ".packets", [".packets"], CategorieEssais, ".paquets [nombre]",
                "Ce que le client envoie et que le serveur ne traite pas encore.", false, ""),
        };

        /// <summary>Tous les noms (affiché, interne, alias) vers le nom interne : le jeu accepte chacun.</summary>
        private static readonly Dictionary<string, string> NomInterne = FabriquerNoms();

        private static Dictionary<string, string> FabriquerNoms()
        {
            var noms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in CatalogueDeBase)
            {
                foreach (string nom in c.Alias.Append(c.Nom).Append(c.Interne))
                    noms.TryAdd(nom, c.Interne);
            }
            return noms;
        }

        /// <summary>
        /// Les mots français après certaines commandes, vers ceux que le code lit
        /// (<c>datos/identite/textes.json</c> › <c>alias_de_commandes</c>, D1a-09).
        /// </summary>
        private static readonly Dictionary<string, Dictionary<string, string>> MotsApres = new(StringComparer.OrdinalIgnoreCase)
        {
            [".gremio"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["créer"] = "crear", ["creer"] = "crear", ["inviter"] = "invitar", ["exclure"] = "expulsar",
                ["rang"] = "rango", ["quitter"] = "salir", ["postuler"] = "solicitar",
            },
            [".raid"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["acheter"] = "comprar", ["lancer"] = "lanzar", ["entrer"] = "entrar", ["sortir"] = "salir",
                ["classement"] = "clasificacion",
            },
        };

        /// <summary>Le nom interne d'une commande écrite sous un de ses noms ; sinon, telle quelle.</summary>
        public static string Canonique(string commande)
            => NomInterne.TryGetValue(commande, out string? interne) ? interne
               : Ajouts.Commun.RegistreCommandesJeu.Trouver(commande)?.Fiche.Interne ?? commande;

        /// <summary>L'entrée du catalogue d'un nom quelconque de la commande, ou null.</summary>
        public static CommandeCatalogue? DuCatalogue(string commande)
        {
            string interne = Canonique(commande);
            return Catalogue.FirstOrDefault(c => c.Interne.Equals(interne, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Le premier mot après la commande, traduit s'il est français (.guilde quitter → .gremio salir).</summary>
        public static string TraduireMots(string interne, string reste)
        {
            if (!MotsApres.TryGetValue(interne, out var mots) || string.IsNullOrWhiteSpace(reste)) return reste ?? "";
            string texte = reste.TrimStart();
            int espace = texte.IndexOf(' ');
            string premier = espace < 0 ? texte : texte[..espace];
            return mots.TryGetValue(premier, out string? code) ? code + (espace < 0 ? "" : texte[espace..]) : reste;
        }

        /// <summary>Le droit dit pour un humain : celui du catalogue s'il en donne un, sinon celui du registre.</summary>
        public static string DroitLisible(CommandeCatalogue c)
        {
            if (c.DroitTexte.Length > 0) return c.DroitTexte;
            return Admin.Droits.RegistreCommandes.Droit(c.Interne, "") ?? "aucun (tout le monde)";
        }
    }
}

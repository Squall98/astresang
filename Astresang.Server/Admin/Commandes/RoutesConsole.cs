using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Handlers;
using Astresang.Server.Network;

namespace Astresang.Server.Admin.Commandes
{
    /// <summary>Une ligne de l'historique de la console : ce qui a été tapé, sur qui, et ce que le serveur a répondu.</summary>
    public sealed record EntreeConsole(string Quand, string Cible, string Ligne, bool Ok, IReadOnlyList<string> Reponse);

    /// <summary>
    /// La console du panel, <c>/admin/v1/console</c> (étape DP-13, cahier 5.4, S2.2) :
    ///
    ///   GET  console             le catalogue (avec ce que ce membre du staff peut lancer), les joueurs en jeu, son historique
    ///   POST console             { cible, ligne } : lance une commande du catalogue sur un joueur connecté
    ///
    /// Deux portes : le droit <c>console.executer</c>, puis le droit du geste lui-même (celui de la
    /// commande dans <see cref="RegistreCommandes"/>) : le droit de la console ne remplace jamais
    /// celui du geste. Téléporter un autre joueur demande <c>deplacements.joueur</c>. Le geste suit
    /// <see cref="ApiAdmin.GesteAsync"/> : rang de la cible, 2FA, deuxième membre du staff, ligne au
    /// journal du staff (origine « console », l'onglet des gestes des MJ), puis le geste.
    /// </summary>
    internal sealed class RoutesConsole
    {
        public const string DroitConsole = "console.executer";
        public const int TopeLigne = 300;
        public const int TopeHistorique = 50;

        /// <summary>L'historique de chaque membre du staff, en mémoire : le journal du staff garde le reste.</summary>
        private static readonly ConcurrentDictionary<long, LinkedList<EntreeConsole>> Historiques = new();

        /// <summary>Trouver un joueur en jeu par son nom. Les tests mettent le leur.</summary>
        internal static Func<string, GameSession?> Trouver = nom => SessionRegistry.FindByName(nom);

        /// <summary>Les joueurs en jeu, pour choisir la cible. Les tests mettent les leurs.</summary>
        internal static Func<IEnumerable<object>> Joueurs = () => SessionRegistry.InWorld().Select(s => (object)new
        {
            nom = s.State.CharacterName,
            niveau = s.State.CharacterLevel,
            carte = s.MapId,
            enCombat = s.State.IsInFight,
        });

        /// <summary>Faire le geste. Les tests mettent le leur, sans session réelle.</summary>
        internal static Func<string, string, GameSession?, string, Task<ResultatConsole>> Executer =
            (interne, reste, cible, qui) => cible != null
                ? CommandHandler.DepuisConsoleAsync(interne, reste, cible, qui)
                : CommandHandler.CombatDepuisConsoleAsync(interne, reste, qui);

        private readonly ApiAdmin _api;

        public RoutesConsole(ApiAdmin api) => _api = api;

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d, string[] m, string methode)
        {
            if (m.Length != 1) return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            if (methode == "GET") return _api.Lecture(d, DroitConsole, Etat);
            if (methode == "POST") return await LancerAsync(d);
            return ApiAdmin.MauvaiseMethode();
        }

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        private ReponseAdmin Etat(long compte)
        {
            var comptes = _api.ComptesAdmin;
            var commandes = CommandHandler.Catalogue.Select(c =>
            {
                string? droit = DroitDeBase(c);
                return new
                {
                    nom = c.Nom,
                    interne = c.Interne,
                    alias = c.Alias,
                    categorie = c.Categorie,
                    syntaxe = c.Syntaxe,
                    description = c.Description,
                    console = c.Console,
                    droit = CommandHandler.DroitLisible(c),
                    permis = c.Console && (droit == null || comptes.A(compte, droit)),
                };
            }).ToList();

            return ReponseAdmin.Bien(new
            {
                commandes,
                joueurs = Joueurs().ToList(),
                historique = Historique(compte),
            });
        }

        /// <summary>Le droit de la commande écrite sans rien derrière : celui qu'il faut au moins avoir.</summary>
        private static string? DroitDeBase(CommandeCatalogue c) => RegistreCommandes.Droit(c.Interne, "");

        private static List<EntreeConsole> Historique(long compte)
        {
            if (!Historiques.TryGetValue(compte, out var liste)) return [];
            lock (liste) return liste.ToList();
        }

        /// <summary>Pour les tests : chaque test part d'un historique vide.</summary>
        internal static void Oublier() => Historiques.Clear();

        private static void Retenir(long compte, EntreeConsole entree)
        {
            var liste = Historiques.GetOrAdd(compte, _ => new LinkedList<EntreeConsole>());
            lock (liste)
            {
                liste.AddFirst(entree);
                while (liste.Count > TopeHistorique) liste.RemoveLast();
            }
        }

        // ─── Lancer ─────────────────────────────────────────────────────────────────────────

        private async Task<ReponseAdmin> LancerAsync(DemandeAdmin d)
        {
            var (compte, nomStaff, refus) = _api.StaffAvecDroit(d, DroitConsole, "console");
            if (refus != null) return refus;

            string ligne = ApiAdmin.Texte(d.Corps, "ligne").Trim();
            string nomCible = ApiAdmin.Texte(d.Corps, "cible").Trim();
            if (ligne.Length == 0 || !ligne.StartsWith('.'))
                return ReponseAdmin.Erreur(400, "ligne", "Une commande commence par un point, par exemple .niveau 200.");
            if (ligne.Length > TopeLigne)
                return ReponseAdmin.Erreur(400, "ligne", $"La ligne dépasse {TopeLigne} caractères.");

            int espace = ligne.IndexOf(' ');
            string tape = (espace < 0 ? ligne : ligne[..espace]).ToLowerInvariant();
            string reste = Raccourcis(espace < 0 ? "" : ligne[(espace + 1)..].Trim());

            var c = CommandHandler.DuCatalogue(tape);
            if (c == null)
                return ReponseAdmin.Erreur(400, "commande", $"La commande {tape} n'existe pas. Le catalogue est à gauche.");
            if (!c.Console)
                return ReponseAdmin.Erreur(400, "hors-console", c.Categorie == CommandHandler.CategorieServeur
                    ? $"{c.Nom} ne se lance pas depuis la console : le panel a sa page pour ça."
                    : $"{c.Nom} se tape en jeu seulement.");

            string interne = c.Interne;
            bool combat = FightStaff.Connait(interne);
            GameSession? session = nomCible.Length > 0 ? Trouver(nomCible) : null;
            if (session == null && !(combat && (nomCible.Length > 0 || reste.Length > 0)))
            {
                return nomCible.Length == 0
                    ? ReponseAdmin.Erreur(400, "cible", "Choisis d'abord le joueur visé.")
                    : ReponseAdmin.Erreur(404, "personnage-deconnecte",
                        $"{nomCible} n'est pas en jeu : la console agit sur un joueur connecté. Hors ligne, passe par sa fiche.");
            }
            if (session != null) nomCible = session.State.CharacterName;

            long compteCible = session?.AccountId ?? 0;
            string? droit = RegistreCommandes.Droit(interne, reste, compte);
            if (interne is ".teleport" or ".relative" or ".incarnam" && compteCible != compte) droit = "deplacements.joueur";
            droit ??= DroitConsole;

            string vise = combat && session == null ? nomCible : "";
            string resteGeste = vise.Length > 0 && reste.Length == 0 ? vise : reste;
            return await _api.GesteAsync(d, droit, "console", nomCible, new { commande = c.Nom, arguments = resteGeste }, async (staff, nom) =>
            {
                var r = await Executer(interne, resteGeste, session, $"{nom} (compte {staff}, console)");
                Retenir(staff, new EntreeConsole(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), nomCible,
                    $"{c.Nom} {resteGeste}".TrimEnd(), r.Ok, r.Ok ? r.Lignes : [r.Message]));
                if (!r.Ok)
                    return ReponseAdmin.Erreur(r.Motif == "personnage-deconnecte" ? 404 : 409, r.Motif, r.Message);

                RegistreCommandes.NoterDon(interne, resteGeste, droit, staff);
                if (Don(staff, nom, compteCible, nomCible, interne, resteGeste) is { } don) JournalStaff.Don(don);
                return ReponseAdmin.Bien(new { bien = true, commande = c.Nom, cible = nomCible, lignes = r.Lignes });
            }, compteCible: compteCible == compte ? 0 : compteCible, origine: JournalStaff.OrigineConsole);
        }

        /// <summary>Ce que donne la commande, pour les alertes de don [S2.15] : à un autre joueur que soi.</summary>
        internal static DonStaff? Don(long staff, string nomStaff, long cible, string nomCible, string interne, string reste)
        {
            if (cible <= 0) return null;
            var morceaux = reste.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            long Nombre(int i) => i < morceaux.Length
                && long.TryParse(morceaux[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;
            return interne switch
            {
                ".kamas" when Nombre(0) > 0 => new DonStaff(staff, nomStaff, cible, nomCible, Nombre(0), 0, 0, JournalStaff.OrigineConsole),
                ".item" when Nombre(0) > 0 => new DonStaff(staff, nomStaff, cible, nomCible, 0, Nombre(0),
                    morceaux.Length > 1 ? Math.Max(0, Nombre(1)) : 1, JournalStaff.OrigineConsole),
                ".itemset" when morceaux.Length > 0 => new DonStaff(staff, nomStaff, cible, nomCible, 0, 0, 1, JournalStaff.OrigineConsole),
                _ => null,
            };
        }

        /// <summary>Les gros chiffres en raccourci (PA-CONSOLE-06) : 10k = 10 000, 1m = 1 000 000, 2,5m = 2 500 000.</summary>
        internal static string Raccourcis(string reste)
            => Regex.Replace(reste ?? "", @"(?<![\w.,])(-?\d+(?:[.,]\d+)?)([kKmM])(?!\w)", m =>
            {
                decimal n = decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                decimal fois = char.ToLowerInvariant(m.Groups[2].Value[0]) == 'k' ? 1_000m : 1_000_000m;
                return decimal.Truncate(n * fois).ToString(CultureInfo.InvariantCulture);
            });
    }
}

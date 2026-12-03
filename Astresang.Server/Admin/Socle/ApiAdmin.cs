using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Reglages;

namespace Astresang.Server.Admin.Socle
{
    /// <summary>Une requête reçue, sans rien savoir de HTTP.</summary>
    /// <param name="Requete">Le texte après « ? » (sans le « ? »).</param>
    /// <param name="Cle">L'en-tête <see cref="ApiAdmin.EnTeteCle"/>.</param>
    /// <param name="JetonStaff">L'en-tête <see cref="ApiAdmin.EnTeteStaff"/> : la session du compte du staff.</param>
    public sealed record DemandeAdmin(string Methode, string Route, string Requete, string? Cle, string? JetonStaff,
                                      string Corps, string Ip = "", string? Session = null, string? IpClient = null,
                                      RejeuValide? Rejeu = null);

    /// <summary>Un geste qu'un deuxième membre du staff vient de valider : il repart au nom de celui qui l'a demandé.</summary>
    public sealed record RejeuValide(long Demandeur, long Demande, long Valideur, string NomValideur);

    /// <summary>Une réponse : un code et du JSON.</summary>
    public sealed record ReponseAdmin(int Code, string Json)
    {
        private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static ReponseAdmin Bien(object corps) => new(200, JsonSerializer.Serialize(corps, Options));

        /// <summary>Les erreurs de l'API : un code stable, et un texte que le web peut remplacer.</summary>
        public static ReponseAdmin Erreur(int code, string motif, string message)
            => new(code, JsonSerializer.Serialize(new { code = motif, message }));

        /// <summary>Le motif stable d'une erreur (champ « code » de son JSON), vide sinon.</summary>
        public string Motif()
        {
            try
            {
                using var doc = JsonDocument.Parse(Json);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("code", out var c)
                       && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
            }
            catch (JsonException) { return ""; }
        }
    }

    /// <summary>Le résultat d'un geste sur le serveur.</summary>
    public sealed record ResultatGeste(bool Ok, string Motif = "", string Message = "", object? Corps = null);

    /// <summary>Ce que le serveur sait faire pour l'API. Le vrai est <see cref="ActionsServeur"/> ; les tests donnent le leur.</summary>
    public interface IActionsServeur
    {
        object Etat();
        object Joueurs();

        /// <summary>Les compteurs du tableau de bord : comptes et personnages.</summary>
        object Chiffres();
        Task<int> AnnoncerAsync(string texte);
        Task<ResultatGeste> ExpulserAsync(long personnage, string motif);
        Task<ResultatGeste> SauvegarderAsync();
        object Reglages();
        ResultatChangement ChangerReglage(string cle, string? valeur, string qui, string motif);
        Task<ResultatGeste> RedemarrerAsync(int minutes, string qui, string motif);
        Task<ResultatGeste> AnnulerRedemarrageAsync(string qui);

        // Les 4 gestes repris du canal du launcher (ControlApi).
        ReponseAdmin Registre(string corps);
        ReponseAdmin Arreter(long compte);
        ReponseAdmin ChangerRole(string corps, long compte);
        ReponseAdmin ModifierPersonnage(string corps, long compte);
    }

    /// <summary>Qui appelle : le compte d'un jeton, son rôle, son nom. Le vrai lit la base.</summary>
    public interface IComptesAdmin
    {
        long Resoudre(string? jeton);
        int Role(long compte);
        string Nom(long compte);
        bool EstFondateur(long compte);

        /// <summary>Si ce compte a ce droit. Le vrai relit la base à chaque question.</summary>
        bool A(long compte, string droit);
        IReadOnlyList<string> Droits(long compte);
        string NomRole(long compte);

        /// <summary>Sa place dans le staff : on n'agit que sur un rang plus bas [S2.23].</summary>
        int Rang(long compte);
        bool PeutAgirSur(long acteur, long cible);

        /// <summary>Passe sans deuxième membre du staff : le fondateur [S2.16].</summary>
        bool SansValidation(long compte);

        /// <summary>Même PC, même IP, même foyer, ou le compte joueur et le compte staff d'une même personne.</summary>
        bool Lies(long a, long b);

        /// <summary>Le compte d'un personnage, ou 0.</summary>
        long CompteDuPersonnage(long personnage);

        /// <summary>Le compte de ce nom de connexion, ou 0.</summary>
        long CompteDuLogin(string login);

        /// <summary>Minutes sans rien faire après lesquelles le panel redemande la connexion.</summary>
        int MinutesInactivite { get; }
    }

    /// <summary>
    /// L'API d'administration, <c>/admin/v1</c> : ce que le panel et le site demandent au serveur
    /// (cahier 5.1, <c>Astresang-Web\ARCHITECTURE.md</c>).
    ///
    /// Deux portes, l'une derrière l'autre. La <b>clé de service</b> dit « c'est bien le panel » ;
    /// seule, elle ne donne droit qu'à l'état du serveur. Le <b>jeton de session</b> dit quel compte
    /// du staff agit : le serveur vérifie son rôle, dans la base, à chaque requête.
    ///
    /// Chaque geste est noté au journal du staff <b>avant</b> d'être fait : si le journal ne peut
    /// pas écrire, le geste n'a pas lieu. Un geste qui rate laisse une seconde ligne, qui le dit.
    /// </summary>
    public sealed partial class ApiAdmin
    {
        private readonly Func<Comptes.ServiceComptes?> _serviceComptes;
        private readonly Func<DoubleValidation?> _validation;

        public const string EnTeteCle = "X-Astresang-Cle";
        public const string EnTeteStaff = "X-Astresang-Staff";
        public const string Prefixe = "/admin/v1/";

        /// <summary>Le plus long texte d'annonce accepté.</summary>
        public const int TopeAnnonce = 500;

        private readonly Func<string?> _cle;
        private readonly IComptesAdmin _comptes;
        private readonly IActionsServeur _actions;

        /// <param name="cle">La clé attendue. Null : personne n'entre.</param>
        /// <param name="serviceComptes">Les comptes (DP-07). Null : les routes de comptes répondent 503.</param>
        /// <param name="validation">La double validation (DP-10). Null : aucun geste n'en demande.</param>
        public ApiAdmin(Func<string?> cle, IComptesAdmin comptes, IActionsServeur actions, Func<Comptes.ServiceComptes?>? serviceComptes = null,
                        Func<DoubleValidation?>? validation = null)
        {
            _validation = validation ?? (() => null);
            _cle = cle;
            _comptes = comptes;
            _actions = actions;
            _serviceComptes = serviceComptes ?? (() => null);
        }

        /// <summary>Compare à temps constant : la durée ne dit rien de la clé. Les empreintes égalisent les longueurs.</summary>
        public static bool MemeCle(string? recue, string? attendue)
        {
            if (string.IsNullOrEmpty(recue) || string.IsNullOrEmpty(attendue)) return false;
            return CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(recue)),
                SHA256.HashData(Encoding.UTF8.GetBytes(attendue)));
        }

        public async Task<ReponseAdmin> RepondreAsync(DemandeAdmin d)
        {
            // La clé d'abord, même sur une route qui n'existe pas : sans clé, on n'apprend rien.
            if (!MemeCle(d.Cle, _cle()))
            {
                ActivityJournal.Current.Write("admin.api.cle_refusee", details: new { ip = d.Ip, route = d.Route });
                return ReponseAdmin.Erreur(401, "cle", "Clé de service absente ou fausse.");
            }

            string route = d.Route.Length > 1 ? d.Route.TrimEnd('/') : d.Route;
            if (route.StartsWith(Comptes.RoutesSite.Prefixe, StringComparison.Ordinal))
                return RepondreSite(d, route);
            if (!route.StartsWith(Prefixe, StringComparison.Ordinal))
                return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            string[] morceaux = route[Prefixe.Length..].Split('/');

            try
            {
                return await AiguillerAsync(d, morceaux);
            }
            catch (Exception ex)
            {
                // Le type seulement, côté réponse : le détail reste à la console du serveur.
                Console.WriteLine($"[API admin] {d.Methode} {route} : {ex}");
                return ReponseAdmin.Erreur(500, "interne", ex.GetType().Name);
            }
        }

        private async Task<ReponseAdmin> AiguillerAsync(DemandeAdmin d, string[] m)
        {
            string methode = d.Methode.ToUpperInvariant();
            switch (m[0])
            {
                case "etat" when m.Length == 1:
                    return methode == "GET" ? ReponseAdmin.Bien(_actions.Etat()) : MauvaiseMethode();

                case "moi" when m.Length == 1:
                    return methode != "GET" ? MauvaiseMethode() : Lecture(d, DroitsStaff.PanelAcceder, Moi);

                case "chiffres" when m.Length == 1:
                    return methode != "GET" ? MauvaiseMethode() : Lecture(d, DroitsStaff.PanelAcceder, _ => ReponseAdmin.Bien(_actions.Chiffres()));

                case "demarrage" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await GesteAsync(d, DroitsStaff.PanelAcceder, "demarrage", "",
                        new { avantConnexion = Booleen(d.Corps, "avantConnexion") }, (_, _) => Task.FromResult(ReponseAdmin.Bien(new { bien = true })));

                case "joueurs" when m.Length == 1:
                    return methode != "GET" ? MauvaiseMethode() : Lecture(d, DroitsStaff.JoueursConsulter, _ => ReponseAdmin.Bien(_actions.Joueurs()));

                case "joueurs" when m.Length == 3 && m[2] == "expulser":
                    return methode != "POST" ? MauvaiseMethode() : await ExpulserAsync(d, m[1]);

                case "annonce" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await AnnonceAsync(d);

                case "sauvegarde" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await GesteAsync(d, DroitsStaff.SauvegardesGerer, "sauvegarde", "", null,
                        async (_, _) => Rendre(await _actions.SauvegarderAsync()));

                case "reglages" when m.Length == 1:
                    if (methode == "GET") return Lecture(d, DroitsStaff.ServeurRegler, _ => ReponseAdmin.Bien(_actions.Reglages()));
                    return methode == "PUT" ? await ChangerReglageAsync(d) : MauvaiseMethode();

                case "reglages":
                    return await new ReglagesDuPanel.RoutesReglages(this).RepondreAsync(d, m, methode);

                case "ouverture":
                    return await new OuvertureDuServeur.RoutesOuverture(this).RepondreAsync(d, m, methode);

                case "base":
                    return await new BaseDeDonnees.RoutesBase(this).RepondreAsync(d, m, methode);

                case "noms":
                    return await new StaffDuJeu.RoutesNoms(this).RepondreAsync(d, m, methode);

                case "mods":
                    return await new ModsDuJeu.RoutesMods(this).RepondreAsync(d, m, methode);

                case "suspects": // comptes suspects, score et comptes liés (DP-26)
                    return await new Suspects.RoutesSuspects(this).RepondreAsync(d, m, methode);

                case "actions": // frise des actions en jeu et doublons gelés (DP-27)
                    return await new JournalDesActions.RoutesJournalActions(this).RepondreAsync(d, m, methode);

                case "redemarrer" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await RedemarrerAsync(d);

                case "registre" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : Lecture(d, DroitsStaff.ConsoleDiagnostic, _ => _actions.Registre(d.Corps));

                case "arreter" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await GesteAsync(d, DroitsStaff.ServeurPiloter, "arret", "", null,
                        (compte, _) => Task.FromResult(_actions.Arreter(compte)));

                case "role" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await GesteAsync(d, DroitsStaff.RolesAttribuer, "role",
                        Texte(d.Corps, "cuenta"), new { rol = Nombre(d.Corps, "rol") },
                        (compte, _) => Task.FromResult(_actions.ChangerRole(d.Corps, compte)),
                        compteCible: _comptes.CompteDuLogin(Texte(d.Corps, "cuenta")));

                case "personnage" when m.Length == 1:
                    return methode != "POST" ? MauvaiseMethode() : await GesteAsync(d, DroitsStaff.ProgressionModifier, "personnage",
                        Texte(d.Corps, "personaje"), Network.ControlApi.DetallesDePersonaje(d.Corps),
                        (compte, _) => Task.FromResult(_actions.ModifierPersonnage(d.Corps, compte)));

                case "journal" when m.Length == 2 && m[1] == "staff":
                    return methode != "GET" ? MauvaiseMethode() : Lecture(d, DroitsStaff.JournauxLire, _ => LireJournal(d));

                case "journal" when m.Length == 3 && m[1] == "staff" && m[2] == "controle":
                    return methode != "GET" ? MauvaiseMethode() : Lecture(d, DroitsStaff.JournauxLire, _ => ControlerJournal());

                case "journaux":
                    return await new JournauxDuServeur.RoutesJournaux(this).RepondreAsync(d, m, methode);

                case "chat":
                    return await new ChatDuJeu.RoutesChat(this).RepondreAsync(d, m, methode);

                case "sanctions":
                    return await new SanctionsDuJeu.RoutesSanctions(this).RepondreAsync(d, m, methode);

                case "signalements":
                    return await new SignalementsDuJeu.RoutesSignalements(this).RepondreAsync(d, m, methode);

                case "actualites":
                    return await new Actualites.RoutesActualites(this).RepondreAsync(d, m, methode);

                case "evenements":
                    return await new Evenements.RoutesEvenements(this).RepondreAsync(d, m, methode);

                case "discord": // sanctions Discord, lien vu du staff, PanelBot (DP-24b)
                    return await new DiscordDuJeu.RoutesDiscordAdmin(this).RepondreAsync(d, m, methode);

                case "moderation-ia": // page « Décisions de l'IA » (D4-24)
                    return await new ModerationIA.RoutesModerationIA(this).RepondreAsync(d, m, methode);

                case "validations":
                    return await ValidationsAsync(d, m, methode);

                case "console":
                    return await new Commandes.RoutesConsole(this).RepondreAsync(d, m, methode);

                case "personnages":
                    return await new FichesPersonnages.RoutesPersonnages(this).RepondreAsync(d, m, methode);

                case "roles":
                    return await RolesAsync(d, m, methode);

                case "equipe" when m.Length == 1:
                    if (methode != "GET") return MauvaiseMethode();
                    return Autorisations.Magasin is { } equipe ? Lecture(d, DroitsStaff.RolesAttribuer, _ => LireEquipe(equipe)) : SansBase();

                case "session":
                case "emails":
                case "comptes":
                    return await ComptesAsync(d, m, methode);

                default:
                    return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            }
        }

        internal static ReponseAdmin MauvaiseMethode() => ReponseAdmin.Erreur(405, "methode", "Pas avec cette méthode.");

        // ─── Qui appelle ────────────────────────────────────────────────────────────────────

        /// <summary>Le compte du staff, ou la réponse de refus. Un refus de rôle se note : c'est un geste tenté.</summary>
        private (long Compte, string Nom, ReponseAdmin? Refus) Staff(DemandeAdmin d, string droit, string action)
        {
            long compte = d.Rejeu?.Demandeur ?? _comptes.Resoudre(d.JetonStaff);
            if (compte <= 0) return (0, "", ReponseAdmin.Erreur(401, "session", "Session du staff absente ou expirée."));

            string nom = _comptes.Nom(compte);
            if (!_comptes.A(compte, droit))
            {
                JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, "refus." + action, "", new { role = _comptes.Role(compte), droit });
                return (compte, nom, ReponseAdmin.Erreur(403, "droit", "Ce compte n'a pas le droit de faire ça."));
            }
            return (compte, nom, null);
        }

        /// <summary>Qui appelle et s'il a ce droit, pour une route rangée ailleurs (la console, DP-13).</summary>
        internal (long Compte, string Nom, ReponseAdmin? Refus) StaffAvecDroit(DemandeAdmin d, string droit, string action)
            => Staff(d, droit, action);

        internal IComptesAdmin ComptesAdmin => _comptes;

        /// <summary>Si le compte qui appelle a ce droit, sans rien noter (pour choisir quelle porte essayer).</summary>
        internal bool ADroit(DemandeAdmin d, string droit)
        {
            long compte = d.Rejeu?.Demandeur ?? _comptes.Resoudre(d.JetonStaff);
            return compte > 0 && _comptes.A(compte, droit);
        }

        internal ReponseAdmin Lecture(DemandeAdmin d, string droit, Func<long, ReponseAdmin> lire)
        {
            var (compte, _, refus) = Staff(d, droit, "lecture:" + d.Route);
            return refus ?? lire(compte);
        }

        /// <summary>
        /// Un geste : la porte du droit, le rang de la cible, la 2FA redemandée et le deuxième membre du
        /// staff s'il en faut, la ligne au journal, le geste, et une seconde ligne s'il rate.
        /// </summary>
        /// <param name="details">Des champs choisis, jamais le corps de la requête.</param>
        /// <param name="compteCible">Le compte sur lequel on agit : le staff n'agit que sur un rang plus bas [S2.23].</param>
        /// <param name="sansDeuxieme">Ce geste du droit ne peut pas attendre (annuler un redémarrage annoncé).</param>
        internal async Task<ReponseAdmin> GesteAsync(DemandeAdmin d, string droit, string action, string cible, object? details,
                                                    Func<long, string, Task<ReponseAdmin>> faire, long compteCible = 0, bool sansDeuxieme = false,
                                                    string origine = JournalStaff.OriginePanel, Func<long, ReponseAdmin?>? verifier = null)
        {
            var (compte, nom, refus) = Staff(d, droit, action);
            if (refus != null) return refus;

            if (compteCible > 0 && !_comptes.PeutAgirSur(compte, compteCible))
            {
                JournalStaff.Noter(origine, compte, nom, "refus." + action, cible, new { droit, motif = "rang" });
                return RefusRang();
            }

            if (verifier?.Invoke(compte) is { } invalide)
            {
                JournalStaff.Noter(origine, compte, nom, "refus." + action, cible, new { droit, invalide.Code });
                return invalide;
            }

            if (d.Rejeu == null && _validation() is { } validation)
            {
                if (validation.TresGrave(droit) && _serviceComptes() is { } service)
                {
                    if (!service.DeuxFaAJour(d.JetonStaff)) return DeuxFaRequise();
                    service.AlerterGesteGrave(d.JetonStaff, action);
                }
                if (!sansDeuxieme && validation.Exigee(droit) && !_comptes.SansValidation(compte))
                    return Demander(validation, d, compte, nom, droit, action, cible, details);
            }

            object? notes = d.Rejeu is { } rejeu
                ? new { details, validation = new { rejeu.Demande, rejeu.Valideur, rejeu.NomValideur } }
                : details;
            if (!JournalStaff.Noter(origine, compte, nom, action, cible, notes))
                return ReponseAdmin.Erreur(503, "journal", "Le journal du staff ne peut pas écrire : le geste n'a pas été fait.");

            var reponse = await faire(compte, nom);
            if (reponse.Code >= 400)
                // D1b-253 : « statut » et « motif », pas « Code » (nom de champ masqué comme un code 2FA : le journal
                // gardait « *** » et le motif du refus était perdu).
                JournalStaff.Noter(origine, compte, nom, action + ".echec", cible, new { statut = reponse.Code, motif = reponse.Motif() });
            return reponse;
        }

        private static ReponseAdmin Rendre(ResultatGeste r)
            => r.Ok ? ReponseAdmin.Bien(r.Corps ?? new { bien = true })
                    : ReponseAdmin.Erreur(CodeDe(r.Motif), r.Motif, r.Message);

        private static ReponseAdmin RefusRang()
            => ReponseAdmin.Erreur(403, "rang", "Le staff n'agit que sur un rang plus bas que le sien, et personne sur le fondateur.");

        private static int CodeDe(string motif) => motif switch
        {
            "personnage-deconnecte" => 404,
            "indisponible" => 503,
            "occupe" => 409,
            _ => 400,
        };

        /// <summary>Qui est connecté, et ce qu'il a le droit de faire : le panel fabrique son menu et ses boutons avec.</summary>
        private ReponseAdmin Moi(long compte)
        {
            return ReponseAdmin.Bien(new
            {
                compte,
                nom = _comptes.Nom(compte),
                role = _comptes.Role(compte),
                roleNom = _comptes.NomRole(compte),
                fondateur = _comptes.EstFondateur(compte),
                droits = _comptes.Droits(compte),
                inactiviteMinutes = _comptes.MinutesInactivite,
            });
        }

        // ─── Les gestes ─────────────────────────────────────────────────────────────────────

        private Task<ReponseAdmin> AnnonceAsync(DemandeAdmin d)
        {
            string texte = Texte(d.Corps, "texte").Trim();
            if (texte.Length == 0)
                return Task.FromResult(ReponseAdmin.Erreur(400, "texte", "L'annonce est vide."));
            if (texte.Length > TopeAnnonce)
                return Task.FromResult(ReponseAdmin.Erreur(400, "texte", $"L'annonce dépasse {TopeAnnonce} caractères."));

            return GesteAsync(d, DroitsStaff.AnnoncesDiffuser, "annonce", "", new { texte }, async (_, _) =>
            {
                int dits = await _actions.AnnoncerAsync(texte);
                // DP-18 : l'annonce à tous est recopiée dans le salon des annonces du Discord (réglage actualites.annonce_discord).
                string discord = await Actualites.ServiceActualites.AnnonceVersDiscordAsync(texte);
                return ReponseAdmin.Bien(new { bien = true, dits, discord });
            });
        }

        private Task<ReponseAdmin> ExpulserAsync(DemandeAdmin d, string id)
        {
            if (!long.TryParse(id, out long personnage) || personnage <= 0)
                return Task.FromResult(ReponseAdmin.Erreur(400, "joueur", "Numéro de joueur illisible."));

            string motif = Texte(d.Corps, "motif").Trim();
            if (motif.Length > 200) motif = motif[..200];
            return GesteAsync(d, DroitsStaff.ComptesExpulser, "expulsion", id, new { motif },
                async (_, _) => Rendre(await _actions.ExpulserAsync(personnage, motif)),
                compteCible: _comptes.CompteDuPersonnage(personnage));
        }

        private Task<ReponseAdmin> ChangerReglageAsync(DemandeAdmin d)
        {
            string cle = Texte(d.Corps, "cle").Trim();
            if (cle.Length == 0) return Task.FromResult(ReponseAdmin.Erreur(400, "cle-reglage", "Quel réglage ?"));
            string valeur = Texte(d.Corps, "valeur");
            string motif = Texte(d.Corps, "motif");

            return GesteAsync(d, DroitsStaff.ServeurRegler, "reglage", cle, new { valeur, motif }, (compte, nom) =>
            {
                var r = _actions.ChangerReglage(cle, valeur, $"{nom} (compte {compte})", motif);
                return Task.FromResult(r.Ok
                    ? ReponseAdmin.Bien(new { bien = true, r.Cle, r.Avant, r.Apres, r.AuRedemarrage })
                    : ReponseAdmin.Erreur(400, "reglage", r.Erreur));
            });
        }

        private Task<ReponseAdmin> RedemarrerAsync(DemandeAdmin d)
        {
            string motif = Texte(d.Corps, "motif").Trim();
            if (Booleen(d.Corps, "annuler"))
                return GesteAsync(d, DroitsStaff.ServeurPiloter, "redemarrage.annule", "", new { motif }, async (compte, nom) =>
                    Rendre(await _actions.AnnulerRedemarrageAsync($"{nom} (compte {compte})")), sansDeuxieme: true);

            long minutes = Nombre(d.Corps, "minutes");
            if (minutes < 0 || minutes > 24 * 60)
                return Task.FromResult(ReponseAdmin.Erreur(400, "minutes", "Entre 0 et 1 440 minutes."));
            return GesteAsync(d, DroitsStaff.ServeurPiloter, "redemarrage", "", new { minutes, motif }, async (compte, nom) =>
                Rendre(await _actions.RedemarrerAsync((int)minutes, $"{nom} (compte {compte})", motif)));
        }

        // ─── Les comptes (DP-07) ─────────────────────────────────────────────────────────────

        private ReponseAdmin RepondreSite(DemandeAdmin d, string route)
        {
            var service = _serviceComptes();
            if (service == null) return ReponseAdmin.Erreur(503, "comptes", "Les comptes ne sont pas ouverts sur ce serveur.");
            try
            {
                return new Comptes.RoutesSite(service).Repondre(d, route);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Comptes] {d.Methode} {route} : {ex}");
                return ReponseAdmin.Erreur(500, "interne", ex.GetType().Name);
            }
        }

        private async Task<ReponseAdmin> ComptesAsync(DemandeAdmin d, string[] m, string methode)
        {
            var s = _serviceComptes();
            if (s == null) return ReponseAdmin.Erreur(503, "comptes", "Les comptes ne sont pas ouverts sur ce serveur.");
            string T(string champ) => Texte(d.Corps, champ);

            // La porte du panel : la clé seule, puis le mot de passe et la 2FA [S1.10]. Le jeton rendu sert d'en-tête staff.
            if (m[0] == "session")
            {
                if (m.Length == 1 && methode == "POST")
                    return NoterEntreePanel(s, Comptes.RoutesSite.Rendre(s.Connecter(new Comptes.DemandeConnexion(T("identifiant"), T("motDePasse"),
                        Comptes.RoutesSite.Client(d), false, T("captcha"), Comptes.EspaceSession.Panel))));
                if (m.Length == 2 && m[1] == "code" && methode == "POST")
                    return NoterEntreePanel(s, Comptes.RoutesSite.Rendre(s.ValiderDefi(T("defi"), T("code"))));
                if (m.Length == 2 && m[1] == "confirmer" && methode == "POST")
                    return ConfirmerDeuxFa(d, s, T("code"));
                if (m.Length == 2 && m[1] == "appareils" && methode == "GET")
                    return Lecture(d, DroitsStaff.PanelAcceder, compte => ReponseAdmin.Bien(s.Appareils(compte)));
                if (m.Length == 4 && m[1] == "appareils" && m[3] == "retirer" && methode == "POST" && long.TryParse(m[2], out long appareil))
                    return await GesteAsync(d, DroitsStaff.PanelAcceder, "appareil.retire", appareil.ToString(), null, (compte, _) =>
                        Task.FromResult(ReponseAdmin.Bien(new { bien = true, retires = s.RetirerAppareils(compte, appareil) })));
                if (m.Length == 1 && methode == "DELETE")
                {
                    s.Deconnecter(d.JetonStaff, Comptes.EspaceSession.Panel);
                    return ReponseAdmin.Bien(new { bien = true });
                }
                return MauvaiseMethode();
            }

            if (m[0] == "emails")
            {
                if (m.Length != 1) return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
                if (methode != "GET") return MauvaiseMethode();
                return Lecture(d, DroitsStaff.ComptesSecurite, _ => ReponseAdmin.Bien(new
                {
                    emails = s.Magasin.Emails((int)Math.Clamp(Requete(d.Requete, "n") ?? 50, 1, 500), Requete(d.Requete, "avant") ?? 0, Requete(d.Requete, "compte") ?? 0),
                }));
            }

            // La liste, la fiche, les notes, l'adresse, la suppression et les cases (DP-11) : Admin\Comptes\RoutesFiches.cs.
            if (await FichesAsync(d, m, methode, s) is { } fiche) return fiche;

            // Créer un compte staff (POST /comptes/staff) : les champs notés sont choisis, jamais le mot de passe.
            if (m.Length == 2 && m[1] == "staff")
            {
                if (methode != "POST") return MauvaiseMethode();
                long joueur = Nombre(d.Corps, "joueur");
                int role = (int)Nombre(d.Corps, "role");
                return await GesteAsync(d, DroitsStaff.RolesAttribuer, "compte.staff", joueur.ToString(), new { login = T("login"), role }, (staff, _) =>
                    Task.FromResult(!_comptes.EstFondateur(staff) && _comptes.Rang(staff) <= (MatriceDepart.DuNiveau(role)?.Rang ?? 0)
                        ? ReponseAdmin.Erreur(403, "rang", "On ne donne qu'un rôle plus bas que le sien.")
                        : Comptes.RoutesSite.Rendre(s.CreerCompteStaff(joueur, T("login"), T("motDePasse"), T("email"), T("pseudo"), role))));
            }

            if (m.Length < 2 || !long.TryParse(m[1], out long compte) || compte <= 0)
                return ReponseAdmin.Erreur(400, "compte", "Numéro de compte illisible.");
            if (m.Length == 2)
            {
                if (methode != "GET") return MauvaiseMethode();
                return Lecture(d, DroitsStaff.ComptesConsulter, _ => s.Existe(compte)
                    ? ReponseAdmin.Bien(s.Fiche(compte))
                    : ReponseAdmin.Erreur(404, "compte", "Ce compte n'existe pas."));
            }
            if (methode != "POST") return MauvaiseMethode();

            string motif = T("motif").Trim();
            string cible = compte.ToString();
            switch (m[2])
            {
                case "role" when Autorisations.Magasin is { } roles:
                    return await DonnerRoleAsync(d, roles, compte);
                case "droit" when Autorisations.Magasin is { } roles:
                    return await ExceptionDroitAsync(d, roles, compte);
                case "depart" when Autorisations.Magasin is { } roles:
                    return await DepartAsync(d, roles, s, compte);
                case "foyer":
                    long foyer = Nombre(d.Corps, "foyer");
                    return await GesteAsync(d, DroitsStaff.FoyersDeclarer, "compte.foyer", cible, new { foyer, motif }, (_, _) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(s.ChangerFoyer(compte, foyer))), compteCible: compte);
                case "foyer-codes":
                    // Les codes que les joueurs copient dans leur launcher (D1b-130, INV-155) : mêmes droit et garde-fous.
                    string codes = T("codes").Trim();
                    var appareils = codes.Split(new[] { ',', ';', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    ResultatGeste Foyer(long staff, string nomStaff, bool ecrire) =>
                        s.TraiterFoyer(compte, appareils, nomStaff, id => _comptes.PeutAgirSur(staff, id), ecrire);
                    ReponseAdmin ReponseFoyer(ResultatGeste r) => r.Motif == "rang" ? RefusRang() : Comptes.RoutesSite.Rendre(r);
                    return await GesteAsync(d, DroitsStaff.FoyersDeclarer, "compte.foyer", cible, new { codes, motif },
                        (staff, nomStaff) => Task.FromResult(ReponseFoyer(Foyer(staff, nomStaff, ecrire: true))), compteCible: compte,
                        verifier: staff => Foyer(staff, "", ecrire: false) is { Ok: false } r ? ReponseFoyer(r) : null);
                case "geler":
                    long minutes = Nombre(d.Corps, "minutes");
                    return await GesteAsync(d, DroitsStaff.SanctionsAppliquer, "compte.gel", cible, new { minutes, motif }, (staff, nomStaff) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(s.Geler(compte, motif, minutes, $"{nomStaff} (compte {staff})"))), compteCible: compte);
                case "degeler":
                    return await GesteAsync(d, DroitsStaff.SanctionsAppliquer, "compte.degel", cible, new { motif }, (staff, nomStaff) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(s.Degeler(compte, $"{nomStaff} (compte {staff})"))), compteCible: compte);
                case "retirer-2fa":
                    return await GesteAsync(d, DroitsStaff.ComptesRetirer2Fa, "compte.retirer_2fa", cible, new { motif }, (staff, nomStaff) =>
                        Task.FromResult(Comptes.RoutesSite.Rendre(s.RetirerDeuxFa(compte, motif, $"{nomStaff} (compte {staff})"))), compteCible: compte);
                default:
                    return ReponseAdmin.Erreur(404, "route", "Cette route n'existe pas.");
            }
        }

        /// <summary>La 2FA redemandée pour une action très grave [S2.16] : un code, puis 30 minutes tranquille.</summary>
        private ReponseAdmin ConfirmerDeuxFa(DemandeAdmin d, Comptes.ServiceComptes s, string code)
        {
            var (compte, nom, refus) = Staff(d, DroitsStaff.PanelAcceder, "2fa.confirmer");
            if (refus != null) return refus;
            var r = s.ConfirmerDeuxFa(d.JetonStaff, code);
            JournalStaff.Noter(JournalStaff.OriginePanel, compte, nom, r.Ok ? "2fa.confirmee" : "2fa.confirmer.echec");
            return Comptes.RoutesSite.Rendre(r);
        }

        /// <summary>Une entrée réussie dans le panel laisse une ligne au journal du staff. Le jeton, jamais.</summary>
        private ReponseAdmin NoterEntreePanel(Comptes.ServiceComptes s, ReponseAdmin reponse)
        {
            if (reponse.Code != 200 || Texte(reponse.Json, "etat") != "ok") return reponse;
            long compte = s.CompteDuPanel(Texte(reponse.Json, "jeton"));
            if (compte > 0) JournalStaff.Noter(JournalStaff.OriginePanel, compte, _comptes.Nom(compte), "connexion");
            return reponse;
        }

        // ─── Le journal du staff, en lecture ────────────────────────────────────────────────

        private static ReponseAdmin LireJournal(DemandeAdmin d)
        {
            var magasin = JournalStaff.Magasin;
            if (magasin == null) return ReponseAdmin.Erreur(503, "journal", "Le journal du staff n'est pas ouvert.");
            int combien = (int)Math.Clamp(Requete(d.Requete, "n") ?? 100, 1, 1000);
            long avant = Requete(d.Requete, "avant") ?? 0;
            return ReponseAdmin.Bien(new { lignes = magasin.Dernieres(combien, avant) });
        }

        private static ReponseAdmin ControlerJournal()
        {
            var magasin = JournalStaff.Magasin;
            if (magasin == null) return ReponseAdmin.Erreur(503, "journal", "Le journal du staff n'est pas ouvert.");
            return ReponseAdmin.Bien(magasin.Controler());
        }

        // ─── Lire sans cérémonie ────────────────────────────────────────────────────────────

        private static long? Requete(string requete, string nom)
        {
            foreach (string morceau in (requete ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = morceau.Split('=', 2);
                if (kv.Length == 2 && kv[0] == nom && long.TryParse(kv[1], out long n)) return n;
            }
            return null;
        }

        internal static string Texte(string json, string champ)
            => Lire(json, champ, v => v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "", "");

        internal static long Nombre(string json, string champ)
            => Lire(json, champ, v => v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0L, 0L);

        internal static bool Booleen(string json, string champ)
            => Lire(json, champ, v => v.ValueKind == JsonValueKind.True, false);

        private static T Lire<T>(string json, string champ, Func<JsonElement, T> lire, T sinon)
        {
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "{}" : json);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(champ, out var v)
                    ? lire(v)
                    : sinon;
            }
            catch (JsonException) { return sinon; }
        }
    }
}

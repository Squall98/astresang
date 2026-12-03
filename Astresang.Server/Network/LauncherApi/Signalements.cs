using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Astresang.Server.Admin.SignalementsDuJeu;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Network
{
    /// <summary>
    /// Les boutons « Signaler » du jeu (étape DL-05, C9, S4.26, S5.68, cahier 11.9) : le clic droit « Signaler » sur un
    /// joueur (pseudo du chat, joueur croisé dans le monde, joueur de la fenêtre de fin de combat) ouvre la petite fenêtre
    /// du jeu ; à « Envoyer », le mod (<c>AstresangFix\Astresang\Signaler.cs</c>) poste ici
    /// <c>POST /api/lanceur/v1/signalements</c> <c>{ cleJeu, cible, lieu, raison, langue }</c>.
    /// Le serveur prend <b>le compte de la clé du jeu et le personnage de sa session</b> (jamais ceux que dirait le client),
    /// puis appelle la même entrée que <c>.signaler</c> et le site (<see cref="ServiceSignalements.DepuisLeMod"/>, contrat
    /// de DP-44) : même table, même limite, mêmes messages du chat joints, même alerte du staff.
    /// </summary>
    /// <remarks>
    /// <b>Le lieu pré-classe</b> (S5.68 : le joueur ne choisit pas de catégorie) : <c>chat</c>, <c>monde</c> ou
    /// <c>combat</c>, selon l'endroit du clic. Pour <c>combat</c>, le serveur cherche lui-même le combat : celui en cours
    /// du joueur s'il y joue avec la cible (<see cref="JournalCombats.CombatEnCoursDe"/>), sinon son dernier combat avec
    /// elle fini depuis au plus <c>signalements_jeu.minutes_combat</c> ; il le note signalé
    /// (<see cref="MagasinCombats.Signaler"/>, gardé 30 jours au lieu de 15). Pas de combat commun : rangé « monde ».
    /// La phrase rendue (<c>message</c>) est aussi dite au joueur dans le chat du jeu (notice du serveur), puisque la
    /// fenêtre du jeu se ferme à l'envoi. Journal : « [Signalements] Bouton du jeu : n° N (lieu, combat C) ».
    /// </remarks>
    public static class SignalementsLanceur
    {
        public const string Version = "v1";
        public const string Route = Version + "/signalements";

        /// <summary>Le chemin complet sur le HAAPI (<c>/api/lanceur/v1/signalements</c>).</summary>
        public static string CheminHaapi => LauncherApi.Prefixe + Route;

        public static bool EstAMoi(string chemin) => chemin == Route || chemin.StartsWith(Route + "/", StringComparison.Ordinal);

        /// <summary>Le personnage d'un compte, tel que le serveur le voit.</summary>
        public sealed record PersonnageVu(long Id, string Nom, long Carte, string Langue);

        // ─── Points d'essai (les tests mettent les leurs) ───────────────────────────────────

        internal static Func<DateTime> Horloge = () => DateTime.UtcNow;
        internal static Func<string, long> CompteDeLaCleJeu = cle => ClientLaunchRegistry.ResolveToken(cle);
        internal static Func<long, PersonnageVu?> PersonnageDe = PersonnageEnJeu;
        internal static Func<long, long> CombatEnCoursDe = JournalCombats.CombatEnCoursDe;
        internal static Func<MagasinCombats?> Combats = () => JournalCombats.Magasin;
        internal static Action<long, string> Dire = DireEnJeu;
        internal static Func<long, long, string, long, string, string, long, long, string, ResultatSignalement> Deposer =
            (compte, perso, nom, cible, lieu, raison, carte, combat, langue) =>
                ServiceSignalements.DepuisLeMod(compte, perso, nom, cible, lieu, raison, carte, combat, langue);

        private static readonly Dictionary<long, List<DateTime>> Essais = new();

        internal static void Oublier() { lock (Essais) Essais.Clear(); }

        // ─── La route ───────────────────────────────────────────────────────────────────────

        /// <summary>Appelé par <see cref="LauncherApi"/> pour <c>v1/signalements</c>, avant la vérification du jeton du launcher.</summary>
        public static ControlApi.Respuesta Responder(string chemin, string metodo, string cuerpo, string ip)
        {
            string langue = "fr";
            try
            {
                if (chemin.TrimEnd('/') != Route) return Erreur(404, "route", langue, TextesSignalementsJeu.Route);
                if (!metodo.Equals("POST", StringComparison.OrdinalIgnoreCase)) return Erreur(405, "methode", langue, TextesSignalementsJeu.Methode);

                JsonElement corps;
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrEmpty(cuerpo) ? "{}" : cuerpo);
                    corps = doc.RootElement.Clone();
                }
                catch (JsonException) { return Erreur(400, "json", langue, TextesSignalementsJeu.Json); }
                if (corps.ValueKind != JsonValueKind.Object) return Erreur(400, "json", langue, TextesSignalementsJeu.Json);
                if (Texte(corps, "langue") is { Length: > 0 and <= 5 } l) langue = l.ToLowerInvariant();

                if (!OuiNon(ReglagesSignalementsJeu.Actif, true)) return Erreur(403, "coupe", langue, TextesSignalementsJeu.Coupe);

                string cle = Texte(corps, "cleJeu").Trim();
                long compte = cle.Length == 0 ? 0 : SansErreur(() => CompteDeLaCleJeu(cle));
                if (compte <= 0) return Erreur(401, "session", langue, TextesSignalementsJeu.Session);

                var perso = SansErreur(() => PersonnageDe(compte));
                if (perso == null || perso.Id <= 0) return Erreur(409, "personnage", langue, TextesSignalementsJeu.Personnage);
                if (perso.Langue is { Length: > 0 } lp && Texte(corps, "langue").Length == 0) langue = lp;

                // Une petite garde contre un mod qui boucle : les refus de ServiceSignalements ne comptent pas dans sa limite.
                int max = (int)Math.Max(1, Entier(ReglagesSignalementsJeu.EssaisParHeure, ReglagesSignalementsJeu.EssaisParHeureDefaut));
                DateTime maintenant = Horloge();
                lock (Essais)
                {
                    if (!Essais.TryGetValue(compte, out var faits)) Essais[compte] = faits = new List<DateTime>();
                    faits.RemoveAll(t => t <= maintenant.AddHours(-1));
                    if (faits.Count >= max) return Erreur(429, "essais", langue, TextesSignalementsJeu.Essais, max);
                    faits.Add(maintenant);
                }

                long cible = Nombre(corps, "cible");
                string lieu = Texte(corps, "lieu").Trim().ToLowerInvariant();
                string raison = Texte(corps, "raison");
                long combat = 0;
                if (lieu == LieuSignalement.Combat)
                {
                    combat = CombatCommun(perso.Id, cible, maintenant);
                    if (combat <= 0) lieu = LieuSignalement.Monde; // aucun combat avec lui : rangé « dans le monde »
                }

                var r = Deposer(compte, perso.Id, perso.Nom, cible, lieu, raison, perso.Carte, combat, langue);
                if (r.Ok && combat > 0)
                {
                    try { Combats()?.Signaler(combat, maintenant); }
                    catch (Exception ex) { Console.WriteLine($"[Signalements] Combat {combat} non marqué signalé : {ex.GetType().Name}"); }
                }
                if (r.Ok)
                    Console.WriteLine($"[Signalements] Bouton du jeu : n° {r.Id} ({lieu}{(combat > 0 ? $", combat {combat}" : "")}, compte {compte}).");

                if (OuiNon(ReglagesSignalementsJeu.DireEnJeu, true) && !string.IsNullOrEmpty(r.Message))
                {
                    try { Dire(perso.Id, r.Message); }
                    catch (Exception ex) { Console.WriteLine($"[Signalements] Réponse non dite en jeu : {ex.GetType().Name}"); }
                }

                return new(r.Ok ? 200 : CodeDuMotif(r.Motif), JsonSerializer.Serialize(new
                {
                    bien = r.Ok,
                    code = r.Ok ? "" : r.Motif,
                    message = r.Message,
                    id = r.Id,
                    restants = r.Restants,
                    messagesJoints = r.Messages,
                    lieu,
                    combat,
                }));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Signalements] Bouton du jeu : {ex.GetType().Name} : {ex.GetType().Name}");
                return Erreur(500, "erreur", langue, TextesSignalementsJeu.Erreur);
            }
        }

        /// <summary>
        /// Le combat où ce personnage a croisé la cible : celui en cours s'il y est avec elle, sinon le dernier fini depuis au
        /// plus <c>signalements_jeu.minutes_combat</c> minutes avec les deux. 0 sinon.
        /// </summary>
        internal static long CombatCommun(long personnage, long cible, DateTime maintenant)
        {
            if (cible <= 0) return 0;
            var magasin = SansErreur(() => Combats());
            long enCours = SansErreur(() => CombatEnCoursDe(personnage));
            if (enCours > 0 && (magasin == null || Contient(SansErreur(() => magasin.Lire(enCours))?.Personnages, cible))) return enCours;
            if (magasin == null) return 0;

            int minutes = (int)Math.Max(1, Entier(ReglagesSignalementsJeu.MinutesCombat, ReglagesSignalementsJeu.MinutesCombatDefaut));
            int combien = (int)Math.Max(1, Entier(ReglagesSignalementsJeu.CombatsRegardes, ReglagesSignalementsJeu.CombatsRegardesDefaut));
            var derniers = SansErreur(() => magasin.Derniers(personnage, combien)) ?? new List<ResumeCombat>();
            var trouve = derniers.FirstOrDefault(c => Contient(c.Personnages, cible)
                                                      && (c.Fin ?? c.Debut) >= maintenant.AddMinutes(-minutes));
            return trouve?.Id ?? 0;
        }

        private static bool Contient(string? personnages, long id)
            => !string.IsNullOrWhiteSpace(personnages)
               && personnages.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(id.ToString(CultureInfo.InvariantCulture));

        private static int CodeDuMotif(string motif) => motif switch
        {
            "limite" => 429,
            "deja" => 409,
            "joueur" or "soi" => 404,
            "signalements" or "session" => 503,
            _ => 400, // lieu, raison
        };

        // ─── Ce que le serveur sait ─────────────────────────────────────────────────────────

        private static PersonnageVu? PersonnageEnJeu(long compte)
        {
            var s = SessionRegistry.InWorld().FirstOrDefault(x => x.AccountId == compte && x.HasCharacter);
            return s == null ? null : new PersonnageVu(s.CharacterId, s.State.CharacterName ?? "", s.MapId, s.State.Language ?? "");
        }

        private static void DireEnJeu(long personnage, string ligne)
        {
            if (SessionRegistry.FindByCharacter(personnage) is not { } session) return;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await session.SendAsync(ConnectionProtocol.Push(Astresang.Protocol.Op.Lqn, ConnectionProtocol.BuildNotice(ligne)));
                }
                catch (Exception ex) { Console.WriteLine($"[Signalements] Message au joueur non parti : {ex.GetType().Name}"); }
            });
        }

        // ─── Petits outils ──────────────────────────────────────────────────────────────────

        private static T? SansErreur<T>(Func<T> f)
        {
            try { return f(); }
            catch (Exception) { return default; }
        }

        private static long Entier(string cle, long defaut)
        {
            try { return ReglagesServeur.Entier(cle); }
            catch (Exception) { return defaut; }
        }

        private static bool OuiNon(string cle, bool defaut)
        {
            try { return ReglagesServeur.Booleen(cle); }
            catch (Exception) { return defaut; }
        }

        private static string Texte(JsonElement e, string champ)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static long Nombre(JsonElement e, string champ)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(champ, out var v)) return 0;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
            // Les numéros de personnage dépassent ce qu'un nombre JavaScript garde exactement : le mod peut l'écrire en texte.
            return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        private static ControlApi.Respuesta Erreur(int code, string motif, string langue, string cle, params object[] valeurs)
            => new(code, JsonSerializer.Serialize(new { bien = false, code = motif, message = TextesSignalementsJeu.Get(langue, cle, valeurs) }));
    }

    /// <summary>Les réglages des boutons « Signaler » du jeu (DL-05). Tous réglables dans le panel.</summary>
    internal sealed class ReglagesSignalementsJeu : IDeclareReglages
    {
        public const string Module = "Signalements du jeu";

        public const string Actif = "signalements_jeu.actif";
        public const string MinutesCombat = "signalements_jeu.minutes_combat";
        public const string CombatsRegardes = "signalements_jeu.combats_regardes";
        public const string EssaisParHeure = "signalements_jeu.essais_par_heure";
        public const string DireEnJeu = "signalements_jeu.dire_en_jeu";
        public const string CacherCategories = "signalements_jeu.cacher_categories";

        // Valeurs de repli (les mêmes que les défauts déclarés).
        public const long MinutesCombatDefaut = 30, CombatsRegardesDefaut = 10, EssaisParHeureDefaut = 20;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module,
                "Boutons « Signaler » du jeu (clic droit sur un joueur : chat, monde, fin de combat) : le signalement arrive au panel.", true);
            yield return Reglage.Nombre(MinutesCombat, Module,
                "Signaler depuis la fin de combat : combien de minutes après la fin le combat est encore retrouvé et joint.", MinutesCombatDefaut, 1, 1440);
            yield return Reglage.Nombre(CombatsRegardes, Module,
                "Signaler depuis la fin de combat : combien de derniers combats du joueur sont regardés pour trouver celui avec la cible.", CombatsRegardesDefaut, 1, 100);
            yield return Reglage.Nombre(EssaisParHeure, Module,
                "Combien d'envois (réussis ou refusés) un compte peut faire en une heure par les boutons du jeu (la limite de 3 par 24 h reste celle des signalements).", EssaisParHeureDefaut, 1, 500);
            yield return Reglage.OuiNon(DireEnJeu, Module,
                "Dire au joueur, dans le chat du jeu, ce que devient son signalement (numéro, ce qui lui reste, ou le refus).", true);
            yield return Reglage.OuiNon(CacherCategories, Module,
                "Cacher les catégories de la fenêtre « Signaler » du jeu (l'endroit du clic classe le signalement) : il ne reste que la description.", true);
        }
    }

    /// <summary>
    /// Publie au mod du jeu, par le canal (sujet <c>signaler-joueur</c>), ce dont les boutons ont besoin : interrupteur,
    /// route, catégories cachées. Rien de privé.
    /// </summary>
    internal sealed class ModuleSignalementsJeu : IFournitModules
    {
        public const string Sujet = "signaler-joueur";

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("SignalementsJeu", "Boutons « Signaler » du jeu : réglages publiés au mod (DL-05)", Demarrer);
        }

        private static void Demarrer()
        {
            try { CanalMod.Publier(Sujet, PourLeMod); }
            catch (Exception ex) { Console.WriteLine($"[Signalements] Canal du mod : {ex.GetType().Name}"); }
        }

        internal static object PourLeMod()
        {
            static bool B(string cle, bool d) { try { return ReglagesServeur.Booleen(cle); } catch (Exception) { return d; } }
            return new
            {
                actif = B(ReglagesSignalementsJeu.Actif, true),
                route = SignalementsLanceur.CheminHaapi,
                cacherCategories = B(ReglagesSignalementsJeu.CacherCategories, true),
            };
        }
    }

    /// <summary>Les phrases propres à la route (fr/es/en) : <c>datos\textes_signalements_jeu.json</c>, repli ici.
    /// Les phrases d'un signalement accepté ou refusé sont celles de <c>textes_signalements.json</c> (DP-44).</summary>
    public static class TextesSignalementsJeu
    {
        public const string Fichier = "textes_signalements_jeu.json";

        public const string Route = "signaler_jeu.route";
        public const string Methode = "signaler_jeu.methode";
        public const string Json = "signaler_jeu.json";
        public const string Coupe = "signaler_jeu.coupe";
        public const string Session = "signaler_jeu.session";
        public const string Personnage = "signaler_jeu.personnage";
        public const string Essais = "signaler_jeu.essais";
        public const string Erreur = "signaler_jeu.erreur";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            [Route] = ("Cette route n'existe pas.", "Esta ruta no existe.", "This route does not exist."),
            [Methode] = ("Cette route se demande en POST.", "Esta ruta se pide por POST.", "This route only accepts POST."),
            [Json] = ("Signalement illisible.", "Denuncia ilegible.", "Unreadable report."),
            [Coupe] = ("Les signalements depuis le jeu sont fermés pour le moment : utilisez .signaler ou le site.",
                       "Las denuncias desde el juego están cerradas por ahora: usa .signaler o la web.",
                       "In-game reports are closed for now: use .signaler or the website."),
            [Session] = ("Le serveur ne reconnaît pas ce jeu : relancez-le depuis le launcher.",
                         "El servidor no reconoce este juego: vuelve a abrirlo desde el launcher.",
                         "The server does not recognise this game: restart it from the launcher."),
            [Personnage] = ("Entrez en jeu avec un personnage pour signaler un joueur.",
                            "Entra en el juego con un personaje para denunciar a un jugador.",
                            "Enter the game with a character to report a player."),
            [Essais] = ("Trop d'envois cette heure-ci ({0}) : réessayez plus tard.",
                        "Demasiados envíos en esta hora ({0}): vuelve a intentarlo más tarde.",
                        "Too many attempts this hour ({0}): please try again later."),
            [Erreur] = ("Le signalement n'a pas pu être enregistré : réessayez dans un moment.",
                        "No se ha podido registrar la denuncia: inténtalo dentro de un rato.",
                        "The report could not be saved: please try again shortly."),
        };

        private static readonly object Verrou = new();
        private static Dictionary<string, Dictionary<string, string>>? _lus;
        private static string? _chemin;
        private static DateTime _date;

        internal static string? CheminForce { get; set; }
        internal static IEnumerable<string> Cles => Repli.Keys;

        public static string Get(string? langue, string cle, params object[] valeurs)
        {
            string l = string.IsNullOrWhiteSpace(langue) ? "fr" : langue.Trim().ToLowerInvariant();
            string? modele = DuFichier(l, cle) ?? DuFichier("fr", cle);
            if (modele == null)
            {
                if (!Repli.TryGetValue(cle, out var t)) return cle;
                modele = l switch { "es" => t.Es, "en" => t.En, _ => t.Fr };
            }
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
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin, Encoding.UTF8));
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
            catch (Exception) { return null; }
        }
    }
}

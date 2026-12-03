using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Network
{
    /// <summary>
    /// « Signaler un bug » depuis le jeu (étape DL-04, S8.16, S2.4, cahier 11.8) : la touche du mod
    /// (<c>AstresangFix\Astresang\SignalerBug\</c>) envoie capture, carte, versions et les 300 dernières lignes de son
    /// journal (déjà nettoyées) sur <c>POST /api/lanceur/v1/bugs/brouillon</c> ; le serveur y ajoute <b>le compte,
    /// le personnage, sa carte et le pseudo</b> (le client ne les dit pas, ou pas sûrement), et relaie au panel
    /// (<c>POST /api/bugs/brouillon</c>, DP-16, <c>Astresang-Web\docs\api-bugs.md</c>) avec la clé de service, qui ne
    /// quitte jamais le serveur. Le mod reçoit <c>{ bien, id, adresse, expireLe }</c> et ouvre <c>adresse</c> : le
    /// formulaire du site, prérempli, <b>dont l'adresse ne porte que la clé du brouillon</b> (vérifié ici).
    /// </summary>
    /// <remarks>
    /// Qui signale : la <b>clé du jeu</b> (<c>cleJeu</c>, le jeton de jeu que le launcher donne au jeu par le Zaap, le
    /// même que la forge lisible) pour <c>source = jeu</c> ; ou le <b>jeton du launcher</b> sur ce PC (<c>jeton</c>,
    /// <c>appareil</c>) pour <c>source = launcher</c> (« le jeu ne se lance pas », DL-15). Sans l'un ni l'autre : 401.
    /// Limites : <c>bugs_jeu.par_heure</c> par compte ; corps jusqu'à <c>bugs_jeu.corps_max_ko</c> (le HAAPI garde
    /// 64 Ko pour toutes les autres routes) ; capture au plus <c>bugs_jeu.capture_max_ko</c> (au-delà : envoyée sans) ;
    /// journal : les <c>bugs_jeu.lignes_journal</c> dernières lignes.
    /// Le mod lit ses réglages (touche, lignes, taille de capture) sur le canal du mod, sujet <c>signaler-bug</c>.
    /// Journal du serveur : « [Bugs] Brouillon n° N relayé au panel (compte C, personnage P) » ; jamais l'adresse.
    /// </remarks>
    public static class BugsLanceur
    {
        public const string Version = "v1";
        public const string Prefixe = Version + "/bugs/";
        public const string Route = Prefixe + "brouillon";

        /// <summary>Le chemin complet sur le HAAPI (<c>/api/lanceur/v1/bugs/brouillon</c>).</summary>
        public static string CheminHaapi => LauncherApi.Prefixe + Route;

        public static bool EstAMoi(string chemin) => chemin.StartsWith(Prefixe, StringComparison.Ordinal);

        /// <summary>Le HAAPI lit un corps plus grand pour cette seule route (la capture).</summary>
        public static bool EstLaRouteHaapi(string? chemin) => string.Equals((chemin ?? "").TrimEnd('/'), CheminHaapi, StringComparison.Ordinal);

        /// <summary>Le plus grand corps accepté sur cette route, en octets.</summary>
        public static int TopeCorps()
            => (int)Math.Clamp(Entier(ReglagesBugsJeu.CorpsMaxKo, ReglagesBugsJeu.CorpsMaxKoDefaut) * 1024, 64 * 1024, 64L * 1024 * 1024);

        // ─── Points d'essai (les tests mettent les leurs) ───────────────────────────────────

        internal static IRelaisPanel Panel = new RelaisPanelHttp(
            secondes: () => (int)Entier(ReglagesBugsJeu.SecondesPanel, ReglagesBugsJeu.SecondesPanelDefaut));
        internal static Func<DateTime> Horloge = () => DateTime.UtcNow;
        internal static Func<long, PersonnageVu?> PersonnageDe = PersonnageEnJeu;
        internal static Func<long, string> PseudoDe = PseudoDuCompte;
        internal static Func<string, long> CompteDeLaCleJeu = cle => ClientLaunchRegistry.ResolveToken(cle);

        /// <summary>Le personnage d'un compte, tel que le serveur le voit (jamais ce que dit le client).</summary>
        public sealed record PersonnageVu(long Id, string Nom, long Carte);

        private static readonly Dictionary<long, List<DateTime>> Envois = new();

        internal static void Oublier() { lock (Envois) Envois.Clear(); }

        // ─── La route ───────────────────────────────────────────────────────────────────────

        /// <summary>Appelé par <see cref="LauncherApi"/> pour <c>v1/bugs/…</c>, avant la vérification du jeton du launcher.</summary>
        public static ControlApi.Respuesta Responder(string chemin, string metodo, string cuerpo, string ip)
        {
            string langue = "fr";
            try
            {
                if (chemin.TrimEnd('/') != Route) return Erreur(404, "route", langue, TextesBugsJeu.Route);
                if (!metodo.Equals("POST", StringComparison.OrdinalIgnoreCase)) return Erreur(405, "methode", langue, TextesBugsJeu.Methode);

                JsonElement corps;
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrEmpty(cuerpo) ? "{}" : cuerpo);
                    corps = doc.RootElement.Clone();
                }
                catch (JsonException) { return Erreur(400, "json", langue, TextesBugsJeu.Json); }
                if (corps.ValueKind != JsonValueKind.Object) return Erreur(400, "json", langue, TextesBugsJeu.Json);
                if (Texte(corps, "langue") is { Length: > 0 and <= 5 } l) langue = l.ToLowerInvariant();

                if (!OuiNon(ReglagesBugsJeu.Actif, true)) return Erreur(403, "coupe", langue, TextesBugsJeu.Coupe);

                var (compte, source) = QuiSignale(corps);
                if (compte <= 0) return Erreur(401, "session", langue, TextesBugsJeu.Session);

                DateTime maintenant = Horloge();
                if (!Reserver(compte, maintenant, out int max)) return Erreur(429, "limite", langue, TextesBugsJeu.Limite, max);

                PersonnageVu? perso = source == SourceJeu ? SansErreur(() => PersonnageDe(compte)) : null;
                string pseudo = SansErreur(() => PseudoDe(compte)) ?? "";
                string envoi = Preparer(compte, source, corps, perso, pseudo);

                ReponsePanel reponse;
                try { reponse = Panel.BrouillonAsync(envoi).GetAwaiter().GetResult(); }
                catch (Exception ex) { Console.WriteLine($"[Bugs] Panel injoignable : {ex.GetType().Name}"); reponse = new ReponsePanel(0, ""); }

                if (reponse.Code == 0 || reponse.Code >= 400)
                {
                    Annuler(compte, maintenant);
                    if (reponse.Code != 0) Console.WriteLine($"[Bugs] Le panel a refusé le brouillon ({reponse.Code}).");
                    return reponse.Code == 0
                        ? Erreur(503, "panel", langue, TextesBugsJeu.PanelAbsent)
                        : Erreur(502, "panel", langue, TextesBugsJeu.PanelRefus);
                }

                long id = ApiAdmin.Nombre(reponse.Json, "id");
                string cle = ApiAdmin.Texte(reponse.Json, "cle");
                string adresse = ApiAdmin.Texte(reponse.Json, "adresse");
                if (!AdresseSure(adresse, cle))
                {
                    // Une adresse qui porterait autre chose que la clé du brouillon (compte, texte…) ne part pas au jeu.
                    Console.WriteLine($"[Bugs] Brouillon n° {id} : adresse du formulaire refusée (elle ne doit porter que la clé).");
                    return Erreur(502, "adresse", langue, TextesBugsJeu.PanelRefus);
                }
                Console.WriteLine($"[Bugs] Brouillon n° {id} relayé au panel ({source}, compte {compte}" +
                                  (perso != null ? $", personnage {perso.Id}, carte {perso.Carte}" : "") + ").");
                return new(200, JsonSerializer.Serialize(new
                {
                    bien = true,
                    id,
                    adresse,
                    expireLe = ApiAdmin.Texte(reponse.Json, "expireLe"),
                    message = TextesBugsJeu.Get(langue, TextesBugsJeu.Ouvert),
                }));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Bugs] Signalement : {ex.GetType().Name}");
                return Erreur(500, "erreur", langue, TextesBugsJeu.PanelAbsent);
            }
        }

        public const string SourceJeu = "jeu";
        public const string SourceLauncher = "launcher";

        /// <summary>Le compte qui signale et d'où : la clé du jeu, sinon le jeton du launcher sur ce PC.</summary>
        internal static (long Compte, string Source) QuiSignale(JsonElement corps)
        {
            string cleJeu = Texte(corps, "cleJeu").Trim();
            if (cleJeu.Length > 0)
            {
                long c = SansErreur(() => CompteDeLaCleJeu(cleJeu));
                return (c, SourceJeu);
            }
            string jeton = Texte(corps, "jeton"), appareil = Texte(corps, "appareil");
            if (jeton.Length > 0 && ServiceComptes.Actuel is { } s && s.SessionLauncher(jeton, appareil) is { } session)
                return (session.Compte, SourceLauncher);
            return (0, SourceJeu);
        }

        /// <summary>
        /// Le corps envoyé au panel : ce que le serveur sait (compte, personnage, carte, pseudo, version du serveur)
        /// passe devant ce que dit le client ; du client, seulement les champs connus, bornés.
        /// </summary>
        internal static string Preparer(long compte, string source, JsonElement corps, PersonnageVu? perso, string pseudo)
        {
            long carte = perso is { Carte: > 0 } ? perso.Carte : Math.Max(0, Nombre(corps, "carte"));
            int lignes = (int)Math.Clamp(Entier(ReglagesBugsJeu.LignesJournal, ReglagesBugsJeu.LignesJournalDefaut), 1, 5000);
            string? capture = CaptureSure(Texte(corps, "capture"),
                Entier(ReglagesBugsJeu.CaptureMaxKo, ReglagesBugsJeu.CaptureMaxKoDefaut) * 1024);

            var contexte = new Dictionary<string, object?>
            {
                ["origine"] = source == SourceJeu ? "touche du jeu" : "launcher",
                ["carteDuClient"] = Nombre(corps, "carte") is > 0 and var cc ? cc : null,
                ["resolution"] = Court(Texte(corps, "resolution"), 20) is { Length: > 0 } r ? r : null,
                ["scene"] = Court(Texte(corps, "scene"), 60) is { Length: > 0 } sc ? sc : null,
                ["resume"] = Resume(corps),
                ["captureJointe"] = capture != null,
            };
            var envoi = new Dictionary<string, object?>
            {
                ["source"] = source,
                ["compte"] = compte,
                ["personnage"] = perso?.Id,
                ["nomPersonnage"] = perso?.Nom is { Length: > 0 } n ? n : null,
                ["carte"] = carte > 0 ? carte : null,
                ["pseudo"] = pseudo.Length > 0 ? pseudo : null,
                ["versionClient"] = Court(Texte(corps, "versionClient"), 40),
                ["versionMod"] = Court(Texte(corps, "versionMod"), 40),
                ["versionServeur"] = VersionServeur(),
                ["versionLauncher"] = Court(Texte(corps, "versionLauncher"), 40) is { Length: > 0 } vl ? vl : null,
                ["heureJeu"] = Court(Texte(corps, "heureJeu"), 40) is { Length: > 0 } h ? h : Horloge().ToString("O", CultureInfo.InvariantCulture),
                ["langue"] = Court(Texte(corps, "langue"), 5) is { Length: > 0 } la ? la : "fr",
                ["capture"] = capture,
                ["journal"] = DernieresLignes(Texte(corps, "journal"), lignes),
                ["contexte"] = contexte,
            };
            // Un champ inconnu reste absent (les valeurs nulles d'un dictionnaire ne sont pas sautées par le sérialiseur).
            foreach (string vide in envoi.Where(p => p.Value == null).Select(p => p.Key).ToList()) envoi.Remove(vide);
            foreach (string vide in contexte.Where(p => p.Value == null).Select(p => p.Key).ToList()) contexte.Remove(vide);
            return JsonSerializer.Serialize(envoi);
        }

        /// <summary>Du résumé du journal (format 2, D1a-37) : seulement les compteurs utiles au staff, jamais de texte libre.</summary>
        internal static Dictionary<string, object?>? Resume(JsonElement corps)
        {
            if (corps.ValueKind != JsonValueKind.Object || !corps.TryGetProperty("resume", out var r) || r.ValueKind != JsonValueKind.Object) return null;
            var garde = new Dictionary<string, object?>();
            foreach (string bloc in new[] { "reseau", "gels", "erreurs", "lancement" })
            {
                if (!r.TryGetProperty(bloc, out var o) || o.ValueKind != JsonValueKind.Object) continue;
                var nombres = new Dictionary<string, double>();
                foreach (var p in o.EnumerateObject().Take(40))
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Name.Length <= 40) nombres[p.Name] = p.Value.GetDouble();
                garde[bloc] = nombres;
            }
            if (r.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.Number) garde["format"] = f.GetInt32();
            if (r.TryGetProperty("duree_s", out var d) && d.ValueKind == JsonValueKind.Number) garde["dureeS"] = d.GetDouble();
            return garde.Count > 0 ? garde : null;
        }

        /// <summary>Les <paramref name="lignes"/> dernières lignes du journal (le mod en envoie déjà autant au plus).</summary>
        internal static string DernieresLignes(string journal, int lignes)
        {
            if (string.IsNullOrEmpty(journal)) return "";
            var toutes = journal.Replace("\r\n", "\n").Split('\n');
            int fin = toutes.Length;
            if (fin > 0 && toutes[fin - 1].Length == 0) fin--;
            int debut = Math.Max(0, fin - lignes);
            return string.Join("\n", toutes, debut, fin - debut);
        }

        /// <summary>Une capture PNG ou JPEG en base64 sans préfixe, pas plus grande que la limite ; sinon null.</summary>
        internal static string? CaptureSure(string base64, long maxOctets)
        {
            if (string.IsNullOrWhiteSpace(base64)) return null;
            if (base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int virgule = base64.IndexOf(',');
                if (virgule < 0) return null;
                base64 = base64.Substring(virgule + 1);
            }
            if ((long)base64.Length * 3 / 4 > maxOctets) return null;
            byte[] octets;
            try { octets = Convert.FromBase64String(base64); }
            catch (FormatException) { return null; }
            if (octets.LongLength > maxOctets || octets.Length < 8) return null;
            bool png = octets[0] == 0x89 && octets[1] == 0x50 && octets[2] == 0x4E && octets[3] == 0x47;
            bool jpeg = octets[0] == 0xFF && octets[1] == 0xD8;
            return png || jpeg ? base64 : null;
        }

        /// <summary>
        /// L'adresse du formulaire ne porte que la clé du brouillon (S8.16, api-bugs.md) : http(s), aucune requête ni
        /// ancre, et le chemin finit par <c>/bugs/brouillon/&lt;clé&gt;</c>.
        /// </summary>
        internal static bool AdresseSure(string adresse, string cle)
        {
            if (string.IsNullOrWhiteSpace(cle) || !Uri.TryCreate(adresse, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
            if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0) return false;
            string attendu = "/bugs/brouillon/" + Uri.EscapeDataString(cle);
            return uri.AbsolutePath.EndsWith(attendu, StringComparison.Ordinal);
        }

        // ─── Ce que le serveur sait ─────────────────────────────────────────────────────────

        private static PersonnageVu? PersonnageEnJeu(long compte)
        {
            var s = SessionRegistry.InWorld().FirstOrDefault(x => x.AccountId == compte && x.HasCharacter);
            return s == null ? null : new PersonnageVu(s.CharacterId, s.State.CharacterName ?? "", s.MapId);
        }

        private static string PseudoDuCompte(long compte)
        {
            if (ServiceComptes.Actuel is not { } s) return "";
            var profil = JsonSerializer.SerializeToElement(s.ProfilLauncher(compte));
            return profil.TryGetProperty("pseudo", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        }

        private static string VersionServeur()
            => VersionDuProjet.Actuelle();

        // ─── Petits outils ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Une place dans la limite du compte (<c>bugs_jeu.par_heure</c>), partagée par la touche du mod et la commande
        /// <c>.bug</c> (D1b-243). Faux quand le compte a déjà tout envoyé cette heure-ci.
        /// </summary>
        internal static bool Reserver(long compte, DateTime maintenant, out int max)
        {
            max = (int)Math.Max(1, Entier(ReglagesBugsJeu.ParHeure, ReglagesBugsJeu.ParHeureDefaut));
            lock (Envois)
            {
                if (!Envois.TryGetValue(compte, out var faits)) Envois[compte] = faits = new List<DateTime>();
                faits.RemoveAll(t => t <= maintenant.AddHours(-1));
                if (faits.Count >= max) return false;
                faits.Add(maintenant);
                return true;
            }
        }

        /// <summary>Rend la place prise par un envoi qui n'est pas arrivé au panel.</summary>
        internal static void Annuler(long compte, DateTime quand)
        {
            lock (Envois) if (Envois.TryGetValue(compte, out var faits)) faits.Remove(quand);
        }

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
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(champ, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

        private static string Court(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        private static ControlApi.Respuesta Erreur(int code, string motif, string langue, string cle, params object[] valeurs)
            => new(code, JsonSerializer.Serialize(new { code = motif, message = TextesBugsJeu.Get(langue, cle, valeurs) }));
    }

    /// <summary>Les réglages de « Signaler un bug » du jeu (DL-04). Tous réglables dans le panel.</summary>
    internal sealed class ReglagesBugsJeu : IDeclareReglages
    {
        public const string Module = "Bugs du jeu";

        public const string Actif = "bugs_jeu.actif";
        public const string Touche = "bugs_jeu.touche";
        public const string ParHeure = "bugs_jeu.par_heure";
        public const string LignesJournal = "bugs_jeu.lignes_journal";
        public const string CaptureMaxKo = "bugs_jeu.capture_max_ko";
        public const string CorpsMaxKo = "bugs_jeu.corps_max_ko";
        public const string SecondesPanel = "bugs_jeu.secondes_panel";
        public const string CapturesGardees = "bugs_jeu.captures_gardees";
        public const string SecondesCapture = "bugs_jeu.secondes_capture";
        public const string MessageConnexion = "bugs_jeu.message_connexion";

        // Valeurs de repli (les mêmes que les défauts déclarés).
        public const string ToucheDefaut = "Ctrl+F12";
        public const long ParHeureDefaut = 5, LignesJournalDefaut = 300, CaptureMaxKoDefaut = 8192, CorpsMaxKoDefaut = 12288,
                          SecondesPanelDefaut = 10, CapturesGardeesDefaut = 5, SecondesCaptureDefaut = 5;

        public IEnumerable<Reglage> Declarer()
        {
            yield return Reglage.OuiNon(Actif, Module,
                "« Signaler un bug » depuis le jeu : la touche du mod envoie un brouillon au panel.", true);
            yield return Reglage.Texte(Touche, Module,
                "La touche « Signaler un bug » du jeu (ex. Ctrl+F12, Alt+F11, F10). Lue par le mod au lancement du jeu.", ToucheDefaut);
            yield return Reglage.Nombre(ParHeure, Module,
                "Combien de signalements un même compte peut envoyer depuis le jeu en une heure.", ParHeureDefaut, 1, 100);
            yield return Reglage.Nombre(LignesJournal, Module,
                "Combien de dernières lignes du journal du jeu partent avec un signalement.", LignesJournalDefaut, 10, 5000);
            yield return Reglage.Nombre(CaptureMaxKo, Module,
                "Taille maximale de la capture d'écran jointe, en Ko (au-delà, le signalement part sans elle).", CaptureMaxKoDefaut, 64, 65536);
            yield return Reglage.Nombre(CorpsMaxKo, Module,
                "Taille maximale d'un signalement reçu du jeu, en Ko (capture comprise ; les autres routes du HAAPI restent à 64 Ko).", CorpsMaxKoDefaut, 64, 65536);
            yield return Reglage.Nombre(SecondesPanel, Module,
                "Combien de secondes le serveur attend le panel quand il lui relaie un signalement du jeu.", SecondesPanelDefaut, 1, 120);
            yield return Reglage.Nombre(CapturesGardees, Module,
                "Combien de captures de signalement le jeu garde sur le PC du joueur (les plus anciennes sont effacées par le jeu).", CapturesGardeesDefaut, 1, 50);
            yield return Reglage.Nombre(SecondesCapture, Module,
                "Combien de secondes le jeu attend que la capture d'écran soit écrite avant d'envoyer sans elle.", SecondesCaptureDefaut, 1, 60);
            yield return Reglage.OuiNon(MessageConnexion, Module,
                "À l'entrée en jeu, rappeler comment signaler un bug (.bug ou la touche) ; phrase « bugs.connexion » de datos\\textes_bugs_jeu.json (D1b-243).", true);
        }
    }

    /// <summary>
    /// Publie au mod du jeu, par le canal (sujet <c>signaler-bug</c>), ce dont la touche a besoin : interrupteur, touche,
    /// nombre de lignes, taille de capture, route. Rien de privé (pas de compte).
    /// </summary>
    internal sealed class ModuleBugsJeu : IFournitModules
    {
        public const string Sujet = "signaler-bug";

        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("BugsJeu", "« Signaler un bug » depuis le jeu : réglages publiés au mod (DL-04)", Demarrer);
        }

        private static void Demarrer()
        {
            try { CanalMod.Publier(Sujet, PourLeMod); }
            catch (Exception ex) { Console.WriteLine($"[Bugs] Canal du mod : {ex.GetType().Name}"); }
        }

        internal static object PourLeMod()
        {
            static long E(string cle, long d) { try { return ReglagesServeur.Entier(cle); } catch (Exception) { return d; } }
            bool actif; try { actif = ReglagesServeur.Booleen(ReglagesBugsJeu.Actif); } catch (Exception) { actif = true; }
            string touche; try { touche = ReglagesServeur.Valeur(ReglagesBugsJeu.Touche); } catch (Exception) { touche = ReglagesBugsJeu.ToucheDefaut; }
            return new
            {
                actif,
                touche = string.IsNullOrWhiteSpace(touche) ? ReglagesBugsJeu.ToucheDefaut : touche.Trim(),
                route = BugsLanceur.CheminHaapi,
                lignesJournal = E(ReglagesBugsJeu.LignesJournal, ReglagesBugsJeu.LignesJournalDefaut),
                captureMaxOctets = E(ReglagesBugsJeu.CaptureMaxKo, ReglagesBugsJeu.CaptureMaxKoDefaut) * 1024,
                capturesGardees = E(ReglagesBugsJeu.CapturesGardees, ReglagesBugsJeu.CapturesGardeesDefaut),
                secondesCapture = E(ReglagesBugsJeu.SecondesCapture, ReglagesBugsJeu.SecondesCaptureDefaut),
            };
        }
    }

    /// <summary>Les phrases de la route (fr/es/en) : <c>datos\textes_bugs_jeu.json</c>, repli ici. Le motif reste stable.</summary>
    public static class TextesBugsJeu
    {
        public const string Fichier = "textes_bugs_jeu.json";

        public const string Route = "bugs.route";
        public const string Methode = "bugs.methode";
        public const string Json = "bugs.json";
        public const string Coupe = "bugs.coupe";
        public const string Session = "bugs.session";
        public const string Limite = "bugs.limite";
        public const string PanelAbsent = "bugs.panel_absent";
        public const string PanelRefus = "bugs.panel_refus";
        public const string Ouvert = "bugs.ouvert";
        // D1b-243 : la commande .bug et le rappel à l'entrée en jeu.
        public const string CommandeAide = "bugs.commande_aide";
        /// <summary>{0} : la touche du mod.</summary>
        public const string CommandeUsage = "bugs.commande_usage";
        /// <summary>{0} : le numéro du bug au panel.</summary>
        public const string CommandeMerci = "bugs.commande_merci";
        /// <summary>{0} : carte, {1} : coordonnées, {2} : case, {3} : combat (ou « - »), {4} : heure UTC.</summary>
        public const string CommandeLieu = "bugs.commande_lieu";
        /// <summary>{0} : heure UTC.</summary>
        public const string CommandeLieuInconnu = "bugs.commande_lieu_inconnu";
        public const string CommandeTitreVide = "bugs.commande_titre_vide";
        /// <summary>{0} : la touche du mod.</summary>
        public const string Connexion = "bugs.connexion";

        private static readonly Dictionary<string, (string Fr, string Es, string En)> Repli = new()
        {
            [Route] = ("Cette route n'existe pas.", "Esta ruta no existe.", "This route does not exist."),
            [Methode] = ("Cette route se demande en POST.", "Esta ruta se pide por POST.", "This route only accepts POST."),
            [Json] = ("Signalement illisible.", "Informe ilegible.", "Unreadable report."),
            [Coupe] = ("Le signalement depuis le jeu est fermé pour le moment : passez par le site.",
                       "Los informes desde el juego están cerrados por ahora: usa la web.",
                       "In-game reporting is closed for now: please use the website."),
            [Session] = ("Le serveur ne reconnaît pas ce jeu : relancez-le depuis le launcher.",
                         "El servidor no reconoce este juego: vuelve a abrirlo desde el launcher.",
                         "The server does not recognise this game: restart it from the launcher."),
            [Limite] = ("Vous avez déjà envoyé {0} signalements cette heure-ci : réessayez plus tard.",
                        "Ya has enviado {0} informes en esta hora: vuelve a intentarlo más tarde.",
                        "You have already sent {0} reports this hour: please try again later."),
            [PanelAbsent] = ("Le suivi des bugs ne répond pas : réessayez dans un moment.",
                             "El seguimiento de errores no responde: inténtalo dentro de un rato.",
                             "Bug tracking is not responding: please try again shortly."),
            [PanelRefus] = ("Le suivi des bugs a refusé le signalement.", "El seguimiento de errores ha rechazado el informe.",
                            "Bug tracking refused the report."),
            [Ouvert] = ("Le formulaire s'ouvre dans votre navigateur.", "El formulario se abre en tu navegador.",
                        "The form is opening in your browser."),
            [CommandeAide] = ("Signale un bug à l'équipe en une ligne : la carte, la case, le combat et l'heure partent avec (D1b-243).",
                "Informa de un error al equipo en una línea: el mapa, la casilla, el combate y la hora van con él.",
                "Report a bug to the team in one line: map, cell, fight and time are attached."),
            [CommandeUsage] = ("Pour signaler un bug : tapez .bug suivi de ce qui ne va pas (ex. .bug le PNJ ne répond pas), ou appuyez sur {0} pour l'envoyer avec une capture d'écran.",
                "Para informar de un error: escribe .bug seguido de lo que falla (ej. .bug el PNJ no responde), o pulsa {0} para enviarlo con una captura.",
                "To report a bug: type .bug followed by what is wrong (e.g. .bug the NPC does not answer), or press {0} to send it with a screenshot."),
            [CommandeMerci] = ("Merci ! Votre bug n° {0} est arrivé à l'équipe, avec la carte, la case et l'heure.",
                "¡Gracias! Tu error n.º {0} ha llegado al equipo, con el mapa, la casilla y la hora.",
                "Thank you! Your bug #{0} has reached the team, with the map, cell and time."),
            [CommandeLieu] = ("Envoyé par .bug : carte {0} {1}, case {2}, combat {3}, heure {4} (UTC).",
                "Enviado con .bug: mapa {0} {1}, casilla {2}, combate {3}, hora {4} (UTC).",
                "Sent with .bug: map {0} {1}, cell {2}, fight {3}, time {4} (UTC)."),
            [CommandeLieuInconnu] = ("Envoyé par .bug, heure {0} (UTC) ; carte inconnue.",
                "Enviado con .bug, hora {0} (UTC); mapa desconocido.",
                "Sent with .bug, time {0} (UTC); map unknown."),
            [CommandeTitreVide] = ("Bug signalé en jeu",
                "Error informado en el juego",
                "Bug reported in game"),
            [Connexion] = ("Un bug ? Tapez .bug suivi de ce qui ne va pas, ou appuyez sur {0} : l'équipe le reçoit avec votre carte et l'heure.",
                "¿Un error? Escribe .bug seguido de lo que falla, o pulsa {0}: el equipo lo recibe con tu mapa y la hora.",
                "A bug? Type .bug followed by what is wrong, or press {0}: the team gets it with your map and the time."),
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
                    // « _note » et toute valeur qui n'est pas un objet de phrases sont ignorées.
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

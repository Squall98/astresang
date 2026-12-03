using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.SignalementsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// La porte du bot Discord (étape DP-24) : sa clé à part (DP-24-01), le /bug relayé au panel en brouillon avec le lien
    /// du fil du forum (DP-24-02), les signalements venus de Discord, vus par la route du panel (DP-24-03), et le lien
    /// facultatif Discord ↔ compte qui les rend possibles. Aucun envoi réel : faux panel sur 127.0.0.1.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class DiscordTests : IDisposable
    {
        private const string CleBot = "cle-du-bot-pour-les-tests";
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const string Membre1 = "123456789012345678";
        private const string Membre2 = "223456789012345678";
        private const long Auteur = 10, PersoAuteur = 1000, Cible = 20, PersoCible = 2000;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "discord-" + Guid.NewGuid().ToString("N"));
        private readonly string _conexion;
        private readonly MagasinLiensDiscord _liens;
        private readonly MagasinSignalements _signalements;
        private readonly MagasinChat _chat;
        private readonly MagasinJournalStaff _staff;
        private readonly FauxPanel _panel = new();
        private readonly List<string> _alertes = new();
        private DateTime _maintenant = new(2026, 11, 19, 14, 0, 0, DateTimeKind.Utc);

        private static readonly Dictionary<string, PersonnageSignale> Persos = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Zorko"] = new(PersoAuteur, Auteur, "Zorko"),
            ["Brutus"] = new(PersoCible, Cible, "Brutus"),
        };

        public DiscordTests()
        {
            Directory.CreateDirectory(_dossier);
            _conexion = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(_conexion))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');";
                t.ExecuteNonQuery();
            }
            Restrictions.Actuel = new Restrictions(_conexion, () => _maintenant);
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            _chat = new MagasinChat(Path.Combine(_dossier, "chat.db"), direct: true);
            ServiceChat.Brancher(_chat, null);
            ServiceSanctions.PourLesTests(new MagasinSanctions(_conexion), () => _maintenant, p => p / 100, (_, _) => { }, (_, _) => { });
            _signalements = new MagasinSignalements(_conexion);
            ServiceSignalements.PourLesTests(_signalements, () => _maintenant,
                nom => Persos.TryGetValue(nom, out var p) ? p : null,
                id => Persos.Values.FirstOrDefault(p => p.Personnage == id),
                compte => Persos.Values.Where(p => p.Compte == compte).Select(p => p.Personnage).ToHashSet(),
                (texte, _, _) => { lock (_alertes) _alertes.Add(texte); });
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
            _liens = new MagasinLiensDiscord(_conexion, () => _maintenant);
        }

        public void Dispose()
        {
            ServiceSignalements.PourLesTests(null);
            ServiceSanctions.PourLesTests(null);
            ServiceChat.Brancher(null, null);
            Restrictions.Actuel = null;
            RoutesLienSite.MagasinForce = null;
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            _chat.Dispose();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private PorteBot Porte(IRelaisPanel? panel = null) => new(() => CleBot, panel ?? _panel, () => _liens, () => _maintenant);

        private static DemandeBot Post(string route, object corps, string? cle = CleBot)
            => new("POST", PorteBot.Prefixe + route, cle, JsonSerializer.Serialize(corps));

        private static object Bug(string discord = Membre1, string titre = "Le PNJ de la banque ne répond plus")
            => new { discordId = discord, pseudoDiscord = "Joueur#1", titre, description = "Je clique, rien ne se passe.\nDepuis ce matin.",
                     categorie = "PNJ et quêtes", fil = "https://discord.com/channels/1/2/3" };

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        // ─── DP-24-01 : la clé du bot ───────────────────────────────────────────────────────

        [Fact]
        public async Task La_porte_refuse_sans_la_cle_du_bot_meme_avec_celle_du_panel()
        {
            var porte = Porte();
            Assert.Equal(401, (await porte.RepondreAsync(new DemandeBot("GET", "/bot/v1/etat", null, ""))).Code);
            Assert.Equal(401, (await porte.RepondreAsync(new DemandeBot("GET", "/bot/v1/etat", CleApi, ""))).Code);
            Assert.Equal(401, (await porte.RepondreAsync(new DemandeBot("GET", "/admin/v1/signalements", CleApi, ""))).Code);
            Assert.Equal(401, (await porte.RepondreAsync(Post("bug", Bug(), cle: "fausse"))).Code);
            Assert.Empty(_panel.Recus);

            var etat = await porte.RepondreAsync(new DemandeBot("GET", "/bot/v1/etat", CleBot, ""));
            Assert.Equal(200, etat.Code);
            Assert.True(Json(etat).GetProperty("signalements").GetBoolean());
            // La clé du bot n'ouvre que /bot/v1 : rien de l'API d'administration.
            Assert.Equal(404, (await porte.RepondreAsync(new DemandeBot("GET", "/admin/v1/signalements", CleBot, ""))).Code);
            Assert.Equal(405, (await porte.RepondreAsync(new DemandeBot("GET", "/bot/v1/bug", CleBot, ""))).Code);
        }

        [Fact]
        public void La_cle_du_bot_est_un_secret_a_part_et_le_relais_ne_part_que_vers_cette_machine()
        {
            Assert.NotEqual(Astresang.Server.Securite.Secrets.ApiAdmin, ReglagesDiscord.NomCle);
            Assert.Equal("bot-serveur", ReglagesDiscord.NomCle);
            Assert.NotNull(RelaisPanelHttp.Locale("http://127.0.0.1:8890/"));
            Assert.NotNull(RelaisPanelHttp.Locale("https://localhost:8890"));
            Assert.NotNull(RelaisPanelHttp.Locale("http://[::1]:8890/"));
            Assert.Null(RelaisPanelHttp.Locale("https://discord.com/api/webhooks/1/x"));
            Assert.Null(RelaisPanelHttp.Locale("http://192.168.1.10:8890/"));
            Assert.Null(RelaisPanelHttp.Locale("file:///C:/x"));
            Assert.Null(RelaisPanelHttp.Locale(""));
        }

        [Fact]
        public async Task Le_relais_presente_la_cle_du_panel_au_panel_et_jamais_ailleurs()
        {
            using var panel = new PanelHttp();
            var relais = new RelaisPanelHttp(() => panel.Adresse, () => CleApi, () => 5);
            var r = await relais.BrouillonAsync("{\"source\":\"jeu\"}");
            Assert.Equal(200, r.Code);
            Assert.Equal("/api/bugs/brouillon", panel.Chemin);
            Assert.Equal(CleApi, panel.Cle);
            Assert.Equal(7, ApiAdmin.Nombre(r.Json, "id"));

            var ailleurs = new RelaisPanelHttp(() => "http://192.0.2.1:8890/", () => CleApi, () => 1);
            Assert.Equal(0, (await ailleurs.BrouillonAsync("{}")).Code);
            var sansCle = new RelaisPanelHttp(() => panel.Adresse, () => null, () => 1);
            Assert.Equal(0, (await sansCle.BrouillonAsync("{}")).Code);
            Assert.Equal(1, panel.Appels);
        }

        // ─── DP-24-02 : /bug et forum miroir ────────────────────────────────────────────────

        [Fact]
        public async Task Un_bug_de_Discord_arrive_au_panel_declare_avec_son_origine_et_le_lien_du_fil()
        {
            var r = await Porte().RepondreAsync(Post("bug", Bug()));
            Assert.Equal(200, r.Code);
            var j = Json(r);
            Assert.Equal(7, j.GetProperty("id").GetInt64());
            Assert.Equal("", j.GetProperty("adresse").GetString());   // plus de brouillon à compléter (DP-48)
            Assert.False(j.GetProperty("brouillon").GetBoolean());
            Assert.False(j.GetProperty("lie").GetBoolean());

            Assert.Equal("declare", Assert.Single(_panel.Routes));
            var recu = JsonDocument.Parse(Assert.Single(_panel.Recus)).RootElement;
            Assert.Equal("discord", recu.GetProperty("source").GetString());
            Assert.Equal("Le PNJ de la banque ne répond plus", recu.GetProperty("titre").GetString());
            Assert.Equal("PNJ et quêtes", recu.GetProperty("categorie").GetString());
            Assert.Contains("Depuis ce matin.", recu.GetProperty("description").GetString());
            Assert.Equal(JsonValueKind.Null, recu.GetProperty("compte").ValueKind);
            Assert.Equal("Joueur#1", recu.GetProperty("pseudo").GetString());
            var contexte = recu.GetProperty("contexte");
            Assert.Equal("discord", contexte.GetProperty("origine").GetString());
            Assert.Equal(Membre1, contexte.GetProperty("discordId").GetString());
            Assert.Equal("https://discord.com/channels/1/2/3", contexte.GetProperty("fil").GetString());
            string journal = recu.GetProperty("journal").GetString()!;
            Assert.Contains("Le PNJ de la banque ne répond plus", journal);
            Assert.Contains("Depuis ce matin.", journal);
            Assert.Contains("https://discord.com/channels/1/2/3", journal);
        }

        [Fact]
        public async Task Un_bug_d_un_compte_lie_porte_son_compte_de_jeu()
        {
            Assert.True(_liens.Lier(Membre1, _liens.CreerCode(Auteur, 10)) == Auteur);
            var r = await Porte().RepondreAsync(Post("bug", Bug()));
            Assert.True(Json(r).GetProperty("lie").GetBoolean());
            Assert.Equal(Auteur, JsonDocument.Parse(_panel.Recus[0]).RootElement.GetProperty("compte").GetInt64());
        }

        [Fact]
        public async Task Bug_refuse_sans_titre_au_dela_de_la_limite_ou_panel_absent()
        {
            var porte = Porte();
            Assert.Equal(400, (await porte.RepondreAsync(Post("bug", new { discordId = Membre1, titre = " ", description = "x" }))).Code);
            Assert.Equal(400, (await porte.RepondreAsync(Post("bug", new { discordId = "pas-un-id", titre = "a", description = "b" }))).Code);

            for (int i = 0; i < 3; i++) Assert.Equal(200, (await porte.RepondreAsync(Post("bug", Bug()))).Code);
            var limite = await porte.RepondreAsync(Post("bug", Bug()));
            Assert.Equal(429, limite.Code);
            Assert.Contains("3", Json(limite).GetProperty("message").GetString());
            Assert.Equal(200, (await porte.RepondreAsync(Post("bug", Bug(Membre2)))).Code);
            _maintenant = _maintenant.AddMinutes(61);
            Assert.Equal(200, (await porte.RepondreAsync(Post("bug", Bug()))).Code);

            // Panel muet ou qui refuse : rien n'est compté contre le joueur.
            var muette = Porte(new FauxPanel { Code = 0 });
            for (int i = 0; i < 4; i++) Assert.Equal(503, (await muette.RepondreAsync(Post("bug", Bug()))).Code);
            var refus = Porte(new FauxPanel { Code = 400 });
            Assert.Equal(502, (await refus.RepondreAsync(Post("bug", Bug()))).Code);
        }

        // ─── DP-24-03 : signalements venus de Discord ───────────────────────────────────────

        [Fact]
        public async Task Sans_lien_pas_de_signalement_depuis_Discord()
        {
            var r = await Porte().RepondreAsync(Post("signalement", new { discordId = Membre1, cible = "Brutus", raison = "Insultes" }));
            Assert.Equal(403, r.Code);
            Assert.Equal("lien", Json(r).GetProperty("code").GetString());
            Assert.Equal(0, _signalements.Compter());
        }

        [Fact]
        public async Task Un_signalement_de_Discord_est_recu_et_vu_par_la_route_du_panel()
        {
            var porte = Porte();
            string code = _liens.CreerCode(Auteur, 10);
            var lien = await porte.RepondreAsync(Post("lien", new { discordId = Membre1, code = code.ToLowerInvariant() }));
            Assert.Equal(200, lien.Code);

            var r = await porte.RepondreAsync(Post("signalement", new
            {
                discordId = Membre1, pseudoDiscord = "Zorko#7", cible = "Brutus", raison = "Il insulte tout le monde",
                extrait = "t'es nul, quitte le serveur", lienMessage = "https://discord.com/channels/1/2/99",
            }));
            Assert.Equal(200, r.Code);
            long id = Json(r).GetProperty("id").GetInt64();
            Assert.Contains("Brutus", Json(r).GetProperty("message").GetString());

            var s = _signalements.Lire(id)!;
            Assert.Equal(SourceSignalement.Discord, s.Source);
            Assert.Equal(LieuSignalement.Autre, s.Lieu);
            Assert.Equal(Auteur, s.CompteAuteur);
            Assert.Equal(Cible, s.CompteCible);
            Assert.Contains("t'es nul, quitte le serveur", s.Raison);
            Assert.Contains("https://discord.com/channels/1/2/99", s.Raison);
            Assert.Contains(_alertes, a => a.Contains("Discord") && a.Contains("Brutus"));

            // Ce que lit le panel : la même route que pour le jeu et le site.
            var liste = await new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin("GET", "/admin/v1/signalements", "etat=nouveau", CleApi, "jeton-modo", ""));
            Assert.Equal(200, liste.Code);
            var vu = JsonDocument.Parse(liste.Json).RootElement.GetProperty("signalements")[0];
            Assert.Equal("discord", vu.GetProperty("source").GetString());
            Assert.Equal("Brutus", vu.GetProperty("cible").GetProperty("nom").GetString());

            // Mêmes règles que le jeu : pas deux fois le même tant que ce n'est pas jugé, pas soi-même.
            Assert.Equal(409, (await porte.RepondreAsync(Post("signalement", new { discordId = Membre1, cible = "Brutus", raison = "Encore" }))).Code);
            Assert.Equal(400, (await porte.RepondreAsync(Post("signalement", new { discordId = Membre1, cible = "Zorko", raison = "Moi-même" }))).Code);
            Assert.Equal(404, (await porte.RepondreAsync(Post("signalement", new { discordId = Membre1, cible = "Personne", raison = "Inconnu" }))).Code);
        }

        [Fact]
        public async Task Le_code_de_liaison_ne_sert_qu_une_fois_et_perime()
        {
            var porte = Porte();
            string code = _liens.CreerCode(Auteur, 10);
            Assert.Equal(MagasinLiensDiscord.LongueurCode, code.Length);
            Assert.Equal(400, (await porte.RepondreAsync(Post("lien", new { discordId = Membre1, code = "FAUXCODE" }))).Code);
            Assert.Equal(200, (await porte.RepondreAsync(Post("lien", new { discordId = Membre1, code }))).Code);
            Assert.Equal(400, (await porte.RepondreAsync(Post("lien", new { discordId = Membre2, code }))).Code);
            Assert.Equal(Auteur, _liens.Compte(Membre1));
            Assert.Equal(Membre1, _liens.Discord(Auteur));

            string perime = _liens.CreerCode(Cible, 10);
            _maintenant = _maintenant.AddMinutes(11);
            Assert.Equal(400, (await porte.RepondreAsync(Post("lien", new { discordId = Membre2, code = perime }))).Code);

            // Un nouveau code du même compte vers un autre Discord remplace l'ancien lien.
            Assert.Equal(200, (await porte.RepondreAsync(Post("lien", new { discordId = Membre2, code = _liens.CreerCode(Auteur, 10) }))).Code);
            Assert.Equal(0, _liens.Compte(Membre1));
            Assert.Equal(Auteur, _liens.Compte(Membre2));
            Assert.Equal(1, _liens.CompterLiens());

            Assert.Equal(200, (await porte.RepondreAsync(Post("lien/retirer", new { discordId = Membre2 }))).Code);
            Assert.Equal(404, (await porte.RepondreAsync(Post("lien/retirer", new { discordId = Membre2 }))).Code);
            Assert.Equal(0, _liens.CompterLiens());
        }

        // ─── DP-48 : le panel d'avant, et le code fabriqué par l'espace joueur ──────────────

        [Fact]
        public async Task Un_panel_sans_la_route_des_bugs_declares_recoit_encore_un_brouillon()
        {
            var panel = new FauxPanel { SansDeclare = true };
            var r = await Porte(panel).RepondreAsync(Post("bug", Bug()));
            Assert.Equal(200, r.Code);
            Assert.True(Json(r).GetProperty("brouillon").GetBoolean());
            Assert.StartsWith("https://127.0.0.1:8891/bugs/brouillon/", Json(r).GetProperty("adresse").GetString());
            Assert.Equal("brouillon", Assert.Single(panel.Routes));
            Assert.Equal("jeu", JsonDocument.Parse(panel.Recus[0]).RootElement.GetProperty("source").GetString());
        }

        [Fact]
        public async Task Le_relais_envoie_le_bug_declare_a_sa_route()
        {
            using var panel = new PanelHttp();
            var relais = new RelaisPanelHttp(() => panel.Adresse, () => CleApi, () => 5);
            var r = await relais.DeclarerAsync("{\"source\":\"discord\"}");
            Assert.Equal(200, r.Code);
            Assert.Equal("/api/bugs/declare", panel.Chemin);
            Assert.Equal(CleApi, panel.Cle);
        }

        private static ReponseAdmin Site(string methode, string chemin, long compte = Auteur) => RoutesLienSite.Repondre(compte, methode, chemin);

        [Fact]
        public async Task L_espace_joueur_fabrique_le_code_que_le_bot_fait_accepter_par_la_porte()
        {
            RoutesLienSite.MagasinForce = () => _liens;
            Assert.True(RoutesLienSite.Concerne("discord") && RoutesLienSite.Concerne("discord/code") && !RoutesLienSite.Concerne("discordx"));

            var avant = Json(Site("GET", "discord"));
            Assert.True(avant.GetProperty("ouvert").GetBoolean());
            Assert.False(avant.GetProperty("lie").GetBoolean());
            Assert.Equal(10, avant.GetProperty("minutes").GetInt32());

            var fabrique = Site("POST", "discord/code");
            Assert.Equal(200, fabrique.Code);
            string code = Json(fabrique).GetProperty("code").GetString()!;
            Assert.Equal(MagasinLiensDiscord.LongueurCode, code.Length);
            // Un deuxième code fait tomber le premier.
            string second = Json(Site("POST", "discord/code")).GetProperty("code").GetString()!;
            Assert.Equal(400, (await Porte().RepondreAsync(Post("lien", new { discordId = Membre1, code }))).Code);
            Assert.Equal(200, (await Porte().RepondreAsync(Post("lien", new { discordId = Membre1, code = second }))).Code);

            var apres = Json(Site("GET", "discord"));
            Assert.True(apres.GetProperty("lie").GetBoolean());
            Assert.Equal(Membre1[^4..], apres.GetProperty("discordFin").GetString());
            Assert.DoesNotContain(Membre1, Site("GET", "discord").Json);   // l'identifiant entier ne sort pas

            // Retirer depuis le site : le bot ne peut plus signaler pour ce compte.
            Assert.Equal(200, Site("POST", "discord/retirer").Code);
            Assert.Equal(404, Site("POST", "discord/retirer").Code);
            Assert.Equal(0, _liens.Compte(Membre1));
            Assert.Equal(404, Site("GET", "discord/autre").Code);

            // Module coupé : la page le dit, rien ne se fabrique.
            RoutesLienSite.MagasinForce = () => null;
            Assert.False(Json(Site("GET", "discord")).GetProperty("ouvert").GetBoolean());
            Assert.Equal(503, Site("POST", "discord/code").Code);
        }
        [Fact]
        public void Les_textes_de_la_porte_ont_tous_une_phrase()
        {
            foreach (string cle in TextesDiscord.Cles) Assert.NotEqual(cle, TextesDiscord.Get("fr", cle));
            Assert.Contains("3", TextesDiscord.Get("fr", TextesDiscord.BugLimite, 3));
        }

        // ─── De bout en bout, en HTTP ───────────────────────────────────────────────────────

        [Fact]
        public async Task L_ecouteur_du_bot_repond_en_HTTP_sur_127_0_0_1()
        {
            int port = PortLibre();
            var ecouteur = new EcouteurBot(port, Porte());
            ecouteur.Demarrer();
            try
            {
                using var client = new HttpClient();
                using var sans = await client.GetAsync($"http://127.0.0.1:{port}/bot/v1/etat");
                Assert.Equal(HttpStatusCode.Unauthorized, sans.StatusCode);

                using var requete = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/bot/v1/bug")
                { Content = new StringContent(JsonSerializer.Serialize(Bug()), Encoding.UTF8, "application/json") };
                requete.Headers.Add(PorteBot.EnTeteCle, CleBot);
                using var r = await client.SendAsync(requete);
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                Assert.Equal(7, ApiAdmin.Nombre(await r.Content.ReadAsStringAsync(), "id"));
                Assert.Single(_panel.Recus);
            }
            finally { ecouteur.Arreter(); }
        }

        /// <summary>
        /// La preuve croisée (essai de l'étape, pas de la suite courante) : le vrai module Python du bot
        /// (<c>Modules/Serveur</c>, ses commandes /lier, /bug, /signaler sur un faux Discord) parle à cette vraie porte,
        /// qui relaie à un faux panel en HTTP. Ne tourne que si <c>ASTRESANG_PREUVE_BOT</c> donne le dossier du bot.
        /// </summary>
        [Fact]
        public async Task Preuve_croisee_avec_le_vrai_module_du_bot()
        {
            string? dossierBot = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_BOT");
            if (string.IsNullOrWhiteSpace(dossierBot)) return;
            string python = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_PYTHON") ?? "python";
            string sortie = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_SORTIE") ?? Path.Combine(_dossier, "preuve.txt");

            using var panelHttp = new PanelHttp();
            int port = PortLibre();
            var porte = new PorteBot(() => CleBot, new RelaisPanelHttp(() => panelHttp.Adresse, () => CleApi, () => 5), () => _liens, () => _maintenant);
            var ecouteur = new EcouteurBot(port, porte);
            ecouteur.Demarrer();
            string secrets = Path.Combine(_dossier, "secrets");
            Directory.CreateDirectory(secrets);
            File.WriteAllText(Path.Combine(secrets, ReglagesDiscord.NomCle), CleBot);
            string code = _liens.CreerCode(Auteur, 10);
            try
            {
                var info = new ProcessStartInfo(python)
                {
                    WorkingDirectory = dossierBot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                foreach (string a in new[] { "-X", "utf8", "-m", "Modules.Serveur.preuve", "--adresse", $"http://127.0.0.1:{port}", "--code", code, "--discord", Membre1 })
                    info.ArgumentList.Add(a);
                info.Environment["ASTRESANG_SECRETS"] = secrets;
                using var p = Process.Start(info)!;
                var lu = p.StandardOutput.ReadToEndAsync();
                var erreurs = p.StandardError.ReadToEndAsync();
                Assert.True(p.WaitForExit(120_000), "Le bot ne s'est pas arrêté.");
                string texte = await lu + "\n--- erreurs ---\n" + await erreurs;

                var signalement = _signalements.Derniers(10, EtatSignalement.Nouveau).Single();
                var liste = await new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                    .RepondreAsync(new DemandeAdmin("GET", "/admin/v1/signalements", "etat=nouveau", CleApi, "jeton-modo", ""));
                var bilan = new StringBuilder()
                    .AppendLine($"Bot (code {p.ExitCode}) :").AppendLine(texte)
                    .AppendLine("--- Reçu par le faux panel (POST " + panelHttp.Chemin + ", clé du panel présentée : " + (panelHttp.Cle == CleApi) + ") ---")
                    .AppendLine(panelHttp.Corps)
                    .AppendLine($"--- Signalement en base : n° {signalement.Id}, source {signalement.Source}, lieu {signalement.Lieu}, compte {signalement.CompteAuteur} → {signalement.NomCible} ---")
                    .AppendLine(signalement.Raison)
                    .AppendLine("--- Route du panel GET /admin/v1/signalements?etat=nouveau ---")
                    .AppendLine(liste.Json);
                File.WriteAllText(sortie, bilan.ToString(), new UTF8Encoding(false));

                Assert.Equal(0, p.ExitCode);
                Assert.Equal(CleApi, panelHttp.Cle);
                Assert.Contains("\"origine\":\"discord\"", panelHttp.Corps);
                Assert.Equal(SourceSignalement.Discord, signalement.Source);
                Assert.Contains("\"source\":\"discord\"", liste.Json);
            }
            finally { ecouteur.Arreter(); }
        }

        /// <summary>
        /// La preuve de bout en bout de DP-48 (essai de l'étape, pas de la suite courante) : le vrai site (sa page
        /// « Discord » de l'espace joueur, lancée par le test <c>Preuve_lien_vers_le_serveur</c> d'Astresang-Web) demande le
        /// code à cette vraie route du serveur (<see cref="RoutesLienSite"/>, derrière une façade <c>/site/v1</c> sur
        /// 127.0.0.1), puis le vrai module du bot le tape avec <c>/lier</c> sur un faux Discord contre la vraie porte
        /// <c>/bot/v1</c>. Échange par fichiers dans <c>ASTRESANG_PREUVE_LIEN</c> ; ne tourne que si elle est donnée.
        /// </summary>
        [Fact]
        public async Task Preuve_lien_du_site_au_bot()
        {
            string? echange = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_LIEN");
            string? dossierBot = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_BOT");
            if (string.IsNullOrWhiteSpace(echange) || string.IsNullOrWhiteSpace(dossierBot)) return;
            string python = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_PYTHON") ?? "python";
            Directory.CreateDirectory(echange);
            RoutesLienSite.MagasinForce = () => _liens;
            const string Session = "jeton-session-preuve";
            var journal = new StringBuilder();

            // La façade /site/v1 : la vraie route du lien, une fiche de compte factice pour la session du site.
            int portSite = PortLibre();
            using var facade = new HttpListener();
            facade.Prefixes.Add($"http://127.0.0.1:{portSite}/");
            facade.Start();
            _ = Task.Run(async () =>
            {
                while (facade.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await facade.GetContextAsync(); } catch (Exception) { return; }
                    string chemin = c.Request.Url!.AbsolutePath, methode = c.Request.HttpMethod;
                    lock (journal) journal.AppendLine($"site → serveur : {methode} {chemin}");
                    ReponseAdmin rep;
                    if (c.Request.Headers[ApiAdmin.EnTeteCle] != CleApi) rep = ReponseAdmin.Erreur(401, "cle", "clé");
                    else if (chemin == "/site/v1/public") rep = ReponseAdmin.Bien(new { inscriptions = "ouvertes", modulesCoupes = Array.Empty<string>() });
                    else if (chemin == "/site/v1/connexion") rep = ReponseAdmin.Bien(new { etat = "ok", jeton = Session, emailManquant = false, reconfigurer2fa = false });
                    else if (c.Request.Headers["X-Astresang-Session"] != Session) rep = ReponseAdmin.Erreur(401, "session", "Session absente ou expirée.");
                    else if (chemin == "/site/v1/compte")
                        rep = ReponseAdmin.Bien(new
                        {
                            id = Auteur, login = "zorko", pseudo = "Zorko", email = "zorko@exemple.test", emailManquant = false, emailEnAttente = (string?)null,
                            deuxFa = false, indiceIpMobile = false, compteTest = true, staff = false, credit = "", derniereConnexion = (object?)null,
                            restrictions = Array.Empty<object>(),
                        });
                    else if (chemin.StartsWith("/site/v1/", StringComparison.Ordinal) && RoutesLienSite.Concerne(chemin["/site/v1/".Length..]))
                        rep = RoutesLienSite.Repondre(Auteur, methode, chemin["/site/v1/".Length..]);
                    else rep = ReponseAdmin.Erreur(404, "route", "route");
                    byte[] o = Encoding.UTF8.GetBytes(rep.Json);
                    c.Response.StatusCode = rep.Code;
                    c.Response.ContentType = "application/json";
                    await c.Response.OutputStream.WriteAsync(o);
                    c.Response.Close();
                }
            });

            using var panelHttp = new PanelHttp();
            int portBot = PortLibre();
            var ecouteur = new EcouteurBot(portBot, new PorteBot(() => CleBot, new RelaisPanelHttp(() => panelHttp.Adresse, () => CleApi, () => 5), () => _liens, () => _maintenant));
            ecouteur.Demarrer();
            string fichierCode = Path.Combine(echange, "code.txt"), fichierFin = Path.Combine(echange, "fin.txt");
            File.Delete(fichierCode);
            File.Delete(fichierFin);
            File.WriteAllText(Path.Combine(echange, "serveur.json"),
                JsonSerializer.Serialize(new { site = $"http://127.0.0.1:{portSite}/admin/v1/", cle = CleApi }));
            try
            {
                // Le site fabrique le code (le joueur clique « Obtenir mon code »).
                var attente = Stopwatch.StartNew();
                while (!File.Exists(fichierCode) && attente.Elapsed < TimeSpan.FromMinutes(8)) await Task.Delay(500);
                Assert.True(File.Exists(fichierCode), "Le site n'a pas donné de code.");
                string code = File.ReadAllText(fichierCode).Trim();
                journal.AppendLine($"code lu sur la page du site : {code.Length} lettres");

                string secrets = Path.Combine(_dossier, "secrets");
                Directory.CreateDirectory(secrets);
                File.WriteAllText(Path.Combine(secrets, ReglagesDiscord.NomCle), CleBot);
                var info = new ProcessStartInfo(python)
                {
                    WorkingDirectory = dossierBot, RedirectStandardOutput = true, RedirectStandardError = true,
                    UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                };
                foreach (string a in new[] { "-X", "utf8", "-m", "Modules.Serveur.preuve", "--adresse", $"http://127.0.0.1:{portBot}", "--code", code, "--discord", Membre1 })
                    info.ArgumentList.Add(a);
                info.Environment["ASTRESANG_SECRETS"] = secrets;
                using var p = Process.Start(info)!;
                var lu = p.StandardOutput.ReadToEndAsync();
                var erreurs = p.StandardError.ReadToEndAsync();
                Assert.True(p.WaitForExit(120_000), "Le bot ne s'est pas arrêté.");
                journal.AppendLine($"--- bot (code {p.ExitCode}) ---").AppendLine(await lu).AppendLine("--- erreurs ---").AppendLine(await erreurs);
                journal.AppendLine($"--- en base : compte de jeu lié à ce Discord = {_liens.Compte(Membre1)} ; liens actifs = {_liens.CompterLiens()} ---");
                journal.AppendLine($"--- faux panel : {panelHttp.Chemin} (clé du panel présentée : {panelHttp.Cle == CleApi}) ---").AppendLine(panelHttp.Corps);
                File.WriteAllText(fichierFin, "lie");

                // Le site relit la page : elle dit « lié ».
                attente.Restart();
                string fichierVu = Path.Combine(echange, "vu.txt");
                while (!File.Exists(fichierVu) && attente.Elapsed < TimeSpan.FromMinutes(3)) await Task.Delay(500);
                if (File.Exists(fichierVu)) journal.AppendLine("--- le site, après /lier ---").AppendLine(File.ReadAllText(fichierVu));
                File.WriteAllText(Path.Combine(echange, "preuve-serveur-bot.txt"), journal.ToString(), new UTF8Encoding(false));

                Assert.Equal(0, p.ExitCode);
                Assert.Equal(Auteur, _liens.Compte(Membre1));
                Assert.Equal("/api/bugs/declare", panelHttp.Chemin);
                Assert.Contains("\"source\":\"discord\"", panelHttp.Corps);
            }
            finally
            {
                ecouteur.Arreter();
                facade.Stop();
            }
        }
        private static int PortLibre()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>Un faux panel en mémoire : garde ce qu'on lui envoie, répond comme <c>/api/bugs/brouillon</c>.</summary>
        private sealed class FauxPanel : IRelaisPanel
        {
            public int Code { get; init; } = 200;
            /// <summary>Faux : un panel d'avant DP-48, sans la route des bugs déclarés (404).</summary>
            public bool SansDeclare { get; init; }
            public List<string> Recus { get; } = new();
            public List<string> Routes { get; } = new();

            public Task<ReponsePanel> BrouillonAsync(string json, CancellationToken arret = default)
            {
                if (Code == 0) return Task.FromResult(new ReponsePanel(0, ""));
                lock (Recus) { Recus.Add(json); Routes.Add("brouillon"); }
                return Task.FromResult(Code == 200
                    ? new ReponsePanel(200, "{\"id\":7,\"cle\":\"abc\",\"adresse\":\"https://127.0.0.1:8891/bugs/brouillon/abc\",\"expireLe\":\"2026-11-22T14:00:00Z\"}")
                    : new ReponsePanel(Code, "{\"code\":\"json\"}"));
            }

            public Task<ReponsePanel> DeclarerAsync(string json, CancellationToken arret = default)
            {
                if (Code == 0) return Task.FromResult(new ReponsePanel(0, ""));
                if (SansDeclare) return Task.FromResult(new ReponsePanel(404, ""));
                lock (Recus) { Recus.Add(json); Routes.Add("declare"); }
                return Task.FromResult(Code == 200
                    ? new ReponsePanel(200, "{\"id\":7,\"etat\":\"nouveau\"}")
                    : new ReponsePanel(Code, "{\"code\":\"json\"}"));
            }
        }

        /// <summary>Un faux panel en HTTP sur 127.0.0.1, qui note le chemin, la clé et le corps reçus.</summary>
        private sealed class PanelHttp : IDisposable
        {
            private readonly HttpListener _ecoute = new();
            public string Adresse { get; }
            public string Chemin { get; private set; } = "";
            public string? Cle { get; private set; }
            public string Corps { get; private set; } = "";
            public int Appels { get; private set; }

            public PanelHttp()
            {
                int port = PortLibre();
                Adresse = $"http://127.0.0.1:{port}/";
                _ecoute.Prefixes.Add(Adresse);
                _ecoute.Start();
                _ = Task.Run(async () =>
                {
                    while (_ecoute.IsListening)
                    {
                        HttpListenerContext c;
                        try { c = await _ecoute.GetContextAsync(); } catch (Exception) { return; }
                        Appels++;
                        Chemin = c.Request.Url!.AbsolutePath;
                        Cle = c.Request.Headers[ApiAdmin.EnTeteCle];
                        using (var r = new StreamReader(c.Request.InputStream, Encoding.UTF8)) Corps = await r.ReadToEndAsync();
                        byte[] o = Encoding.UTF8.GetBytes(Chemin == RelaisPanelHttp.RouteDeclare ? "{\"id\":7,\"etat\":\"nouveau\"}"
                            : "{\"id\":7,\"cle\":\"abc\",\"adresse\":\"https://127.0.0.1:8891/bugs/brouillon/abc\",\"expireLe\":\"2026-11-22T14:00:00Z\"}");
                        c.Response.ContentType = "application/json";
                        await c.Response.OutputStream.WriteAsync(o);
                        c.Response.Close();
                    }
                });
            }

            public void Dispose()
            {
                try { _ecoute.Stop(); _ecoute.Close(); } catch (Exception) { }
            }
        }
    }
}

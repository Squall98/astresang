using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Les sanctions Discord et le bannissement des deux côtés (étape DP-24b, décision S7.23), le lien Discord vu et retiré par
    /// le staff (2.7), et le tour du bot qui applique les sanctions et les demandes de modules du PanelBot (S7.20, S7.21).
    /// Aucun vrai Discord : le « bot » est la porte <c>/bot/v1</c> appelée comme le bot l'appelle.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class DiscordSanctionsTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const string CleBot = "cle-du-bot-pour-les-tests";
        // Identifiants Discord fictifs (le contrôle d'anonymat prend un long nombre nu pour une fuite : constantes nommées).
        private const string Membre = "323456789012345678";
        private const string MembreLie = "423456789012345678";

        private readonly Banc _b = new();
        private readonly MagasinSanctions _sanctions;
        private readonly MagasinBannissements _bans;
        private readonly MagasinLiensDiscord _liens;
        private readonly MagasinSanctionsDiscord _discord;
        private readonly EtatBots _bots;
        private readonly PorteBot _porte;
        private readonly MagasinJournalStaff _staff;
        private readonly string _journal = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "discord-sanctions-staff-" + Guid.NewGuid().ToString("N") + ".db");

        public DiscordSanctionsTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            string conexion = _b.Magasin.Conexion;
            _sanctions = new MagasinSanctions(conexion);
            _bans = new MagasinBannissements(conexion);
            ServiceSanctions.PourLesTests(_sanctions, () => _b.Maintenant, _ => 0, (_, _) => { }, (_, _) => { });
            ServiceBannissements.PourLesTests(_bans, () => _b.Maintenant, _ => { });
            _b.Service.Bannissements = _bans;
            _staff = new MagasinJournalStaff(_journal);
            JournalStaff.Brancher(_staff);

            _liens = new MagasinLiensDiscord(conexion, () => _b.Maintenant);
            _discord = new MagasinSanctionsDiscord(conexion);
            _bots = new EtatBots(conexion, () => _b.Maintenant);
            ModuleDiscord.PourLesTests(_liens, _bots);
            ServiceSanctionsDiscord.PourLesTests(_discord, () => _liens, () => _b.Maintenant);
            _porte = new PorteBot(() => CleBot, new PanelMuet(), () => _liens, () => _b.Maintenant, () => _bots);
        }

        public void Dispose()
        {
            ServiceSanctionsDiscord.PourLesTests(null);
            ModuleDiscord.PourLesTests(null, null);
            ServiceSanctions.PourLesTests(null);
            ServiceBannissements.PourLesTests(null);
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            _b.Dispose();
            try { System.IO.File.Delete(_journal); } catch (System.IO.IOException) { }
        }

        private sealed class PanelMuet : IRelaisPanel
        {
            public Task<ReponsePanel> BrouillonAsync(string json, CancellationToken arret = default) => Task.FromResult(new ReponsePanel(0, ""));
            public Task<ReponsePanel> DeclarerAsync(string json, CancellationToken arret = default) => Task.FromResult(new ReponsePanel(0, ""));
        }

        private static Task<ReponseAdmin> Api(string methode, string route, string staff, object? corps = null)
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", CleApi, staff, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private Task<ReponseAdmin> Bot(string route, object corps, string cle = CleBot)
            => _porte.RepondreAsync(new DemandeBot("POST", PorteBot.Prefixe + route, cle, JsonSerializer.Serialize(corps), "127.0.0.1"));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        /// <summary>Lie un compte à Discord comme le fait le joueur : code de l'espace joueur, puis /lier.</summary>
        private void Lier(long compte, string discord) => Assert.Equal(compte, _liens.Lier(discord, _liens.CreerCode(compte, 10)));

        /// <summary>Un tour du bot Sentinelle (celui qui applique les sanctions) : ses tâches.</summary>
        private async Task<List<JsonElement>> TourSentinelle()
        {
            var r = await Bot("tour", new { identite = "sentinelle", sanctions = true, modules = new[] { new { nom = "Moderation", description = "Sanctions", allume = true } } });
            Assert.Equal(200, r.Code);
            return Json(r).GetProperty("taches").EnumerateArray().ToList();
        }

        // ─── DP-24b-01 : bannir des deux côtés ──────────────────────────────────────────────

        [Fact]
        public async Task Bannir_des_deux_cotes_bannit_en_jeu_et_sur_Discord_en_une_action_et_le_bot_l_applique()
        {
            long lina = _b.Actif();
            long zorko = _b.Actif("zorko", "zorko@example.com");
            Lier(lina, Membre);

            // Un seul geste du panel : bannir 7 jours, avec Discord coché, et un compte lié (multicompte) qui n'a pas Discord.
            var r = await Api("POST", "sanctions/bannir", "jeton-admin",
                new { compte = lina, motif = "Triche prouvée", minutes = 10080, comptesLies = new[] { zorko }, discord = true });
            Assert.Equal(200, r.Code);
            var corps = Json(r);
            Assert.Equal("banni", _b.Service.ControlerEntree(lina, _b.Ip).Motif);                  // côté jeu
            var discord = corps.GetProperty("discord");
            Assert.Equal(1, discord.GetProperty("posees").GetArrayLength());                       // côté Discord
            Assert.Equal(new[] { zorko }, discord.GetProperty("sansLien").EnumerateArray().Select(e => e.GetInt64()));
            Assert.Contains("1 ban(s) posé(s), 1 compte(s) sans Discord lié", discord.GetProperty("message").GetString());

            var s = _discord.DuCompte(lina).Single();
            Assert.Equal(GenreSanctionDiscord.Ban, s.Genre);
            Assert.Equal(EtatSanctionDiscord.Attente, s.Etat);
            Assert.Equal(_b.Maintenant.AddDays(7), s.FinLe);
            Assert.Equal(_bans.DuCompte(lina).Single(b => b.Genre == GenreBan.Compte).Id, s.Bannissement);

            // Le journal du staff note un seul geste, avec Discord.
            Assert.Contains(_staff.Dernieres(50), l => l.Action == "sanction.bannir" && l.Details.Contains("\"discord\":true"));

            // Le bot Héraut (sans les sanctions) ne reçoit rien ; Sentinelle reçoit le ban, sans le nom du staff.
            var heraut = await Bot("tour", new { identite = "heraut", sanctions = false, modules = Array.Empty<object>() });
            Assert.Empty(Json(heraut).GetProperty("taches").EnumerateArray());
            var tache = (await TourSentinelle()).Single();
            Assert.Equal("appliquer", tache.GetProperty("action").GetString());
            Assert.Equal("ban", tache.GetProperty("genre").GetString());
            Assert.Equal(Membre, tache.GetProperty("discordId").GetString());
            Assert.DoesNotContain("compte1", tache.GetRawText());

            // Le bot l'a fait : « appliquée », plus dans ses tâches ; la fiche du compte le montre.
            Assert.Equal(200, (await Bot($"sanctions/{s.Id}", new { action = "appliquer", ok = true, message = "banni" })).Code);
            Assert.Empty(await TourSentinelle());
            var fiche = Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo"));
            Assert.True(fiche.GetProperty("lie").GetBoolean());
            Assert.Equal(Membre, fiche.GetProperty("discordId").GetString());
            var enCours = fiche.GetProperty("enCours").EnumerateArray().Single();
            Assert.Equal("faite", enCours.GetProperty("etat").GetString());
            Assert.Equal("appliquée", enCours.GetProperty("etatTexte").GetString());

            // Sans la case : le jeu seulement (sanctions séparées).
            long autre = _b.Actif("brutus", "brutus@example.com");
            Lier(autre, MembreLie);
            var seul = await Api("POST", "sanctions/bannir", "jeton-admin", new { compte = autre, motif = "Insultes", minutes = 60 });
            Assert.Equal(200, seul.Code);
            Assert.Equal(JsonValueKind.Null, Json(seul).GetProperty("discord").ValueKind);
            Assert.Empty(_discord.DuCompte(autre));
        }

        [Fact]
        public async Task Un_ban_Discord_a_duree_se_leve_seul_a_sa_fin_et_un_ban_leve_par_le_staff_aussi()
        {
            long lina = _b.Actif();
            Lier(lina, Membre);
            var pose = await Api("POST", "discord/sanctions", "jeton-admin", new { compte = lina, genre = "ban", minutes = 60, motif = "Spam de liens" });
            Assert.Equal(200, pose.Code);
            long id = Json(pose).GetProperty("sanction").GetProperty("id").GetInt64();
            Assert.Equal(409, (await Api("POST", "discord/sanctions", "jeton-admin", new { compte = lina, genre = "ban", minutes = 60, motif = "Encore" })).Code);
            Assert.Equal(200, (await Bot($"sanctions/{id}", new { action = "appliquer", ok = true })).Code);

            // 59 minutes : rien à faire. Une heure passée : le ban devient « à lever », le bot le défait.
            _b.Maintenant = _b.Maintenant.AddMinutes(59);
            Assert.Empty(await TourSentinelle());
            _b.Maintenant = _b.Maintenant.AddMinutes(2);
            var lever = (await TourSentinelle()).Single();
            Assert.Equal("lever", lever.GetProperty("action").GetString());
            Assert.Equal(200, (await Bot($"sanctions/{id}", new { action = "lever", ok = true })).Code);
            var apres = _discord.Lire(id)!;
            Assert.Equal(EtatSanctionDiscord.Levee, apres.Etat);
            Assert.Equal("fin de la durée", apres.LeveePar);

            // Définitif, levé par le staff : le bot le défait au tour suivant.
            var def = Json(await Api("POST", "discord/sanctions", "jeton-admin", new { compte = lina, genre = "ban", minutes = -1, motif = "Triche" }));
            long idDef = def.GetProperty("sanction").GetProperty("id").GetInt64();
            Assert.Null(_discord.Lire(idDef)!.FinLe);
            await Bot($"sanctions/{idDef}", new { action = "appliquer", ok = true });
            Assert.Equal(400, (await Api("POST", $"discord/sanctions/{idDef}/lever", "jeton-admin", new { motif = "" })).Code);
            Assert.Equal(200, (await Api("POST", $"discord/sanctions/{idDef}/lever", "jeton-admin", new { motif = "Contestation acceptée" })).Code);
            Assert.Equal("lever", (await TourSentinelle()).Single().GetProperty("action").GetString());
            await Bot($"sanctions/{idDef}", new { action = "lever", ok = true });
            Assert.Equal(EtatSanctionDiscord.Levee, _discord.Lire(idDef)!.Etat);
            Assert.Equal(409, (await Api("POST", $"discord/sanctions/{idDef}/lever", "jeton-admin", new { motif = "Deux fois" })).Code);
        }

        [Fact]
        public async Task Exclusion_et_expulsion_droits_lien_duree_annulation_et_echec_du_bot()
        {
            long lina = _b.Actif();

            // Sans lien Discord : rien à sanctionner sur Discord. Un joueur : pas le droit.
            var sansLien = await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 60, motif = "Flood" });
            Assert.Equal(400, sansLien.Code);
            Assert.Equal("lien", Json(sansLien).GetProperty("code").GetString());
            Lier(lina, Membre);
            Assert.Equal(403, (await Api("POST", "discord/sanctions", "jeton-joueur", new { compte = lina, genre = "exclusion", minutes = 60, motif = "Flood" })).Code);
            Assert.Equal(400, (await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "mitraillette", minutes = 60, motif = "Flood" })).Code);
            Assert.Equal(400, (await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 40321, motif = "Flood" })).Code);
            Assert.Equal(400, (await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 0, motif = "Flood" })).Code);

            // Un modérateur exclut 1 h ; levée avant que le bot passe : annulée, le bot ne la voit jamais.
            long ex = Json(await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 60, motif = "Flood" }))
                .GetProperty("sanction").GetProperty("id").GetInt64();
            Assert.Equal(200, (await Api("POST", $"discord/sanctions/{ex}/lever", "jeton-modo", new { motif = "Erreur de personne" })).Code);
            Assert.Equal(EtatSanctionDiscord.Annulee, _discord.Lire(ex)!.Etat);
            Assert.Empty(await TourSentinelle());

            // Expulsion : appliquée, elle ne se lève pas.
            long ko = Json(await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "expulsion", motif = "Pub" }))
                .GetProperty("sanction").GetProperty("id").GetInt64();
            Assert.Equal(200, (await Bot($"sanctions/{ko}", new { action = "appliquer", ok = true })).Code);
            Assert.Equal(409, (await Api("POST", $"discord/sanctions/{ko}/lever", "jeton-modo", new { motif = "Revenir" })).Code);
            Assert.False(_discord.Lire(ko)!.EnCours(_b.Maintenant));

            // Le bot n'y arrive pas : il réessaie, puis « échec » au 3e essai, avec son message.
            long rate = Json(await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 30, motif = "Flood" }))
                .GetProperty("sanction").GetProperty("id").GetInt64();
            for (int i = 0; i < 2; i++)
            {
                Assert.Single(await TourSentinelle());
                await Bot($"sanctions/{rate}", new { action = "appliquer", ok = false, message = "Discord a refusé (403)" });
                Assert.Equal(EtatSanctionDiscord.Attente, _discord.Lire(rate)!.Etat);
            }
            await Bot($"sanctions/{rate}", new { action = "appliquer", ok = false, message = "Discord a refusé (403)" });
            var echec = _discord.Lire(rate)!;
            Assert.Equal(EtatSanctionDiscord.Echec, echec.Etat);
            Assert.Equal("Discord a refusé (403)", echec.Message);
            Assert.Empty(await TourSentinelle());
            // Un rapport en double est refusé (l'état a changé).
            Assert.Equal(409, (await Bot($"sanctions/{rate}", new { action = "appliquer", ok = true })).Code);

            // La personne a quitté le Discord : une exclusion n'a plus d'objet, échec tout de suite.
            long partie = Json(await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 30, motif = "Flood" }))
                .GetProperty("sanction").GetProperty("id").GetInt64();
            await Bot($"sanctions/{partie}", new { action = "appliquer", ok = false, absent = true, message = "absente du serveur Discord" });
            Assert.Equal(EtatSanctionDiscord.Echec, _discord.Lire(partie)!.Etat);

            // Tout se lit dans la fiche, et chaque geste est au journal du staff.
            var fiche = Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo"));
            Assert.Equal(4, fiche.GetProperty("historique").GetArrayLength());
            Assert.Equal(40320, fiche.GetProperty("exclusionMax").GetInt32());
            Assert.Equal(4, _staff.Dernieres(100).Count(l => l.Action == "discord.sanction"));
        }

        // ─── DP-24b-02 : le lien vu et retiré par le staff ──────────────────────────────────

        [Fact]
        public async Task Le_staff_voit_le_lien_Discord_du_compte_et_peut_le_retirer()
        {
            long lina = _b.Actif();
            var avant = Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo"));
            Assert.False(avant.GetProperty("lie").GetBoolean());
            Assert.Equal(404, (await Api("POST", $"discord/compte/{lina}/delier", "jeton-admin", new { motif = "rien" })).Code);

            Lier(lina, Membre);
            var lie = Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo"));
            Assert.True(lie.GetProperty("lie").GetBoolean());
            Assert.Equal(Membre, lie.GetProperty("discordId").GetString());
            Assert.Equal(403, (await Api("GET", $"discord/compte/{lina}", "jeton-joueur")).Code);

            // Le retrait demande « Modifier un compte » : un modérateur ne l'a pas, l'administrateur oui.
            Assert.Equal(403, (await Api("POST", $"discord/compte/{lina}/delier", "jeton-modo", new { motif = "Compte volé" })).Code);
            Assert.Equal(200, (await Api("POST", $"discord/compte/{lina}/delier", "jeton-admin", new { motif = "Compte volé" })).Code);
            var apres = Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo"));
            Assert.False(apres.GetProperty("lie").GetBoolean());
            Assert.Equal(1, apres.GetProperty("anciensLiens").GetInt32());
            Assert.Equal(0, _liens.Compte(Membre));
            Assert.Contains(_staff.Dernieres(50), l => l.Action == "discord.delier");

            // Délié : plus de sanction Discord possible ; relié par le joueur : de nouveau.
            Assert.Equal(400, (await Api("POST", "discord/sanctions", "jeton-modo", new { compte = lina, genre = "exclusion", minutes = 5, motif = "Flood" })).Code);
            Lier(lina, MembreLie);
            Assert.Equal(MembreLie, Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo")).GetProperty("discordId").GetString());
        }

        // ─── DP-24b-03 : le PanelBot pilote les modules par le serveur ──────────────────────

        [Fact]
        public async Task Le_PanelBot_voit_les_bots_et_leurs_modules_et_le_bot_applique_la_demande()
        {
            Assert.Equal(401, (await Bot("tour", new { identite = "heraut" }, cle: "mauvaise")).Code);
            Assert.Equal(400, (await Bot("tour", new { identite = "inconnu" })).Code);

            var tour = await Bot("tour", new
            {
                identite = "heraut",
                sanctions = false,
                modules = new[]
                {
                    new { nom = "Sondages", description = "Sondages communautaires", allume = true },
                    new { nom = "Concours", description = "Concours et tirages au sort", allume = false },
                    new { nom = "Serveur", description = "Liaison avec le serveur du jeu", allume = true },
                },
            });
            Assert.Equal(200, tour.Code);
            Assert.Empty(Json(tour).GetProperty("modules").EnumerateArray());

            // Le PanelBot (droit « Gérer les modules Discord ») voit Héraut présent, ses modules ; Sentinelle jamais vue.
            Assert.Equal(403, (await Api("GET", "discord/bot", "jeton-modo")).Code);
            var etat = Json(await Api("GET", "discord/bot", "jeton-admin"));
            var heraut = etat.GetProperty("bots").EnumerateArray().Single(b => b.GetProperty("identite").GetString() == "heraut");
            Assert.True(heraut.GetProperty("present").GetBoolean());
            Assert.Equal(3, heraut.GetProperty("modules").GetArrayLength());
            Assert.True(heraut.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("nom").GetString() == "Serveur").GetProperty("liaison").GetBoolean());
            Assert.False(etat.GetProperty("bots").EnumerateArray().Single(b => b.GetProperty("identite").GetString() == "sentinelle").GetProperty("present").GetBoolean());

            // Allumer Concours : demande enregistrée (journal du staff), donnée au bot à son tour, faite par lui.
            Assert.Equal(400, (await Api("POST", "discord/bot/modules", "jeton-admin", new { identite = "heraut", nom = "Serveur", allume = false })).Code);
            Assert.Equal(404, (await Api("POST", "discord/bot/modules", "jeton-admin", new { identite = "heraut", nom = "Inexistant", allume = true })).Code);
            Assert.Equal(403, (await Api("POST", "discord/bot/modules", "jeton-modo", new { identite = "heraut", nom = "Concours", allume = true })).Code);
            var demande = await Api("POST", "discord/bot/modules", "jeton-admin", new { identite = "heraut", nom = "Concours", allume = true });
            Assert.Equal(200, demande.Code);
            long id = Json(demande).GetProperty("id").GetInt64();
            Assert.Contains(_staff.Dernieres(50), l => l.Action == "discord.module.allumer" && l.Cible == "heraut/Concours");

            Assert.Empty(Json(await Bot("tour", new { identite = "sentinelle", sanctions = true })).GetProperty("modules").EnumerateArray());
            var aFaire = Json(await Bot("tour", new { identite = "heraut", modules = Array.Empty<object>() })).GetProperty("modules").EnumerateArray().Single();
            Assert.Equal(id, aFaire.GetProperty("id").GetInt64());
            Assert.True(aFaire.GetProperty("allume").GetBoolean());
            Assert.Equal(404, (await Bot($"modules/{id}", new { identite = "sentinelle", ok = true })).Code);
            Assert.Equal(200, (await Bot($"modules/{id}", new { identite = "heraut", ok = true, message = "Module mis à jour" })).Code);
            Assert.Equal(404, (await Bot($"modules/{id}", new { identite = "heraut", ok = true })).Code);
            var faite = Json(await Api("GET", "discord/bot", "jeton-admin")).GetProperty("demandes").EnumerateArray().Single();
            Assert.True(faite.GetProperty("reussie").GetBoolean());

            // Le bot absent : au-delà de discord_bot.secondes_absent, le PanelBot le dit.
            _b.Maintenant = _b.Maintenant.AddMinutes(5);
            var plusTard = Json(await Api("GET", "discord/bot", "jeton-admin"));
            Assert.False(plusTard.GetProperty("bots").EnumerateArray().Single(b => b.GetProperty("identite").GetString() == "heraut").GetProperty("present").GetBoolean());
        }

        // ─── La preuve croisée : le vrai tour du bot contre la vraie porte ──────────────────

        private static int PortLibre()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static async Task<(int Code, string Texte)> LancerLeBot(string dossierBot, string python, int port, string secrets, string[] membres,
                                                                        params string[] bannis)
        {
            var info = new ProcessStartInfo(python)
            {
                WorkingDirectory = dossierBot, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (string a in new[] { "-X", "utf8", "-m", "Modules.Serveur.preuve_sanctions", "--adresse", $"http://127.0.0.1:{port}" })
                info.ArgumentList.Add(a);
            foreach (string m in membres) { info.ArgumentList.Add("--membre"); info.ArgumentList.Add(m); }
            foreach (string b in bannis) { info.ArgumentList.Add("--banni"); info.ArgumentList.Add(b); }
            info.Environment["ASTRESANG_SECRETS"] = secrets;
            using var p = Process.Start(info)!;
            var lu = p.StandardOutput.ReadToEndAsync();
            var erreurs = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(120_000), "Le bot ne s'est pas arrêté.");
            return (p.ExitCode, await lu + (await erreurs is { Length: > 0 } e ? "\n--- erreurs ---\n" + e : ""));
        }

        /// <summary>
        /// La preuve de DP-24b (essai de l'étape, pas de la suite courante) : le panel bannit des deux côtés et exclut sur
        /// Discord par les vraies routes, le PanelBot demande un module ; le vrai tour du bot (<c>python -m
        /// Modules.Serveur.preuve_sanctions</c>, faux serveur Discord) passe par la vraie porte <c>/bot/v1</c> en HTTP sur
        /// 127.0.0.1, applique, rend compte ; puis la levée. Ne tourne que si <c>ASTRESANG_PREUVE_BOT</c> donne le dossier du bot.
        /// </summary>
        [Fact]
        public async Task Preuve_croisee_sanctions_et_modules_avec_le_vrai_bot()
        {
            string? dossierBot = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_BOT");
            if (string.IsNullOrWhiteSpace(dossierBot)) return;
            string python = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_PYTHON") ?? "python";
            string sortie = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_SORTIE")
                            ?? Path.Combine(Path.GetTempPath(), "preuve-dp24b-" + Guid.NewGuid().ToString("N") + ".txt");
            string secrets = Directory.CreateTempSubdirectory("dp24b-secrets-").FullName;
            File.WriteAllText(Path.Combine(secrets, ReglagesDiscord.NomCle), CleBot);
            int port = PortLibre();
            var ecouteur = new EcouteurBot(port, _porte);
            ecouteur.Demarrer();
            var bilan = new StringBuilder();
            try
            {
                _b.Maintenant = DateTime.UtcNow;   // le vrai bot compare l'exclusion à la vraie heure
                long lina = _b.Actif();
                long zorko = _b.Actif("zorko", "zorko@example.com");
                Lier(lina, Membre);
                Lier(zorko, MembreLie);
                // Héraut a déjà fait un tour (le PanelBot ne propose que les modules qu'un bot a dits).
                await Bot("tour", new { identite = "heraut", modules = new[] { new { nom = "Concours", description = "Concours", allume = false } } });

                var ban = await Api("POST", "sanctions/bannir", "jeton-admin", new { compte = lina, motif = "Triche prouvée", minutes = 10080, discord = true });
                var ex = await Api("POST", "discord/sanctions", "jeton-modo", new { compte = zorko, genre = "exclusion", minutes = 60, motif = "Flood en vocal" });
                var module = await Api("POST", "discord/bot/modules", "jeton-admin", new { identite = "heraut", nom = "Concours", allume = true });
                bilan.AppendLine("Panel : bannir des deux côtés → " + ban.Code + " " + Json(ban).GetProperty("discord").GetRawText());
                bilan.AppendLine("Panel : exclusion Discord → " + ex.Code + " ; PanelBot : allumer Concours → " + module.Code);

                var (code1, texte1) = await LancerLeBot(dossierBot, python, port, secrets, new[] { MembreLie });
                bilan.AppendLine($"--- 1er passage du vrai bot (code {code1}) ---").AppendLine(texte1);
                var apres1 = Json(await Api("GET", $"discord/compte/{lina}", "jeton-modo")).GetProperty("historique").GetRawText();
                bilan.AppendLine("--- Fiche Discord du compte banni ---").AppendLine(apres1);

                long idBan = _discord.DuCompte(lina).Single().Id;
                var lever = await Api("POST", $"discord/sanctions/{idBan}/lever", "jeton-admin", new { motif = "Contestation acceptée" });
                bilan.AppendLine("Panel : lever le ban Discord → " + lever.Code);
                var (code2, texte2) = await LancerLeBot(dossierBot, python, port, secrets, new[] { MembreLie }, Membre);
                bilan.AppendLine($"--- 2e passage du vrai bot (code {code2}) ---").AppendLine(texte2);
                var etat = Json(await Api("GET", "discord/bot", "jeton-admin"));
                bilan.AppendLine("--- PanelBot : GET /admin/v1/discord/bot (demandes) ---").AppendLine(etat.GetProperty("demandes").GetRawText());
                bilan.AppendLine("--- Journal du staff ---");
                foreach (var l in _staff.Dernieres(20).OrderBy(l => l.N)) bilan.AppendLine($"{l.N} {l.Action} {l.Cible} {l.Details}");

                Assert.Equal(0, code1);
                Assert.Equal(0, code2);
                Assert.Equal("banni", _b.Service.ControlerEntree(lina, _b.Ip).Motif);
                Assert.Equal(EtatSanctionDiscord.Levee, _discord.Lire(idBan)!.Etat);
                Assert.Equal(EtatSanctionDiscord.Faite, _discord.DuCompte(zorko).Single().Etat);
                Assert.Contains("ban " + Membre, texte1);
                Assert.Contains("unban " + Membre, texte2);
                Assert.Contains("module Concours : allumé", texte1);
                Assert.Contains("exclusion de " + MembreLie, texte1);
                Assert.True(etat.GetProperty("demandes").EnumerateArray().Single().GetProperty("reussie").GetBoolean());
            }
            finally
            {
                ecouteur.Arreter();
                File.WriteAllText(sortie, bilan.ToString(), new UTF8Encoding(false));
                try { Directory.Delete(secrets, recursive: true); } catch (IOException) { }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.ModerationIA;
using Astresang.Server.Admin.SignalementsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// La MJ-IA branchée au serveur (étape D4-24) : éteinte au départ, ce qu'elle lit (chat douteux, privés seulement signalés, Discord),
    /// les trois niveaux appliqués par les restrictions existantes (muet, attente, gel), chacun chez soi sauf au niveau 3, jamais de
    /// bannissement, et ce que fait le staff (lever, « elle avait raison » / « elle s'est trompée »).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ModerationIATests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const string CleIA = "cle-du-moteur-pour-les-tests";
        private const string CleBot = "cle-du-bot-pour-les-tests";
        private const long Joueur = 3;          // un joueur (rôle 1 des faux comptes)
        private const long Lie = 7;             // un joueur qui a lié son Discord
        private const string DiscordLie = "membre-lie";
        private const string DiscordSeul = "membre-seul";

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "mjia-" + Guid.NewGuid().ToString("N"));
        private readonly string _conexion;
        private readonly ServiceReglages _reglages;
        private readonly Restrictions _restrictions;
        private readonly MagasinModerationIA _magasin;
        private readonly MagasinChat _chat;
        private readonly MagasinJournalStaff _staff;
        private readonly List<(string Sujet, string Texte)> _alertes = new();
        private readonly List<Signalement> _signalements = new();
        private readonly Dictionary<long, List<MessageJoint>> _joints = new();
        private DateTime _maintenant = new(2026, 11, 21, 20, 0, 0, DateTimeKind.Utc);
        private readonly PorteIA _porte = new(() => CleIA, () => CleBot);

        public ModerationIATests()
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
            _restrictions = new Restrictions(_conexion, () => _maintenant);
            Restrictions.Actuel = _restrictions;
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);

            _chat = new MagasinChat(Path.Combine(_dossier, "chat.db"), direct: true);
            _magasin = new MagasinModerationIA(Path.Combine(_dossier, "moderation_ia.db"));
            ModerationApi.PourLesTests(_magasin, () => _maintenant, (s, t, _, _) => { lock (_alertes) _alertes.Add((s, t)); },
                c => c == Lie ? DiscordLie : null, d => d == DiscordLie ? Lie : 0, () => _chat.Chemin,
                () => _signalements, s => _joints.TryGetValue(s, out var l) ? l : new List<MessageJoint>());
        }

        public void Dispose()
        {
            ModerationApi.PourLesTests(null);
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            _chat.Dispose();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private void Allumer() => Assert.True(_reglages.Changer(ReglagesModerationIA.Actif, "true", "test").Ok);

        private void Dire(long compte, string nom, string texte, string etat = EtatMessage.Envoye, int canal = 0)
            => _chat.Deposer(new LigneChat(0, MagasinChat.Date(_maintenant), compte, compte * 100, nom, canal, texte, texte, 0, "", 0, etat));

        private Task<ReponseAdmin> IA(string route, string corps = "", string? cle = CleIA, string methode = "POST")
            => _porte.RepondreAsync(new DemandeIA(methode, "/ia/v1/" + route, cle, null, corps));

        private Task<ReponseAdmin> Bot(string route, string corps = "", string? cle = CleBot)
            => _porte.RepondreAsync(new DemandeIA("POST", "/ia/v1/" + route, null, cle, corps));

        private static Task<ReponseAdmin> Panel(string methode, string route, string staff, string corps = "", string requete = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/moderation-ia/" + route, requete, CleApi, staff, corps));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        private async Task<List<JsonElement>> Tour()
        {
            var r = await IA("tour");
            Assert.Equal(200, r.Code);
            return Json(r).GetProperty("messages").EnumerateArray().ToList();
        }

        private async Task<JsonElement> Decider(JsonElement message, string categorie, int minutes = 10, double confiance = 0.9)
        {
            var corps = JsonSerializer.Serialize(new
            {
                message = message.GetProperty("id").GetString(), statut = "decide", categorie, confiance, minutes,
                motif = $"MJ-IA : {categorie}.", modele = "simule", raison = "test",
            });
            var r = await IA("decision", corps);
            Assert.True(r.Code == 200, r.Json);
            return Json(r);
        }

        private List<Restriction> Actives(long compte) => _restrictions.Actives(compte);

        // ─── Éteinte ────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Eteinte_au_depart_elle_ne_recoit_rien_et_rien_n_est_applique()
        {
            Assert.False(ReglagesModerationIA.EstActive());
            Dire(Joueur, "Lina", "t'es un *******", EtatMessage.Masque);
            var r = Json(await IA("tour"));
            Assert.False(r.GetProperty("actif").GetBoolean());
            Assert.Empty(r.GetProperty("messages").EnumerateArray());
            var d = await IA("decision", "{\"message\":\"1\",\"statut\":\"decide\",\"categorie\":\"insulte\"}");
            Assert.Equal(409, d.Code);
            Assert.Contains("eteinte", d.Json);
            var b = Json(await Bot("discord/message", "{\"discordId\":\"x\",\"messageId\":\"1\",\"texte\":\"fdp\"}"));
            Assert.False(b.GetProperty("pris").GetBoolean());
            Assert.Empty(Actives(Joueur));
            Assert.Equal(0, _magasin.Compter(EtatFileIA.Attente));
        }

        [Fact]
        public async Task Les_cles_sont_verifiees_et_separees()
        {
            Assert.Equal(401, (await IA("tour", cle: "fausse")).Code);
            Assert.Equal(401, (await IA("tour", cle: null)).Code);
            Assert.Equal(401, (await Bot("discord/tour", cle: CleIA)).Code);   // la clé du moteur n'ouvre pas les routes du bot
            Assert.Equal(401, (await _porte.RepondreAsync(new DemandeIA("POST", "/ia/v1/tour", null, CleBot, ""))).Code);
            Assert.Equal(200, (await IA("etat", methode: "GET")).Code);
        }

        // ─── Ce qu'elle lit ─────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Elle_lit_seulement_le_chat_public_douteux_a_partir_de_maintenant()
        {
            Dire(Joueur, "Lina", "vieux message déjà là", EtatMessage.Masque);
            Allumer();
            Assert.Empty(await Tour());   // premier tour : la lecture part de maintenant
            Dire(Joueur, "Lina", "bonjour tout le monde");                                 // normal : pas lu
            Dire(Joueur, "Lina", "t'es un *******", EtatMessage.Masque);                  // masqué par le filtre : lu
            Dire(Joueur, "Lina", "kamas-pas-cher.com", EtatMessage.Lien);                  // lien bloqué : lu
            Dire(Joueur, "Lina", "je sais où tu habites");                                 // passé, mais mot douteux : lu
            Dire(Joueur, "Lina", "appelle le 06 00 00 00 00");                             // numéro de téléphone : lu
            Dire(Joueur, "Lina", "donne-moi ton mot de passe", canal: CanauxChat.Prive);   // privé non signalé : jamais lu
            Dire(Joueur, "Lina", "insulte de muet", EtatMessage.Muet);                     // déjà muet : pas relu
            var messages = await Tour();
            Assert.Equal(new[] { "t'es un *******", "kamas-pas-cher.com", "je sais où tu habites", "appelle le 06 00 00 00 00" },
                messages.Select(m => m.GetProperty("texte").GetString()).ToArray());
            Assert.All(messages, m => Assert.False(m.GetProperty("prive").GetBoolean()));
            Assert.Equal("douteux", messages[2].GetProperty("etatFiltre").GetString());
            Assert.Empty(await Tour());   // rien n'est donné deux fois
            _maintenant = _maintenant.AddMinutes(11);
            Assert.Equal(4, (await Tour()).Count);   // sans réponse après 10 min : redonné
        }

        [Fact]
        public async Task Un_message_prive_signale_est_lu_avec_les_lignes_du_signale()
        {
            Allumer();
            await Tour();
            _signalements.Add(new Signalement(5, _maintenant, "jeu", "chat", 9, 900, "Victime", Joueur, 300, "Lina", "il veut mon mot de passe", 0, 0,
                "nouveau", "", "", 0, null, 0));
            _joints[5] = new List<MessageJoint>
            {
                new(40, MagasinChat.Date(_maintenant), Joueur, "Lina", CanauxChat.Prive, "donne-moi ton mot de passe", "Victime", "envoye"),
                new(41, MagasinChat.Date(_maintenant), 9, "Victime", CanauxChat.Prive, "non merci", "Lina", "envoye"),
            };
            var messages = await Tour();
            var m = Assert.Single(messages);
            Assert.Equal("donne-moi ton mot de passe", m.GetProperty("texte").GetString());
            Assert.True(m.GetProperty("prive").GetBoolean());
            Assert.True(m.GetProperty("signale").GetBoolean());
            Assert.Equal("signalement", m.GetProperty("source").GetString());
        }

        [Fact]
        public async Task Le_tour_donne_au_moteur_les_niveaux_du_panel()
        {
            Allumer();
            _reglages.Changer(ReglagesModerationIA.Niveau2, "insulte, menace", "test");
            var r = Json(await IA("tour"));
            Assert.Contains("insulte", r.GetProperty("niveaux").GetProperty("2").EnumerateArray().Select(e => e.GetString()));
            Assert.Equal(10, r.GetProperty("muet").GetProperty("minutes_min").GetInt32());
        }

        // ─── Les trois niveaux en jeu ───────────────────────────────────────────────────────

        [Fact]
        public async Task Niveau_1_en_jeu_muet_court_rien_a_valider()
        {
            Allumer();
            await Tour();
            Dire(Joueur, "Lina", "t'es un *******", EtatMessage.Masque);
            var r = await Decider((await Tour())[0], "insulte", minutes: 20);
            var d = r.GetProperty("decision");
            Assert.Equal(1, d.GetProperty("niveau").GetInt32());
            var muet = Assert.Single(Actives(Joueur));
            Assert.Equal(GenreRestriction.Muet, muet.Genre);
            Assert.Equal(_maintenant.AddMinutes(20), muet.Fin);
            Assert.StartsWith("mjia:", muet.Source);
            Assert.Empty(_alertes);
            Assert.Empty(_magasin.Decisions("a_valider"));
            Assert.False(Restrictions.Verifier(Joueur, ActionControlee.Parler).Permis);
            Assert.True(Restrictions.Verifier(Joueur, ActionControlee.Echanger).Permis);   // muet seulement
        }

        [Fact]
        public async Task Niveau_1_muet_borne_de_10_min_a_1_h()
        {
            Allumer();
            await Tour();
            Dire(Joueur, "Lina", "*******", EtatMessage.Masque);
            await Decider((await Tour())[0], "insulte", minutes: 600);
            Assert.Equal(_maintenant.AddMinutes(60), Assert.Single(Actives(Joueur)).Fin);
        }

        [Fact]
        public async Task Niveau_2_en_jeu_mise_en_attente_sans_duree_et_alerte()
        {
            Allumer();
            await Tour();
            Dire(Joueur, "Lina", "je sais où tu habites");
            var d = (await Decider((await Tour())[0], "menace")).GetProperty("decision");
            Assert.Equal(2, d.GetProperty("niveau").GetInt32());
            var attente = Assert.Single(Actives(Joueur));
            Assert.Equal(GenreRestriction.Muet, attente.Genre);
            Assert.Null(attente.Fin);   // sans durée : jusqu'à ce que le staff lève
            // Le joueur lit qu'il attend le staff, avec le motif (pas « pendant encore . »).
            string dit = Restrictions.Verifier(Joueur, ActionControlee.Parler).Message("fr", _maintenant);
            Assert.Contains("jusqu'à la décision du staff", dit);
            Assert.Contains("MJ-IA : menace.", dit);
            Assert.Equal(ModerationApi.SujetAlerte, Assert.Single(_alertes).Sujet);
            _maintenant = _maintenant.AddDays(30);
            Assert.Single(Actives(Joueur));   // pas de levée automatique
            Assert.Single(_magasin.Decisions("a_valider"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Lever_une_decision_heritee_preserve_l_autre_attente(bool secondeEnPremier)
        {
            Allumer();
            await Tour();
            Dire(Joueur, "Compte essai", "je sais où tu habites");
            long a = (await Decider((await Tour())[0], "menace")).GetProperty("decision").GetProperty("id").GetInt64();
            _maintenant = _maintenant.AddMinutes(1);
            Dire(Joueur, "Compte essai", "je sais où tu habites encore");
            long b = (await Decider((await Tour())[0], "menace")).GetProperty("decision").GetProperty("id").GetInt64();
            using (var c = new SqliteConnection(_conexion))
            {
                c.Open();
                using var sql = c.CreateCommand();
                sql.CommandText = "DELETE FROM Restrictions WHERE Source = $source;";
                sql.Parameters.AddWithValue("$source", $"mjia:{b}");
                Assert.Equal(1, sql.ExecuteNonQuery());
            }

            long premiere = secondeEnPremier ? b : a;
            long restante = secondeEnPremier ? a : b;
            Assert.True(ModerationApi.Lever(premiere, "staff", "vérifiée").Ok);
            Assert.Equal($"mjia:{restante}", Assert.Single(Actives(Joueur)).Source);
            Assert.True(ModerationApi.Lever(restante, "staff", "vérifiée").Ok);
            Assert.Empty(Actives(Joueur));
        }

        [Fact]
        public async Task Niveau_3_en_jeu_attente_gel_alerte_urgente_et_discord_si_lie()
        {
            Allumer();
            await Tour();
            Dire(Lie, "Kao", "appelle le 06 00 00 00 00");
            var r = await Decider((await Tour())[0], "infos_personnelles");
            Assert.Equal(3, r.GetProperty("decision").GetProperty("niveau").GetInt32());
            var genres = Actives(Lie).Select(x => x.Genre).OrderBy(g => g).ToList();
            Assert.Equal(new[] { GenreRestriction.CompteGele, GenreRestriction.Muet }.OrderBy(g => g), genres);
            Assert.False(Restrictions.Verifier(Lie, ActionControlee.Echanger).Permis);   // gelé : ni échanger, ni vendre
            Assert.Equal(ModerationApi.SujetUrgent, Assert.Single(_alertes).Sujet);
            var t = Assert.Single(_magasin.TachesAFaire(10, 3));
            Assert.Equal((GenreTacheIA.Exclure, DiscordLie, 40320), (t.Genre, t.DiscordId, t.Minutes));
        }

        [Fact]
        public async Task Niveau_3_sans_discord_lie_seulement_le_jeu()
        {
            Allumer();
            await Tour();
            Dire(Joueur, "Lina", "donne-moi ton mot de passe");
            var r = await Decider((await Tour())[0], "arnaque_en_cours");
            Assert.Contains(r.GetProperty("faits").EnumerateArray(), f => f.GetString()!.Contains("pas de compte Discord lié"));
            Assert.Empty(_magasin.TachesAFaire(10, 3));
            Assert.Equal(2, Actives(Joueur).Count);
        }

        [Fact]
        public async Task Le_serveur_recalcule_le_niveau_avec_le_panel()
        {
            Allumer();
            _reglages.Changer(ReglagesModerationIA.Niveau1, "spam", "test");
            _reglages.Changer(ReglagesModerationIA.Niveau3, "infos_personnelles, insulte", "test");
            await Tour();
            Dire(Joueur, "Lina", "*******", EtatMessage.Masque);
            var d = (await Decider((await Tour())[0], "insulte")).GetProperty("decision");
            Assert.Equal(3, d.GetProperty("niveau").GetInt32());
        }

        [Fact]
        public async Task Jamais_de_bannissement_meme_si_on_le_regle()
        {
            Allumer();
            _reglages.Changer(ReglagesModerationIA.Actions1, "masquer, bannir, expulser, muet", "test");
            _reglages.Changer(ReglagesModerationIA.Actions3, "bannir", "test");
            Assert.DoesNotContain("bannir", ModerationApi.ActionsDe(1));
            Assert.Equal(new[] { "mise_en_attente", "gel_compte" }, ModerationApi.ActionsDe(3));
            Assert.All(ModerationApi.ActionsPermises, a => Assert.DoesNotContain("ban", a));
            await Tour();
            Dire(Joueur, "Lina", "*******", EtatMessage.Masque);
            var d = (await Decider((await Tour())[0], "insulte")).GetProperty("decision");
            Assert.DoesNotContain("bannir", d.GetProperty("actions").GetString()!.Split(','));
            Assert.Equal(GenreRestriction.Muet, Assert.Single(Actives(Joueur)).Genre);
        }

        [Fact]
        public async Task Rien_incertain_ou_categorie_hors_niveaux_ne_fait_rien()
        {
            Allumer();
            await Tour();
            Dire(Joueur, "Lina", "*******", EtatMessage.Masque);
            Dire(Joueur, "Lina", "**", EtatMessage.Masque);
            Dire(Joueur, "Lina", "***", EtatMessage.Masque);
            var m = await Tour();
            await IA("decision", JsonSerializer.Serialize(new { message = m[0].GetProperty("id").GetString(), statut = "incertain", categorie = "menace", confiance = 0.3 }));
            await IA("decision", JsonSerializer.Serialize(new { message = m[1].GetProperty("id").GetString(), statut = "decide", categorie = "aucune", confiance = 0.9 }));
            await IA("decision", JsonSerializer.Serialize(new { message = m[2].GetProperty("id").GetString(), statut = "decide", categorie = "bannissement", confiance = 0.99 }));
            Assert.Empty(Actives(Joueur));
            Assert.Empty(_alertes);
            Assert.Single(_magasin.Decisions("incertaines"));
            Assert.Equal(409, (await IA("decision", JsonSerializer.Serialize(new { message = m[0].GetProperty("id").GetString(), statut = "decide", categorie = "menace" }))).Code);
        }

        // ─── Discord ────────────────────────────────────────────────────────────────────────

        private async Task<JsonElement> DepuisDiscord(string discord, string texte, string messageId)
        {
            var b = Json(await Bot("discord/message", JsonSerializer.Serialize(new { discordId = discord, pseudo = "Membre", salon = "general", messageId, texte })));
            Assert.True(b.GetProperty("pris").GetBoolean());
            return (await Tour()).Single(m => m.GetProperty("source").GetString() == "discord");
        }

        [Fact]
        public async Task Discord_niveau_1_message_supprime_et_exclusion_courte_le_jeu_n_est_pas_touche()
        {
            Allumer();
            await Tour();
            var m = await DepuisDiscord(DiscordLie, "fdp", "m1");
            Assert.Equal(Lie, m.GetProperty("compte").GetInt64());
            await Decider(m, "insulte");
            var taches = _magasin.TachesAFaire(10, 3);
            Assert.Equal(new[] { GenreTacheIA.Supprimer, GenreTacheIA.Exclure }, taches.Select(t => t.Genre).ToArray());
            Assert.Equal("m1", taches[0].MessageDiscord);
            Assert.Equal(10, taches[1].Minutes);
            Assert.Empty(Actives(Lie));   // chacun chez soi : faute sur Discord, bloqué sur Discord
        }

        [Fact]
        public async Task Discord_niveau_3_d_un_compte_lie_bloque_aussi_le_jeu()
        {
            Allumer();
            await Tour();
            var m = await DepuisDiscord(DiscordLie, "il habite au 3 avenue Inventée", "m2");
            await Decider(m, "infos_personnelles");
            Assert.Equal(2, Actives(Lie).Count);
            Assert.Contains(_magasin.TachesAFaire(10, 3), t => t.Genre == GenreTacheIA.Exclure && t.Minutes == 40320);
        }

        [Fact]
        public async Task Discord_sans_lien_seulement_discord_et_le_bot_rend_compte()
        {
            Allumer();
            await Tour();
            var m = await DepuisDiscord(DiscordSeul, "je sais où tu vis", "m3");
            Assert.Equal(0, m.GetProperty("compte").GetInt64());
            await Decider(m, "menace");
            var taches = Json(await Bot("discord/tour")).GetProperty("taches").EnumerateArray().ToList();
            Assert.Equal(2, taches.Count);
            long id = taches[1].GetProperty("id").GetInt64();
            Assert.Equal(200, (await Bot($"discord/taches/{id}", "{\"ok\":true,\"message\":\"exclu\"}")).Code);
            Assert.Single(Json(await Bot("discord/tour")).GetProperty("taches").EnumerateArray());
            Assert.Equal(404, (await Bot("discord/taches/999", "{\"ok\":true}")).Code);
            Assert.Single(_alertes);
        }

        [Fact]
        public async Task Un_geste_discord_rate_trois_fois_passe_en_echec()
        {
            Allumer();
            await Tour();
            await Decider(await DepuisDiscord(DiscordSeul, "fdp", "m4"), "insulte");
            long id = _magasin.TachesAFaire(10, 3)[0].Id;
            for (int i = 0; i < 3; i++) await Bot($"discord/taches/{id}", "{\"ok\":false,\"message\":\"refus\"}");
            Assert.Equal("echec", _magasin.Tache(id)!.Etat);
        }

        // ─── Le staff : lever, juger (pas de levée automatique) ─────────────────────────────

        private async Task<long> PoserNiveau3()
        {
            Allumer();
            await Tour();
            Dire(Lie, "Kao", "appelle le 06 00 00 00 00");
            return (await Decider((await Tour())[0], "infos_personnelles")).GetProperty("decision").GetProperty("id").GetInt64();
        }

        [Fact]
        public async Task Le_staff_leve_une_mise_en_attente_jeu_et_discord()
        {
            long id = await PoserNiveau3();
            Assert.Equal(403, (await Panel("POST", $"decisions/{id}/lever", "jeton-joueur", "{\"motif\":\"x\"}")).Code);
            var r = await Panel("POST", $"decisions/{id}/lever", "jeton-modo", "{\"motif\":\"vérifié : numéro inventé\"}");
            Assert.True(r.Code == 200, r.Json);
            Assert.Empty(Actives(Lie));
            Assert.Contains(_magasin.TachesAFaire(10, 3), t => t.Genre == GenreTacheIA.Lever && t.DiscordId == DiscordLie);
            Assert.NotEqual("", _magasin.Decision(id)!.LeveeLe);
            Assert.Equal(409, (await Panel("POST", $"decisions/{id}/lever", "jeton-modo", "{\"motif\":\"x\"}")).Code);
            Assert.Contains(_staff.Dernieres(50), l => l.Action == "mjia.lever");
        }

        [Fact]
        public async Task Elle_s_est_trompee_leve_tout_elle_avait_raison_garde()
        {
            long id = await PoserNiveau3();
            var r = Json(await Panel("POST", $"decisions/{id}/verdict", "jeton-modo", "{\"verdict\":\"erreur\",\"note\":\"faux numéro\"}"));
            Assert.Equal("erreur", r.GetProperty("decision").GetProperty("verdict").GetString());
            Assert.Empty(Actives(Lie));

            Dire(Joueur, "Lina", "*******", EtatMessage.Masque);
            long id2 = (await Decider((await Tour())[0], "insulte")).GetProperty("decision").GetProperty("id").GetInt64();
            await Panel("POST", $"decisions/{id2}/verdict", "jeton-modo", "{\"verdict\":\"raison\"}");
            Assert.Single(Actives(Joueur));
            Assert.Equal(400, (await Panel("POST", $"decisions/{id2}/verdict", "jeton-modo", "{\"verdict\":\"peut-etre\"}")).Code);
            var resume = Json(await Panel("GET", "resume", "jeton-modo")).GetProperty("chiffres");
            Assert.Equal(1, resume.GetProperty("raison").GetInt64());
            Assert.Equal(1, resume.GetProperty("erreur").GetInt64());
        }

        [Fact]
        public async Task Le_panel_cache_le_texte_d_un_prive_sauf_avec_son_droit()
        {
            Allumer();
            await Tour();
            _signalements.Add(new Signalement(6, _maintenant, "jeu", "chat", 9, 900, "Victime", Joueur, 300, "Lina", "arnaque", 0, 0, "nouveau", "", "", 0, null, 0));
            _joints[6] = new List<MessageJoint> { new(50, MagasinChat.Date(_maintenant), Joueur, "Lina", CanauxChat.Prive, "donne-moi ton mot de passe", "Victime", "envoye") };
            long id = (await Decider((await Tour())[0], "arnaque_en_cours")).GetProperty("decision").GetProperty("id").GetInt64();
            var liste = Json(await Panel("GET", "decisions", "jeton-admin")).GetProperty("decisions").EnumerateArray().ToList();
            Assert.Equal("", Assert.Single(liste).GetProperty("texte").GetString());
            Assert.True(liste[0].GetProperty("prive").GetBoolean());
            var detail = await Panel("GET", $"decisions/{id}", "jeton-admin");
            Assert.Contains("donne-moi ton mot de passe", detail.Json);
            Assert.Contains(_staff.Dernieres(50), l => l.Action == "mjia.lire_prive");
            Assert.Equal(403, (await Panel("GET", "decisions", "jeton-joueur")).Code);
        }
    }
}

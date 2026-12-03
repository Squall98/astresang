using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.SignalementsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Tests.Admin;
using AstresangFix.Astresang;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Les boutons « Signaler » du jeu (étape DL-05) : la route <c>/api/lanceur/v1/signalements</c>
    /// (<c>Network\LauncherApi\Signalements.cs</c>), branchée sur la vraie entrée des signalements
    /// (<c>ServiceSignalements.DepuisLeMod</c>, DP-44) et sur un vrai journal des combats ; la partie du mod sans le jeu
    /// (<c>AstresangFix\Astresang\Signaler.Paquet.cs</c>). Le jeu n'est pas lancé : les fenêtres elles-mêmes se prouvent en jeu.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SignalerJoueurTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const string CleDuJeu = "cle-du-jeu-de-test-dl05";
        private const long Auteur = 10, PersoAuteur = 1000;
        private const long Cible = 20, PersoCible = 2000;
        private const long Autre = 30, PersoAutre = 3000;
        private const long Carte = 154010883;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dl05-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinSignalements _magasin;
        private readonly MagasinChat _chat;
        private readonly MagasinCombats _combats;
        private readonly MagasinJournalStaff _staff;
        private readonly ServiceReglages _reglages;
        private readonly Func<long, SignalementsLanceur.PersonnageVu?> _persoAvant = SignalementsLanceur.PersonnageDe;
        private readonly Action<long, string> _direAvant = SignalementsLanceur.Dire;
        private readonly List<(long Perso, string Texte)> _dits = new();
        private DateTime _maintenant = new(2026, 11, 19, 21, 0, 0, DateTimeKind.Utc);
        private long _enCours;

        private static readonly Dictionary<string, PersonnageSignale> Persos = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Zorko"] = new(PersoAuteur, Auteur, "Zorko"),
            ["Brutus"] = new(PersoCible, Cible, "Brutus"),
            ["Lina"] = new(PersoAutre, Autre, "Lina"),
            ["Zorko-Bis"] = new(PersoAuteur + 1, Auteur, "Zorko-Bis"),
        };

        public SignalerJoueurTests()
        {
            Directory.CreateDirectory(_dossier);
            string conexion = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(conexion))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');";
                t.ExecuteNonQuery();
            }
            Restrictions.Actuel = new Restrictions(conexion, () => _maintenant);
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);

            _chat = new MagasinChat(Path.Combine(_dossier, "chat.db"), direct: true);
            ServiceChat.Brancher(_chat, null);
            ServiceSanctions.PourLesTests(new MagasinSanctions(conexion), () => _maintenant, p => p / 100, (_, _) => { }, (_, _) => { });

            _magasin = new MagasinSignalements(conexion);
            ServiceSignalements.PourLesTests(_magasin, () => _maintenant,
                nom => Persos.TryGetValue(nom, out var p) ? p : null,
                id => Persos.Values.FirstOrDefault(p => p.Personnage == id),
                compte => Persos.Values.Where(p => p.Compte == compte).Select(p => p.Personnage).ToHashSet(),
                (_, _, _) => { });
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);

            _combats = new MagasinCombats(Path.Combine(_dossier, "combats.db"), Path.Combine(_dossier, "archives"), () => _maintenant);
            _combats.Preparer();

            SignalementsLanceur.Oublier();
            SignalementsLanceur.Horloge = () => _maintenant;
            SignalementsLanceur.CompteDeLaCleJeu = cle => cle == CleDuJeu ? Auteur : 0;
            SignalementsLanceur.PersonnageDe = c => c == Auteur ? new SignalementsLanceur.PersonnageVu(PersoAuteur, "Zorko", Carte, "fr") : null;
            SignalementsLanceur.CombatEnCoursDe = _ => _enCours;
            SignalementsLanceur.Combats = () => _combats;
            SignalementsLanceur.Dire = (p, t) => { lock (_dits) _dits.Add((p, t)); };
        }

        public void Dispose()
        {
            SignalementsLanceur.Oublier();
            SignalementsLanceur.Horloge = () => DateTime.UtcNow;
            SignalementsLanceur.CompteDeLaCleJeu = cle => ClientLaunchRegistry.ResolveToken(cle);
            SignalementsLanceur.CombatEnCoursDe = JournalCombats.CombatEnCoursDe;
            SignalementsLanceur.Combats = () => JournalCombats.Magasin;
            SignalementsLanceur.PersonnageDe = _persoAvant;
            SignalementsLanceur.Dire = _direAvant;
            ServiceSignalements.PourLesTests(null);
            ServiceSanctions.PourLesTests(null);
            ServiceChat.Brancher(null, null);
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            _chat.Dispose();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────

        private static ControlApi.Respuesta Poster(string corps, string metodo = "POST", string route = SignalementsLanceur.Route)
            => SignalementsLanceur.Responder(route, metodo, corps, "127.0.0.1");

        private static ControlApi.Respuesta Envoyer(long cible, string lieu, string raison = "Il insulte tout le groupe", string cle = CleDuJeu, string langue = "")
            => Poster(PaquetSignaler.Corps(cle, cible, lieu, raison, langue));

        private static JsonElement Json(ControlApi.Respuesta r) => JsonDocument.Parse(r.Json).RootElement;

        /// <summary>Un combat noté dans le journal des combats (comme JournalCombats l'écrit), fini <paramref name="finiIlYa"/> avant.</summary>
        private void Combat(long id, TimeSpan finiIlYa, params long[] personnages)
        {
            _combats.Ouvrir(id, 500 + id, "pvm", personnages.Length > 1, Carte, Carte, _maintenant - finiIlYa - TimeSpan.FromMinutes(3),
                personnages.Select((p, i) => new Combattant(p, "P" + p, 0, false, 0, 0, 100, p, 100 + i, "{}")), personnages);
            _combats.Fermer(id, _maintenant - finiIlYa, "0", 4);
        }

        private Task<ReponseAdmin> Panel(string route = "", string requete = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin("GET", "/admin/v1/signalements" + route, requete, CleApi, "jeton-modo", ""));

        // ─── La preuve : de la fin de combat à la page Signalements du panel ────────────────

        [Fact]
        public async Task Signaler_depuis_la_fin_de_combat_joint_le_combat_le_marque_et_arrive_au_panel()
        {
            Combat(41, TimeSpan.FromMinutes(40), PersoAuteur, PersoCible);   // trop vieux
            Combat(42, TimeSpan.FromMinutes(2), PersoAuteur, PersoCible);    // celui qu'on vient de finir
            Combat(43, TimeSpan.FromMinutes(1), PersoAuteur, PersoAutre);    // plus récent, mais sans la cible

            var r = Envoyer(PersoCible, PaquetSignaler.Combat, "Il a abandonné le groupe exprès");
            Assert.Equal(200, r.Codigo);
            var j = Json(r);
            Assert.True(j.GetProperty("bien").GetBoolean(), r.Json);
            Assert.Equal("combat", j.GetProperty("lieu").GetString());
            Assert.Equal(42, j.GetProperty("combat").GetInt64());

            // En base : source jeu, lieu combat, combat 42, le personnage visé ; l'auteur est celui de la session.
            var s = _magasin.Lire(j.GetProperty("id").GetInt64())!;
            Assert.Equal(SourceSignalement.Jeu, s.Source);
            Assert.Equal(LieuSignalement.Combat, s.Lieu);
            Assert.Equal(42, s.Combat);
            Assert.Equal(PersoCible, s.PersonnageCible);
            Assert.Equal(PersoAuteur, s.PersonnageAuteur);
            Assert.Equal(Carte, s.Carte);

            // Le journal des combats le sait (gardé 30 jours au lieu de 15) ; les autres combats non.
            Assert.Equal(_maintenant, _combats.Lire(42)!.SignaleLe);
            Assert.Null(_combats.Lire(41)!.SignaleLe);
            Assert.Null(_combats.Lire(43)!.SignaleLe);

            // Le joueur lit la réponse dans le chat du jeu.
            Assert.Contains(_dits, d => d.Perso == PersoAuteur && d.Texte == j.GetProperty("message").GetString());

            // La page Signalements du panel : le signalement y est, rangé « Fin de combat », avec son combat.
            var liste = await Panel(requete: "etat=nouveau");
            Assert.Equal(200, liste.Code);
            var vu = JsonDocument.Parse(liste.Json).RootElement.GetProperty("signalements")[0];
            Assert.Equal("combat", vu.GetProperty("lieu").GetString());
            Assert.Equal(LieuSignalement.Nom(LieuSignalement.Combat), vu.GetProperty("nomLieu").GetString());
            Assert.Equal(42, vu.GetProperty("combat").GetInt64());
            Assert.Equal("Brutus", vu.GetProperty("cible").GetProperty("nom").GetString());
            Assert.Equal("jeu", vu.GetProperty("source").GetString());
        }

        [Fact]
        public void Un_combat_en_cours_avec_la_cible_passe_devant_les_combats_finis()
        {
            Combat(50, TimeSpan.FromMinutes(5), PersoAuteur, PersoCible);
            Combat(52, TimeSpan.FromMinutes(2), PersoAuteur, PersoAutre);
            // Le joueur est dans un combat en cours sans la cible (n° 52 n'a pas Brutus) : on prend le dernier fini avec elle.
            _enCours = 52;
            Assert.Equal(50, SignalementsLanceur.CombatCommun(PersoAuteur, PersoCible, _maintenant));

            // Un combat en cours avec la cible passe devant.
            _combats.Ouvrir(51, 551, "pvm", true, Carte, Carte, _maintenant.AddMinutes(-1),
                new[] { new Combattant(PersoAuteur, "Zorko", 0, false, 0, 0, 100, PersoAuteur, 1, "{}"),
                        new Combattant(PersoCible, "Brutus", 0, false, 0, 0, 100, PersoCible, 2, "{}") },
                new[] { PersoAuteur, PersoCible });
            _enCours = 51;
            Assert.Equal(51, SignalementsLanceur.CombatCommun(PersoAuteur, PersoCible, _maintenant));

            Assert.Equal(52, SignalementsLanceur.CombatCommun(PersoAuteur, PersoAutre, _maintenant));
            Assert.Equal(0, SignalementsLanceur.CombatCommun(PersoAuteur, 4242, _maintenant));
            Assert.Equal(0, SignalementsLanceur.CombatCommun(PersoAuteur, 0, _maintenant));
        }

        [Fact]
        public void Sans_combat_commun_un_signalement_de_combat_est_range_dans_le_monde()
        {
            Combat(60, TimeSpan.FromMinutes(5), PersoAuteur, PersoAutre);
            var j = Json(Envoyer(PersoCible, PaquetSignaler.Combat));
            Assert.True(j.GetProperty("bien").GetBoolean());
            Assert.Equal("monde", j.GetProperty("lieu").GetString());
            Assert.Equal(0, j.GetProperty("combat").GetInt64());
            var s = _magasin.Lire(j.GetProperty("id").GetInt64())!;
            Assert.Equal(LieuSignalement.Monde, s.Lieu);
            Assert.Equal(0, s.Combat);
            Assert.Null(_combats.Lire(60)!.SignaleLe);
        }

        [Fact]
        public void Le_chat_et_le_monde_gardent_leur_lieu_sans_combat()
        {
            Combat(70, TimeSpan.FromMinutes(1), PersoAuteur, PersoCible);
            var chat = Json(Envoyer(PersoCible, PaquetSignaler.Chat, "Insultes dans le canal général"));
            Assert.True(chat.GetProperty("bien").GetBoolean(), chat.GetRawText());
            Assert.Equal(LieuSignalement.Chat, _magasin.Lire(chat.GetProperty("id").GetInt64())!.Lieu);
            Assert.Equal(0, _magasin.Lire(chat.GetProperty("id").GetInt64())!.Combat);

            var monde = Json(Envoyer(PersoAutre, PaquetSignaler.Monde, "Il bloque l'entrée du donjon"));
            Assert.True(monde.GetProperty("bien").GetBoolean());
            Assert.Equal(LieuSignalement.Monde, _magasin.Lire(monde.GetProperty("id").GetInt64())!.Lieu);
            Assert.Null(_combats.Lire(70)!.SignaleLe);
        }

        [Fact]
        public void Les_regles_de_signaler_restent_celles_du_serveur()
        {
            // Lieu inconnu, soi-même, personnage inconnu, raison trop courte : refus avec la phrase du serveur.
            var lieu = Envoyer(PersoCible, "ailleurs");
            Assert.Equal(400, lieu.Codigo);
            Assert.Equal("lieu", Json(lieu).GetProperty("code").GetString());
            Assert.Equal(404, Envoyer(PersoAuteur + 1, PaquetSignaler.Monde).Codigo);
            Assert.Equal("soi", Json(Envoyer(PersoAuteur + 1, PaquetSignaler.Monde)).GetProperty("code").GetString());
            Assert.Equal("joueur", Json(Envoyer(4242, PaquetSignaler.Chat)).GetProperty("code").GetString());
            Assert.Equal("raison", Json(Envoyer(PersoCible, PaquetSignaler.Chat, "x")).GetProperty("code").GetString());

            // Le même joueur une fois tant que ce n'est pas jugé (la limite de 3 par 24 h : test suivant).
            Assert.True(Json(Envoyer(PersoCible, PaquetSignaler.Chat)).GetProperty("bien").GetBoolean());
            var deja = Envoyer(PersoCible, PaquetSignaler.Monde);
            Assert.Equal(409, deja.Codigo);
            Assert.Equal("deja", Json(deja).GetProperty("code").GetString());
            // Chaque refus est dit au joueur dans le jeu.
            Assert.True(_dits.Count >= 6);
            Assert.All(_dits, d => Assert.Equal(PersoAuteur, d.Perso));
        }

        [Fact]
        public void La_limite_de_trois_par_jour_vaut_aussi_pour_les_boutons()
        {
            Persos["Un"] = new(5001, 51, "Un");
            Persos["Deux"] = new(5002, 52, "Deux");
            Persos["Trois"] = new(5003, 53, "Trois");
            Persos["Quatre"] = new(5004, 54, "Quatre");
            try
            {
                foreach (long p in new long[] { 5001, 5002, 5003 })
                    Assert.True(Json(Envoyer(p, PaquetSignaler.Chat)).GetProperty("bien").GetBoolean());
                var r = Envoyer(5004, PaquetSignaler.Chat);
                Assert.Equal(429, r.Codigo);
                Assert.Equal("limite", Json(r).GetProperty("code").GetString());
                Assert.False(string.IsNullOrWhiteSpace(Json(r).GetProperty("message").GetString()));
            }
            finally { foreach (var n in new[] { "Un", "Deux", "Trois", "Quatre" }) Persos.Remove(n); }
        }

        [Fact]
        public void Qui_signale_est_celui_de_la_session_jamais_celui_que_dit_le_jeu()
        {
            // Pas de clé, mauvaise clé : 401 ; clé bonne mais personne en jeu : 409.
            Assert.Equal(401, Envoyer(PersoCible, PaquetSignaler.Chat, cle: "").Codigo);
            Assert.Equal(401, Envoyer(PersoCible, PaquetSignaler.Chat, cle: "pas-la-bonne").Codigo);
            var avant = SignalementsLanceur.PersonnageDe;
            try
            {
                SignalementsLanceur.PersonnageDe = _ => null;
                var r = Envoyer(PersoCible, PaquetSignaler.Chat);
                Assert.Equal(409, r.Codigo);
                Assert.Equal("personnage", Json(r).GetProperty("code").GetString());
            }
            finally { SignalementsLanceur.PersonnageDe = avant; }

            // Un auteur glissé dans le corps est ignoré.
            var corps = "{\"cleJeu\":\"" + CleDuJeu + "\",\"cible\":\"2000\",\"lieu\":\"chat\",\"raison\":\"Spam en boucle\",\"compte\":30,\"personnage\":3000,\"nomAuteur\":\"Lina\"}";
            var j = Json(Poster(corps));
            Assert.True(j.GetProperty("bien").GetBoolean());
            var s = _magasin.Lire(j.GetProperty("id").GetInt64())!;
            Assert.Equal(Auteur, s.CompteAuteur);
            Assert.Equal("Zorko", s.NomAuteur);

            // Le numéro de la cible en nombre JSON est lu aussi.
            Persos["Nombre"] = new(6000, 60, "Nombre");
            try
            {
                var n = Json(Poster("{\"cleJeu\":\"" + CleDuJeu + "\",\"cible\":6000,\"lieu\":\"monde\",\"raison\":\"Il vole les monstres\"}"));
                Assert.True(n.GetProperty("bien").GetBoolean(), n.GetRawText());
            }
            finally { Persos.Remove("Nombre"); }
        }

        [Fact]
        public void La_route_refuse_proprement_ce_qui_n_est_pas_un_signalement()
        {
            Assert.Equal(405, Poster("{}", "GET").Codigo);
            Assert.Equal(404, Poster("{}", route: SignalementsLanceur.Route + "/autre").Codigo);
            Assert.Equal(400, Poster("pas du json").Codigo);
            Assert.Equal(400, Poster("[1,2]").Codigo);
            Assert.True(SignalementsLanceur.EstAMoi(SignalementsLanceur.Route));
            Assert.False(SignalementsLanceur.EstAMoi("v1/signalementsx"));
            Assert.Equal("/api/lanceur/v1/signalements", SignalementsLanceur.CheminHaapi);

            // Coupé dans le panel : 403, rien d'enregistré.
            _reglages.Changer(ReglagesSignalementsJeu.Actif, "false", "test");
            var r = Envoyer(PersoCible, PaquetSignaler.Chat);
            Assert.Equal(403, r.Codigo);
            Assert.Equal("coupe", Json(r).GetProperty("code").GetString());
            Assert.Empty(_magasin.Derniers(10));
        }

        [Fact]
        public void La_garde_contre_un_mod_qui_boucle_compte_aussi_les_refus()
        {
            _reglages.Changer(ReglagesSignalementsJeu.EssaisParHeure, "2", "test");
            Envoyer(4242, PaquetSignaler.Chat);
            Envoyer(4242, PaquetSignaler.Chat);
            var r = Envoyer(PersoCible, PaquetSignaler.Chat);
            Assert.Equal(429, r.Codigo);
            Assert.Equal("essais", Json(r).GetProperty("code").GetString());
            _maintenant = _maintenant.AddMinutes(61);
            Assert.True(Json(Envoyer(PersoCible, PaquetSignaler.Chat)).GetProperty("bien").GetBoolean());
        }

        [Fact]
        public void Le_joueur_n_est_pas_prevenu_dans_le_jeu_si_le_reglage_est_coupe_et_la_langue_de_la_session_sert()
        {
            _reglages.Changer(ReglagesSignalementsJeu.DireEnJeu, "false", "test");
            Assert.True(Json(Envoyer(PersoCible, PaquetSignaler.Chat)).GetProperty("bien").GetBoolean());
            Assert.Empty(_dits);

            var avant = SignalementsLanceur.PersonnageDe;
            try
            {
                SignalementsLanceur.PersonnageDe = c => c == Auteur ? new SignalementsLanceur.PersonnageVu(PersoAuteur, "Zorko", Carte, "en") : null;
                string en = Json(Envoyer(4242, PaquetSignaler.Chat)).GetProperty("message").GetString()!;
                string fr = Json(Envoyer(4242, PaquetSignaler.Chat, langue: "fr")).GetProperty("message").GetString()!;
                Assert.NotEqual(fr, en);
            }
            finally { SignalementsLanceur.PersonnageDe = avant; }
        }

        [Fact]
        public void Le_mod_recoit_ses_reglages_par_le_canal()
        {
            var r = ReglagesSignalerJoueur.Lire(JsonSerializer.Serialize(ModuleSignalementsJeu.PourLeMod()));
            Assert.True(r.DuServeur);
            Assert.True(r.Actif);
            Assert.True(r.CacherCategories);
            Assert.Equal(SignalementsLanceur.CheminHaapi, r.Route);

            _reglages.Changer(ReglagesSignalementsJeu.CacherCategories, "false", "test");
            _reglages.Changer(ReglagesSignalementsJeu.Actif, "false", "test");
            r = ReglagesSignalerJoueur.Lire(JsonSerializer.Serialize(ModuleSignalementsJeu.PourLeMod()));
            Assert.False(r.Actif);
            Assert.False(r.CacherCategories);

            // Serveur muet ou réponse abîmée : valeurs de repli.
            var repli = ReglagesSignalerJoueur.Lire(null);
            Assert.False(repli.DuServeur);
            Assert.True(repli.Actif);
            Assert.Equal("/api/lanceur/v1/signalements", repli.Route);
            Assert.Equal("/api/lanceur/v1/signalements", ReglagesSignalerJoueur.Lire("{\"route\":\"http://ailleurs\"}").Route);
            Assert.False(ReglagesSignalerJoueur.Lire("pas du json").DuServeur);
        }

        [Fact]
        public void Le_lieu_vient_de_l_endroit_ou_le_menu_du_joueur_a_ete_construit()
        {
            // Les constructeurs du menu du joueur du client 3.6.10.11 (types de leurs paramètres).
            Assert.Equal("chat", PaquetSignaler.LieuDuConstructeur(new[] { "String", "fdf", "Int64", "Boolean", "eih", "jo", "PlayerHyperlinkTextWrapper", "Int32", "Boolean", "Boolean", "Boolean", "Boolean" }));
            Assert.Equal("chat", PaquetSignaler.LieuDuConstructeur(new[] { "EntityInfo", "PlayerHyperlinkTextWrapper", "fdf" }));
            Assert.Equal("monde", PaquetSignaler.LieuDuConstructeur(new[] { "EntityInfo", "Entity", "fdf" }));
            Assert.Equal("combat", PaquetSignaler.LieuDuConstructeur(new[] { "EntityInfo", "ii", "fdf" }));
            Assert.Equal("combat", PaquetSignaler.LieuDuConstructeur(new[] { "EntityInfo", "fdf", "Boolean", "Boolean" }));
            Assert.Equal("combat", PaquetSignaler.LieuDuConstructeur(null));
        }

        [Fact]
        public void Le_corps_et_la_reponse_du_mod()
        {
            string longue = new string('a', 2500);
            var c = JsonDocument.Parse(PaquetSignaler.Corps("cle", 1234567890123, "combat", "  " + longue + "  ", "")).RootElement;
            Assert.Equal("1234567890123", c.GetProperty("cible").GetString());   // en texte : exact
            Assert.Equal(PaquetSignaler.RaisonMax, c.GetProperty("raison").GetString()!.Length);
            Assert.Equal("", c.GetProperty("langue").GetString());
            Assert.Equal("es", JsonDocument.Parse(PaquetSignaler.Corps("cle", 1, "chat", "x", " ES ")).RootElement.GetProperty("langue").GetString());

            var lu = PaquetSignaler.LireReponse("{\"bien\":true,\"code\":\"\",\"message\":\"Signalement n° 7 envoyé\",\"id\":7,\"lieu\":\"combat\"}");
            Assert.True(lu.Bien);
            Assert.Equal(7, lu.Id);
            Assert.Equal("combat", lu.Lieu);
            var non = PaquetSignaler.LireReponse("{\"bien\":false,\"code\":\"limite\",\"message\":\"…\"}");
            Assert.False(non.Bien);
            Assert.Equal("limite", non.Code);
            Assert.False(PaquetSignaler.LireReponse("").Bien);
            Assert.False(PaquetSignaler.LireReponse("<html>").Bien);
        }

        [Fact]
        public void Les_phrases_de_la_route_sont_dans_le_fichier_dans_les_trois_langues()
        {
            string chemin = Path.Combine(Racine(), "datos", TextesSignalementsJeu.Fichier);
            Assert.True(File.Exists(chemin), chemin);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesSignalementsJeu.Cles)
                    Assert.False(string.IsNullOrWhiteSpace(phrases.GetProperty(cle).GetString()), $"{langue}/{cle}");
            }

            // Le fichier passe devant le code.
            string copie = Path.Combine(_dossier, TextesSignalementsJeu.Fichier);
            File.WriteAllText(copie, "{\"fr\":{\"signaler_jeu.session\":\"Phrase du fichier\"}}");
            TextesSignalementsJeu.CheminForce = copie;
            try
            {
                Assert.Equal("Phrase du fichier", TextesSignalementsJeu.Get("fr", TextesSignalementsJeu.Session));
                Assert.Equal("Phrase du fichier", TextesSignalementsJeu.Get("de", TextesSignalementsJeu.Session));
                Assert.Equal("Trop d'envois cette heure-ci (5) : réessayez plus tard.", TextesSignalementsJeu.Get("fr", TextesSignalementsJeu.Essais, 5));
            }
            finally { TextesSignalementsJeu.CheminForce = null; }
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Astresang.sln");
        }
    }
}

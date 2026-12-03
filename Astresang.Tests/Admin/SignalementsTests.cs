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
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Les signalements des joueurs (étape DP-22) : <c>.signaler</c>, les messages joints, 3 par jour, pas soi-même ni deux
    /// fois le même, le score de fiabilité des deux côtés, les routes du panel (juger, sanctionner d'un geste, messages privés
    /// au seul droit « Lire les messages privés ») et celles du site.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SignalementsTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const long Auteur = 10, PersoAuteur = 1000;
        private const long Cible = 20, PersoCible = 2000;
        private const long Autre = 30, PersoAutre = 3000;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "signalements-" + Guid.NewGuid().ToString("N"));
        private readonly string _conexion;
        private readonly MagasinSignalements _magasin;
        private readonly MagasinSanctions _sanctions;
        private readonly MagasinChat _chat;
        private readonly MagasinJournalStaff _staff;
        private readonly List<string> _alertes = new();
        private DateTime _maintenant = new(2026, 11, 8, 3, 0, 0, DateTimeKind.Utc);

        private static readonly Dictionary<string, PersonnageSignale> Persos = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Zorko"] = new(PersoAuteur, Auteur, "Zorko"),
            ["Brutus"] = new(PersoCible, Cible, "Brutus"),
            ["Lina"] = new(PersoAutre, Autre, "Lina"),
            ["Zorko-Bis"] = new(PersoAuteur + 1, Auteur, "Zorko-Bis"),
        };

        public SignalementsTests()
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

            _sanctions = new MagasinSanctions(_conexion);
            ServiceSanctions.PourLesTests(_sanctions, () => _maintenant, p => p / 100, (_, _) => { }, (_, _) => { });

            _magasin = new MagasinSignalements(_conexion);
            ServiceSignalements.PourLesTests(_magasin, () => _maintenant,
                nom => Persos.TryGetValue(nom, out var p) ? p : null,
                id => Persos.Values.FirstOrDefault(p => p.Personnage == id),
                compte => Persos.Values.Where(p => p.Compte == compte).Select(p => p.Personnage).ToHashSet(),
                (texte, _, _) => { lock (_alertes) _alertes.Add(texte); });

            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
        }

        public void Dispose()
        {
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

        private void Dire(long compte, long perso, string nom, string texte, int canal = CanauxChat.General, long cible = 0, string cibleNom = "", int ilYaMinutes = 1)
            => _chat.Deposer(new LigneChat(0, MagasinChat.Date(_maintenant.AddMinutes(-ilYaMinutes)), compte, perso, nom, canal, texte, texte, cible, cibleNom, 0, EtatMessage.Envoye));

        private static DemandeSignalement Demande(string cible, string raison = "Insultes en boucle", long auteur = Auteur, string source = SourceSignalement.Jeu)
            => new(source, LieuSignalement.Commande, auteur, auteur * 100, "Zorko", cible, raison, 154010883);

        [Fact]
        public void Un_signalement_part_avec_les_derniers_messages_des_deux_et_leurs_seuls_messages_prives()
        {
            Dire(Cible, PersoCible, "Brutus", "t'es nul, quitte le jeu", ilYaMinutes: 5);
            Dire(Auteur, PersoAuteur, "Zorko", "arrête stp", ilYaMinutes: 4);
            Dire(Cible, PersoCible, "Brutus", "je vais te pourrir", CanauxChat.Prive, PersoAuteur, "Zorko", ilYaMinutes: 3);
            Dire(Autre, PersoAutre, "Lina", "vends dofus", CanauxChat.Commerce, ilYaMinutes: 2);
            Dire(Auteur, PersoAuteur, "Zorko", "rdv ce soir", CanauxChat.Prive, PersoAutre, "Lina", ilYaMinutes: 2);
            Dire(Cible, PersoCible, "Brutus", "vieux message", ilYaMinutes: 60 * 30);

            var r = ServiceSignalements.Deposer(Demande("brutus"));
            Assert.True(r.Ok, r.Message);
            Assert.Equal(3, r.Messages);
            Assert.Equal(2, r.Restants);
            Assert.Contains("Signalement n° 1 sur Brutus envoyé", r.Message);

            var s = _magasin.Lire(r.Id)!;
            Assert.Equal(Cible, s.CompteCible);
            Assert.Equal(PersoCible, s.PersonnageCible);
            Assert.Equal(EtatSignalement.Nouveau, s.Etat);
            var joints = _magasin.Messages(r.Id);
            Assert.Equal(new[] { "t'es nul, quitte le jeu", "arrête stp", "je vais te pourrir" }, joints.Select(m => m.Texte));
            Assert.True(joints[2].Prive);
            Assert.DoesNotContain(joints, m => m.Nom == "Lina");
            Assert.Single(_alertes);
            Assert.Contains("Zorko signale Brutus", _alertes[0]);
        }

        [Fact]
        public void Pas_soi_meme_ni_un_inconnu_ni_deux_fois_le_meme_et_trois_par_jour()
        {
            Assert.Equal("soi", ServiceSignalements.Deposer(Demande("Zorko-Bis")).Motif);
            Assert.Equal("joueur", ServiceSignalements.Deposer(Demande("Personne")).Motif);
            Assert.Equal("raison", ServiceSignalements.Deposer(Demande("Brutus", " ")).Motif);

            Assert.True(ServiceSignalements.Deposer(Demande("Brutus")).Ok);
            var deja = ServiceSignalements.Deposer(Demande("Brutus", "encore lui"));
            Assert.Equal("deja", deja.Motif);
            Assert.Contains("déjà signalé Brutus", deja.Message);

            Persos["Truc"] = new(4000, 40, "Truc");
            Persos["Machin"] = new(5000, 50, "Machin");
            try
            {
                Assert.True(ServiceSignalements.Deposer(Demande("Lina")).Ok);
                var troisieme = ServiceSignalements.Deposer(Demande("Truc"));
                Assert.True(troisieme.Ok);
                Assert.Equal(0, troisieme.Restants);
                var limite = ServiceSignalements.Deposer(Demande("Machin"));
                Assert.Equal("limite", limite.Motif);
                Assert.Contains("3 signalements ces dernières 24 heures", limite.Message);

                // 24 heures plus tard, le compteur repart.
                _maintenant = _maintenant.AddHours(24).AddMinutes(1);
                Assert.True(ServiceSignalements.Deposer(Demande("Machin")).Ok);
            }
            finally
            {
                Persos.Remove("Truc");
                Persos.Remove("Machin");
            }
        }

        [Fact]
        public async Task La_commande_signaler_dans_les_trois_langues()
        {
            var dits = new List<string>();
            async Task Taper(string arguments, string langue = "fr")
                => await CommandeSignaler.TraiterAsync(new ContexteCommande(null!, ".signaler", arguments, Auteur, PersoAuteur, langue,
                    t => { dits.Add(t); return Task.CompletedTask; }));

            await Taper("");
            await Taper("Brutus");
            await Taper("Brutus il m'insulte depuis 10 minutes");
            await Taper("Lina spam", "en");
            Assert.StartsWith("Usage : .signaler", dits[0]);
            Assert.StartsWith("Usage : .signaler", dits[1]);
            Assert.StartsWith("Signalement n° 1 sur Brutus envoyé à l'équipe", dits[2]);
            Assert.StartsWith("Report #2 about Lina sent to the team", dits[3]);
            Assert.Equal("il m'insulte depuis 10 minutes", _magasin.Lire(1)!.Raison);
            Assert.NotNull(RegistreCommandesJeu.Trouver(".signaler"));
            Assert.Null(RegistreCommandesJeu.Trouver(".signaler")!.Droit);
            Assert.NotNull(RegistreCommandesJeu.Trouver(".report"));
        }

        [Fact]
        public void Le_score_de_fiabilite_part_de_50_et_un_abusif_pese_double_pour_son_auteur()
        {
            Assert.Equal(50, ServiceSignalements.Score(new BilanSignalements(0, 0, 0, 0), true));
            Assert.Equal(80, ServiceSignalements.Score(new BilanSignalements(3, 0, 0, 0), true));
            Assert.Equal(20, ServiceSignalements.Score(new BilanSignalements(0, 3, 0, 0), true));
            Assert.Equal(14, ServiceSignalements.Score(new BilanSignalements(0, 1, 2, 0), true));
            Assert.Equal(20, ServiceSignalements.Score(new BilanSignalements(0, 1, 2, 0), false));
        }

        // ─── Les routes ─────────────────────────────────────────────────────────────────────

        private static Task<ReponseAdmin> Api(string methode, string route, string staff, string corps = "", string requete = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/signalements" + route, requete, CleApi, staff, corps));

        [Fact]
        public async Task Le_staff_lit_juge_et_sanctionne_d_un_geste_et_le_score_suit()
        {
            Dire(Cible, PersoCible, "Brutus", "nul nul nul");
            Dire(Cible, PersoCible, "Brutus", "je te retrouve", CanauxChat.Prive, PersoAuteur, "Zorko");
            long id = ServiceSignalements.Deposer(Demande("Brutus")).Id;

            Assert.Equal(403, (await Api("GET", "", "jeton-joueur")).Code);

            var liste = await Api("GET", "", "jeton-modo", requete: "etat=nouveau");
            Assert.Equal(200, liste.Code);
            var l = JsonDocument.Parse(liste.Json).RootElement;
            Assert.Equal(1, l.GetProperty("aTraiter").GetInt64());
            Assert.Equal("Brutus", l.GetProperty("signalements")[0].GetProperty("cible").GetProperty("nom").GetString());

            var fiche = JsonDocument.Parse((await Api("GET", "/" + id, "jeton-modo")).Json).RootElement;
            Assert.Equal(1, fiche.GetProperty("messages").GetArrayLength());
            Assert.Equal(1, fiche.GetProperty("prives").GetInt32());
            Assert.False(fiche.GetProperty("peutLirePrives").GetBoolean());
            Assert.Equal("muet_public", fiche.GetProperty("proposition").GetProperty("type").GetString());

            // Les messages privés : au seul droit « Lire les messages privés », et la lecture est notée.
            Assert.Equal(403, (await Api("GET", $"/{id}/prives", "jeton-modo")).Code);
            var prives = await Api("GET", $"/{id}/prives", "jeton-admin");
            Assert.Equal(200, prives.Code);
            Assert.Equal("je te retrouve", JsonDocument.Parse(prives.Json).RootElement.GetProperty("messages")[0].GetProperty("texte").GetString());
            Assert.Contains("signalement.lire_prives", _staff.Dernieres(50).Select(x => x.Action));

            // Non fondé ne se sanctionne pas.
            var refus = await Api("POST", $"/{id}/juger", "jeton-modo", JsonSerializer.Serialize(new { decision = EtatSignalement.NonFonde, type = "malus_gains" }));
            Assert.Equal(400, refus.Code);
            Assert.Empty(_sanctions.DuCompte(Cible));

            var juge = await Api("POST", $"/{id}/juger", "jeton-modo",
                JsonSerializer.Serialize(new { decision = EtatSignalement.Fonde, note = "Insultes confirmées par le chat", type = "malus_gains" }));
            Assert.Equal(200, juge.Code);
            long sanction = JsonDocument.Parse(juge.Json).RootElement.GetProperty("sanction").GetInt64();
            Assert.True(sanction > 0);
            var posee = _sanctions.Lire(sanction)!;
            Assert.Equal(Cible, posee.Compte);
            Assert.Contains($"Signalement n° {id}", posee.Motif);
            Assert.True(posee.MalusActif);
            Assert.Equal(0.5m, ServiceSanctions.FacteurPour(PersoCible, GainTaux.Xp));

            var s = _magasin.Lire(id)!;
            Assert.Equal(EtatSignalement.Fonde, s.Etat);
            Assert.Equal(sanction, s.Sanction);
            Assert.Contains("compte2", s.TraitePar);
            Assert.Equal(409, (await Api("POST", $"/{id}/juger", "jeton-modo", JsonSerializer.Serialize(new { decision = EtatSignalement.Abusif }))).Code);
            Assert.Contains("signalement.juger_sanctionner", _staff.Dernieres(50).Select(x => x.Action));

            var compte = JsonDocument.Parse((await Api("GET", "/compte/" + Auteur, "jeton-modo")).Json).RootElement;
            Assert.Equal(1, compte.GetProperty("commeAuteur").GetProperty("fondes").GetInt32());
            Assert.Equal(JsonValueKind.Null, compte.GetProperty("commeAuteur").GetProperty("score").ValueKind); // pas assez de recul (3)
        }

        [Fact]
        public void Le_site_envoie_au_meme_endroit_et_le_joueur_ne_lit_que_l_essentiel()
        {
            var r = RoutesSignalements.Site.Envoyer(Auteur, JsonSerializer.Serialize(new { cible = "Brutus", raison = "Il vole les monstres", lieu = "combat" }));
            Assert.Equal(200, r.Code);
            var s = _magasin.Lire(1)!;
            Assert.Equal(SourceSignalement.Site, s.Source);
            Assert.Equal(LieuSignalement.Combat, s.Lieu);

            Assert.Equal(404, RoutesSignalements.Site.Envoyer(Auteur, JsonSerializer.Serialize(new { cible = "Inconnu", raison = "ok ok" })).Code);
            Assert.Equal(409, RoutesSignalements.Site.Envoyer(Auteur, JsonSerializer.Serialize(new { cible = "Brutus", raison = "encore" })).Code);

            ServiceSignalements.Juger(1, EtatSignalement.NonFonde, "Rien dans le chat", 1, "compte1");
            var lu = JsonDocument.Parse(RoutesSignalements.Site.Lire(Auteur).Json).RootElement;
            Assert.Equal(2, lu.GetProperty("restants").GetInt32());
            var premier = lu.GetProperty("signalements")[0];
            Assert.Equal("non_retenu", premier.GetProperty("etat").GetString());
            Assert.False(premier.TryGetProperty("note", out _));
        }

        // ─── Reprise DP-44 ──────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_textes_viennent_du_fichier_et_toutes_les_cles_y_sont()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d!.FullName, "datos", TextesSignalements.Fichier))))
            {
                var fr = doc.RootElement.GetProperty("fr");
                foreach (string cle in TextesSignalements.Cles)
                    Assert.True(fr.TryGetProperty(cle, out var v) && v.GetString()!.Length > 0, "clé absente : " + cle);
                foreach (string langue in new[] { "es", "en" })
                    foreach (string cle in TextesSignalements.Cles.Where(c => c.StartsWith("joueur.", StringComparison.Ordinal)))
                        Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out _), $"{langue} : clé absente : {cle}");
            }

            // Une phrase changée dans le fichier se lit sans rien recompiler ; une clé absente prend le repli du code.
            string essai = Path.Combine(_dossier, "textes.json");
            File.WriteAllText(essai, "{\"fr\": {\"joueur.soi\": \"Pas vous-même, voyons.\"}}");
            TextesSignalements.CheminForce = essai;
            try
            {
                Assert.Equal("Pas vous-même, voyons.", ServiceSignalements.Deposer(Demande("Zorko-Bis")).Message);
                Assert.Equal("Fin de combat", LieuSignalement.Nom(LieuSignalement.Combat));
                Assert.Equal("Pas vous-même, voyons.", ServiceSignalements.Textes.Soi("en")); // langue absente du fichier : son français
            }
            finally { TextesSignalements.CheminForce = null; }
        }

        [Fact]
        public void Le_meme_joueur_une_seule_fois_tant_que_le_premier_n_est_pas_juge_meme_apres_24_heures()
        {
            var r = ServiceSignalements.Deposer(Demande("Brutus"));
            Assert.True(r.Ok);
            _maintenant = _maintenant.AddDays(3);
            var encore = ServiceSignalements.Deposer(Demande("Brutus", "toujours lui"));
            Assert.Equal("deja", encore.Motif);

            Assert.True(ServiceSignalements.Juger(r.Id, EtatSignalement.NonFonde, "", 1, "compte1").Ok);
            Assert.True(ServiceSignalements.Deposer(Demande("Brutus", "toujours lui")).Ok);
        }

        [Fact]
        public void Le_motif_par_defaut_ne_montre_pas_au_joueur_sanctionne_le_texte_de_celui_qui_signale()
        {
            long id = ServiceSignalements.Deposer(Demande("Brutus", "Il m'insulte, moi Zorko, depuis une heure")).Id;
            var j = ServiceSignalements.Juger(id, EtatSignalement.Fonde, "", 1, "compte1", "malus_gains");
            Assert.True(j.Ok, j.Message);
            Assert.Equal($"Signalement n° {id} : comportement confirmé par l'équipe.", j.Sanction!.Motif);
            Assert.DoesNotContain("Zorko", j.Sanction.Motif);

            // Le motif écrit par le staff reste le sien.
            long id2 = ServiceSignalements.Deposer(Demande("Lina", "Vol de monstres")).Id;
            var j2 = ServiceSignalements.Juger(id2, EtatSignalement.Fonde, "", 1, "compte1", "malus_gains", "Vol de monstres répété");
            Assert.True(j2.Ok, j2.Message);
            Assert.Equal("Vol de monstres répété", j2.Sanction!.Motif);
        }

        [Fact]
        public void La_porte_des_boutons_du_mod_connait_le_personnage_vise_et_refuse_un_lieu_inconnu()
        {
            Assert.Equal("lieu", ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", PersoCible, LieuSignalement.Commande, "Insultes").Motif);
            Assert.Equal("lieu", ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", PersoCible, "nimporte", "Insultes").Motif);
            Assert.Equal("joueur", ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", 0, LieuSignalement.Chat, "Insultes").Motif);
            Assert.Equal("soi", ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", PersoAuteur + 1, LieuSignalement.Monde, "Insultes").Motif);

            var r = ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", PersoCible, LieuSignalement.Combat, "Il abandonne le groupe", 154010883, 77);
            Assert.True(r.Ok, r.Message);
            var s = _magasin.Lire(r.Id)!;
            Assert.Equal(SourceSignalement.Jeu, s.Source);
            Assert.Equal(LieuSignalement.Combat, s.Lieu);
            Assert.Equal(77, s.Combat);
            Assert.Equal(PersoCible, s.PersonnageCible);
            Assert.Equal("Brutus", s.NomCible);

            var chat = ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", PersoAutre, LieuSignalement.Chat, "Spam", combat: 99);
            Assert.True(chat.Ok, chat.Message);
            Assert.Equal(0, _magasin.Lire(chat.Id)!.Combat);
            Assert.Equal("joueur", ServiceSignalements.DepuisLeMod(Auteur, PersoAuteur, "Zorko", 4242, LieuSignalement.Monde, "Insultes", langue: "en").Motif);
        }

        [Fact]
        public async Task La_liste_du_panel_donne_la_limite_par_jour_reglee()
        {
            var l = JsonDocument.Parse((await Api("GET", "", "jeton-modo")).Json).RootElement;
            Assert.Equal(3, l.GetProperty("parJour").GetInt32());
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.FichesPersonnages;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Les personnages depuis le panel (DP-12), par la vraie API, sur une petite base du monde à part : un geste sur un
    /// personnage déconnecté s'écrit dans la base ; sur un connecté, il part dans sa session (remplacée ici).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class PersonnagesPanelTests : IDisposable
    {
        private const string Cle = "cle";
        private const long Lina = 500, Bob = 501;
        private const long CompteLina = 50, CompteBob = 51;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp12-" + Path.GetRandomFileName());
        private readonly string _connexion;
        private readonly JournalJetable _journal = new();
        private readonly ApiAdmin _api;
        private long _uid = 9_000;
        private readonly Func<long, OrdrePersonnage, Task<ResultatGeste?>> _faireAvant = EnJeu.Faire;
        private readonly Func<long, bool> _connecteAvant = EnJeu.Connecte;
        private readonly Func<int, int, long, long> _coordonneesAvant = RoutesPersonnages.CarteAuxCoordonnees;

        public PersonnagesPanelTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dossier, "world.db"), Pooling = false }.ToString();
            Sql("""
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, Name TEXT, Breed INTEGER, Sex INTEGER, Level INTEGER,
                  MapId INTEGER, CellId INTEGER, RemainingPoints INTEGER, Vitality INTEGER, Wisdom INTEGER, Strength INTEGER,
                  Intelligence INTEGER, Chance INTEGER, Agility INTEGER, Look TEXT, Orientation INTEGER, Kamas INTEGER, Experience INTEGER,
                  ServerId INTEGER, LastConnection TEXT, HeadId INTEGER, Size INTEGER, LastIp TEXT, ScrolledVitality INTEGER,
                  ScrolledWisdom INTEGER, ScrolledStrength INTEGER, ScrolledIntelligence INTEGER, ScrolledChance INTEGER,
                  ScrolledAgility INTEGER, VieManquante INTEGER, CarteSauvegarde INTEGER, CaseSauvegarde INTEGER);
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY, CharacterId INTEGER, Uid INTEGER, Gid INTEGER, Quantity INTEGER,
                  Position INTEGER, Effects TEXT);
                CREATE TABLE CharacterSpellBar (CharacterId INTEGER, Slot INTEGER, SpellId INTEGER);
                CREATE TABLE CharacterJobs (CharacterId INTEGER, JobId INTEGER, Experience INTEGER);
                CREATE TABLE MapPositions (MapId INTEGER, PosX INTEGER, PosY INTEGER, SubAreaId INTEGER, Outdoor INTEGER, Name TEXT);
                INSERT INTO MapPositions VALUES (1000, 4, -18, 95, 1, ''), (2000, -1, -3, 450, 1, '');
                INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Level, MapId, CellId, RemainingPoints, Vitality, Wisdom, Strength,
                  Intelligence, Chance, Agility, Look, Kamas, Experience, LastConnection, Size, CarteSauvegarde)
                VALUES (500, 50, 'Lina', 8, 1, 10, 1000, 300, 12, 0, 0, 20, 0, 0, 0, '', 1000, 3000, '2026-11-03T20:00:00Z', 100, 2000),
                       (501, 51, 'Bob', 9, 0, 1, 1000, 300, 0, 0, 0, 0, 0, 0, 0, '', 0, 0, '2026-11-02T20:00:00Z', 100, 0);
                INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects)
                VALUES (500, 77, 8537, 1, 63, '[[118,4,0,0],[125,10,0,0]]'), (500, 78, 8537, 1, 1, '[[118,5,0,0]]');
                INSERT INTO CharacterSpellBar VALUES (500, 0, 141), (500, 1, 142);
                INSERT INTO CharacterJobs VALUES (500, 2, 1500);
                """);

            var monde = new MondePersonnages
            {
                EffetsParfaits = gid => gid == 8537 ? "[[118,6,0,0]]" : null,
                EffetsAleatoires = gid => gid == 8537 ? "[[118,5,0,0]]" : null,
                MaximaDuModele = gid => gid == 8537 ? new Dictionary<int, int> { [118] = 6, [125] = 15 } : null,
                ProchainUid = () => ++_uid,
                Arrivee = (carte, cellule) => carte is 1000 or 2000 or 154010371 ? cellule + 1 : null,
                NomObjet = gid => gid == 8537 ? "Plussain" : "",
                NomZone = z => z == 95 ? "Astrub" : "",
                TexteEffet = e => e == 118 ? "#1{{~1~2 à }}#2 force" : "",
                PlancherXp = n => n * 100L,
                NiveauDeXp = xp => (int)Math.Max(1, xp / 100),
                NiveauMax = () => 200,
            };
            MagasinPersonnages.Actuel = new MagasinPersonnages(_connexion, monde);
            EnJeu.Faire = (_, _) => Task.FromResult<ResultatGeste?>(null);
            EnJeu.Connecte = _ => false;
            RoutesPersonnages.CarteAuxCoordonnees = (x, y, _) => x == 4 && y == -18 ? 1000 : 0;
            JournalStaff.Brancher(_journal.Magasin);
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses());
        }

        public void Dispose()
        {
            MagasinPersonnages.Actuel = null;
            EnJeu.Faire = _faireAvant;
            EnJeu.Connecte = _connecteAvant;
            RoutesPersonnages.CarteAuxCoordonnees = _coordonneesAvant;
            JournalStaff.Brancher(null);
            _journal.Dispose();
            try { Directory.Delete(_dossier, recursive: true); } catch { }
        }

        private void Sql(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        private object? Valeur(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            return q.ExecuteScalar();
        }

        private Task<ReponseAdmin> Appel(string methode, string route, string jeton = "admin", object? corps = null, string requete = "")
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, requete, Cle, jeton, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        private List<(string Action, string Cible)> Journal() => _journal.Magasin.Dernieres(200, 0).Select(l => (l.Action, l.Cible)).ToList();

        // ─── Lire ───────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task La_recherche_trouve_par_nom_ou_numero_et_dit_qui_est_en_ligne()
        {
            EnJeu.Connecte = p => p == Bob;
            var r = Json(await Appel("GET", "personnages", requete: "q=li"));
            var seul = Assert.Single(r.GetProperty("personnages").EnumerateArray());
            Assert.Equal(Lina, seul.GetProperty("id").GetInt64());
            Assert.False(seul.GetProperty("enLigne").GetBoolean());

            var tous = Json(await Appel("GET", "personnages")).GetProperty("personnages").EnumerateArray().ToList();
            Assert.Equal(2, tous.Count);
            Assert.Equal(Bob, tous[0].GetProperty("id").GetInt64());   // les connectés d'abord
            Assert.True(tous[0].GetProperty("enLigne").GetBoolean());

            var parNumero = Json(await Appel("GET", "personnages", requete: "q=501")).GetProperty("personnages");
            Assert.Equal(Bob, Assert.Single(parNumero.EnumerateArray()).GetProperty("id").GetInt64());
        }

        [Fact]
        public async Task La_fiche_montre_position_caracteristiques_objets_et_jets()
        {
            var r = await Appel("GET", $"personnages/{Lina}");
            Assert.Equal(200, r.Code);
            var f = Json(r).GetProperty("fiche");
            Assert.Equal("Lina", f.GetProperty("nom").GetString());
            Assert.Equal(CompteLina, f.GetProperty("compte").GetInt64());
            Assert.Equal(4, f.GetProperty("x").GetInt32());
            Assert.Equal("Astrub", f.GetProperty("zone").GetString());
            Assert.Equal(20, f.GetProperty("caracteristiques").GetProperty("force").GetInt32());
            Assert.Equal(1000, f.GetProperty("experienceNiveau").GetInt64());
            var objets = f.GetProperty("objets").EnumerateArray().ToList();
            Assert.Equal(2, objets.Count);
            var porte = objets.Single(o => o.GetProperty("uid").GetInt64() == 78);
            Assert.True(porte.GetProperty("porte").GetBoolean());
            var sac = objets.Single(o => o.GetProperty("uid").GetInt64() == 77);
            Assert.Equal("Plussain", sac.GetProperty("nom").GetString());
            var force = sac.GetProperty("effets").EnumerateArray().First();
            Assert.Equal("4 force", force.GetProperty("texte").GetString());
            Assert.Equal(6, force.GetProperty("maxModele").GetInt32());
            Assert.Equal(new[] { 141, 142 }, f.GetProperty("sorts").EnumerateArray().Select(x => x.GetInt32()));
            Assert.Equal(2, f.GetProperty("metiers")[0].GetProperty("metier").GetInt32());

            Assert.Equal(404, (await Appel("GET", "personnages/999")).Code);
        }

        // ─── Déconnecté : dans la base ──────────────────────────────────────────────────────

        [Fact]
        public async Task Objet_niveau_et_teleportation_a_un_deconnecte_s_ecrivent_dans_la_base_et_au_journal()
        {
            var objet = await Appel("POST", $"personnages/{Lina}/objet", corps: new { gid = 8537, quantite = 2, jets = "aleatoire" });
            Assert.Equal(200, objet.Code);
            Assert.False(Json(objet).GetProperty("enLigne").GetBoolean());
            Assert.Equal(2L, Valeur($"SELECT Quantity FROM CharacterItems WHERE CharacterId = {Lina} AND Uid = {_uid}"));
            Assert.Equal("[[118,5,0,0]]", Valeur($"SELECT Effects FROM CharacterItems WHERE Uid = {_uid}"));
            Assert.Equal(63L, Valeur($"SELECT Position FROM CharacterItems WHERE Uid = {_uid}"));

            var niveau = await Appel("POST", $"personnages/{Lina}/niveau", corps: new { niveau = 50 });
            Assert.Equal(200, niveau.Code);
            Assert.Equal(50L, Valeur($"SELECT Level FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(5000L, Valeur($"SELECT Experience FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(12L + 40 * 5, Valeur($"SELECT RemainingPoints FROM Characters WHERE Id = {Lina}"));

            var tp = await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { carte = 2000, cellule = 100 });
            Assert.Equal(200, tp.Code);
            Assert.Equal(2000L, Valeur($"SELECT MapId FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(101L, Valeur($"SELECT CellId FROM Characters WHERE Id = {Lina}"));

            var j = Journal();
            Assert.Contains(("personnage.objet", Lina.ToString()), j);
            Assert.Contains(("personnage.niveau", Lina.ToString()), j);
            Assert.Contains(("personnage.deplacer", Lina.ToString()), j);
        }

        // DP-49 : le panel refusait au staff de téléporter son propre personnage (contrôle du rang sur lui-même).
        [Fact]
        public async Task Un_staff_se_teleporte_lui_meme_avec_le_droit_deplacements_soi()
        {
            // 502 est au modo (compte 4), 503 à un administrateur (compte 2, rang plus haut).
            Sql("INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Level, MapId, CellId, RemainingPoints, Vitality, Wisdom, Strength, Intelligence, Chance, Agility, Look, Kamas, Experience, LastConnection, Size, CarteSauvegarde) VALUES " +
                "(502, 4, 'Garde', 1, 0, 50, 1000, 300, 0, 0, 0, 0, 0, 0, 0, '', 0, 0, '2026-11-20T10:00:00Z', 100, 0), (503, 2, 'Chef', 1, 0, 50, 1000, 300, 0, 0, 0, 0, 0, 0, 0, '', 0, 0, '2026-11-20T10:00:00Z', 100, 0)");

            var r = await Appel("POST", "personnages/502/deplacer", "modo", new { carte = 2000, cellule = 100 });
            Assert.Equal(200, r.Code);
            Assert.Equal(2000L, Valeur("SELECT MapId FROM Characters WHERE Id = 502"));
            Assert.Equal(101L, Valeur("SELECT CellId FROM Characters WHERE Id = 502"));
            Assert.Contains(("personnage.deplacer", "502"), Journal());

            // Le rang compte toujours pour le personnage d'un autre membre du staff.
            var autre = await Appel("POST", "personnages/503/deplacer", "modo", new { carte = 2000 });
            Assert.Equal(403, autre.Code);
            Assert.Equal(1000L, Valeur("SELECT MapId FROM Characters WHERE Id = 503"));
        }

        [Fact]
        public async Task Sans_le_droit_deplacements_soi_le_staff_ne_se_teleporte_pas_lui_meme()
        {
            Sql("INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Level, MapId, CellId, RemainingPoints, Vitality, Wisdom, Strength, Intelligence, Chance, Agility, Look, Kamas, Experience, LastConnection, Size, CarteSauvegarde) VALUES " +
                "(502, 4, 'Garde', 1, 0, 50, 1000, 300, 0, 0, 0, 0, 0, 0, 0, '', 0, 0, '2026-11-20T10:00:00Z', 100, 0)");
            var api = new ApiAdmin(() => Cle, new ComptesSansDroit(new ComptesAvecDroits(), RoutesPersonnages.DroitDeplacerSoi), new ActionsFausses());
            DemandeAdmin Deplacer(long id) => new("POST", $"/admin/v1/personnages/{id}/deplacer", "", Cle, "modo",
                JsonSerializer.Serialize(new { carte = 2000, cellule = 100 }));

            var soi = await api.RepondreAsync(Deplacer(502));
            Assert.Equal(403, soi.Code);
            Assert.Equal(1000L, Valeur("SELECT MapId FROM Characters WHERE Id = 502"));

            // Il garde « deplacements.joueur » : un joueur, il le téléporte encore.
            Assert.Equal(200, (await api.RepondreAsync(Deplacer(Lina))).Code);
            Assert.Equal(2000L, Valeur($"SELECT MapId FROM Characters WHERE Id = {Lina}"));
        }

        /// <summary>Les comptes des tests, moins un droit (pour voir le refus).</summary>
        private sealed class ComptesSansDroit(IComptesAdmin c, string retire) : IComptesAdmin
        {
            public long Resoudre(string? jeton) => c.Resoudre(jeton);
            public int Role(long compte) => c.Role(compte);
            public string Nom(long compte) => c.Nom(compte);
            public bool EstFondateur(long compte) => c.EstFondateur(compte);
            public bool A(long compte, string droit) => droit != retire && c.A(compte, droit);
            public IReadOnlyList<string> Droits(long compte) => c.Droits(compte).Where(d => d != retire).ToList();
            public string NomRole(long compte) => c.NomRole(compte);
            public int Rang(long compte) => c.Rang(compte);
            public bool PeutAgirSur(long acteur, long cible) => c.PeutAgirSur(acteur, cible);
            public bool SansValidation(long compte) => c.SansValidation(compte);
            public bool Lies(long a, long b) => c.Lies(a, b);
            public long CompteDuPersonnage(long personnage) => c.CompteDuPersonnage(personnage);
            public long CompteDuLogin(string login) => c.CompteDuLogin(login);
            public int MinutesInactivite => c.MinutesInactivite;
        }

        [Fact]
        public async Task Les_raccourcis_de_teleportation_et_les_coordonnees_trouvent_la_carte()
        {
            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { vers = "sauvegarde" })).Code);
            Assert.Equal(2000L, Valeur($"SELECT MapId FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { x = 4, y = -18 })).Code);
            Assert.Equal(1000L, Valeur($"SELECT MapId FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { vers = "incarnam" })).Code);
            Assert.Equal(154010371L, Valeur($"SELECT MapId FROM Characters WHERE Id = {Lina}"));

            Assert.Equal(400, (await Appel("POST", $"personnages/{Bob}/deplacer", corps: new { vers = "sauvegarde" })).Code);
            Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { x = 99, y = 99 })).Code);
            Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { carte = 4242 })).Code);
        }

        [Fact]
        public async Task Kamas_experience_et_caracteristiques_hors_ligne()
        {
            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/kamas", corps: new { montant = -5000 })).Code);
            Assert.Equal(0L, Valeur($"SELECT Kamas FROM Characters WHERE Id = {Lina}"));   // jamais sous zéro

            var xp = Json(await Appel("POST", $"personnages/{Lina}/experience", corps: new { montant = 2500 }));
            Assert.Equal(55, xp.GetProperty("niveau").GetInt32());   // 3000 + 2500 = 5500 → niveau 55 (table d'essai)
            Assert.Equal(5500L, Valeur($"SELECT Experience FROM Characters WHERE Id = {Lina}"));

            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/caracteristiques", corps: new { force = 101, agilite = -3 })).Code);
            Assert.Equal(101L, Valeur($"SELECT Strength FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(0L, Valeur($"SELECT Agility FROM Characters WHERE Id = {Lina}"));
            Assert.Equal(0L, Valeur($"SELECT Vitality FROM Characters WHERE Id = {Lina}"));
        }

        [Fact]
        public async Task La_forge_change_les_jets_ligne_par_ligne_ou_au_plus_haut()
        {
            var r = await Appel("POST", $"personnages/{Lina}/objets/77/forge", corps: new { effets = new[] { new { effet = 118, valeur = 30 } } });
            Assert.Equal(200, r.Code);
            Assert.Equal("[[118,30,0,0],[125,10,0,0]]", Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 77"));

            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/objets/77/forge", corps: new { parfait = true })).Code);
            Assert.Equal("[[118,6,0,0],[125,15,0,0]]", Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 77"));

            Assert.Equal(404, (await Appel("POST", $"personnages/{Bob}/objets/77/forge", corps: new { parfait = true })).Code);
            Assert.Contains(("personnage.forge", Lina.ToString()), Journal());
        }

        [Fact]
        public void La_forge_garde_les_des_d_une_arme_et_ajoute_une_ligne_absente()
        {
            var avant = new List<Equipment.ItemEffect> { new(100, 0, 5, 9), new(118, 4, 0, 0) };
            var apres = MagasinPersonnages.NouveauxEffets(avant, new Dictionary<int, long> { [100] = 99, [126] = 7 }, null);
            Assert.Equal(5, apres[0].DiceNum);
            Assert.Equal(9, apres[0].DiceSide);
            Assert.Equal(4, apres[1].Value);
            Assert.Equal(126, apres[2].Effect);
            Assert.Equal(7, apres[2].Value);
        }

        [Fact]
        public void Le_capital_suit_le_niveau_sans_passer_sous_zero_et_se_fige_au_200()
        {
            Assert.Equal(12 + 5, MagasinPersonnages.Points(12, 10, 11));
            Assert.Equal(0, MagasinPersonnages.Points(12, 10, 1));
            Assert.Equal(7, MagasinPersonnages.Points(7, 200, 1500));
        }

        // ─── Connecté : dans sa session ─────────────────────────────────────────────────────

        [Fact]
        public async Task Un_connecte_recoit_le_geste_dans_sa_session_et_la_base_n_est_pas_touchee()
        {
            var recus = new List<OrdrePersonnage>();
            EnJeu.Faire = (p, o) =>
            {
                recus.Add(o);
                return Task.FromResult<ResultatGeste?>(new ResultatGeste(true, Corps: new { bien = true, enLigne = true }));
            };
            var r = await Appel("POST", $"personnages/{Lina}/objet", corps: new { gid = 8537, quantite = 1 });
            Assert.Equal(200, r.Code);
            Assert.True(Json(r).GetProperty("enLigne").GetBoolean());
            Assert.Equal("objet", Assert.Single(recus).Genre);
            Assert.Equal("parfait", recus[0].Jets);
            Assert.Equal(2L, Valeur($"SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = {Lina}"));

            Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/niveau", corps: new { niveau = 80 })).Code);
            Assert.Equal(80, recus[1].Niveau);
            Assert.Equal(10L, Valeur($"SELECT Level FROM Characters WHERE Id = {Lina}"));
        }

        [Fact]
        public async Task Un_refus_en_jeu_remonte_au_panel_et_se_note()
        {
            EnJeu.Faire = (_, _) => Task.FromResult<ResultatGeste?>(new ResultatGeste(false, "en-combat", "en combat"));
            var r = await Appel("POST", $"personnages/{Lina}/deplacer", corps: new { carte = 2000 });
            Assert.Equal(409, r.Code);
            Assert.Contains(("personnage.deplacer.echec", Lina.ToString()), Journal());
        }

        [Fact]
        public async Task Connecte_entre_deux_le_geste_n_ecrit_pas_sous_sa_copie_en_memoire()
        {
            EnJeu.Connecte = _ => true;   // la session vient d'apparaître, sans être encore prête
            var r = await Appel("POST", $"personnages/{Lina}/kamas", corps: new { montant = 10 });
            Assert.Equal(409, r.Code);
            Assert.Equal(1000L, Valeur($"SELECT Kamas FROM Characters WHERE Id = {Lina}"));
        }

        // ─── Les portes ─────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Un_modo_ne_change_pas_le_niveau_et_le_refus_se_note()
        {
            var r = await Appel("POST", $"personnages/{Lina}/niveau", "modo", new { niveau = 200 });
            Assert.Equal(403, r.Code);
            Assert.Equal(10L, Valeur($"SELECT Level FROM Characters WHERE Id = {Lina}"));
            Assert.Contains(Journal(), l => l.Action == "refus.personnage.niveau");
        }

        [Fact]
        public async Task Sans_session_du_staff_rien_ne_se_lit_ni_ne_se_fait()
        {
            Assert.Equal(401, (await Appel("GET", $"personnages/{Lina}", "inconnu")).Code);
            Assert.Equal(401, (await Appel("POST", $"personnages/{Lina}/kamas", "inconnu", new { montant = 10 })).Code);
            Assert.Equal(1000L, Valeur($"SELECT Kamas FROM Characters WHERE Id = {Lina}"));
        }

        /// <summary>
        /// D1b-211 (n° 12) : au-delà du réglage niveau.maximum, le panel refuse au lieu de monter. D1b-216 : le
        /// réglage part à 1 889 (Oméga ouvert) ; on le baisse à 200 pour l'essai.
        /// </summary>
        [Fact]
        public async Task Le_panel_refuse_un_niveau_au_dela_du_maximum()
        {
            Astresang.Server.Reglages.ReglagesServeur.Remplacer(new Astresang.Server.Reglages.ServiceReglages(
                Astresang.Server.Reglages.ReglagesServeur.DeclaresDans(typeof(Astresang.Server.Reglages.ReglagesServeur).Assembly),
                null, Astresang.Server.Reglages.Profil.Developpement));
            try
            {
                Assert.True(Astresang.Server.Reglages.ReglagesServeur.Actuel.Changer("niveau.maximum", "200", "test").Ok);
                Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/niveau", corps: new { niveau = 300 })).Code);
                Assert.Equal(10L, Valeur($"SELECT Level FROM Characters WHERE Id = {Lina}"));
                Assert.DoesNotContain(Journal(), l => l.Action == "personnage.niveau");
                Assert.Equal(200, (await Appel("POST", $"personnages/{Lina}/niveau", corps: new { niveau = 200 })).Code);
            }
            finally { Astresang.Server.Reglages.ReglagesServeur.Remplacer(null); }
        }

        [Fact]
        public async Task Les_demandes_mal_faites_sont_refusees_sans_rien_noter()
        {
            Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/objet", corps: new { gid = 0 })).Code);
            Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/objet", corps: new { gid = 8537, quantite = -1 })).Code);
            Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/niveau", corps: new { niveau = 0 })).Code);
            Assert.Equal(404, (await Appel("POST", "personnages/999/niveau", corps: new { niveau = 5 })).Code);
            Assert.Equal(400, (await Appel("POST", $"personnages/{Lina}/objet", corps: new { gid = 4242 })).Code);   // objet inconnu : noté en échec
            Assert.Equal(409, (await Appel("POST", $"personnages/{Lina}/combat/gagner", corps: new { camp = "bleu" })).Code);
            Assert.DoesNotContain(Journal(), l => l.Action == "personnage.niveau");
        }
    }
}

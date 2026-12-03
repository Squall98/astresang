using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Carte;
using Astresang.Server.Admin.FichesPersonnages;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Le plan tactique et la carte du monde du panel (DP-25), par la vraie API : <c>personnages/{id}/plan</c> et
    /// <c>personnages/{id}/monde</c>, sur une petite base du monde à part et des cartes posées par le test.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class CarteTests : IDisposable
    {
        private const string Cle = "cle";
        private const long Lina = 500;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp25-" + Path.GetRandomFileName());
        private readonly JournalJetable _journal = new();
        private readonly ApiAdmin _api;

        private readonly Func<IReadOnlyDictionary<long, CarteConnue>> _cartesAvant = SourceCarte.Cartes;
        private readonly Func<long, IReadOnlyCollection<int>> _marcheAvant = SourceCarte.Marche;
        private readonly Func<long, IReadOnlyCollection<int>> _combatAvant = SourceCarte.Combat;
        private readonly Func<long, IReadOnlyCollection<int>> _opaquesAvant = SourceCarte.Opaques;
        private readonly Func<long, long[]> _voisinesAvant = SourceCarte.Voisines;
        private readonly Func<int, string> _zoneAvant = SourceCarte.NomZone;
        private readonly Func<long, bool> _connecteAvant = EnJeu.Connecte;

        // Monde 1 : Astrub [5,-18] (1000) et sa voisine de droite [6,-18] (1001) ; une copie d'événement aux mêmes
        // coordonnées que 1000 (999, sans voisines) ; une carte d'intérieur [5,-17] (1002). Monde 2 : Incarnam (2000).
        private readonly Dictionary<long, CarteConnue> _cartes = new()
        {
            [999] = new(999, 5, -18, 95, true, 1),
            [1000] = new(1000, 5, -18, 95, true, 1),
            [1001] = new(1001, 6, -18, 95, true, 1),
            [1002] = new(1002, 5, -17, 96, false, 1),
            [2000] = new(2000, 0, 3, 450, true, 2),
        };

        public CarteTests()
        {
            Directory.CreateDirectory(_dossier);
            string connexion = new SqliteConnectionStringBuilder { DataSource = Path.Combine(_dossier, "world.db"), Pooling = false }.ToString();
            using (var c = new SqliteConnection(connexion))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = """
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
                    INSERT INTO MapPositions VALUES (1000, 5, -18, 95, 1, '');
                    INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Level, MapId, CellId, RemainingPoints, Vitality, Wisdom, Strength,
                      Intelligence, Chance, Agility, Look, Kamas, Experience, LastConnection, Size, CarteSauvegarde)
                    VALUES (500, 50, 'Lina', 8, 1, 10, 1000, 300, 0, 0, 0, 0, 0, 0, 0, '', 0, 0, '2026-11-03T20:00:00Z', 100, 0);
                    """;
                q.ExecuteNonQuery();
            }
            MagasinPersonnages.Actuel = new MagasinPersonnages(connexion, new MondePersonnages
            {
                Arrivee = (carte, cellule) => _cartes.ContainsKey(carte) ? cellule : null,
                NomZone = z => z == 95 ? "Astrub" : "",
            });
            EnJeu.Connecte = _ => false;

            SourceCarte.Cartes = () => _cartes;
            SourceCarte.Marche = carte => carte == 1000 ? new[] { 300, 301, 600, -1 } : Array.Empty<int>();
            SourceCarte.Combat = carte => carte == 1000 ? new HashSet<int> { 301 } : new HashSet<int>();
            SourceCarte.Opaques = carte => carte == 1000 ? new HashSet<int> { 302 } : new HashSet<int>();
            SourceCarte.Voisines = carte => carte == 1000 ? new long[] { 0, 1001, 1002, 0 } : new long[4];
            SourceCarte.NomZone = z => z switch { 95 => "Astrub", 96 => "Cité d'Astrub", 450 => "Incarnam", _ => "" };
            TextesCarte.Remplaces = TextesCarte.Depuis("""{"textes":{"carte-inconnue":"Pas de carte {0}."},"reglages":{"monde_par_defaut":1}}""");

            JournalStaff.Brancher(_journal.Magasin);
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses());
        }

        public void Dispose()
        {
            SourceCarte.Cartes = _cartesAvant;
            SourceCarte.Marche = _marcheAvant;
            SourceCarte.Combat = _combatAvant;
            SourceCarte.Opaques = _opaquesAvant;
            SourceCarte.Voisines = _voisinesAvant;
            SourceCarte.NomZone = _zoneAvant;
            TextesCarte.Remplaces = null;
            MagasinPersonnages.Actuel = null;
            EnJeu.Connecte = _connecteAvant;
            JournalStaff.Brancher(null);
            _journal.Dispose();
            try { Directory.Delete(_dossier, recursive: true); } catch { }
        }

        private Task<ReponseAdmin> Appel(string methode, string route, string jeton = "admin", string requete = "", object? corps = null)
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, requete, Cle, jeton, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        private static List<int> Liste(JsonElement e, string nom) => e.GetProperty(nom).EnumerateArray().Select(x => x.GetInt32()).ToList();

        [Fact]
        public async Task Le_plan_de_la_carte_du_personnage_donne_ses_cases_sa_position_et_ses_voisines()
        {
            var r = await Appel("GET", $"personnages/{Lina}/plan");
            Assert.Equal(200, r.Code);
            var j = Json(r);
            Assert.Equal(1000, j.GetProperty("carte").GetInt64());
            Assert.Equal(5, j.GetProperty("x").GetInt32());
            Assert.Equal(-18, j.GetProperty("y").GetInt32());
            Assert.Equal("Astrub", j.GetProperty("nomZone").GetString());
            Assert.Equal(560, j.GetProperty("cases").GetInt32());
            Assert.Equal(300, j.GetProperty("ici").GetInt32());                 // la case où il est
            Assert.Equal(new[] { 300, 301 }, Liste(j, "marche"));               // 600 et -1 sont hors de la carte
            Assert.Equal(new[] { 301 }, Liste(j, "combat"));
            Assert.Equal(new[] { 302 }, Liste(j, "opaques"));
            Assert.Equal(1001, j.GetProperty("voisines").GetProperty("droite").GetInt64());
            Assert.Equal(1002, j.GetProperty("voisines").GetProperty("bas").GetInt64());
        }

        [Fact]
        public async Task Le_plan_d_une_autre_carte_ne_marque_pas_le_personnage_et_une_carte_inconnue_est_refusee()
        {
            var j = Json(await Appel("GET", $"personnages/{Lina}/plan", requete: "carte=1001"));
            Assert.Equal(1001, j.GetProperty("carte").GetInt64());
            Assert.Equal(JsonValueKind.Null, j.GetProperty("ici").ValueKind);

            var r = await Appel("GET", $"personnages/{Lina}/plan", requete: "carte=4242");
            Assert.Equal(404, r.Code);
            Assert.Equal("carte-inconnue", Json(r).GetProperty("code").GetString());
            Assert.Equal("Pas de carte 4242.", Json(r).GetProperty("message").GetString());   // le texte vient du JSON
        }

        [Fact]
        public async Task La_carte_du_monde_donne_une_carte_par_coordonnees_la_bonne_d_abord()
        {
            var j = Json(await Appel("GET", $"personnages/{Lina}/monde"));
            Assert.Equal(1, j.GetProperty("monde").GetInt32());                 // le monde du personnage
            var cartes = j.GetProperty("cartes").EnumerateArray().Select(c => c.EnumerateArray().Select(v => v.GetInt64()).ToArray()).ToList();
            Assert.Equal(3, cartes.Count);                                      // [5,-18], [6,-18], [5,-17]
            var astrub = Assert.Single(cartes, c => c[0] == 5 && c[1] == -18);
            Assert.Equal(1000, astrub[2]);                                      // pas la copie 999, qui n'a pas de voisines
            Assert.Equal(1000, j.GetProperty("ici").GetProperty("carte").GetInt64());
            Assert.Equal("Cité d'Astrub", j.GetProperty("zones").GetProperty("96").GetString());

            var incarnam = Json(await Appel("GET", $"personnages/{Lina}/monde", requete: "monde=2"));
            Assert.Equal(2000, Assert.Single(incarnam.GetProperty("cartes").EnumerateArray())[2].GetInt64());

            var vide = await Appel("GET", $"personnages/{Lina}/monde", requete: "monde=77");
            Assert.Equal(404, vide.Code);
            Assert.Equal("monde-inconnu", Json(vide).GetProperty("code").GetString());
        }

        [Fact]
        public async Task Sans_session_du_staff_ni_le_plan_ni_la_carte_ne_se_lisent_et_un_personnage_inconnu_est_404()
        {
            Assert.NotEqual(200, (await Appel("GET", $"personnages/{Lina}/plan", jeton: "personne")).Code);
            Assert.NotEqual(200, (await Appel("GET", $"personnages/{Lina}/monde", jeton: "personne")).Code);
            Assert.Equal(404, (await Appel("GET", "personnages/77777/plan")).Code);
            Assert.NotEqual(200, (await Appel("POST", $"personnages/{Lina}/plan")).Code);   // une lecture seulement
        }

        [Fact]
        public async Task Un_clic_sur_le_plan_teleporte_sur_la_case_par_la_route_de_DP12_et_le_note_au_journal()
        {
            var r = await Appel("POST", $"personnages/{Lina}/deplacer", "fondateur", corps: new { carte = 1001, cellule = 301 });
            Assert.Equal(200, r.Code);
            var fiche = MagasinPersonnages.Actuel!.Fiche(Lina)!;
            Assert.Equal(1001, fiche.Carte);
            Assert.Equal(301, fiche.Cellule);
            Assert.Contains(_journal.Magasin.Dernieres(50, 0), l => l.Action == "personnage.deplacer");
        }

        [Fact]
        public void Les_textes_absents_prennent_la_phrase_de_repli()
        {
            var t = TextesCarte.Depuis("""{"textes":{}}""");
            Assert.Equal("Le monde 3 n'a aucune carte connue.", t.Texte("monde-inconnu", "Le monde {0} n'a aucune carte connue.", 3));
            Assert.Equal(1, t.MondeParDefaut);
            Assert.Equal(1, TextesCarte.Lire(Path.Combine(_dossier, "absent.json")).MondeParDefaut);
        }
    }
}

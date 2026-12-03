using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Forge;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Ajouts.Poubelles;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Economy
{
    /// <summary>Étape D1b-129 (lot J14) : poubelles publiques, sans copie ni perte.</summary>
    [Collection("Réglages du serveur")]
    public sealed class PoubellesTests : IDisposable
    {
        private const long CompteA = 11, CompteB = 22, Alice = 101, Bob = 202;
        private const int Poubelle = 515000, AutrePoubelle = 515001, Carte = 191104002;
        private const string Cape = "[[118,25,0,0],[-1,1234,0,0]]";

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "poubelles-" + Guid.NewGuid().ToString("N"));
        private readonly Func<int, int?>? _drapeauxAvant = ObjetsLies.LireDrapeaux;
        private readonly Func<IEnumerable<GameSession>> _sessionsAvant = ServicePoubelles.SessionsEnJeu;
        private readonly Restrictions? _restrictionsAvant = Restrictions.Actuel;
        private readonly List<GameSession> _enJeu = new();
        private readonly string _monde;
        private readonly string _auth;
        private readonly StockPoubelles _stock;
        private long _uid = 8_000_000;

        public PoubellesTests()
        {
            Directory.CreateDirectory(_dossier);
            _monde = Connexion("world.db");
            _auth = Connexion("auth.db");
            Sql(_monde, $@"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                    Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                INSERT INTO Characters VALUES ({Alice}, {CompteA}, 0), ({Bob}, {CompteB}, 0);
                INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                    ({Alice}, 1, 289, 37, 63, '[]'), ({Alice}, 2, 44, 1, 63, '{Cape}'),
                    ({Alice}, 3, 44, 1, 0, '[]'), ({Alice}, 4, 44, 1, 63, '[[981,0,0,0]]'),
                    ({Bob}, 5, 289, 8, 63, '[]');");
            Sql(_auth, @"CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');");
            _stock = StockPoubelles.Creer(_monde);
            _stock.UidNeuf = () => System.Threading.Interlocked.Increment(ref _uid);
            StockPoubelles.Actuel = _stock;
            Restrictions.Actuel = new Restrictions(_auth, () => DateTime.UtcNow);
            ObjetsLies.LireDrapeaux = _ => ObjetsLies.BitEchangeable;
            GardeTransactions.DemandePin = _ => null;
            ServicePoubelles.SessionsEnJeu = () => _enJeu;
        }

        public void Dispose()
        {
            foreach (var s in _enJeu) EtatModules.Oublier(s);
            StockPoubelles.Actuel = null!;
            Restrictions.Actuel = _restrictionsAvant;
            ObjetsLies.LireDrapeaux = _drapeauxAvant;
            ServicePoubelles.SessionsEnJeu = _sessionsAvant;
            GardeTransactions.Vider();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private string Connexion(string fichier) => $"Data Source={Path.Combine(_dossier, fichier).Replace('\\', '/')};Pooling=False";

        private static void Sql(string connexion, string sql)
        {
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        private long Lire(string sql)
        {
            using var c = new SqliteConnection(_monde);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return Convert.ToInt64(t.ExecuteScalar());
        }

        private long BleEnTout()
            => Lire("SELECT IFNULL((SELECT SUM(Quantity) FROM CharacterItems WHERE Gid=289),0) + IFNULL((SELECT SUM(Quantite) FROM PoubelleObjets WHERE Gid=289),0)");

        private GameSession Joueur(long compte, long perso, int poubelle = Poubelle)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.EnterWorld();
            s.State.MapId = Carte;
            s.State.IsBinOpen = true;
            ServicePoubelles.Ouvrir(s, poubelle);
            _enJeu.Add(s);
            return s;
        }

        private static async Task<(bool Fait, string? Refus)> Geste(GameSession s, long uid, int quantite = 0, bool? sens = null)
        {
            using (SessionContext.Push(s))
                return await ServicePoubelles.BougerAsync(s, ServicePoubelles.Ouverte(s)!, uid, quantite, sens);
        }

        [Fact]
        public async Task Ce_qu_un_joueur_jette_un_autre_le_reprend_identique_et_une_seule_fois()
        {
            var alice = Joueur(CompteA, Alice);
            var bob = Joueur(CompteB, Bob);

            Assert.True((await Geste(alice, 2)).Fait);
            Assert.Equal(0, Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid=2"));
            var dedans = Assert.Single(_stock.Contenu(Poubelle));
            Assert.Equal((2L, 44, 1, Cape), (dedans.Uid, dedans.Gid, dedans.Quantity, dedans.Effects));

            Assert.True((await Geste(bob, 2)).Fait);
            Assert.Empty(_stock.Contenu(Poubelle));
            Assert.Equal(1, Lire($"SELECT COUNT(*) FROM CharacterItems WHERE CharacterId={Bob} AND Uid=2 AND Effects='{Cape}'"));

            // Le second clic ne trouve plus rien à prendre.
            Assert.False((await Geste(alice, 2, sens: false)).Fait);
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid=2"));
        }

        [Fact]
        public async Task Une_part_de_pile_se_regroupe_et_le_total_ne_change_jamais()
        {
            var alice = Joueur(CompteA, Alice);
            var bob = Joueur(CompteB, Bob);
            long avant = BleEnTout();

            Assert.True((await Geste(alice, 1, 10)).Fait);
            Assert.True((await Geste(bob, 5)).Fait);
            var pile = Assert.Single(_stock.Contenu(Poubelle));
            Assert.Equal(18, pile.Quantity);
            Assert.Equal(27, Lire("SELECT Quantity FROM CharacterItems WHERE Uid=1"));
            Assert.Equal(avant, BleEnTout());

            Assert.True((await Geste(alice, pile.Uid, 4)).Fait);
            Assert.Equal(31, Lire("SELECT Quantity FROM CharacterItems WHERE Uid=1"));
            Assert.Equal(14, _stock.Objet(Poubelle, pile.Uid)!.Quantity);
            Assert.Equal(avant, BleEnTout());

            // Plus que la pile : toute la pile, jamais plus.
            Assert.True((await Geste(bob, pile.Uid, int.MaxValue)).Fait);
            Assert.Equal(avant, BleEnTout());
            Assert.Empty(_stock.Contenu(Poubelle));
        }

        [Fact]
        public void Deux_joueurs_qui_prennent_le_meme_objet_en_meme_temps_n_en_font_pas_deux()
        {
            for (int tour = 0; tour < 25; tour++)
            {
                Sql(_monde, "DELETE FROM CharacterItems WHERE Gid=777; DELETE FROM PoubelleObjets;" +
                            $"INSERT INTO PoubelleObjets (Uid, Element, Gid, Quantite, Effets) VALUES ({900 + tour}, {Poubelle}, 777, 5, '[]');");
                long uid = 900 + tour;
                var gestes = new StockPoubelles.Geste[2];
                Parallel.Invoke(
                    () => gestes[0] = _stock.Reprendre(Poubelle, Alice, uid, 0),
                    () => gestes[1] = _stock.Reprendre(Poubelle, Bob, uid, 0));
                Assert.Single(gestes, g => g.Fait);
                Assert.Equal(5, Lire("SELECT IFNULL(SUM(Quantity),0) FROM CharacterItems WHERE Gid=777"));
            }
        }

        [Fact]
        public async Task Un_objet_porte_ou_lie_ou_d_un_autre_ne_se_jette_pas()
        {
            var alice = Joueur(CompteA, Alice);
            Assert.False((await Geste(alice, 3)).Fait);     // porté
            var lie = await Geste(alice, 4);
            Assert.False(lie.Fait);                         // lié au personnage
            Assert.False(string.IsNullOrEmpty(lie.Refus));
            Assert.False((await Geste(alice, 5)).Fait);     // à Bob
            Assert.Empty(_stock.Contenu(Poubelle));
            Assert.Equal(5, Lire("SELECT COUNT(*) FROM CharacterItems"));
        }

        [Fact]
        public async Task Un_compte_gele_ne_jette_ni_ne_reprend()
        {
            var alice = Joueur(CompteA, Alice);
            var bob = Joueur(CompteB, Bob);
            Assert.True((await Geste(alice, 2)).Fait);

            Restrictions.Actuel!.Poser(CompteB, GenreRestriction.DoublonGele, null, "essai", "test");
            var refus = await Geste(bob, 2);
            Assert.False(refus.Fait);
            Assert.False(string.IsNullOrEmpty(refus.Refus));
            Assert.NotNull(_stock.Objet(Poubelle, 2));
        }

        [Fact]
        public void Une_poubelle_pleine_refuse_mais_complete_encore_sa_pile()
        {
            Assert.True(_stock.Jeter(Poubelle, Alice, 1, 10, places: 1).Fait);
            Assert.Equal(StockPoubelles.Refus.Pleine, _stock.Jeter(Poubelle, Alice, 2, 0, places: 1).Refus);
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid=2"));
            Assert.True(_stock.Jeter(Poubelle, Bob, 5, 0, places: 1).Fait);
            Assert.Equal(18, Assert.Single(_stock.Contenu(Poubelle)).Quantity);
        }

        [Fact]
        public void Chaque_poubelle_a_son_contenu()
        {
            Assert.True(_stock.Jeter(Poubelle, Alice, 2, 0, 100).Fait);
            Assert.Empty(_stock.Contenu(AutrePoubelle));
            Assert.Equal(StockPoubelles.Refus.Absent, _stock.Reprendre(AutrePoubelle, Bob, 2, 0).Refus);
        }

        [Fact]
        public void Une_poubelle_quittee_ou_fermee_ne_prend_plus_de_geste()
        {
            var alice = Joueur(CompteA, Alice);
            Assert.NotNull(ServicePoubelles.Ouverte(alice));
            alice.State.MapId = Carte + 1;
            Assert.Null(ServicePoubelles.Ouverte(alice));
            alice.State.MapId = Carte;
            alice.State.IsBinOpen = false;
            Assert.Null(ServicePoubelles.Ouverte(alice));
        }

        [Fact]
        public void Le_donneur_d_uid_regarde_les_poubelles()
            => Assert.Contains(DatabaseManager.TablesDObjets, t => t.Table == StockPoubelles.Table);

        [Fact]
        public void Les_phrases_des_poubelles_sont_dans_le_fichier()
        {
            string fichier = File.ReadAllText(Paths.Resolve(TextesPoubelles.Fichier));
            using var doc = System.Text.Json.JsonDocument.Parse(fichier);
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesPoubelles.Cles)
                    Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out _), $"{langue} : {cle}");
        }
    }

    /// <summary>Étape D1b-129 (lot J14) : HDV du monde, piles coupées, butin.</summary>
    [Collection("Réglages du serveur")]
    public sealed class LotJ14Tests
    {
        private readonly ITestOutputHelper _sortie;

        public LotJ14Tests(ITestOutputHelper sortie) => _sortie = sortie;

        [Theory]
        [InlineData(153879299, 515303, 1261)]   // Incarnam, ressources : le premier HDV d'un nouveau joueur
        [InlineData(191102976, 515219, 1263)]   // Astrub, consommables : était un décor
        [InlineData(212861952, 535580, 1261)]   // Brâkmar : même dessin, cinq familles (toutes « consommables » avant)
        [InlineData(212860930, 535621, 1262)]
        [InlineData(212863491, 535623, 1263)]
        [InlineData(212861957, 535624, 1264)]
        [InlineData(212862469, 535625, 1265)]
        [InlineData(219677441, 523902, 1266)]
        [InlineData(192417794, 537303, 1267)]   // Astrub, cosmétiques, en intérieur
        public void Chaque_panneau_ouvre_l_HDV_de_sa_famille(long carte, int element, int id)
        {
            Interactives.Initialize();
            Assert.Equal(id, HotelsDeVente.DeElement(carte, element)?.Id);
        }

        [Fact]
        public void Les_45_HDV_du_client_sont_cliquables_avec_acheter_et_vendre()
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Paths.Resolve(HotelsDeVente.Fichier)));
            var lignes = doc.RootElement.GetProperty("elements").EnumerateArray().ToList();
            Assert.Equal(45, lignes.Count);

            Interactives.Initialize();
            TeleportManager.Initialize();
            Workshops.Initialize();
            InteractiveRegistry.Initialize();
            foreach (var ligne in lignes)
            {
                int element = ligne.GetProperty("element").GetInt32();
                int type = ligne.GetProperty("type").GetInt32();
                foreach (long carte in ligne.GetProperty("cartes").EnumerateArray().Select(c => c.GetInt64()))
                {
                    var declare = InteractiveRegistry.OnMap(carte).Single(x => x.Element.Id == element);
                    Assert.Equal(type, declare.Type);
                    var gestes = declare.Actions.Where(a => a.Kind == InteractiveActionKind.Hdv).Select(a => a.SkillId).OrderBy(s => s);
                    Assert.Equal(new[] { HotelsDeVente.CompetenceAcheter, HotelsDeVente.CompetenceVendre }, gestes);
                }
            }
        }

        [Fact]
        public void Une_table_des_HDV_illisible_ne_fait_rien_planter()
            => Assert.Empty(HotelsDeVente.LireLaTable(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json")));

        [Fact]
        public void Le_reste_d_une_pile_coupee_reste_dans_l_onglet_de_la_pile()
        {
            string fichier = Path.Combine(Path.GetTempPath(), "j14-" + Guid.NewGuid().ToString("N") + ".db");
            string connexion = $"Data Source={fichier.Replace('\\', '/')};Pooling=False";
            try
            {
                using var c = new SqliteConnection(connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER, Uid INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);
                                  CREATE TABLE boites_objets (Uuid TEXT NOT NULL, Uid INTEGER NOT NULL, PRIMARY KEY (Uuid, Uid));
                                  INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES (1, 5, 990129001, 3, 63, '[]'), (1, 6, 990129002, 3, 63, '[]');
                                  INSERT INTO boites_objets VALUES ('boite', 5);";
                t.ExecuteNonQuery();

                var rangee = PileSurLaTable.Separer(connexion, 1, 5, 990129001, 3, "[]", regrouper: true, uidNeuf: 99);
                Assert.True(rangee!.DansUneBoite);
                var libre = PileSurLaTable.Separer(connexion, 1, 6, 990129002, 3, "[]", regrouper: true, uidNeuf: 100);
                Assert.False(libre!.DansUneBoite);

                t.CommandText = "SELECT GROUP_CONCAT(Uid) FROM (SELECT Uid FROM boites_objets ORDER BY Uid);";
                Assert.Equal("5,99", t.ExecuteScalar());
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        [Fact]
        public void Le_coefficient_de_brisage_ne_baisse_qu_a_partir_de_la_population_voulue()
        {
            try
            {
                Breaking.PlayersNeeded = 50;
                Breaking.PlayersOnline = () => 49;
                Assert.False(Breaking.Applies());
                Assert.Equal(Breaking.FullCoefficient, Breaking.CoefficientOf(990129003));
                Breaking.PlayersOnline = () => 50;
                Assert.True(Breaking.Applies());
                Breaking.PlayersNeeded = 0;      // le départ : toujours, comme avant
                Breaking.PlayersOnline = () => 0;
                Assert.True(Breaking.Applies());
                Assert.Equal("0", Assert.Single(new ReglagesBrisage().Declarer()).Defaut);
            }
            finally
            {
                Breaking.PlayersNeeded = null;
                Breaking.PlayersOnline = null;
            }
        }

        [Fact]
        public void Un_retrait_de_banque_demesure_ne_deborde_pas()
        {
            string fichier = Path.Combine(Path.GetTempPath(), "j14-banque-" + Guid.NewGuid().ToString("N") + ".db");
            string connexion = $"Data Source={fichier.Replace('\\', '/')};Pooling=False";
            try
            {
                var banque = Server.Ajouts.Banque.StockBanque.Creer(connexion);
                using var c = new SqliteConnection(connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Kamas INTEGER); INSERT INTO Characters VALUES (1, 5000);";
                t.ExecuteNonQuery();

                Assert.Null(banque.BougerKamas(11, 1, 5000, long.MinValue));
                Assert.Null(banque.BougerKamas(11, 1, 5000, long.MinValue + 1));
                Assert.Null(banque.BougerKamas(11, 1, 5000, long.MaxValue));
                Assert.Equal(0, banque.Kamas(11));
                Assert.Equal((4000L, 1000L), banque.BougerKamas(11, 1, 5000, 1000)!.Value);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        [Theory]
        [InlineData(500L, 10L)]
        [InlineData(1L, 1L)]
        [InlineData(long.MaxValue, 184467440737095517L)]
        [InlineData(4700000000000000000L, 94000000000000000L)]
        public void La_taxe_de_l_HDV_ne_deborde_pas(long prix, long attendue)
            => Assert.Equal(attendue, GestesHdv.Taxe(prix, 2));

        [Theory]
        [InlineData(1L, 500L, false, true)]
        [InlineData(1000L, 100000L, false, true)]
        [InlineData(1000000L, 1L, false, true)]
        [InlineData(1000001L, 0L, false, false)]               // au-dessus de la borne, même gratuit
        [InlineData(18446744073709552L, 500L, false, false)]   // le message rejoué le 22/11
        [InlineData(100000L, 100000000000000L, false, false)]  // le total déborde sur 64 bits
        [InlineData(100000L, 30000L, true, false)]             // en fiches, il doit tenir sur 32 bits
        public void Un_achat_chez_un_PNJ_ne_deborde_pas(long quantite, long prix, bool fiches, bool permis)
            => Assert.Equal(permis, Server.Ajouts.VentePnj.GardeAchatPnj.Impossible(quantite, prix, fiches, 1_000_000) == null);

        /// <summary>La preuve demandée par le lot : le butin mesuré sur 1 000 combats, et le prix de la lecture d'une table.</summary>
        [Fact]
        public void Le_butin_sur_1000_tirages_suit_ses_taux()
        {
            if (!File.Exists(Paths.WorldDb)) return;
            var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            var taux = new ContexteTaux { Niveau = 100, Personnage = 1, Reglages = reglages };
            var de = new Random(129);

            var chrono = Stopwatch.StartNew();
            var table = DatabaseManager.GetMonsterLoot(281, 0);
            for (int i = 1; i < 1000; i++) DatabaseManager.GetMonsterLoot(281, 0);
            chrono.Stop();
            _sortie.WriteLine($"GetMonsterLoot : {chrono.Elapsed.TotalMilliseconds / 1000:0.000} ms par monstre");
            Assert.NotEmpty(table);

            foreach (var ligne in table)
            {
                double chance = TirageButin.Chance(registre, ligne, taux, 100);
                var butin = new Dictionary<int, int>();
                for (int i = 0; i < 1000; i++)
                {
                    var combat = new Dictionary<int, int>();
                    TirageButin.Tirer(new[] { ligne }, _ => true, _ => chance, () => de.NextDouble() * 100, combat);
                    if (combat.TryGetValue(ligne.ObjectId, out int n)) butin[ligne.ObjectId] = butin.GetValueOrDefault(ligne.ObjectId) + n;
                }
                double attendu = chance * 10;
                double ecart = 5 * Math.Sqrt(Math.Max(1, attendu * (1 - chance / 100)));
                int tombes = butin.GetValueOrDefault(ligne.ObjectId);
                _sortie.WriteLine($"objet {ligne.ObjectId} : {chance:0.###} % attendu {attendu:0.#}, tombé {tombes}");
                Assert.InRange(tombes, Math.Floor(attendu - ecart), Math.Ceiling(attendu + ecart));
            }
        }
    }
}

namespace Astresang.Tests.Economy
{
    /// <summary>Étape D1b-129 (INV-335) : la ligne annoncée d'un objet sans état de forge.</summary>
    [Collection("forgemagic")]
    public sealed class LigneAnnonceeTests
    {
        private const long Perso = 9_129_000_001;
        private const int Force = 118, Vitalite = 125, Anneau = 990_129_101;

        [Fact]
        public void La_vue_garde_la_ligne_annoncee_d_un_objet_arrive_sans_etat_de_forge()
        {
            Forgemagic.Declare(Force, 1);
            Forgemagic.Declare(Vitalite, 0.2);
            ForgeServeur.DeclarerFamilles(new Dictionary<int, int[]> { [Force] = new[] { 1, 3, 10 }, [Vitalite] = new[] { 5, 15, 50 } });
            var modele = new Forgemagic.Template
            {
                Gid = Anneau, Level = 100, Type = 9,
                Lines = new List<Forgemagic.TemplateLine> { new(Force, 10, 20, 0), new(Vitalite, 100, 200, 0) },
            };
            Forgemagic.Declare(modele);

            var s = GameSession.SinSocket();
            s.BindAccount(Perso, 1);
            s.State.CharacterId = Perso;
            using (SessionContext.Push(s))
            {
                long uid = DatabaseManager.NextItemUid();
                const string effets = "[[118,15,0,0],[125,150,0,0]]";
                Assert.True(DatabaseManager.InsertCharacterItem(uid, Perso, Anneau, 1, Equipment.Bag, effets));
                try
                {
                    Equipment.Add(uid, Anneau, 1, Equipment.Bag, effets);
                    var objet = Equipment.ByUid(uid)!;

                    Assert.True(ForgeMod.GarderLaLigneAnnoncee(modele, objet, new HasardRejoue(new[] { 0.25 })));
                    string garde = Forgemagic.Serialize(objet.Effects);
                    Assert.Contains("u=0.25", garde);

                    // Une autre lecture, avec un autre tirage : rien ne bouge.
                    Assert.False(ForgeMod.GarderLaLigneAnnoncee(modele, objet, new HasardRejoue(new[] { 0.9 })));
                    Assert.Equal(garde, Forgemagic.Serialize(objet.Effects));

                    // Et c'est en base : la ligne tient aussi après une déconnexion.
                    using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
                    c.Open();
                    using var t = c.CreateCommand();
                    t.CommandText = "SELECT Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u;";
                    t.Parameters.AddWithValue("$p", Perso);
                    t.Parameters.AddWithValue("$u", uid);
                    Assert.Equal(garde, t.ExecuteScalar());
                }
                finally
                {
                    DatabaseManager.DestroyCharacterItem(Perso, uid, 1);
                    Equipment.Remove(uid, 1);
                }
            }
        }
    }
}

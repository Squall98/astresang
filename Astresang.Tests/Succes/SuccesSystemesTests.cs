using System;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Ligues;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Ajouts.Succes;
using Astresang.Server.Network;
using Astresang.Server;
using Astresang.World.Achievements;
using Astresang.World.Content;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Succes
{
    /// <summary>
    /// Étape D1b-297 : les succès des systèmes ajoutés à la V1, lus dans les tables de leur module (élevage, ligues) par
    /// le vrai suivi des succès, et les critères du catalogue du client qui les portent.
    /// </summary>
    [Collection("Montures")]
    public sealed class SuccesSystemesTests : IDisposable
    {
        private const int Perso = 4297;
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "succes-systemes-" + Guid.NewGuid().ToString("N"));

        public SuccesSystemesTests()
        {
            Directory.CreateDirectory(_dossier);
            DonneesMontures.Forcees = DonneesMontures.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesMontures.Fichier)));
            TextesMontures.CheminForce = Path.Combine(Racine(), "datos", TextesMontures.Fichier);
            ServiceReproduction.Hasard = new Random(297);
            MagasinMontures.ConnexionPourTests = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            MagasinMontures.OublierCache();
        }

        public void Dispose()
        {
            DonneesMontures.Forcees = null;
            TextesMontures.CheminForce = null;
            ServiceReproduction.Hasard = Random.Shared;
            MagasinMontures.ConnexionPourTests = null;
            MagasinMontures.OublierCache();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        private SuiviSucces Suivi()
        {
            string chaine = $"Data Source={Path.Combine(_dossier, "succes.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(chaine))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = @"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, ServerId INTEGER,
                                      Level INTEGER, Experience INTEGER, Kamas INTEGER, RemainingPoints INTEGER);
                                  CREATE TABLE CharacterAchievements (CharacterId INTEGER, AchievementId INTEGER,
                                      Claimed INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (CharacterId, AchievementId));
                                  INSERT INTO Characters VALUES (" + Perso + ", 500, 290, 10, 1000, 50, 0);";
                q.ExecuteNonQuery();
            }
            var magasin = new MagasinSucces(chaine);
            magasin.CreerTables();
            var suivi = new SuiviSucces(Perso, new SessionState(), new QuestLog(new QuestCatalogue(), () => 1, () => 0), magasin, () => 0);
            suivi.Charger(Array.Empty<int>());
            return suivi;
        }

        private static Answer Juger(string critere, IAchievementFacts qui)
            => AchievementCriterion.Judge(critere, new AchievementCriterion.Who(qui, _ => false, () => 0));

        private static Monture Feconde(int modele, int sexe) => new()
        {
            Personnage = Perso, Modele = modele, Objet = DonneesMontures.Actuelles!.Modeles[modele].Objet, Sexe = sexe, Niveau = 100,
            Amour = 20000, Maturite = 20000, Endurance = 20000, Fertile = true, Capacites = Array.Empty<int>(), Lieu = LieuMonture.Etable,
        };

        [Fact]
        public void Une_naissance_a_l_etable_donne_les_succes_EB_de_son_modele_apres_le_signal()
        {
            var suivi = Suivi();
            Assert.Equal(0, suivi.Count(AchievementCounters.Births, AchievementCounters.Any));
            Assert.Equal(Answer.False, Juger("(EB>0,0)", suivi));

            // Client 3.6.10.11 : 33 × 46 (génération 2) ; les petits sont des 33, 46 ou 3 (génération 3).
            long pere = MagasinMontures.Ajouter(Feconde(33, 0));
            long mere = MagasinMontures.Ajouter(Feconde(46, 1));
            var r = ServiceReproduction.Accoupler(Perso, "fr", pere, mere);
            Assert.True(r.Reussi);
            int nes = r.Petits!.Count;
            int modele = r.Petits![0].Modele;

            // Lu une fois jusqu'au signal du système (ServiceReproduction le donne ; ici, pas de session en jeu).
            Assert.Equal(0, suivi.Count(AchievementCounters.Births, AchievementCounters.Any));
            suivi.Oublier(AchievementCounters.Births);
            Assert.Equal(nes, suivi.Count(AchievementCounters.Births, AchievementCounters.Any));
            Assert.Equal(r.Petits!.Count(p => p.Modele == modele), suivi.Count(AchievementCounters.Births, modele));

            Assert.Equal(Answer.True, Juger($"(EB>{modele},0)", suivi));
            Assert.Equal(Answer.True, Juger("(EB>0,0)", suivi));
            Assert.Equal(Answer.False, Juger("(EB>0,9)", suivi));            // Matrone : 10 naissances
            Assert.Equal(Answer.False, Juger("(EB>19,0)", suivi));           // Pourpre : jamais née ici
        }

        [Fact]
        public void La_ligue_du_Kolizeum_est_lue_dans_la_table_des_cotes()
        {
            string chaine = $"Data Source={Path.Combine(_dossier, "ligues.db").Replace('\\', '/')};Pooling=False";
            using var c = new SqliteConnection(chaine);
            c.Open();
            Assert.Empty(MagasinLigues.Ligues(c, Perso));                    // table absente : rien, sans erreur
            MagasinLigues.Initialiser(c);
            MagasinLigues.Ecrire(c, new CoteKolizeum(Perso, 1, 72, 1500, 17, 12, 3, 1500, 0));
            MagasinLigues.Ecrire(c, new CoteKolizeum(Perso, 3, 72, 300, 6, 1, 0, 300, 0));
            MagasinLigues.Ecrire(c, new CoteKolizeum(Perso + 1, 1, 72, 3000, 47, 99, 0, 3000, 0));
            var ligues = MagasinLigues.Ligues(c, Perso).ToDictionary(x => x.Ligue, x => x.Lignes);
            Assert.Equal(new[] { 6, 17 }, ligues.Keys.OrderBy(x => x));
        }

        [Fact]
        public void Les_succes_des_systemes_existent_dans_le_catalogue_du_client_et_se_jugent()
        {
            if (!File.Exists(Paths.AchievementsJson)) return;
            var book = new AchievementCatalogue();
            // Un succès de chaque système, critère lu dans le client 3.6.10.11.
            var attendus = new (int Succes, string Code)[]
            {
                (106, "EB"), (96, "EB"), (9025, "NC"), (8999, "NT"), (7804, "lB"), (1213, "Pr"), (1203, "Pa"),
                (9016, "EJ"), (8869, "ET"), (8870, "EY"), (8871, "EW"), (8898, "EZ"),
            };
            foreach (var (id, code) in attendus)
            {
                var a = book.Every.Single(x => x.Id == id);
                Assert.Contains(a.Objectives, o => o.Criterion.Contains(code, StringComparison.Ordinal));
                Assert.Contains(code, AchievementCriterion.Judged);
                // Un personnage neuf ne l'a pas ; personne n'en reste « inconnu ».
                foreach (var o in a.Objectives)
                    Assert.NotEqual(Answer.Unknown, Juger(o.Criterion, new Neuf()));
            }
        }

        /// <summary>Un personnage neuf, aligné nulle part mais connu (camp 0, niveau 0, rang 0).</summary>
        private sealed class Neuf : IAchievementFacts
        {
            public int Level => 1;
            public long MapId => 0;
            public bool Finished(int questId) => false;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
            public int? AlignmentSide => 0;
            public int? AlignmentLevel => 0;
            public int? AlignmentRank => 0;
            public long Count(string counter, int id) => 0;
            public long ItemCount(int itemId) => 0;
            public System.Collections.Generic.IEnumerable<(int Job, int Level)> Jobs => Array.Empty<(int, int)>();
            public int FinishedQuests => 0;
            public int ServerType => 0;
            public bool EarnedByAnotherOfTheAccount(int achievementId) => false;
        }
    }
}

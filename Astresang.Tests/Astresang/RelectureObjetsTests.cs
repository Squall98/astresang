using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Relecture D1b-184 des objets utilisables de D1b-162 : les quêtes qui redemandent l'objet qui les ouvre
    /// (point 2), les conditions de quête que le moteur ne sait pas lire (point 5), et la potion retirée du sac
    /// et son expérience écrites ensemble (point 3).
    /// </summary>
    public sealed class RelectureObjetsTests
    {
        // ─── Point 2 : l'objet que la quête redemande reste dans le sac ─────────────────────────────

        [Theory]
        [InlineData(600, 11269)]    // Vieille peluche : objectif 3798, la rapporter au PNJ 1279
        [InlineData(555, 11133)]    // objectif 3661, au PNJ 1275
        [InlineData(1516, 15335)]   // objectif 8592, au PNJ 2388
        public void L_objet_que_sa_quete_redemande_reste_meme_si_le_reglage_le_consomme(int quete, int modele)
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var livre = new QuestCatalogue();
            Assert.True(EffetsLecture.GarderObjet(reglageGarde: false, livre.Of(quete), modele));
            var p = EffetsLecture.PrevoirQuete(quete, q => true, EffetsLecture.GarderObjet(false, livre.Of(quete), modele));
            Assert.Equal(quete, p.Montant);
            Assert.True(p.Garde);
        }

        [Fact]
        public void Un_objet_que_sa_quete_ne_redemande_pas_suit_le_reglage()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var livre = new QuestCatalogue();
            // Vieille peluche Féca 11268 → quête 599 : aucun objectif ne la redemande.
            Assert.False(EffetsLecture.GarderObjet(reglageGarde: false, livre.Of(599), 11268));
            Assert.True(EffetsLecture.GarderObjet(reglageGarde: true, livre.Of(599), 11268));
            Assert.False(EffetsLecture.GarderObjet(reglageGarde: false, null, 11268));
        }

        // ─── Relecture D1b-185 (R1) : un document qui se donne lui-même ne double pas ────────────────

        private static Equipment.ItemEffect E(int effet, long num, long side = 0, long valeur = 0) => new(effet, valeur, num, side);

        [Fact]
        public void Lire_l_objet_29172_garde_exactement_un_exemplaire()
        {
            // 29172 : 620 (document 581, se relit), 2892 (descriptif) et 193 qui donne 29172 lui-même. Le 620 garde
            // l'objet ; le 193 le redonnait en plus : +1 à chaque lecture (duplication).
            var etat = new EtatUsage(200, 0, new Dictionary<int, int>(), 100, Modele: 29172);
            var plan = UsageObjets.Planifier(new[] { E(620, 581), E(2892, 422), E(193, 29172) }, "", etat, false, (a, b) => b);
            Assert.Null(plan.Refus);
            Assert.False(plan.Consomme);
            Assert.DoesNotContain(plan.Actions, a => a.Effet.Effect == 193);
            Assert.Contains(plan.Actions, a => a.Effet.Effect == 620);
        }

        [Fact]
        public void Un_don_d_un_autre_objet_reste_et_un_don_de_soi_consomme_reste_comme_avant()
        {
            // Une potion qui donne un autre objet : don gardé. Un objet consommé qui se redonne : solde nul, comme avant.
            var etat = new EtatUsage(200, 0, new Dictionary<int, int>(), 100, Modele: 29172);
            var autre = UsageObjets.Planifier(new[] { E(620, 581), E(193, 12345) }, "", etat, false, (a, b) => b);
            Assert.Contains(autre.Actions, a => a.Effet.Effect == 193);
            var seul = UsageObjets.Planifier(new[] { E(193, 29172) }, "", etat, false, (a, b) => b);
            Assert.True(seul.Consomme);
            Assert.Contains(seul.Actions, a => a.Effet.Effect == 193);
        }

        // ─── Point 5 : une condition à moitié lue n'ouvre pas la quête par l'objet ──────────────────

        private sealed class Faits : IQuestFacts
        {
            public int Level { get; init; } = 200;
            public long MapId => 0;
            public bool Finished(int questId) => false;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
        }

        private static readonly IReadOnlySet<string> Aucun = new HashSet<string>();

        [Fact]
        public void Une_condition_comprise_en_entier_ouvre_la_quete()
        {
            Assert.True(EffetsLecture.ConditionComplete(QuestCriterion.Judge("PL>99", new Faits()), Aucun));
            Assert.False(EffetsLecture.ConditionComplete(QuestCriterion.Judge("PL>99", new Faits { Level = 50 }), Aucun));
        }

        [Fact]
        public void Un_terme_que_le_moteur_ne_lit_pas_garde_la_quete_fermee()
        {
            // Peluche 11272 → quête 603 « PL>159&Sc=702 » : Sc (part de Frigost, lot 13) n'est pas lu, le moteur le laisse passer.
            var verdict = QuestCriterion.Judge("PL>159&Sc=702", new Faits());
            Assert.True(verdict.Met);
            Assert.Contains("Sc=702", verdict.Skipped);
            Assert.False(EffetsLecture.ConditionComplete(verdict, Aucun));
        }

        [Fact]
        public void Un_terme_accepte_par_le_fichier_ouvre_la_quete()
        {
            var verdict = QuestCriterion.Judge("PL>99&PZ=1", new Faits());
            Assert.False(EffetsLecture.ConditionComplete(verdict, Aucun));
            Assert.True(EffetsLecture.ConditionComplete(verdict, new HashSet<string> { "PZ=1" }));
            Assert.False(EffetsLecture.ConditionComplete(QuestCriterion.Judge("PL>99&PZ=1", new Faits { Level = 10 }),
                                                         new HashSet<string> { "PZ=1" }));
        }

        [Fact]
        public void Le_fichier_des_termes_acceptes_se_lit()
        {
            var acceptes = EffetsLecture.LireTermesAcceptes(Paths.Resolve(EffetsLecture.FichierTermesAcceptes));
            Assert.Contains("PZ=1", acceptes);
            // D1b-235, lot 13 : Sc=701/702/703 sont les parts de Frigost, pas des événements : acceptés (peluches 603-611, 1299-1303).
            Assert.Contains("Sc=702", acceptes);
            Assert.Contains("Sc=703", acceptes);
            Assert.DoesNotContain("Sc=967", acceptes);
            Assert.Empty(EffetsLecture.LireTermesAcceptes(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json")));
        }

        // ─── Point 3 : la potion part du sac et l'expérience s'écrit dans la même transaction ───────

        private sealed class BaseMonde : IDisposable
        {
            private readonly string _fichier = Path.Combine(Path.GetTempPath(), "d1b184-" + Guid.NewGuid().ToString("N") + ".db");
            public string Connexion => $"Data Source={_fichier.Replace('\\', '/')};Pooling=False";

            public BaseMonde(bool avecPersonnage = true)
            {
                Sql(@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Level INTEGER, Experience INTEGER, RemainingPoints INTEGER, VieManquante INTEGER DEFAULT 0);
                      CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                                                   Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);
                      INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES (7, 70, 34347, 3, 63, '[]');");
                if (avecPersonnage) Sql("INSERT INTO Characters VALUES (7, 10, 9000, 0, 12);");
            }

            public void Sql(string sql)
            {
                using var c = new SqliteConnection(Connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = sql;
                t.ExecuteNonQuery();
            }

            public object? Lire(string sql)
            {
                using var c = new SqliteConnection(Connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = sql;
                return t.ExecuteScalar();
            }

            public void Dispose()
            {
                try { File.Delete(_fichier); } catch { }
            }
        }

        [Fact]
        public void La_potion_part_et_l_experience_s_ecrit_ensemble()
        {
            using var b = new BaseMonde();
            Assert.True(DatabaseManager.ConsommerPourExperience(b.Connexion, 7, 70, 1, experience: 5_359_000, niveau: 50, points: 200, vieManquante: 0));
            Assert.Equal(2L, b.Lire("SELECT Quantity FROM CharacterItems WHERE Uid = 70;"));
            Assert.Equal(5_359_000L, b.Lire("SELECT Experience FROM Characters WHERE Id = 7;"));
            Assert.Equal(50L, b.Lire("SELECT Level FROM Characters WHERE Id = 7;"));
            Assert.Equal(200L, b.Lire("SELECT RemainingPoints FROM Characters WHERE Id = 7;"));
            Assert.Equal(0L, b.Lire("SELECT VieManquante FROM Characters WHERE Id = 7;"));
        }

        [Fact]
        public void Si_l_experience_ne_s_ecrit_pas_la_potion_reste_dans_le_sac()
        {
            // La ligne du personnage manque : l'écriture de l'expérience échoue, le retrait est annulé avec elle.
            using var b = new BaseMonde(avecPersonnage: false);
            Assert.False(DatabaseManager.ConsommerPourExperience(b.Connexion, 7, 70, 1, 5_359_000, 50, 200, 0));
            Assert.Equal(3L, b.Lire("SELECT Quantity FROM CharacterItems WHERE Uid = 70;"));
        }

        [Fact]
        public void Une_interruption_entre_le_retrait_et_le_gain_ne_perd_pas_la_potion()
        {
            using var b = new BaseMonde();
            DatabaseManager.PanneEntreRetraitEtGain = () => throw new IOException("coupure simulée");
            try
            {
                Assert.False(DatabaseManager.ConsommerPourExperience(b.Connexion, 7, 70, 1, 5_359_000, 50, 200, 0));
            }
            finally { DatabaseManager.PanneEntreRetraitEtGain = null; }
            Assert.Equal(3L, b.Lire("SELECT Quantity FROM CharacterItems WHERE Uid = 70;"));
            Assert.Equal(9000L, b.Lire("SELECT Experience FROM Characters WHERE Id = 7;"));
        }

        [Fact]
        public void Sans_potion_dans_le_sac_rien_ne_s_ecrit()
        {
            using var b = new BaseMonde();
            Assert.False(DatabaseManager.ConsommerPourExperience(b.Connexion, 7, 999, 1, 5_359_000, 50, 200, 0));
            Assert.False(DatabaseManager.ConsommerPourExperience(b.Connexion, 8, 70, 1, 5_359_000, 50, 200, 0));   // l'objet d'un autre
            Assert.Equal(9000L, b.Lire("SELECT Experience FROM Characters WHERE Id = 7;"));
            Assert.Equal(3L, b.Lire("SELECT Quantity FROM CharacterItems WHERE Uid = 70;"));
        }

        [Fact]
        public void La_derniere_potion_de_la_pile_part_entiere()
        {
            using var b = new BaseMonde();
            b.Sql("UPDATE CharacterItems SET Quantity = 1 WHERE Uid = 70;");
            Assert.True(DatabaseManager.ConsommerPourExperience(b.Connexion, 7, 70, 1, 5_359_000, 50, 200, 0));
            Assert.Equal(0L, b.Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 70;"));
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-177 : popoches de havre-sac (2031), visages (3796), corps (4060) et poses (4061) débloqués
    /// et gardés par personnage. Objets de world.db : 22072 Popoche Amakna (2031 → 2, 983), 34142 visage
    /// (3796 → 604 et 605), 34159 corps (4060 → 76 et 77), 34180 pose (4061 → 17).
    /// </summary>
    [Collection("D1b-177 deblocages")]
    public sealed class EffetsDeblocagesTests
    {
        private static Equipment.ItemEffect E(int effet, long valeur) => new(effet, valeur, 0, 0);

        private static EtatUsage Etat() => new(50, 0, new Dictionary<int, int>(), 100);

        private static PlanUsage Plan(IReadOnlyList<Equipment.ItemEffect> effets, Func<string, int, bool> deja, string? criteres = null)
        {
            var avant = EffetsDeblocages.DejaDebloque;
            var themes = EffetsDeblocages.ThemeConnu;
            try
            {
                EffetsDeblocages.DejaDebloque = deja;
                EffetsDeblocages.ThemeConnu = t => t is 2 or 57;
                return UsageObjets.Planifier(effets, criteres, Etat(), enCombat: false);
            }
            finally
            {
                EffetsDeblocages.DejaDebloque = avant;
                EffetsDeblocages.ThemeConnu = themes;
            }
        }

        [Fact]
        public void Une_popoche_reste_au_sac_quand_le_catalogue_des_themes_est_vide()
        {
            // D1b-191 : catalogue vide (illisible ou absent) = aucun thème reconnu, la popoche n'est pas consommée.
            Assert.False(EffetsDeblocages.ThemeDuCatalogue(2, themesDuCatalogue: 0, _ => true));
            Assert.True(EffetsDeblocages.ThemeDuCatalogue(2, themesDuCatalogue: 40, t => t == 2));
            Assert.False(EffetsDeblocages.ThemeDuCatalogue(999, themesDuCatalogue: 40, t => t == 2));
            var themes = EffetsDeblocages.ThemeConnu;
            var avant = EffetsDeblocages.DejaDebloque;
            try
            {
                EffetsDeblocages.DejaDebloque = (g, i) => false;
                EffetsDeblocages.ThemeConnu = t => EffetsDeblocages.ThemeDuCatalogue(t, 0, _ => true);
                var plan = UsageObjets.Planifier(new[] { E(2031, 2), E(983, 180) }, "OH!2", Etat(), enCombat: false);
                Assert.False(plan.Consomme);
            }
            finally
            {
                EffetsDeblocages.ThemeConnu = themes;
                EffetsDeblocages.DejaDebloque = avant;
            }
        }

        [Fact]
        public void Les_quatre_effets_sont_inscrits()
        {
            foreach (int e in new[] { 2031, 3796, 4060, 4061 })
                Assert.NotNull(UsageObjets.Traitement(e));
        }

        [Fact]
        public void La_popoche_debloque_son_theme_et_part()
        {
            var plan = Plan(new[] { E(2031, 2), E(983, 180) }, (g, i) => false, "OH!2");
            Assert.Null(plan.Refus);
            Assert.True(plan.Consomme);
            var a = Assert.Single(plan.Actions);
            Assert.Equal(2031, a.Effet.Effect);
            Assert.Equal(2, a.Montant);
        }

        [Fact]
        public void Un_theme_deja_debloque_ou_inconnu_laisse_la_popoche_dans_le_sac()
        {
            var deja = Plan(new[] { E(2031, 2) }, (g, i) => g == "theme" && i == 2);
            Assert.Equal(MessageJeu.PasLesConditions, deja.Refus);
            Assert.False(deja.Consomme);

            var inconnu = Plan(new[] { E(2031, 999) }, (g, i) => false);
            Assert.Equal(MessageJeu.PasLesConditions, inconnu.Refus);
        }

        [Fact]
        public void Un_visage_a_deux_tetes_debloque_celle_qui_manque()
        {
            var plan = Plan(new[] { E(3796, 604), E(3796, 605), E(983, 0) }, (g, i) => g == "visage" && i == 604);
            Assert.True(plan.Consomme);
            var a = Assert.Single(plan.Actions);
            Assert.Equal(605, a.Montant);

            var tout = Plan(new[] { E(3796, 604), E(3796, 605) }, (g, i) => true);
            Assert.Equal(MessageJeu.PasLesConditions, tout.Refus);
        }

        [Fact]
        public void Corps_et_pose_se_debloquent()
        {
            var corps = Plan(new[] { E(4060, 76), E(4060, 77) }, (g, i) => false);
            Assert.Equal(new long[] { 76, 77 }, corps.Actions.Select(a => a.Montant).ToArray());
            var pose = Plan(new[] { E(4061, 17) }, (g, i) => false);
            Assert.Equal(17, Assert.Single(pose.Actions).Montant);
            Assert.Equal("pose", EffetsDeblocages.Genre(4061));
            Assert.Equal("corps", EffetsDeblocages.Genre(4060));
        }

        [Fact]
        public void Le_deblocage_est_garde_par_personnage()
        {
            string f = Path.Combine(Path.GetTempPath(), $"d1b177-{Guid.NewGuid():N}.db");
            var avant = MagasinDeblocages.ConnexionForcee;
            try
            {
                MagasinDeblocages.ConnexionForcee = $"Data Source={f};Pooling=False";
                Assert.False(MagasinDeblocages.Possede(7, "theme", 2));
                Assert.True(MagasinDeblocages.Ajouter(7, "theme", 2, 22072));
                Assert.False(MagasinDeblocages.Ajouter(7, "theme", 2, 22072));   // déjà là : rien de plus
                Assert.True(MagasinDeblocages.Possede(7, "theme", 2));
                Assert.False(MagasinDeblocages.Possede(8, "theme", 2));          // un autre personnage
                Assert.False(MagasinDeblocages.Possede(7, "visage", 2));         // un autre genre
                Assert.True(MagasinDeblocages.Ajouter(7, "theme", 57, 27459));
                Assert.Equal(new[] { 2, 57 }, MagasinDeblocages.Liste(7, "theme"));
            }
            finally
            {
                MagasinDeblocages.ConnexionForcee = avant;
                try { File.Delete(f); } catch { }
            }
        }

        // ─── Relecture D1b-189 ───────────────────────────────────────────────────────────────

        private const long Perso = 1_000_001, Uid = 555_001;

        /// <summary>Une base à part : les objets du personnage (une pile de 3 visages 34142) et la table des déblocages.</summary>
        private static string BaseAPart(out string fichier)
        {
            fichier = Path.Combine(Path.GetTempPath(), $"d1b189-{Guid.NewGuid():N}.db");
            string cs = $"Data Source={fichier};Pooling=False";
            using var cx = new Microsoft.Data.Sqlite.SqliteConnection(cs);
            cx.Open();
            using var cmd = cx.CreateCommand();
            cmd.CommandText = @"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Name TEXT NOT NULL);
                CREATE TABLE CharacterItems (Uid INTEGER PRIMARY KEY, CharacterId INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL);";
            cmd.ExecuteNonQuery();
            cmd.CommandText = $"INSERT INTO Characters VALUES ({Perso}, 10, 'Ancien'); INSERT INTO CharacterItems VALUES ({Uid}, {Perso}, 34142, 3);";
            cmd.ExecuteNonQuery();
            MagasinDeblocages.CreerTable(cx, null);
            return cs;
        }

        private static long Scalaire(string cs, string sql)
        {
            using var cx = new Microsoft.Data.Sqlite.SqliteConnection(cs);
            cx.Open();
            using var cmd = cx.CreateCommand();
            cmd.CommandText = sql;
            return cmd.ExecuteScalar() is long n ? n : -1;
        }

        /// <summary>Les écritures que le gestionnaire passe à la transaction, pour ces effets (comme ItemUseHandler).</summary>
        private static List<Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, bool>> Ecritures(
            int modele, params (int Effet, long Id)[] effets)
            => effets.Select(x =>
            {
                var t = UsageObjets.Traitement(x.Effet)!;
                Assert.NotNull(t.Ecrire);
                return (Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, bool>)
                    ((cx, tx) => t.Ecrire!(cx, tx, Perso, modele, x.Id));
            }).ToList();

        [Fact]
        public void Les_quatre_deblocages_s_ecrivent_dans_la_transaction_du_retrait()
        {
            foreach (int e in new[] { 2031, 3796, 4060, 4061 })
                Assert.NotNull(UsageObjets.Traitement(e)!.Ecrire);
        }

        [Fact]
        public void Si_la_seconde_tete_est_refusee_l_objet_reste_et_rien_n_est_debloque()
        {
            string cs = BaseAPart(out string f);
            try
            {
                using (var cx = new Microsoft.Data.Sqlite.SqliteConnection(cs))
                {
                    cx.Open();
                    using var cmd = cx.CreateCommand();
                    cmd.CommandText = @"CREATE TRIGGER refus605 BEFORE INSERT ON DeblocagesPersonnage
                        WHEN NEW.Ident = 605 BEGIN SELECT RAISE(ABORT, 'refus d''essai'); END;";
                    cmd.ExecuteNonQuery();
                }
                Assert.False(RetraitAvecEcritures.Valider(cs, Perso, Uid, 1, Ecritures(34142, (3796, 604), (3796, 605))));
                Assert.Equal(3, Scalaire(cs, $"SELECT Quantity FROM CharacterItems WHERE Uid={Uid}"));
                Assert.Equal(0, Scalaire(cs, "SELECT COUNT(*) FROM DeblocagesPersonnage"));
            }
            finally { try { File.Delete(f); } catch { } }
        }

        [Fact]
        public void Sur_une_pile_le_premier_usage_debloque_et_le_second_garde_l_objet()
        {
            string cs = BaseAPart(out string f);
            try
            {
                Assert.True(RetraitAvecEcritures.Valider(cs, Perso, Uid, 1, Ecritures(34142, (3796, 604), (3796, 605))));
                Assert.Equal(2, Scalaire(cs, $"SELECT Quantity FROM CharacterItems WHERE Uid={Uid}"));
                Assert.Equal(2, Scalaire(cs, $"SELECT COUNT(*) FROM DeblocagesPersonnage WHERE CharacterId={Perso} AND Genre='visage'"));

                // Déjà débloqué (deux usages qui se croisent) : rien de neuf, la pile ne bouge pas.
                Assert.False(RetraitAvecEcritures.Valider(cs, Perso, Uid, 1, Ecritures(34142, (3796, 604))));
                Assert.Equal(2, Scalaire(cs, $"SELECT Quantity FROM CharacterItems WHERE Uid={Uid}"));
                Assert.Equal(2, Scalaire(cs, "SELECT COUNT(*) FROM DeblocagesPersonnage"));

                // L'objet d'un autre : rien.
                Assert.False(RetraitAvecEcritures.Valider(cs, Perso + 1, Uid, 1, Ecritures(22072, (2031, 2))));
                Assert.Equal(2, Scalaire(cs, $"SELECT Quantity FROM CharacterItems WHERE Uid={Uid}"));
            }
            finally { try { File.Delete(f); } catch { } }
        }

        [Fact]
        public void Un_personnage_supprime_ne_laisse_pas_ses_deblocages_a_qui_reprend_son_identifiant()
        {
            string cs = BaseAPart(out string f);
            var avant = MagasinDeblocages.ConnexionForcee;
            try
            {
                MagasinDeblocages.ConnexionForcee = cs;
                Assert.True(MagasinDeblocages.Ajouter(Perso, "theme", 2, 22072));
                Assert.Equal("Ancien", Astresang.Server.DatabaseManager.DeleteCharacterRows(Perso, 10, cs));

                // Même identifiant (MAX(Id) + 1), autre compte.
                Assert.Equal(0, Scalaire(cs, "SELECT COUNT(*) FROM Characters"));
                Scalaire(cs, $"INSERT INTO Characters VALUES ({Perso}, 20, 'Nouveau')");
                Assert.False(MagasinDeblocages.Possede(Perso, "theme", 2));
            }
            finally
            {
                MagasinDeblocages.ConnexionForcee = avant;
                try { File.Delete(f); } catch { }
            }
        }

        [Fact]
        public void Chaque_phrase_a_un_texte()
        {
            foreach (string cle in TextesDeblocages.Cles)
            {
                string t = TextesDeblocages.Get("fr", cle, 5);
                Assert.NotEqual(cle, t);
                Assert.Contains("5", t);
            }
        }
    }
}

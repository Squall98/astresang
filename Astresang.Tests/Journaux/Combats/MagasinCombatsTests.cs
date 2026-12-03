using System;
using System.IO;
using System.Linq;
using Astresang.Server.Journaux.Combats;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    /// <summary>
    /// La base des journaux de combat : écrire, lire, garder, et la purge du cahier (5.8, RF.20),
    /// avec une horloge qu'on avance à la main.
    /// </summary>
    public class MagasinCombatsTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "combats-tests-" + Guid.NewGuid().ToString("N"));
        private DateTime _maintenant = new DateTime(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);
        private static readonly ReglesPurge Regles = new ReglesPurge(15, 15, 30, 24);

        private MagasinCombats Magasin()
        {
            // Sans pool (D1b-270w) : les autres classes appellent SqliteConnection.ClearAllPools() en parallèle ;
            // fermer ainsi une connexion WAL de ce test pendant que Deplacer ouvre la base donnait « database is locked ».
            string chemin = Path.Combine(_dossier, "combats.db");
            var m = new MagasinCombats(chemin, Path.Combine(_dossier, "archives", "combats"),
                                       new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString(),
                                       () => _maintenant);
            m.Preparer();
            return m;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private long Combat(MagasinCombats m, bool aPlusieurs, DateTime debut, long personnage = 7)
        {
            long id = m.ProchainNumero();
            m.Ouvrir(id, 1000 + id, aPlusieurs ? "defi" : "monstres", aPlusieurs, 1, 2, debut,
                     new[]
                     {
                         new Combattant(personnage, "Essai", 0, false, 0, 0, 50, personnage, 300, "{}"),
                         new Combattant(-1, "Bouftou", 1, true, 101, 2, 6, 0, 330, "{}"),
                     },
                     new[] { personnage });
            m.Ajouter(id, new[] { new Evenement(0, debut, 1, "debut", 0, "{}"), new Evenement(1, debut, 1, "tour", personnage, "{}") });
            m.Fermer(id, debut.AddMinutes(3), "bleu", 4);
            return id;
        }

        [Fact]
        public void Un_combat_s_ecrit_et_se_relit()
        {
            var m = Magasin();
            long id = Combat(m, false, _maintenant);

            var r = m.Lire(id)!;
            Assert.Equal("monstres", r.Genre);
            Assert.False(r.APlusieurs);
            Assert.Equal("bleu", r.Gagnant);
            Assert.Equal(4, r.Rondes);
            Assert.Equal(2, r.Evenements);
            Assert.Equal("7", r.Personnages);
            Assert.Null(r.Archive);
            Assert.Equal(new[] { "debut", "tour" }, m.Journal(id).Select(e => e.Genre));
            Assert.Equal(new[] { 300, 330 }, m.Combattants(id).OrderBy(c => c.Equipe).Select(c => c.CaseDepart));
            Assert.Single(m.Derniers(7, 10));
            Assert.Empty(m.Derniers(8, 10));
        }

        [Fact]
        public void Un_combat_solo_s_efface_au_bout_de_15_jours_sans_archive()
        {
            var m = Magasin();
            long id = Combat(m, false, _maintenant);

            _maintenant = _maintenant.AddDays(14);
            Assert.Equal(0, m.Purger(Regles).Supprimes);
            Assert.NotNull(m.Lire(id));

            _maintenant = _maintenant.AddDays(2);
            var b = m.Purger(Regles);
            Assert.Equal(1, b.Supprimes);
            Assert.Equal(0, b.Archives);
            Assert.Null(m.Lire(id));
            Assert.Empty(m.Archives());
            Assert.Empty(m.Journal(id));
        }

        [Fact]
        public void Un_combat_a_plusieurs_part_a_l_archive_de_son_mois()
        {
            var m = Magasin();
            long id = Combat(m, true, _maintenant);

            _maintenant = _maintenant.AddDays(16);
            var b = m.Purger(Regles);
            Assert.Equal(1, b.Archives);
            Assert.Equal(0, b.Supprimes);

            var r = m.Lire(id)!;
            Assert.Equal("combats-2026-10.db", r.Archive);
            Assert.Equal(2, r.Evenements);
            Assert.Empty(m.Derniers(0, 10));
        }

        [Fact]
        public void Un_combat_signale_reste_30_jours_puis_part_a_l_archive()
        {
            var m = Magasin();
            long id = Combat(m, false, _maintenant);
            Assert.True(m.Signaler(id, _maintenant));

            _maintenant = _maintenant.AddDays(20);
            Assert.Equal(0, m.Purger(Regles).Archives);
            Assert.Null(m.Lire(id)!.Archive);

            _maintenant = _maintenant.AddDays(11);
            var b = m.Purger(Regles);
            Assert.Equal(1, b.Archives);
            Assert.Equal(0, b.Supprimes);
            Assert.NotNull(m.Lire(id)!.Archive);
        }

        [Fact]
        public void Un_combat_garde_ne_part_jamais_et_la_garde_se_retire()
        {
            var m = Magasin();
            long id = Combat(m, false, _maintenant);
            Assert.Equal(ResultatGarde.Garde, m.Garder(id, true, "MJ Essai", "bug du sort"));
            Assert.Equal(ResultatGarde.DejaGarde, m.Garder(id, true, "MJ Essai", ""));

            _maintenant = _maintenant.AddYears(5);
            var b = m.Purger(Regles);
            Assert.Equal(0, b.Supprimes);
            Assert.Equal(1, b.Gardes);
            var r = m.Lire(id)!;
            Assert.True(r.Garde);
            Assert.Equal("bug du sort", r.GardeMotif);

            Assert.Equal(ResultatGarde.Retire, m.Garder(id, false, "MJ Essai", ""));
            Assert.Equal(ResultatGarde.PasGarde, m.Garder(id, false, "MJ Essai", ""));
            Assert.Equal(1, m.Purger(Regles).Supprimes);
            Assert.Equal(ResultatGarde.Introuvable, m.Garder(id, true, "MJ Essai", ""));
        }

        [Fact]
        public void Garder_un_combat_archive_le_ramene_dans_la_base()
        {
            var m = Magasin();
            long id = Combat(m, true, _maintenant);
            _maintenant = _maintenant.AddDays(16);
            m.Purger(Regles);
            Assert.NotNull(m.Lire(id)!.Archive);

            Assert.Equal(ResultatGarde.Garde, m.Garder(id, true, "MJ Essai", "signalement"));
            var r = m.Lire(id)!;
            Assert.Null(r.Archive);
            Assert.True(r.Garde);
            Assert.Equal(2, m.Journal(id).Count);
            Assert.Equal(2, m.Combattants(id).Count);
        }

        [Fact]
        public void Une_sanction_en_cours_retient_le_combat_et_plus_apres()
        {
            var m = Magasin();
            long id = Combat(m, false, _maintenant);
            Assert.True(m.LierSanction(id, _maintenant.AddDays(60)));

            _maintenant = _maintenant.AddDays(40);
            Assert.Equal(0, m.Purger(Regles).Supprimes);
            Assert.NotNull(m.Lire(id));

            _maintenant = _maintenant.AddDays(30);
            Assert.Equal(1, m.Purger(Regles).Supprimes);
        }

        [Fact]
        public void Les_archives_expirent_apres_24_mois_sauf_sanction_en_cours()
        {
            var m = Magasin();
            long simple = Combat(m, true, _maintenant);
            long sanctionne = Combat(m, true, _maintenant);
            Assert.True(m.LierSanction(sanctionne, null));     // sans fin
            m.Signaler(sanctionne, _maintenant);

            // La sanction retient le second dans la base vivante ; le premier part à l'archive.
            _maintenant = _maintenant.AddDays(16);
            Assert.Equal(1, m.Purger(Regles).Archives);

            // 24 mois après la fin du mois d'octobre 2026 : l'archive se vide et s'efface.
            _maintenant = new DateTime(2028, 10, 31, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(0, m.Purger(Regles).ArchivesExpirees);
            _maintenant = new DateTime(2028, 11, 1, 1, 0, 0, DateTimeKind.Utc);
            var b = m.Purger(Regles);
            Assert.Equal(1, b.ArchivesExpirees);
            Assert.Equal(1, b.FichiersSupprimes);
            Assert.Null(m.Lire(simple));
            Assert.NotNull(m.Lire(sanctionne));
            Assert.Empty(m.Archives());
        }

        [Fact]
        public void Une_archive_garde_un_combat_dont_la_sanction_court_encore()
        {
            var m = Magasin();
            long id = Combat(m, true, _maintenant);
            _maintenant = _maintenant.AddDays(16);
            m.Purger(Regles);
            Assert.NotNull(m.Lire(id)!.Archive);

            // Une sanction posée sur un combat déjà archivé le ramène dans la base vivante.
            Assert.True(m.LierSanction(id, null));
            Assert.Null(m.Lire(id)!.Archive);
            _maintenant = _maintenant.AddYears(10);
            m.Purger(Regles);
            Assert.NotNull(m.Lire(id));
        }

        [Fact]
        public void Les_numeros_ne_reviennent_jamais()
        {
            var m = Magasin();
            long a = Combat(m, false, _maintenant);
            _maintenant = _maintenant.AddDays(20);
            m.Purger(Regles);
            long b = Combat(m, false, _maintenant);
            Assert.True(b > a);
        }
    }
}

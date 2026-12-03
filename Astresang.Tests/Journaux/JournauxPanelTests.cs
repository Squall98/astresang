using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.JournauxDuServeur;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Journaux;
using Astresang.Server.Reglages;
using Astresang.Tests.Admin;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Journaux
{
    /// <summary>La base des journaux, ses archives chiffrées et la sortie du journal du staff (DP-09), sur des fichiers jetables.</summary>
    public sealed class JournauxPanelTests : IDisposable
    {
        private static readonly byte[] Cle = CoffreArchive.Cle("cle-de-test");

        private readonly string _dossier = Directory.CreateTempSubdirectory("astresang-journaux-").FullName;
        private readonly MagasinJournaux _magasin;
        private readonly MagasinJournalStaff _staff;
        private readonly ArchivesJournaux _archives;
        private DateTime _maintenant = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);
        private byte[]? _cle = Cle;

        public JournauxPanelTests()
        {
            _magasin = new MagasinJournaux(Path.Combine(_dossier, "journaux.db"), direct: true);
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            _archives = Nouvelles();
        }

        private ArchivesJournaux Nouvelles() =>
            new(_magasin, () => _staff, Path.Combine(_dossier, "archives"), () => _cle, () => _maintenant);

        public void Dispose()
        {
            _magasin.Dispose();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private void Ligne(string quand, string evenement = "fight.started", long compte = 7, long personnage = 70, string details = "{\"carte\":1}")
            => _magasin.Deposer(new ActivityJournal.LigneActivite(DateTimeOffset.Parse(quand), evenement, compte, personnage, details));

        private void Geste(string quand, string action = "annonce")
            => _staff.Ajouter(DateTime.Parse(quand).ToUniversalTime(), "panel", 1, "Chef", action, "", "{}");

        private string Chemin(string fichier) => Path.Combine(_archives.Dossier, fichier);

        // ─── La base ────────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("alerte.staff", "alertes")]
        [InlineData("triche.refusee", "securite")]
        [InlineData("paquets.coupure", "securite")]
        [InlineData("command.requested", "staff")]
        [InlineData("compte.connexion", "connexions")]
        [InlineData("fight.ended", "combats")]
        [InlineData("item.granted", "jeu")]
        [InlineData("nouveau.jamais_vu", "jeu")]
        public void Chaque_evenement_a_son_onglet(string evenement, string famille)
            => Assert.Equal(famille, MagasinJournaux.FamilleDe(evenement));

        [Fact]
        public void Le_journal_d_activite_recopie_chaque_ligne_et_le_fichier_reste_ecrit()
        {
            var fichier = new List<string>();
            var journal = new ActivityJournal(fichier.Add) { Copie = _magasin.Deposer };

            journal.Write("compte.connexion", 5, 50, new { espace = "jeu" });

            Assert.Single(fichier);
            var l = Assert.Single(_magasin.Chercher(new FiltreJournal("connexions")));
            Assert.Equal((5L, 50L), (l.Compte, l.Personnage));
            Assert.Contains("\"espace\":\"jeu\"", l.Details);
        }

        [Fact]
        public void Une_base_en_panne_ne_coute_rien_au_fichier()
        {
            var fichier = new List<string>();
            var journal = new ActivityJournal(fichier.Add) { Copie = _ => throw new IOException("disque") };
            journal.Write("compte.connexion", 5);
            Assert.Single(fichier);
        }

        [Fact]
        public void Les_filtres_se_cumulent_et_les_refus_sans_compte_se_cachent()
        {
            Ligne("2026-10-01T10:00:00Z", "triche.refusee", 0, 0, "{\"quoi\":\"sort\"}");
            Ligne("2026-10-02T10:00:00Z", "triche.refusee", 9, 90, "{\"quoi\":\"marche\"}");
            Ligne("2026-10-03T10:00:00Z", "item.granted", 9, 90);

            Assert.Single(_magasin.Chercher(new FiltreJournal("securite")));
            Assert.Equal(2, _magasin.Chercher(new FiltreJournal("securite", AvecSansCompte: true)).Count);
            Assert.Equal(2, _magasin.Chercher(new FiltreJournal(Compte: 9)).Count);
            Assert.Single(_magasin.Chercher(new FiltreJournal(Texte: "marche")));
            Assert.Single(_magasin.Chercher(new FiltreJournal(Depuis: "2026-10-03", Jusqua: "2026-10-03")));
            Assert.Equal(1L, _magasin.CompterParFamille()["jeu"]);
        }

        // ─── Les archives ───────────────────────────────────────────────────────────────────

        [Fact]
        public void La_limite_garde_trois_mois_entiers()
        {
            Assert.Equal(new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), ArchivesJournaux.LimiteDeGarde(_maintenant, 3));
            Assert.Equal(new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc), ArchivesJournaux.LimiteDeGarde(new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc), 3));
        }

        [Fact]
        public void Un_mois_qui_a_fait_son_temps_part_chiffre_et_se_rouvre_a_l_identique()
        {
            Ligne("2026-05-10T10:00:00Z", details: "{\"secret\":\"mot-cherche\"}");
            Ligne("2026-05-11T10:00:00Z", compte: 8);
            Ligne("2026-06-11T10:00:00Z");
            Ligne("2026-10-11T10:00:00Z");

            var bilan = _archives.Exporter(ArchivesJournaux.LimiteDeGarde(_maintenant, 3));

            Assert.Equal("", bilan.Erreur);
            Assert.Equal(new[] { "journaux-2026-05.astj", "journaux-2026-06.astj" }, bilan.Fichiers);
            Assert.Equal(3, bilan.LignesJournal);
            Assert.Equal("2026-10", Assert.Single(_magasin.Chercher(new FiltreJournal())).Quand[..7]);

            // Chiffré : rien ne se lit dans le fichier, et ce n'est même plus une base.
            byte[] brut = File.ReadAllBytes(Chemin("journaux-2026-05.astj"));
            Assert.DoesNotContain("mot-cherche", System.Text.Encoding.Latin1.GetString(brut));
            Assert.DoesNotContain("SQLite", System.Text.Encoding.Latin1.GetString(brut));

            Assert.Null(_archives.Ouvrir("journaux-2026-05.astj"));
            var lues = MagasinJournaux.Chercher(_archives.Ouverte("journaux-2026-05.astj")!, new FiltreJournal());
            Assert.Equal(2, lues.Count);
            Assert.Contains(lues, l => l.Details.Contains("mot-cherche"));
            Assert.Single(MagasinJournaux.Chercher(_archives.Ouverte("journaux-2026-05.astj")!, new FiltreJournal(Compte: 8)));

            var registre = _magasin.Registre().Single(a => a.Fichier == "journaux-2026-05.astj");
            Assert.Equal(2, registre.Lignes);
            Assert.Equal(new[] { "7", "8" }, registre.Comptes.Split(',').OrderBy(x => x));

            _archives.Fermer("journaux-2026-05.astj");
            Assert.Null(_archives.Ouverte("journaux-2026-05.astj"));
            Assert.Empty(Directory.GetFiles(Path.Combine(_archives.Dossier, "ouvertes")));
        }

        [Fact]
        public void Exporter_deux_fois_le_meme_mois_ne_remplace_rien()
        {
            Ligne("2026-10-01T10:00:00Z");
            Assert.Equal("journaux-2026-10.astj", _archives.Exporter(_maintenant).Fichiers.Single());
            Ligne("2026-10-02T10:00:00Z");
            Assert.Equal("journaux-2026-10-2.astj", _archives.Exporter(_maintenant).Fichiers.Single());
            Assert.Empty(_archives.Exporter(_maintenant).Fichiers);
        }

        [Fact]
        public void Sans_cle_rien_ne_part_et_rien_n_est_perdu()
        {
            _cle = null;
            Ligne("2026-01-10T10:00:00Z");
            var bilan = _archives.Exporter(_maintenant);
            Assert.Contains("clé", bilan.Erreur);
            Assert.Single(_magasin.Chercher(new FiltreJournal()));
            Assert.Empty(Directory.GetFiles(_archives.Dossier, "*.astj"));
        }

        [Fact]
        public void Une_archive_touchee_ou_une_mauvaise_cle_ne_s_ouvre_pas()
        {
            Ligne("2026-01-10T10:00:00Z");
            _archives.Exporter(_maintenant);
            string fichier = "journaux-2026-01.astj";

            _cle = CoffreArchive.Cle("une-autre");
            Assert.Contains("déchiffre", _archives.Ouvrir(fichier));

            _cle = Cle;
            byte[] brut = File.ReadAllBytes(Chemin(fichier));
            brut[^1] ^= 1;
            File.WriteAllBytes(Chemin(fichier), brut);
            Assert.Contains("changé", _archives.Ouvrir(fichier));

            // Même sans le registre pour le dire, le chiffrement le voit.
            _magasin.OublierArchive(fichier);
            Assert.Contains("déchiffre", _archives.Ouvrir(fichier));
        }

        [Fact]
        public void Un_fichier_coupe_a_la_fin_ne_s_ouvre_pas()
        {
            string clair = Path.Combine(_dossier, "clair.bin"), chiffre = Path.Combine(_dossier, "c.astj"), relu = Path.Combine(_dossier, "relu.bin");
            // Plus gros qu'un morceau, et incompressible : plusieurs morceaux.
            File.WriteAllBytes(clair, RandomNumberGenerator.GetBytes(9 * 1024 * 1024));
            CoffreArchive.Chiffrer(clair, chiffre, Cle);
            CoffreArchive.Dechiffrer(chiffre, relu, Cle);
            Assert.Equal(CoffreArchive.Empreinte(clair), CoffreArchive.Empreinte(relu));

            byte[] brut = File.ReadAllBytes(chiffre);
            File.WriteAllBytes(chiffre, brut[..(4 * 1024 * 1024 + 100)]);
            Assert.ThrowsAny<Exception>(() => CoffreArchive.Dechiffrer(chiffre, relu, Cle));
        }

        [Theory]
        [InlineData("..\\journal-staff.db")]
        [InlineData("../journaux-2026-01.astj")]
        [InlineData("journaux-2026-01.db")]
        [InlineData("autre-2026-01.astj")]
        public void Ouvrir_refuse_ce_qui_n_est_pas_un_nom_d_archive(string nom)
            => Assert.Contains("nom", _archives.Ouvrir(nom));

        [Fact]
        public void Ce_qu_un_arret_brutal_a_laisse_en_clair_disparait_au_demarrage()
        {
            Ligne("2026-01-10T10:00:00Z");
            _archives.Exporter(_maintenant);
            Assert.Null(_archives.Ouvrir("journaux-2026-01.astj"));
            Assert.Single(Directory.GetFiles(Path.Combine(_archives.Dossier, "ouvertes")));

            _ = Nouvelles();

            Assert.False(Directory.Exists(Path.Combine(_archives.Dossier, "ouvertes")));
        }

        [Fact]
        public void Une_archive_ouverte_et_oubliee_se_referme_seule()
        {
            Ligne("2026-01-10T10:00:00Z");
            _archives.Exporter(_maintenant);
            _archives.Ouvrir("journaux-2026-01.astj");

            _maintenant = _maintenant.AddMinutes(59);
            _archives.FermerLesOubliees();
            Assert.NotNull(_archives.Ouverte("journaux-2026-01.astj"));

            _maintenant = _maintenant.AddMinutes(61);
            _archives.FermerLesOubliees();
            Assert.Null(_archives.Ouverte("journaux-2026-01.astj"));
        }

        [Fact]
        public void Au_bout_de_deux_ans_seules_les_archives_sans_sanction_en_cours_s_en_vont()
        {
            Ligne("2024-01-10T10:00:00Z", compte: 11);
            Ligne("2024-02-10T10:00:00Z", compte: 22);
            Ligne("2026-01-10T10:00:00Z", compte: 11);
            Geste("2024-01-10T10:00:00Z");
            _archives.Exporter(_maintenant);

            var (effacees, gardees) = _archives.Expirer(24, compte => compte == 22);

            Assert.Equal((1, 1), (effacees, gardees));
            Assert.False(File.Exists(Chemin("journaux-2024-01.astj")));
            Assert.True(File.Exists(Chemin("journaux-2024-02.astj")));
            Assert.True(File.Exists(Chemin("journaux-2026-01.astj")));
            Assert.True(File.Exists(Chemin("staff-2024-01.astj")));
        }

        // ─── Le journal du staff ────────────────────────────────────────────────────────────

        [Fact]
        public void Le_staff_sort_de_la_base_et_la_chaine_reste_entiere()
        {
            Geste("2026-05-10T10:00:00Z");
            Geste("2026-05-11T10:00:00Z");
            Geste("2026-06-11T10:00:00Z");
            Geste("2026-10-11T10:00:00Z");
            string empreinte3 = _staff.Dernieres(1, 4).Single().Empreinte;

            var bilan = _archives.Exporter(ArchivesJournaux.LimiteDeGarde(_maintenant, 3));

            Assert.Equal("", bilan.Erreur);
            Assert.Equal(3, bilan.LignesStaff);
            Assert.Equal(new[] { "staff-2026-05.astj", "staff-2026-06.astj" }, bilan.Fichiers);

            Assert.Equal(4, Assert.Single(_staff.Dernieres(100)).N);
            Assert.Equal(3, _staff.Reprise()!.N);
            Assert.Equal(empreinte3, _staff.Reprise()!.Empreinte);

            Assert.True(_staff.Controler().Ok);
            var complet = _archives.Controler();
            Assert.True(complet.Ok, complet.Raison);
            Assert.Equal(4, complet.Lignes);
            Assert.Equal(2, complet.Archives);

            // La suite s'accroche, et les gardes sont toujours là.
            Assert.Equal(5, _staff.Ajouter(_maintenant, "panel", 1, "Chef", "apres", "", "{}").N);
            Assert.True(_archives.Controler().Ok);
            using var c = new SqliteConnection($"Data Source={_staff.Chemin};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM Lignes;";
            Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
        }

        [Fact]
        public void Tout_sortir_laisse_une_base_vide_qui_continue_au_bon_numero()
        {
            Geste("2026-05-10T10:00:00Z");
            Geste("2026-05-11T10:00:00Z");
            _archives.Exporter(_maintenant);

            Assert.Empty(_staff.Dernieres(10));
            var controle = _staff.Controler();
            Assert.True(controle.Ok);
            Assert.Equal(2, controle.Lignes);

            Assert.Equal(3, _staff.Ajouter(_maintenant, "panel", 1, "Chef", "apres", "", "{}").N);
            Assert.True(_archives.Controler().Ok);
        }

        [Fact]
        public void Une_archive_du_staff_ouverte_se_lit_comme_la_base()
        {
            Geste("2026-05-10T10:00:00Z", "expulsion");
            Geste("2026-05-11T10:00:00Z", "annonce");
            _archives.Exporter(_maintenant);

            Assert.Null(_archives.Ouvrir("staff-2026-05.astj"));
            var lignes = new MagasinJournalStaff(_archives.Ouverte("staff-2026-05.astj")!).Chercher("", "expulsion", 10);
            Assert.Equal("expulsion", Assert.Single(lignes).Action);
        }

        [Fact]
        public void Une_archive_retiree_ou_changee_casse_le_controle_complet()
        {
            Geste("2026-05-10T10:00:00Z");
            Geste("2026-06-10T10:00:00Z");
            Geste("2026-10-10T10:00:00Z");
            _archives.Exporter(ArchivesJournaux.LimiteDeGarde(_maintenant, 3));
            Assert.True(_archives.Controler().Ok);

            string cible = Chemin("staff-2026-05.astj");
            byte[] brut = File.ReadAllBytes(cible);

            brut[^1] ^= 1;
            File.WriteAllBytes(cible, brut);
            var change = _archives.Controler();
            Assert.False(change.Ok);
            Assert.Contains("a changé", change.Raison);

            File.Delete(cible);
            var retire = _archives.Controler();
            Assert.False(retire.Ok);
            Assert.Contains("plus là", retire.Raison);

            // Le registre oublié aussi : la ligne 1 manque quand même.
            _magasin.OublierArchive("staff-2026-05.astj");
            var oublie = _archives.Controler();
            Assert.False(oublie.Ok);
            Assert.Contains("disparu", oublie.Raison);
        }

        [Fact]
        public void Une_ancre_d_avant_la_sortie_se_verifie_dans_les_archives()
        {
            Geste("2026-05-10T10:00:00Z");
            Geste("2026-05-11T10:00:00Z");
            var bonne = _staff.Controler();
            _staff.AjouterAncre("2026-05-11", bonne.Lignes, bonne.Empreinte, _maintenant);
            Geste("2026-10-10T10:00:00Z");
            _archives.Exporter(ArchivesJournaux.LimiteDeGarde(_maintenant, 3));

            // Elle est gardée dans la base neuve, et la chaîne relue la retrouve.
            Assert.Single(_staff.Ancres());
            Assert.True(_staff.Controler().Ok);
            Assert.True(_archives.Controler().Ok);

            // Une ancre qui ne colle pas à une ligne archivée ne se voit qu'au contrôle complet.
            _staff.AjouterAncre("2026-05-12", 1, "fausse-empreinte", _maintenant);
            Assert.True(_staff.Controler().Ok);
            var complet = _archives.Controler();
            Assert.False(complet.Ok);
            Assert.Contains("ancre", complet.Raison);
        }

        [Fact]
        public void Une_ancre_fausse_sur_une_ligne_en_base_empeche_la_sortie()
        {
            Geste("2026-05-10T10:00:00Z");
            _staff.AjouterAncre("2026-05-12", 1, "fausse-empreinte", _maintenant);

            var refus = _archives.Exporter(_maintenant);

            Assert.Contains("ne se vérifie plus", refus.Erreur);
            Assert.Single(_staff.Dernieres(10));
        }

        [Fact]
        public void Une_chaine_cassee_n_est_pas_sortie_c_est_une_preuve()
        {
            Geste("2026-05-10T10:00:00Z");
            using (var c = new SqliteConnection($"Data Source={_staff.Chemin};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DROP TRIGGER Lignes_pas_de_modification; UPDATE Lignes SET Nom = 'Autre';";
                cmd.ExecuteNonQuery();
            }

            var bilan = _archives.Exporter(_maintenant);

            Assert.Contains("ne se vérifie plus", bilan.Erreur);
            Assert.Empty(bilan.Fichiers);
            Assert.Single(_staff.Dernieres(10));
        }

        [Fact]
        public void Un_export_rate_apres_l_archive_ne_compte_pas_deux_fois_au_controle()
        {
            Geste("2026-05-10T10:00:00Z");
            Geste("2026-10-10T10:00:00Z");
            string neuve = _staff.Chemin + ".neuve";

            // L'archive est faite, les lignes restent : c'est ce que laisse un remplacement qui rate.
            string travail = Path.Combine(_dossier, "copie.db");
            _staff.Copier(travail, 1, 1);
            CoffreArchive.Chiffrer(travail, Chemin("staff-2026-05.astj"), Cle);
            _magasin.NoterArchive(new EntreeArchive("staff-2026-05.astj", ArchivesJournaux.GenreStaff, "2026-05", 1, 1, 1, 0,
                CoffreArchive.Empreinte(Chemin("staff-2026-05.astj")), "2026-10-31", ""));

            var complet = _archives.Controler();
            Assert.True(complet.Ok, complet.Raison);
            Assert.Equal(2, complet.Lignes);
            Assert.False(File.Exists(neuve));
        }
    }

    /// <summary>Les actions non gérées vues par le panel : même liste que D1a-12, dans une base temporaire.</summary>
    [Collection("Lista de acciones")]
    public sealed class ActionsDuPanelTests : IDisposable
    {
        private readonly string _ancienne = ActionsNonGerees.Conexion;
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"actions-panel-{Guid.NewGuid():N}.db");

        public ActionsDuPanelTests()
        {
            ActionsNonGerees.OlvidarMemoria();
            ActionsNonGerees.Conexion = "Data Source=" + _fichier.Replace('\\', '/') + ";Pooling=False";
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto", "uso 1");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto", "uso 2");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Efecto, "efecto 1016", "Ninjattaque");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Pnj, "pnj 23 tienda vacía");
        }

        public void Dispose()
        {
            ActionsNonGerees.OlvidarMemoria();
            ActionsNonGerees.Conexion = _ancienne;
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        private static ActionsNonGerees.Filtro Tout => new();

        [Fact]
        public void La_liste_va_du_plus_frequent_au_moins_frequent_et_filtre()
        {
            var tout = ActionsNonGerees.Listar(Tout, 100);
            Assert.Equal(3, tout.Count);
            Assert.Equal(("objeto 548 sin efecto", 2L), (tout[0].Clave, tout[0].Veces));
            Assert.Equal("nuevo", tout[0].Estado);

            Assert.Single(ActionsNonGerees.Listar(new ActionsNonGerees.Filtro(Tipo: "pnj"), 100));
            Assert.Equal("efecto 1016", Assert.Single(ActionsNonGerees.Listar(new ActionsNonGerees.Filtro(Texto: "Ninja"), 100)).Clave);
        }

        [Fact]
        public void La_pastille_compte_ce_qui_n_a_pas_ete_vu()
        {
            Assert.Equal(3, ActionsNonGerees.Nuevas());
            long id = ActionsNonGerees.Listar(new ActionsNonGerees.Filtro(Tipo: "pnj"), 1).Single().Id;

            Assert.Equal(1, ActionsNonGerees.Marcar(Tout, "vu", id));
            Assert.Equal(2, ActionsNonGerees.Nuevas());

            Assert.Equal(2, ActionsNonGerees.Marcar(new ActionsNonGerees.Filtro(Estado: "nuevo"), "vu"));
            Assert.Equal(0, ActionsNonGerees.Nuevas());
        }

        [Fact]
        public void Une_ligne_vue_le_reste_une_ligne_corrigee_qui_revient_redevient_nouvelle()
        {
            var filtre = new ActionsNonGerees.Filtro(Tipo: "objeto");
            ActionsNonGerees.Marcar(filtre, "vu");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto");
            Assert.Equal("vu", ActionsNonGerees.Listar(filtre, 1).Single().Estado);

            ActionsNonGerees.Marcar(filtre, "corrige");
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto");
            var fila = ActionsNonGerees.Listar(filtre, 1).Single();
            Assert.Equal(("nuevo", 4L), (fila.Estado, fila.Veces));
        }

        [Fact]
        public void Une_note_reste_sur_sa_ligne_et_se_cherche()
        {
            long id = ActionsNonGerees.Listar(new ActionsNonGerees.Filtro(Tipo: "pnj"), 1).Single().Id;
            Assert.True(ActionsNonGerees.Comentar(id, "pour plus tard"));
            Assert.False(ActionsNonGerees.Comentar(99999, "rien"));
            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Pnj, "pnj 23 tienda vacía");
            Assert.Equal("pour plus tard", Assert.Single(ActionsNonGerees.Listar(new ActionsNonGerees.Filtro(Texto: "plus tard"), 10)).Notas);
        }

        [Fact]
        public void Effacer_ne_retire_que_le_filtre_et_ce_qui_revient_repart_de_un()
        {
            Assert.Equal(1, ActionsNonGerees.Borrar(new ActionsNonGerees.Filtro(Tipo: "objeto")));
            Assert.Equal(2, ActionsNonGerees.Listar(Tout, 100).Count);

            ActionsNonGerees.Anotar(ActionsNonGerees.Tipo.Objeto, "objeto 548 sin efecto");
            Assert.Equal(1, ActionsNonGerees.Listar(new ActionsNonGerees.Filtro(Tipo: "objeto"), 1).Single().Veces);
        }
    }

    /// <summary>Les interrupteurs des alertes, et les routes du panel à travers la vraie API.</summary>
    [Collection("Réglages du serveur")]
    public sealed class AlertesEtRoutesTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";

        private readonly string _dossier = Directory.CreateTempSubdirectory("astresang-journaux-").FullName;
        private readonly MagasinJournaux _magasin;
        private readonly MagasinJournalStaff _staff;
        private readonly ServiceReglages _reglages;
        private readonly List<string> _envoyes = new();
        private readonly ApiAdmin _api;
        private readonly Action<ActivityJournal.LigneActivite>? _copieAvant = ActivityJournal.Current.Copie;

        public AlertesEtRoutesTests()
        {
            _magasin = new MagasinJournaux(Path.Combine(_dossier, "journaux.db"), direct: true);
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
            ServiceJournaux.Brancher(_magasin, new ArchivesJournaux(_magasin, () => _staff, Path.Combine(_dossier, "archives"), () => CoffreArchive.Cle("x")));
            ActivityJournal.Current.Copie = _magasin.Deposer;

            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            AlertesDuStaff.Brancher(t => { lock (_envoyes) _envoyes.Add(t); return Task.FromResult(true); });
            AlertesDuStaff.PourLesTests(permis: () => true, estTest: c => c == 99);

            _api = new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses());
        }

        public void Dispose()
        {
            ActivityJournal.Current.Copie = _copieAvant;
            AlertesDuStaff.Brancher(null);
            AlertesDuStaff.PourLesTests(permis: () => false, estTest: _ => false);
            ReglagesServeur.Remplacer(null);
            ServiceJournaux.Brancher(null, null);
            JournalStaff.Brancher(null);
            _magasin.Dispose();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private List<LigneJournal> Alertes() => _magasin.Chercher(new FiltreJournal("alertes"));

        private Task<ReponseAdmin> Appel(string methode, string route, string? staff = "jeton-admin", string corps = "", string requete = "")
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/journaux/" + route, requete, CleApi, staff, corps));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        [Fact]
        public void Une_alerte_va_aux_deux_endroits()
        {
            AlertesDuStaff.Alerter("essai", "Quelque chose", 5, 50);

            var l = Assert.Single(Alertes());
            Assert.Equal((5L, 50L), (l.Compte, l.Personnage));
            Assert.Contains("Quelque chose", l.Details);
            Assert.Equal("🚨 Quelque chose", Assert.Single(_envoyes));
        }

        [Fact]
        public void Sans_serveur_demarre_rien_ne_part_sur_discord()
        {
            AlertesDuStaff.Brancher(null);
            AlertesDuStaff.Alerter("essai", "Depuis un test");
            Assert.Single(Alertes());
            Assert.Empty(_envoyes);
        }

        [Fact]
        public void Chaque_interrupteur_coupe_son_cote()
        {
            _reglages.Changer(AlertesDuStaff.Discord, "false", "test", "");
            AlertesDuStaff.Alerter("essai", "Panel seul");
            Assert.Single(Alertes());
            Assert.Empty(_envoyes);

            _reglages.Changer(AlertesDuStaff.Discord, "true", "test", "");
            _reglages.Changer(AlertesDuStaff.Panel, "false", "test", "");
            AlertesDuStaff.Alerter("essai", "Discord seul");
            Assert.Single(Alertes());
            Assert.Single(_envoyes);
        }

        [Fact]
        public void Un_compte_de_test_n_alerte_personne_et_une_copie_n_envoie_rien()
        {
            AlertesDuStaff.Alerter("essai", "Compte de test", 99);
            Assert.Empty(Alertes());
            Assert.Empty(_envoyes);

            AlertesDuStaff.PourLesTests(permis: () => false);
            AlertesDuStaff.Alerter("essai", "Depuis une copie");
            Assert.Single(Alertes());
            Assert.Empty(_envoyes);
        }

        [Fact]
        public async Task Sans_le_droit_de_lire_les_journaux_tout_est_ferme()
        {
            foreach (string route in new[] { "resume", "lignes", "staff", "actions", "combats", "archives", "staff/controle" })
                Assert.Equal(403, (await Appel("GET", route, "jeton-modo")).Code);
            Assert.Equal(401, (await Appel("GET", "resume", null)).Code);
            Assert.Equal(403, (await Appel("POST", "archives/exporter", "jeton-modo")).Code);
            Assert.Equal(404, (await Appel("GET", "inconnue")).Code);
        }

        [Fact]
        public async Task Les_lignes_se_filtrent_par_la_requete()
        {
            _magasin.Deposer(new ActivityJournal.LigneActivite(DateTimeOffset.UtcNow, "compte.connexion", 5, 0, "{\"espace\":\"jeu et panel\"}"));
            _magasin.Deposer(new ActivityJournal.LigneActivite(DateTimeOffset.UtcNow, "fight.started", 6, 60, ""));

            var r = await Appel("GET", "lignes", requete: "famille=connexions&texte=jeu%20et");
            Assert.Equal(200, r.Code);
            Assert.Equal(5, Json(r).GetProperty("lignes").EnumerateArray().Single().GetProperty("compte").GetInt64());
        }

        [Fact]
        public async Task Exporter_rouvrir_et_controler_par_l_api_et_chaque_geste_est_note()
        {
            _magasin.Deposer(new ActivityJournal.LigneActivite(DateTimeOffset.UtcNow.AddMinutes(-1), "fight.started", 6, 60, "{\"mot\":\"retrouve\"}"));
            JournalStaff.Noter(JournalStaff.OriginePanel, 1, "compte1", "annonce");

            var export = await Appel("POST", "archives/exporter", corps: "{}");
            Assert.Equal(200, export.Code);
            string mois = DateTime.UtcNow.ToString("yyyy-MM");
            Assert.Contains($"journaux-{mois}.astj", export.Json);
            Assert.Contains($"staff-{mois}.astj", export.Json);
            Assert.Empty(_magasin.Chercher(new FiltreJournal("combats")));

            // Pas ouverte : refusé.
            Assert.Equal(409, (await Appel("GET", "lignes", requete: $"archive=journaux-{mois}.astj")).Code);

            Assert.Equal(200, (await Appel("POST", "archives/ouvrir", corps: $"{{\"fichier\":\"journaux-{mois}.astj\"}}")).Code);
            var lues = await Appel("GET", "lignes", requete: $"archive=journaux-{mois}.astj&texte=retrouve");
            Assert.Single(Json(lues).GetProperty("lignes").EnumerateArray());

            Assert.Equal(200, (await Appel("POST", "archives/fermer", corps: $"{{\"fichier\":\"journaux-{mois}.astj\"}}")).Code);
            Assert.Equal(409, (await Appel("GET", "lignes", requete: $"archive=journaux-{mois}.astj")).Code);

            var controle = Json(await Appel("GET", "staff/controle"));
            Assert.True(controle.GetProperty("ok").GetBoolean(), controle.GetRawText());

            var gestes = _staff.Dernieres(10).Select(l => l.Action).ToList();
            Assert.Contains("journaux.exporter.bilan", gestes);
            Assert.Contains("journaux.archive.ouvrir", gestes);
        }

        [Fact]
        public async Task Une_archive_ne_s_ouvre_que_par_son_nom()
        {
            var r = await Appel("POST", "archives/ouvrir", corps: "{\"fichier\":\"..\\\\journal-staff.db\"}");
            Assert.Equal(400, r.Code);
            Assert.Equal(409, (await Appel("GET", "staff", requete: "archive=..%5Cjournal-staff.db")).Code);
        }

        [Fact]
        public async Task L_onglet_des_gestes_des_mj_ne_montre_que_le_jeu()
        {
            JournalStaff.Noter(JournalStaff.OriginePanel, 1, "compte1", "annonce");
            JournalStaff.Noter(JournalStaff.OrigineJeu, 1, "compte1", "commande");

            var r = await Appel("GET", "staff", requete: "origine=jeu");
            Assert.Equal("commande", Json(r).GetProperty("lignes").EnumerateArray().Single().GetProperty("action").GetString());
        }
    }
}

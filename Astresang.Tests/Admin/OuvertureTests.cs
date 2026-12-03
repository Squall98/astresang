using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.BaseDeDonnees;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Admin.ReglagesDuPanel;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Astresang.Tests.Comptes;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>L'ouverture sans base : qui entre selon l'état, le plafond et la maintenance (DP-17).</summary>
    public class OuvertureRegleTests
    {
        private static SituationEntree Joueur(bool liste = false, int enJeu = 0, bool deja = false, bool maintenance = false, bool test = false)
            => new(false, liste, enJeu, deja, maintenance, test);

        private static readonly SituationEntree Staff = new(true, false, 999, false, true, false);

        [Theory]
        [InlineData(ReglagesOuverture.Ferme, false, Ouverture.MotifFerme)]
        [InlineData(ReglagesOuverture.Ferme, true, Ouverture.MotifFerme)]
        [InlineData(ReglagesOuverture.BetaFermee, false, Ouverture.MotifListeBlanche)]
        [InlineData(ReglagesOuverture.BetaFermee, true, null)]
        [InlineData(ReglagesOuverture.BetaOuverte, false, null)]
        [InlineData(ReglagesOuverture.Ouvert, false, null)]
        public void Chaque_etat_laisse_entrer_qui_il_doit(string etat, bool listeBlanche, string? motif)
        {
            var v = Ouverture.Verifier(Joueur(listeBlanche), etat, 0, "");
            Assert.Equal(motif, v?.Motif);
            if (v != null) Assert.False(v.Permis);
        }

        [Theory]
        [InlineData(ReglagesOuverture.Ferme)]
        [InlineData(ReglagesOuverture.BetaFermee)]
        public void Le_staff_entre_toujours(string etat)
            => Assert.Null(Ouverture.Verifier(Staff, etat, 10, ""));

        [Fact]
        public void Le_message_du_panel_suit_le_refus_quand_c_est_ferme()
        {
            var v = Ouverture.Verifier(Joueur(), ReglagesOuverture.Ferme, 0, " Retour vers 18 h. ");
            Assert.Equal("Le serveur est fermé pour l'instant. Retour vers 18 h.", v!.Message);
        }

        [Fact]
        public void Le_plafond_refuse_le_suivant_mais_pas_celui_qui_revient()
        {
            Assert.Null(Ouverture.Verifier(Joueur(enJeu: 9), ReglagesOuverture.Ouvert, 10, ""));
            Assert.Equal(Ouverture.MotifPlein, Ouverture.Verifier(Joueur(enJeu: 10), ReglagesOuverture.Ouvert, 10, "")!.Motif);
            Assert.Null(Ouverture.Verifier(Joueur(enJeu: 10, deja: true), ReglagesOuverture.Ouvert, 10, ""));
            Assert.Null(Ouverture.Verifier(Joueur(enJeu: 5000), ReglagesOuverture.Ouvert, 0, ""));
        }

        [Fact]
        public void La_maintenance_refuse_au_launcher_sauf_qui_peut_aller_sur_le_monde_de_test()
        {
            var v = Ouverture.Verifier(Joueur(maintenance: true), ReglagesOuverture.Ouvert, 0, "Une heure.");
            Assert.Equal(Ouverture.MotifMaintenance, v!.Motif);
            Assert.Contains("Une heure.", v.Message);
            Assert.Null(Ouverture.Verifier(Joueur(liste: true, maintenance: true, test: true), ReglagesOuverture.Ouvert, 0, ""));
        }
    }

    /// <summary>Les pseudos réservés : la liste, et qui peut prendre un nom réservé.</summary>
    public class PseudosReservesTests
    {
        [Fact]
        public void La_liste_se_remet_en_forme_et_refuse_ce_qui_ne_va_pas()
        {
            Assert.Equal("Lina:lina_93\nBerru", PseudosReserves.Normaliser(" Lina : lina_93 , Berru ;berru\r\n"));
            Assert.Equal("", PseudosReserves.Normaliser(""));
            Assert.Null(PseudosReserves.Normaliser("A"));
            Assert.Null(PseudosReserves.Normaliser("Nom avec espace"));
            Assert.Null(PseudosReserves.Normaliser("Lina:<script>"));
        }

        [Fact]
        public void Un_nom_reserve_ne_va_qu_a_son_compte_ou_au_staff()
        {
            var liste = PseudosReserves.Lire("Élise:lina\nBerru");
            Assert.NotNull(PseudosReserves.Refus("elise", "autre", false, liste));
            Assert.NotNull(PseudosReserves.Refus("ELISE", "autre", false, liste));
            Assert.Null(PseudosReserves.Refus("Elise", "LINA", false, liste));
            Assert.NotNull(PseudosReserves.Refus("Berru", "lina", false, liste));
            Assert.Null(PseudosReserves.Refus("Berru", "", true, liste));
            Assert.Null(PseudosReserves.Refus("Autre", "x", false, liste));
        }

        [Fact]
        public void Le_reglage_refuse_une_liste_mal_ecrite()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.False(s.Changer(ReglagesOuverture.PseudosReserves, "Nom avec espace", "essai").Ok);
            Assert.True(s.Changer(ReglagesOuverture.PseudosReserves, "Lina:lina, Berru", "essai").Ok);
            Assert.Equal("Lina:lina\nBerru", s.Valeur(ReglagesOuverture.PseudosReserves));
        }
    }

    /// <summary>
    /// La preuve de DP-17 par les tests : hors liste blanche refusé (launcher), un réglage remis par le retour
    /// arrière, la page SQL refusée à un administrateur ; plus la liste blanche du panel et les garde-fous du SQL.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class OuverturePanelTests : IDisposable
    {
        private const string Cle = "cle";

        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly MagasinDroits _droits;
        private readonly ServiceReglages _reglages;
        private readonly ApiAdmin _api;
        private readonly string _dossier = Directory.CreateTempSubdirectory("dp17-").FullName;
        private readonly HashSet<long> _listeBlanche = new();
        private readonly HashSet<long> _staff = new();

        private sealed class Comptes : IComptesAdmin
        {
            private readonly ComptesAvecDroits _base = new();
            private readonly Banc _b;
            public Comptes(Banc b) => _b = b;
            public long Resoudre(string? jeton) => _base.Resoudre(jeton);
            public int Role(long compte) => _base.Role(compte);
            public string Nom(long compte) => _base.Nom(compte);
            public bool EstFondateur(long compte) => _base.EstFondateur(compte);
            public bool A(long compte, string droit) => _base.A(compte, droit);
            public IReadOnlyList<string> Droits(long compte) => _base.Droits(compte);
            public string NomRole(long compte) => _base.NomRole(compte);
            public int Rang(long compte) => _base.Rang(compte);
            public bool PeutAgirSur(long acteur, long cible) => _base.PeutAgirSur(acteur, cible);
            public bool SansValidation(long compte) => _base.SansValidation(compte);
            public bool Lies(long a, long b) => false;
            public long CompteDuPersonnage(long personnage) => 0;
            public long CompteDuLogin(string login) => _b.Magasin.ParLogin(login)?.Id ?? 0;
            public int MinutesInactivite => 30;
        }

        public OuverturePanelTests()
        {
            JournalStaff.Brancher(_journal.Magasin);
            _droits = new MagasinDroits(_b.Magasin.Conexion);
            _droits.Semer();
            Autorisations.Brancher(_droits);
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly),
                new MagasinReglages(Path.Combine(_dossier, "reglages.db")), Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            Ouverture.SituationEssai = c => new SituationEntree(_staff.Contains(c), _listeBlanche.Contains(c), 0, false, false, false);
            _api = new ApiAdmin(() => Cle, new Comptes(_b), new ActionsFausses(), () => _b.Service, null);
            // Les faux comptes du staff ont les numéros 1 à 6 : les comptes des tests viennent après.
            for (int i = 0; i < 6; i++) _b.Actif($"reserve{i}", $"reserve{i}@example.com");
        }

        public void Dispose()
        {
            Ouverture.SituationEssai = null;
            ServiceBase.FichiersEssai = null;
            ReglagesServeur.Remplacer(null);
            Autorisations.Brancher(null);
            JournalStaff.Brancher(null);
            SqliteConnection.ClearAllPools();
            _journal.Dispose();
            _b.Dispose();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        private Task<ReponseAdmin> Appel(string methode, string route, string? jeton, object? corps = null, string requete = "")
            => _api.RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, requete, Cle, jeton, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        // ─── Hors liste blanche refusé ─────────────────────────────────────────────────────

        [Fact]
        public void En_beta_fermee_le_launcher_refuse_qui_n_est_pas_sur_la_liste_blanche()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            long berru = _b.Actif("berru", "berru@example.com");
            _listeBlanche.Add(berru);
            Assert.True(_b.Service.ControlerEntree(lina, _b.Ip).Permis);

            Assert.True(_reglages.Changer(ReglagesOuverture.Etat, "beta_fermee", "essai").Ok);
            var refus = _b.Service.ControlerEntree(lina, _b.Ip);
            Assert.False(refus.Permis);
            Assert.Equal(Ouverture.MotifListeBlanche, refus.Motif);
            Assert.Contains("bêta fermée", refus.Message);
            Assert.True(_b.Service.ControlerEntree(berru, _b.Ip).Permis);

            // Le site reste ouvert : lire ses sanctions, télécharger, contester.
            var site = ControleEntree.Verifier(_b.Magasin.ParId(lina), _b.Ip, null, _b.Maintenant, espace: EspaceSession.Site);
            Assert.True(site.Permis);
        }

        [Fact]
        public void Le_vrai_role_beta_testeur_met_sur_la_liste_blanche()
        {
            Ouverture.SituationEssai = null;
            long lina = _b.Actif("lina", "lina@example.com");
            Assert.True(_reglages.Changer(ReglagesOuverture.Etat, "beta_fermee", "essai").Ok);
            Assert.Equal(Ouverture.MotifListeBlanche, _b.Service.ControlerEntree(lina, _b.Ip).Motif);

            var beta = _droits.RoleParCle(RoutesOuverture.RoleBeta)!;
            Assert.True(_droits.PoserRole(lina, beta.Id, beta.Niveau));
            Assert.True(_b.Service.ControlerEntree(lina, _b.Ip).Permis);
        }

        [Fact]
        public async Task La_liste_blanche_se_gere_depuis_le_panel_et_chaque_geste_est_note()
        {
            long lina = _b.Actif("lina", "lina@example.com");
            var ajout = await Appel("POST", "ouverture/liste-blanche", "admin", new { login = "lina", ajouter = true });
            Assert.Equal(200, ajout.Code);
            Assert.Equal(_droits.RoleParCle(RoutesOuverture.RoleBeta)!.Id, Autorisations.RoleDe(lina)!.Id);

            var etat = Json(await Appel("GET", "ouverture", "admin"));
            Assert.Equal("ouvert", etat.GetProperty("etat").GetString());
            Assert.Contains(etat.GetProperty("listeBlanche").EnumerateArray(), x => x.GetProperty("login").GetString() == "lina");

            Assert.Equal(200, (await Appel("POST", "ouverture/liste-blanche", "admin", new { login = "lina", ajouter = false })).Code);
            Assert.Null(Autorisations.RoleDe(lina));
            var lignes = _journal.Magasin.Dernieres(10).Select(l => l.Action).ToList();
            Assert.Contains("liste_blanche.ajout", lignes);
            Assert.Contains("liste_blanche.retrait", lignes);

            Assert.Equal(403, (await Appel("POST", "ouverture/liste-blanche", "modo", new { login = "lina", ajouter = true })).Code);
            Assert.Equal(404, (await Appel("POST", "ouverture/liste-blanche", "admin", new { login = "personne", ajouter = true })).Code);
        }

        [Fact]
        public async Task Un_membre_du_staff_ne_passe_pas_par_la_liste_blanche()
        {
            long modo = _b.Actif("modeste", "modeste@example.com");
            var role = _droits.RoleParCle("modo")!;
            _droits.PoserRole(modo, role.Id, role.Niveau);
            var r = await Appel("POST", "ouverture/liste-blanche", "admin", new { login = "modeste", ajouter = true });
            Assert.Equal(409, r.Code);
            Assert.Equal(role.Id, Autorisations.RoleDe(modo)!.Id);
        }

        // ─── Réglage remis par retour arrière ──────────────────────────────────────────────

        [Fact]
        public async Task Un_reglage_change_revient_par_l_historique_du_panel()
        {
            var change = _reglages.Changer("taux.kamas", "2", "compte1", "essai");
            Assert.True(change.Ok);
            Assert.Equal("2", _reglages.Valeur("taux.kamas"));

            var historique = Json(await Appel("GET", "reglages/historique", "fondateur", requete: "cle=taux.kamas"));
            var ligne = historique.GetProperty("lignes").EnumerateArray().First();
            Assert.Equal("2", ligne.GetProperty("apres").GetString());
            long id = ligne.GetProperty("id").GetInt64();

            var annule = await Appel("POST", "reglages/annuler", "fondateur", new { ligne = id });
            Assert.Equal(200, annule.Code);
            Assert.Equal(_reglages.Definition("taux.kamas").Defaut, _reglages.Valeur("taux.kamas"));
            Assert.Contains($"annule la ligne n°{id}", _reglages.Historique(1)[0].Motif);
            Assert.Contains(_journal.Magasin.Dernieres(5), l => l.Action == "reglage.annule");
        }

        [Fact]
        public async Task Revenir_a_une_date_remet_chaque_reglage_comme_alors()
        {
            Assert.True(_reglages.Changer("taux.kamas", "2", "essai").Ok);
            var avant = DateTime.UtcNow;
            await Task.Delay(20);
            Assert.True(_reglages.Changer("taux.kamas", "3", "essai").Ok);
            Assert.True(_reglages.Changer(ReglagesOuverture.Etat, "ferme", "essai").Ok);

            var r = await Appel("POST", "reglages/retour", "fondateur", new { date = avant.ToString("o") });
            Assert.Equal(200, r.Code);
            Assert.Equal("2", _reglages.Valeur("taux.kamas"));
            Assert.Equal("ouvert", _reglages.Valeur(ReglagesOuverture.Etat));
            Assert.Equal(2, Json(r).GetProperty("changes").GetArrayLength());
        }

        [Fact]
        public async Task La_valeur_de_depart_se_remet_et_un_moderateur_n_y_touche_pas()
        {
            Assert.True(_reglages.Changer("taux.kamas", "2", "essai").Ok);
            Assert.Equal(403, (await Appel("POST", "reglages/defaut", "modo", new { cle = "taux.kamas" })).Code);
            Assert.Equal(200, (await Appel("POST", "reglages/defaut", "fondateur", new { cle = "taux.kamas" })).Code);
            Assert.False(_reglages.EstChange("taux.kamas"));
            Assert.Equal(400, (await Appel("POST", "reglages/retour", "fondateur", new { date = "pas une date" })).Code);
        }

        [Theory]
        [InlineData("08/11/2026 14:30", "2026-11-08T13:30:00Z")]
        [InlineData("2026-07-01T10:00", "2026-07-01T08:00:00Z")]
        [InlineData("2026-11-08T13:30:00Z", "2026-11-08T13:30:00Z")]
        public void Les_dates_du_panel_sont_a_l_heure_de_paris(string texte, string attendu)
        {
            Assert.True(RoutesReglages.LireDate(texte, out var utc));
            Assert.Equal(DateTime.Parse(attendu, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal), utc);
        }

        // ─── La page SQL ───────────────────────────────────────────────────────────────────

        private string BaseEssai()
        {
            string f = Path.Combine(_dossier, "essai.db");
            using (var c = new SqliteConnection($"Data Source={f};Pooling=False"))
            {
                c.Open();
                using var q = c.CreateCommand();
                q.CommandText = "CREATE TABLE IF NOT EXISTS T (Id INTEGER PRIMARY KEY, Nom TEXT); DELETE FROM T; INSERT INTO T (Nom) VALUES ('a'), ('b'), ('c');";
                q.ExecuteNonQuery();
            }
            string staff = Path.Combine(_dossier, "journal-staff.db");
            File.WriteAllBytes(staff, File.ReadAllBytes(f));
            ServiceBase.FichiersEssai = () => new[] { f, staff };
            return f;
        }

        [Fact]
        public async Task La_page_SQL_est_refusee_a_un_administrateur_et_le_refus_est_note()
        {
            BaseEssai();
            var r = await Appel("POST", "base/requete", "admin", new { @base = "essai.db", sql = "SELECT * FROM T" });
            Assert.Equal(403, r.Code);
            Assert.Equal(403, (await Appel("GET", "base", "admin")).Code);
            Assert.Contains(_journal.Magasin.Dernieres(5), l => l.Action == "refus.base.lecture" && l.Compte == 2);
        }

        [Fact]
        public async Task Le_fondateur_lit_une_base_et_rien_ne_s_ecrit_en_lecture()
        {
            BaseEssai();
            var bases = Json(await Appel("GET", "base", "fondateur"));
            Assert.False(bases.GetProperty("ecriture").GetBoolean());
            Assert.Contains(bases.GetProperty("bases").EnumerateArray(), b => b.GetProperty("nom").GetString() == "essai.db");

            var lu = await Appel("POST", "base/requete", "fondateur", new { @base = "essai.db", sql = "SELECT Nom FROM T ORDER BY Id" });
            Assert.Equal(200, lu.Code);
            Assert.Equal(3, Json(lu).GetProperty("lignes").GetArrayLength());
            Assert.Contains(_journal.Magasin.Dernieres(5), l => l.Action == "base.lecture" && l.Details.Contains("SELECT Nom FROM T"));

            // En lecture, la base est ouverte en lecture seule : un DELETE tapé là ne passe pas.
            var efface = await Appel("POST", "base/requete", "fondateur", new { @base = "essai.db", sql = "DELETE FROM T" });
            Assert.Equal(400, efface.Code);
            Assert.Contains("lecture seule", Json(efface).GetProperty("message").GetString());
            Assert.Equal(3, Json(await Appel("POST", "base/requete", "fondateur", new { @base = "essai.db", sql = "SELECT * FROM T" })).GetProperty("lignes").GetArrayLength());

            var attache = await Appel("POST", "base/requete", "fondateur", new { @base = "essai.db", sql = "ATTACH 'x.db' AS x" });
            Assert.Equal(400, attache.Code);
        }

        [Fact]
        public async Task Ecrire_demande_l_interrupteur_et_jamais_le_journal_du_staff()
        {
            string f = BaseEssai();
            var coupe = await Appel("POST", "base/requete", "fondateur", new { @base = "essai.db", sql = "DELETE FROM T WHERE Nom = 'a'", ecrire = true });
            Assert.Equal(403, coupe.Code);
            Assert.Equal("interrupteur", Json(coupe).GetProperty("code").GetString());

            // Interrupteur allumé : l'écriture passe (ici sans la copie, qui se fait au dossier des sauvegardes du serveur).
            Assert.True(_reglages.Changer(ReglagesBase.Ecriture, "oui", "essai").Ok);
            var b = ServiceBase.Trouver("essai.db")!;
            var r = ServiceBase.Lancer(b, "DELETE FROM T WHERE Nom = 'a'", ecrire: true);
            Assert.True(r.Ok, r.Erreur);
            Assert.Equal(1, r.Modifiees);
            Assert.Equal(2, ServiceBase.Lancer(b, "SELECT * FROM T", ecrire: false).Lignes.Count);

            var staff = ServiceBase.Trouver("journal-staff.db")!;
            Assert.False(staff.Inscriptible);
            Assert.False(ServiceBase.Lancer(staff, "DELETE FROM T", ecrire: true).Ok);
            Assert.True(File.Exists(f));
        }

        [Fact]
        public void En_production_l_ecriture_ne_s_allume_pas()
        {
            var prod = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Production);
            Assert.False(prod.Changer(ReglagesBase.Ecriture, "oui", "essai").Ok);
        }

        [Fact]
        public void Les_longues_listes_sont_coupees_a_500_lignes()
        {
            string f = BaseEssai();
            var b = ServiceBase.Trouver("essai.db")!;
            var r = ServiceBase.Lancer(b, "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n WHERE x < 2000) SELECT x FROM n", ecrire: false);
            Assert.True(r.Ok, r.Erreur);
            Assert.Equal(ServiceBase.MaxLignes, r.Lignes.Count);
            Assert.True(r.Coupe);
        }
    }
}

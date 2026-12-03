using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Admin;
using Astresang.Server.Admin.JournalDesActions;
using Astresang.Server.Ajouts.Commun;
using Microsoft.Data.Sqlite;
using Xunit;
using JA = Astresang.Server.Admin.JournalDesActions.JournalActions;

namespace Astresang.Tests.JournalActions
{
    /// <summary>
    /// Étape DP-27 : la frise des actions (abonnée à la garde des transactions, branchée sur détruire et supprimer un
    /// personnage), l'alerte des gros transferts et le gel des objets en double par <see cref="Restrictions"/>.
    /// Tout sur des bases de test : rien ne touche aux vraies, rien ne part sur Discord (alerte remplacée).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class JournalActionsTests : IDisposable
    {
        private const long A = 2_701, B = 2_702, C = 2_703;
        private const long PersoA = 270_100, PersoB = 270_200, PersoC = 270_300;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp27-" + Guid.NewGuid().ToString("N"));
        private readonly string _monde, _auth;
        private readonly MagasinActions _magasin;
        private readonly Restrictions _restrictions;
        private readonly System.Collections.Generic.List<(string Texte, long Compte)> _alertes = new();
        private DateTime _maintenant = new(2026, 11, 21, 20, 0, 0, DateTimeKind.Utc);
        private ReglesJournalActions _regles = new();

        public JournalActionsTests()
        {
            Directory.CreateDirectory(_dossier);
            _monde = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            _auth = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            Executer(_monde, @"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Name TEXT NOT NULL, Level INTEGER NOT NULL DEFAULT 1, Kamas INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL, Gid INTEGER NOT NULL,
                                             Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                CREATE UNIQUE INDEX CharacterItemsUid ON CharacterItems (Uid);
                CREATE TABLE BanqueObjets (Uid INTEGER PRIMARY KEY, Compte INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantite INTEGER NOT NULL DEFAULT 1, Effets TEXT);
                CREATE TABLE BanqueKamas (Compte INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL DEFAULT 0);
                INSERT INTO Characters (Id, AccountId, Name, Kamas) VALUES (270100, 2701, 'Victime', 1000000), (270200, 2702, 'Voleur', 0), (270300, 2703, 'Neutre', 0);
                INSERT INTO BanqueKamas (Compte, Kamas) VALUES (2701, 0);");
            Executer(_auth, @"
                CREATE TABLE Accounts (Id INTEGER PRIMARY KEY, Login TEXT NOT NULL, Nickname TEXT, CreeLe TEXT);
                INSERT INTO Accounts (Id, Login, Nickname, CreeLe) VALUES (2701, 'a', 'Victime', '2026-01-01T00:00:00Z'), (2702, 'b', 'Voleur', '2026-11-20T10:00:00Z'), (2703, 'c', 'Neutre', '2026-01-01T00:00:00Z');
                CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');");

            _restrictions = new Restrictions(_auth, () => _maintenant);
            Restrictions.Actuel = _restrictions;
            GardeTransactions.Maintenant = () => _maintenant;
            GardeTransactions.DemandePin = _ => null;

            _magasin = new MagasinActions(Path.Combine(_dossier, "journaux.db"));
            var doublons = new Doublons(_monde, _magasin, () => _restrictions, (t, c) => _alertes.Add((t, c)), () => _maintenant);
            JA.Brancher(_magasin, _monde, _auth, doublons);
            JA.Lancement = c => c == A ? ("203.0.113.7", "PC-VICTIME") : c == B ? ("198.51.100.9", "PC-VOLEUR") : ("", "");
            JA.CouleurSuspect = c => c == C ? "rouge" : "vert";
            JA.Maintenant = () => _maintenant;
            JA.Alerter = (t, c) => _alertes.Add((t, c));
            JA.Regles = () => _regles;
        }

        public void Dispose()
        {
            JA.Debrancher();
            Restrictions.Actuel = null;
            GardeTransactions.Vider();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static void Executer(string connexion, string sql)
        {
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        private static Transaction Echange(long de, long persoDe, long vers, long persoVers, long kamas, params ObjetTransfere[] objets)
            => new(GenreTransaction.Echange, new Partie(de, persoDe), new Partie(vers, persoVers), objets, kamas);

        // ─── La frise ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Un_echange_donne_une_ligne_par_objet_et_une_pour_les_kamas_avec_ip_et_appareil_des_deux_cotes()
        {
            GardeTransactions.Conclure(Echange(A, PersoA, B, PersoB, 1_500, new ObjetTransfere(9_001, 8_500, 1, "[]"), new ObjetTransfere(9_002, 289, 20, null)));

            var frise = _magasin.Frise(A);
            Assert.Equal(3, frise.Count);
            Assert.All(frise, l => Assert.Equal("Echange", l.Genre));
            Assert.All(frise, l => Assert.Equal(("203.0.113.7", "PC-VICTIME", B, "198.51.100.9", "PC-VOLEUR"), (l.Ip, l.Appareil, l.VersCompte, l.VersIp, l.VersAppareil)));
            Assert.Contains(frise, l => l.Uid == 9_001 && l.Gid == 8_500 && l.Quantite == 1 && l.Effets == "[]");
            Assert.Contains(frise, l => l.Uid == 9_002 && l.Quantite == 20);
            Assert.Contains(frise, l => l.Kamas == 1_500 && l.Uid == 0);
            // La frise du receveur montre les mêmes lignes (il est « vers »).
            Assert.Equal(3, _magasin.Frise(B).Count);
            Assert.Empty(_magasin.Frise(C));
        }

        [Fact]
        public void Le_filtre_par_periode_ne_garde_que_la_soiree()
        {
            _maintenant = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
            GardeTransactions.Conclure(Echange(A, PersoA, C, PersoC, 10));
            _maintenant = new DateTime(2026, 11, 21, 21, 0, 0, DateTimeKind.Utc);
            GardeTransactions.Conclure(Echange(A, PersoA, B, PersoB, 20));

            var soiree = _magasin.Frise(A, new DateTime(2026, 11, 21, 18, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 21, 23, 59, 0, DateTimeKind.Utc));
            Assert.Single(soiree);
            Assert.Equal(20, soiree[0].Kamas);
            Assert.Equal(2, _magasin.Frise(A).Count);
        }

        [Fact]
        public void Detruire_et_supprimer_un_personnage_vont_dans_la_frise_avec_de_quoi_les_annuler()
        {
            Executer(_monde, "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES (270100, 9100, 2473, 3, '[{\"e\":118}]'), (270300, 9101, 39, 1, NULL);");
            var avant = JA.ObjetDuSac(PersoA, 9_100);
            Assert.Equal((2473, "[{\"e\":118}]"), avant);
            JA.Noter(GenresAction.Detruit, A, PersoA, 9_100, avant!.Value.Gid, 2, avant.Value.Effets);

            string? instantane = JA.InstantanePersonnage(PersoC);
            Assert.NotNull(instantane);
            JA.PersonnageSupprime(C, PersoC, "Neutre", instantane);

            var detruit = Assert.Single(_magasin.Frise(A));
            Assert.Equal((GenresAction.Detruit, 9_100L, 2473, 2, "203.0.113.7"), (detruit.Genre, detruit.Uid, detruit.Gid, detruit.Quantite, detruit.Ip));

            var supprime = Assert.Single(_magasin.Frise(C));
            Assert.Equal(GenresAction.PersonnageSupprime, supprime.Genre);
            using var doc = JsonDocument.Parse(supprime.Details);
            Assert.Equal("Neutre", doc.RootElement.GetProperty("nom").GetString());
            var inst = doc.RootElement.GetProperty("instantane");
            Assert.Equal(PersoC, inst.GetProperty("personnage").GetProperty("Id").GetInt64());
            Assert.Equal(9_101, inst.GetProperty("objets")[0].GetProperty("Uid").GetInt64());
        }

        [Fact]
        public void Sans_frise_ouverte_rien_n_est_note_et_rien_ne_tombe()
        {
            JA.Debrancher();
            GardeTransactions.Conclure(Echange(A, PersoA, B, PersoB, 10_000_000));
            JA.Noter(GenresAction.Detruit, A, PersoA, 1, 1, 1);
            Assert.Null(JA.InstantanePersonnage(PersoA));
            Assert.Equal(0, _magasin.Compter());
        }

        // ─── Gros transferts ────────────────────────────────────────────────────────────────

        [Fact]
        public void Cinq_millions_de_kamas_vers_un_autre_compte_alertent_le_staff()
        {
            GardeTransactions.Conclure(Echange(A, PersoA, C, PersoC, 5_000_000));
            var (texte, compte) = Assert.Single(_alertes);
            Assert.Equal(A, compte);
            Assert.Contains("5 000 000 kamas", texte.Replace(' ', ' ').Replace(' ', ' '));
            Assert.Contains("Victime (n° 2701)", texte);
            Assert.Contains("Neutre (n° 2703)", texte);
            Assert.DoesNotContain("203.0.113.7", texte); // aucune IP dans le salon
        }

        [Fact]
        public void Un_quart_de_la_fortune_alerte_mais_pas_un_dixieme()
        {
            // Fortune de A : 1 000 000 sur son personnage. 250 000 = 25 % de la fortune d'avant (1 000 000).
            Executer(_monde, "UPDATE Characters SET Kamas = 750000 WHERE Id = 270100;");
            var v = JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(C, PersoC), 250_000, _maintenant));
            Assert.NotNull(v);
            Assert.Equal(1_000_000, v!.FortuneAvant);
            Assert.Contains("25 %", v.Raison);

            Executer(_monde, "UPDATE Characters SET Kamas = 900000 WHERE Id = 270100;");
            Assert.Null(JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(C, PersoC), 100_000, _maintenant)));
        }

        [Fact]
        public void La_part_de_la_fortune_ne_joue_pas_sous_le_minimum()
        {
            Executer(_monde, "UPDATE Characters SET Kamas = 0 WHERE Id = 270100;");
            // 50 000 kamas : 100 % d'une petite fortune, mais sous le minimum de 100 000.
            Assert.Null(JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(C, PersoC), 50_000, _maintenant)));
            Assert.Empty(_alertes);
        }

        [Fact]
        public void Entre_ses_propres_personnages_ou_vers_un_pnj_ce_n_est_pas_un_transfert()
        {
            GardeTransactions.Conclure(Echange(A, PersoA, A, PersoA + 1, 9_000_000));
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Hdv, new Partie(A, PersoA), null, Array.Empty<ObjetTransfere>(), 9_000_000));
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Banque, new Partie(A, PersoA), null, Array.Empty<ObjetTransfere>(), 9_000_000));
            Assert.Empty(_alertes);
        }

        [Fact]
        public void Un_receveur_recent_ou_suspect_renforce_l_alerte()
        {
            var recent = JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(B, PersoB), 6_000_000, _maintenant));
            Assert.True(recent!.Renforcee);
            Assert.Contains("récent", recent.Receveur);

            var suspect = JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(C, PersoC), 6_000_000, _maintenant));
            Assert.True(suspect!.Renforcee);
            Assert.Contains("rouge", suspect.Receveur);
            Assert.Contains(_alertes, a => a.Texte.Contains("Alerte renforcée"));
        }

        [Fact]
        public void Les_seuils_se_changent_et_l_alerte_se_coupe()
        {
            _regles = new ReglesJournalActions { SeuilKamas = 1_000, SeuilPourcent = 100 };
            Assert.NotNull(JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(C, PersoC), 1_000, _maintenant)));
            _regles = new ReglesJournalActions { AlerteGrosTransfert = false };
            Assert.Null(JA.VerifierGrosTransfert(
                new ChangementKamas(GenreTransaction.Echange, new Partie(A, PersoA), new Partie(C, PersoC), 50_000_000, _maintenant)));
        }

        // ─── Doublons ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Un_doublon_est_gele_par_Restrictions_puis_debloque_par_le_staff()
        {
            // L'objet 9 500 est dans le sac de A et, copié, dans la banque de B.
            Executer(_monde, "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity) VALUES (270100, 9500, 8500, 1);" +
                             "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite) VALUES (9500, 2702, 8500, 1);");
            // Des kamas seuls : la liaison des objets lit les modèles, absents de cette base de test.
            var echangeDeB = Echange(B, PersoB, C, PersoC, 10);
            Assert.True(GardeTransactions.Verifier(echangeDeB).Permis);

            var gels = JA.Doublons!.Verifier();
            var d = Assert.Single(gels);
            Assert.Equal((9_500L, 8_500), (d.Uid, d.Gid));
            Assert.Equal(new[] { A, B }, d.Comptes);
            Assert.Contains(_alertes, a => a.Texte.Contains("9500") && a.Texte.Contains("banque") && a.Texte.Contains("sac d'un personnage"));

            // Gelé : ni échange, ni HDV, ni mode marchand ; le joueur lit pourquoi. Parler reste permis.
            var refus = GardeTransactions.Verifier(echangeDeB, "fr");
            Assert.Equal(MotifRefus.Restriction, refus.Motif);
            Assert.Contains("en double", refus.Texte);
            Assert.False(Restrictions.Verifier(A, ActionControlee.Hdv).Permis);
            Assert.False(Restrictions.Verifier(B, ActionControlee.ModeMarchand).Permis);
            Assert.True(Restrictions.Verifier(B, ActionControlee.Parler).Permis);
            Assert.True(Restrictions.Verifier(C, ActionControlee.Echanger).Permis);
            // Rien n'est supprimé : les deux copies sont toujours là.
            Assert.Equal(2, JA.Doublons!.Chercher().Single().Places.Count);

            // Une deuxième recherche ne regèle pas et ne réalerte pas.
            int alertes = _alertes.Count;
            Assert.Empty(JA.Doublons!.Verifier());
            Assert.Equal(alertes, _alertes.Count);

            // Le staff vérifie et débloque.
            var vu = Assert.Single(_magasin.Doublons(seulementGeles: true));
            var leve = JA.Doublons!.Lever(vu.Id, "Modo (compte 1)");
            Assert.True(leve.Fait);
            Assert.True(GardeTransactions.Verifier(echangeDeB).Permis);
            Assert.True(Restrictions.Verifier(A, ActionControlee.Hdv).Permis);
            Assert.Empty(_magasin.Doublons(seulementGeles: true));
            Assert.Equal("deja", JA.Doublons!.Lever(vu.Id, "Modo").Erreur);

            // Déjà vu et débloqué pour les mêmes comptes : pas regelé à la recherche suivante.
            Assert.Empty(JA.Doublons!.Verifier());
            Assert.True(Restrictions.Verifier(B, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Un_doublon_qui_circule_est_vu_a_la_transaction_et_le_nouveau_compte_est_gele_aussi()
        {
            Executer(_monde, "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity) VALUES (270100, 9600, 289, 1);" +
                             "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite) VALUES (9600, 2702, 289, 1);");
            // B vend la copie à l'HDV, puis elle arrive chez C : la garde publie, la frise cherche ce n° unique.
            GardeTransactions.Conclure(Echange(B, PersoB, A, PersoA, 0, new ObjetTransfere(9_600, 289, 1, null)));
            Assert.False(Restrictions.Verifier(A, ActionControlee.Echanger).Permis);
            Assert.False(Restrictions.Verifier(B, ActionControlee.Echanger).Permis);

            Executer(_monde, "DELETE FROM BanqueObjets WHERE Uid = 9600; INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite) VALUES (9600, 2703, 289, 1);");
            GardeTransactions.Conclure(Echange(B, PersoB, C, PersoC, 0, new ObjetTransfere(9_600, 289, 1, null)));
            Assert.False(Restrictions.Verifier(C, ActionControlee.Echanger).Permis);
            Assert.Single(_magasin.Doublons(seulementGeles: true));
        }

        [Fact]
        public void Le_gel_des_doublons_se_coupe_au_panel()
        {
            _regles = new ReglesJournalActions { GelDoublons = false };
            Executer(_monde, "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity) VALUES (270100, 9700, 289, 1);" +
                             "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite) VALUES (9700, 2702, 289, 1);");
            GardeTransactions.Conclure(Echange(B, PersoB, A, PersoA, 0, new ObjetTransfere(9_700, 289, 1, null)));
            Assert.True(Restrictions.Verifier(A, ActionControlee.Echanger).Permis);
        }

        [Fact]
        public void Un_objet_seul_a_sa_place_n_est_jamais_un_doublon()
        {
            Executer(_monde, "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity) VALUES (270100, 9800, 289, 1), (270200, 9801, 289, 1);" +
                             "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite) VALUES (9802, 2702, 289, 1);");
            Assert.Empty(JA.Doublons!.Verifier());
        }

        // ─── Textes ─────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_fichier_des_textes_a_toutes_les_cles_du_code()
        {
            string chemin = Path.Combine(Racine(), "datos", TextesJournalActions.Dossier, TextesJournalActions.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (string cle in TextesJournalActions.Cles)
                Assert.True(fr.TryGetProperty(cle, out _), $"clé absente du fichier : {cle}");
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "datos", TextesJournalActions.Dossier))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("datos");
        }
    }
}

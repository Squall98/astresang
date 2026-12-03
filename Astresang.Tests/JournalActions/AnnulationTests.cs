using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Admin;
using Astresang.Server.Admin.JournalDesActions;
using Astresang.Server.Ajouts.Commun;
using Microsoft.Data.Sqlite;
using Xunit;
using JA = Astresang.Server.Admin.JournalDesActions.JournalActions;

namespace Astresang.Tests.JournalActions
{
    /// <summary>
    /// Étape DP-27b : « Annuler cette action » et le mode piratage [S2.7], sur l'exemple du cahier (5.5) : le compte de la
    /// victime est piraté un soir ; trois objets et 2 000 000 kamas partent vers le compte B ; deux objets sont encore
    /// chez B (ou un compte lié), le troisième a été revendu à un tiers ; B a dépensé 500 000 kamas.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class AnnulationTests : IDisposable
    {
        private const long Victime = 2_711, Voleur = 2_712, Lie = 2_713, Tiers = 2_714;
        private const long PersoV = 271_100, PersoB = 271_200, PersoL = 271_300, PersoT = 271_400;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp27b-" + Guid.NewGuid().ToString("N"));
        private readonly string _monde, _auth;
        private readonly MagasinActions _magasin;
        private readonly HashSet<long> _enJeu = new();
        private DateTime _maintenant = new(2026, 11, 21, 21, 0, 0, DateTimeKind.Utc);

        public AnnulationTests()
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
                INSERT INTO Characters (Id, AccountId, Name, Kamas) VALUES (271100, 2711, 'Lina', 0), (271200, 2712, 'Pirate', 1500000), (271300, 2713, 'Mule', 0), (271400, 2714, 'Passant', 0);");
            Executer(_auth, "CREATE TABLE Accounts (Id INTEGER PRIMARY KEY, Login TEXT NOT NULL, Nickname TEXT, CreeLe TEXT);" +
                            "INSERT INTO Accounts (Id, Login, Nickname) VALUES (2711, 'v', 'Lina'), (2712, 'b', 'Pirate'), (2713, 'l', 'Mule'), (2714, 't', 'Passant');");

            _magasin = new MagasinActions(Path.Combine(_dossier, "journaux.db"));
            var annulation = new Annulation(_monde, _magasin, c => c == Voleur ? new[] { Lie } : Array.Empty<long>(), () => _enJeu, () => _maintenant);
            JA.Brancher(_magasin, _monde, _auth, new Doublons(_monde, _magasin, () => null, (_, _) => { }, () => _maintenant), annulation);
            JA.Lancement = _ => ("", "");
            JA.Maintenant = () => _maintenant;
            JA.Alerter = (_, _) => { };
            JA.CouleurSuspect = _ => null;
            JA.Regles = () => new ReglesJournalActions { GelDoublons = false };
            GardeTransactions.Maintenant = () => _maintenant;
        }

        public void Dispose()
        {
            JA.Debrancher();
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

        private long Lire(string sql)
        {
            using var c = new SqliteConnection(_monde);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            return Convert.ToInt64(q.ExecuteScalar() ?? 0L);
        }

        /// <summary>Le soir du piratage : 3 objets et 2 000 000 kamas partent par échange vers B ; puis ce que B en fait.</summary>
        private void Pirater()
        {
            _maintenant = new DateTime(2026, 11, 20, 22, 0, 0, DateTimeKind.Utc);
            var objets = new[] { new ObjetTransfere(9_901, 8_500, 1, "[]"), new ObjetTransfere(9_902, 8_501, 1, null), new ObjetTransfere(9_903, 8_502, 1, null) };
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, new Partie(Victime, PersoV), new Partie(Voleur, PersoB), objets, 2_000_000));
            // Où sont les objets maintenant : 9901 dans le sac de B, 9902 dans la banque de la mule (compte lié), 9903 revendu à un passant.
            Executer(_monde, "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES (271200, 9901, 8500, 1, '[]'), (271400, 9903, 8502, 1, NULL);" +
                             "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite) VALUES (9902, 2713, 8501, 1);");
            // B a déjà dépensé 500 000 des 2 000 000 : il lui en reste 1 500 000 (posé dans le constructeur).
            // Une ligne d'avant le piratage, hors de la période choisie.
            _maintenant = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, new Partie(Victime, PersoV), new Partie(Tiers, PersoT), Array.Empty<ObjetTransfere>(), 100));
            _maintenant = new DateTime(2026, 11, 21, 21, 0, 0, DateTimeKind.Utc);
        }

        private static readonly DateTime Soir = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc), FinSoir = new(2026, 11, 21, 6, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Mode_piratage_exemple_du_cahier_repris_recree_kamas_manquants_et_lignes_restaurees()
        {
            Pirater();
            var plan = JA.Annulation!.Piratage(Victime, Soir, FinSoir);

            // Tout est coché : les 4 lignes du soir, pas celle du 10/11.
            Assert.Equal(4, plan.Etapes.Count);
            Assert.True(plan.Possible);
            Assert.Equal(2, plan.Etapes.Count(e => e.Geste == GestesAnnulation.Reprendre));
            var recree = Assert.Single(plan.Etapes, e => e.Geste == GestesAnnulation.Recreer);
            Assert.Equal(9_903, recree.Uid);
            Assert.Contains(plan.Etapes, e => e.Geste == GestesAnnulation.Reprendre && e.Uid == 9_902 && e.CompteSource == Lie);
            Assert.Equal(1_500_000, plan.KamasRendus);
            Assert.Equal(500_000, plan.KamasManquants);
            Assert.Equal(new[] { Voleur }, plan.ASanctionner);

            var (fait, erreur) = JA.Annulation!.Appliquer(plan, "Modo (compte 1)");
            Assert.Equal("", erreur);

            // Les deux objets retrouvés quittent B et la mule ; le troisième reste chez le passant (rien ne lui est pris).
            Assert.Equal(0, Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 9901"));
            Assert.Equal(0, Lire("SELECT COUNT(*) FROM BanqueObjets WHERE Uid = 9902 AND Compte = 2713"));
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 9903 AND CharacterId = 271400"));
            // La victime a les trois dans sa banque (le troisième sous un numéro neuf) et 1 500 000 kamas.
            Assert.Equal(3, Lire("SELECT COUNT(*) FROM BanqueObjets WHERE Compte = 2711"));
            Assert.Equal(2, Lire("SELECT COUNT(*) FROM BanqueObjets WHERE Compte = 2711 AND Uid IN (9901, 9902)"));
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM BanqueObjets WHERE Compte = 2711 AND Gid = 8502 AND Uid NOT IN (9901, 9902, 9903)"));
            Assert.Equal(1_500_000, Lire("SELECT Kamas FROM BanqueKamas WHERE Compte = 2711"));
            Assert.Equal(0, Lire("SELECT Kamas FROM Characters WHERE Id = 271200"));

            // Manquants sur la fiche du voleur : l'objet recréé et 500 000 kamas.
            var manquants = _magasin.Manquants(Voleur);
            Assert.Contains(manquants, x => x.Genre == "kamas" && x.Kamas == 500_000);
            Assert.Contains(manquants, x => x.Genre == "objet" && x.Gid == 8_502);

            // Les lignes sont « restaurées » : jamais deux fois.
            Assert.All(_magasin.Frise(Victime, Soir, FinSoir), l => Assert.Equal("Modo (compte 1)", l.RestaureePar));
            Assert.Empty(JA.Annulation!.Piratage(Victime, Soir, FinSoir).Etapes);
            var encore = JA.Annulation!.Resumer(Victime, fait.Etapes.Select(e => e.Ligne));
            Assert.All(encore.Etapes, e => Assert.Equal(GestesAnnulation.Rien, e.Geste));
            Assert.Equal("rien", JA.Annulation!.Appliquer(encore, "Modo").Erreur);
        }

        [Fact]
        public void Un_compte_concerne_en_jeu_empeche_l_annulation()
        {
            Pirater();
            _enJeu.Add(Voleur);
            var plan = JA.Annulation!.Piratage(Victime, Soir, FinSoir);
            Assert.False(plan.Possible);
            Assert.Equal(new[] { Voleur }, plan.Connectes);
            Assert.Equal("connectes", JA.Annulation!.Appliquer(plan, "Modo").Erreur);
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 9901"));
            Assert.All(_magasin.Frise(Victime), l => Assert.Null(l.RestaureeLe));
        }

        [Fact]
        public void Annuler_une_seule_ligne_ne_touche_qu_a_elle()
        {
            Pirater();
            long ligne = _magasin.Frise(Victime).Single(l => l.Uid == 9_901).Id;
            var plan = JA.Annulation!.Resumer(Victime, new[] { ligne });
            var e = Assert.Single(plan.Etapes);
            Assert.Equal(GestesAnnulation.Reprendre, e.Geste);
            Assert.Contains("repris", e.Texte);
            Assert.Equal("", JA.Annulation!.Appliquer(plan, "Modo").Erreur);
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM BanqueObjets WHERE Compte = 2711"));
            Assert.Equal(0, Lire("SELECT IFNULL(SUM(Kamas), 0) FROM BanqueKamas WHERE Compte = 2711"));
        }

        [Fact]
        public void Un_objet_detruit_et_un_personnage_supprime_reviennent()
        {
            Executer(_monde, "INSERT INTO Characters (Id, AccountId, Name, Kamas) VALUES (271101, 2711, 'Second', 42);" +
                             "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES (271101, 9950, 2473, 2, '[1]');");
            JA.Noter(GenresAction.Detruit, Victime, PersoV, 9_940, 289, 5, null);
            string? inst = JA.InstantanePersonnage(271_101);
            Executer(_monde, "DELETE FROM CharacterItems WHERE CharacterId = 271101; DELETE FROM Characters WHERE Id = 271101;");
            JA.PersonnageSupprime(Victime, 271_101, "Second", inst);

            var plan = JA.Annulation!.Resumer(Victime, _magasin.Frise(Victime).Select(l => l.Id));
            Assert.Contains(plan.Etapes, e => e.Geste == GestesAnnulation.Recreer && e.Gid == 289);
            Assert.Contains(plan.Etapes, e => e.Geste == GestesAnnulation.Personnage && e.Texte.Contains("Second"));
            Assert.Empty(plan.ASanctionner);
            Assert.Equal("", JA.Annulation!.Appliquer(plan, "Modo").Erreur);

            Assert.Equal(42, Lire("SELECT Kamas FROM Characters WHERE Id = 271101 AND Name = 'Second' AND AccountId = 2711"));
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = 271101 AND Uid = 9950 AND Quantity = 2 AND Effects = '[1]'"));
            Assert.Equal(5, Lire("SELECT Quantite FROM BanqueObjets WHERE Compte = 2711 AND Gid = 289"));
        }

        [Fact]
        public void Un_nom_repris_empeche_de_remettre_le_personnage()
        {
            Executer(_monde, "INSERT INTO Characters (Id, AccountId, Name) VALUES (271102, 2711, 'Tiers');");
            string? inst = JA.InstantanePersonnage(271_102);
            Executer(_monde, "DELETE FROM Characters WHERE Id = 271102; INSERT INTO Characters (Id, AccountId, Name) VALUES (271999, 2714, 'Tiers');");
            JA.PersonnageSupprime(Victime, 271_102, "Tiers", inst);
            var e = Assert.Single(JA.Annulation!.Resumer(Victime, _magasin.Frise(Victime).Select(l => l.Id)).Etapes);
            Assert.Equal(GestesAnnulation.Rien, e.Geste);
            Assert.Contains("Tiers", e.Texte);
        }

        [Fact]
        public void Ce_que_la_victime_a_recu_n_est_pas_une_perte()
        {
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, new Partie(Tiers, PersoT), new Partie(Victime, PersoV), Array.Empty<ObjetTransfere>(), 50));
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Banque, new Partie(Victime, PersoV), null, Array.Empty<ObjetTransfere>(), 50));
            Assert.Empty(JA.Annulation!.Piratage(Victime, null, null).Etapes);
            var r = JA.Annulation!.Resumer(Victime, _magasin.Frise(Victime).Select(l => l.Id));
            Assert.All(r.Etapes, e => Assert.Equal(GestesAnnulation.Rien, e.Geste));
        }
    }
}

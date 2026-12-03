using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Server.Admin;
using Astresang.Server.Admin.JournalDesActions;
using Astresang.Server.Ajouts.Commun;
using Microsoft.Data.Sqlite;
using Xunit;
using JA = Astresang.Server.Admin.JournalDesActions.JournalActions;

namespace Astresang.Tests.JournalActions
{
    /// <summary>
    /// La preuve de DP-27 sur une <b>copie</b> des vraies bases (celles de l'atelier) : un vrai objet d'un vrai personnage
    /// est copié dans la banque d'un autre compte ; la garde le voit passer, les deux comptes sont gelés, l'échange est
    /// refusé avec le motif, le staff débloque ; puis un gros transfert alerte. Ne tourne que si <c>DP27_PREUVE</c> donne
    /// le dossier des bases à copier et le fichier du compte rendu (« dossier|fichier ») ; sinon il ne fait rien.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class JournalActionsPreuveTests
    {
        [Fact]
        public void Preuve_sur_une_copie_des_vraies_bases()
        {
            string? demande = Environment.GetEnvironmentVariable("DP27_PREUVE");
            if (string.IsNullOrWhiteSpace(demande)) return;
            var parts = demande.Split('|');
            string source = parts[0], rapport = parts[1];

            string dossier = Path.Combine(Path.GetTempPath(), "dp27-preuve-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            var r = new StringBuilder();
            void Dire(string s) { r.AppendLine(s); }
            try
            {
                foreach (string n in new[] { "world", "auth" })
                {
                    using var s = new SqliteConnection($"Data Source={Path.Combine(source, n + ".db").Replace('\\', '/')};Mode=ReadOnly;Pooling=False");
                    using var d = new SqliteConnection($"Data Source={Path.Combine(dossier, n + ".db").Replace('\\', '/')};Pooling=False");
                    s.Open(); d.Open(); s.BackupDatabase(d);
                }
                string monde = $"Data Source={Path.Combine(dossier, "world.db").Replace('\\', '/')};Pooling=False";
                string auth = $"Data Source={Path.Combine(dossier, "auth.db").Replace('\\', '/')};Pooling=False";
                Dire($"Preuve DP-27, {DateTime.Now:dd/MM/yyyy HH:mm}, sur une copie des bases de {source} (copiées par l'API de sauvegarde SQLite dans un dossier temporaire).");

                long uid, perso, compteA, persoB, compteB; int gid;
                using (var c = new SqliteConnection(monde))
                {
                    c.Open();
                    using var q = c.CreateCommand();
                    q.CommandText = @"CREATE TABLE IF NOT EXISTS BanqueObjets (Uid INTEGER PRIMARY KEY, Compte INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantite INTEGER NOT NULL DEFAULT 1, Effets TEXT);
                                      CREATE TABLE IF NOT EXISTS BanqueKamas (Compte INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL DEFAULT 0);
                                      SELECT i.Uid, i.Gid, i.CharacterId, ch.AccountId FROM CharacterItems i JOIN Characters ch ON ch.Id = i.CharacterId ORDER BY i.Uid LIMIT 1;";
                    using (var l = q.ExecuteReader()) { l.Read(); uid = l.GetInt64(0); gid = l.GetInt32(1); perso = l.GetInt64(2); compteA = l.GetInt64(3); }
                    q.CommandText = "SELECT Id, AccountId FROM Characters WHERE AccountId <> $a ORDER BY Id LIMIT 1;";
                    q.Parameters.AddWithValue("$a", compteA);
                    using (var l = q.ExecuteReader()) { l.Read(); persoB = l.GetInt64(0); compteB = l.GetInt64(1); }
                    q.CommandText = "INSERT INTO BanqueObjets (Uid, Compte, Gid, Quantite, Effets) SELECT Uid, $b, Gid, Quantity, Effects FROM CharacterItems WHERE Uid = $u;";
                    q.Parameters.AddWithValue("$b", compteB);
                    q.Parameters.AddWithValue("$u", uid);
                    q.ExecuteNonQuery();
                }
                Dire($"1. Copie simulée : l'objet {gid} (n° unique {uid}) du personnage {perso} (compte {compteA}) est recopié dans la banque du compte {compteB}.");

                var restrictions = new Restrictions(auth);
                Restrictions.Actuel = restrictions;
                GardeTransactions.DemandePin = _ => null;
                var alertes = new List<string>();
                var magasin = new MagasinActions(Path.Combine(dossier, "journaux.db"));
                JA.Brancher(magasin, monde, auth, new Doublons(monde, magasin, () => restrictions, (t, _) => alertes.Add(t)));
                JA.Alerter = (t, _) => alertes.Add(t);
                JA.Regles = () => new ReglesJournalActions();
                JA.CouleurSuspect = _ => null;

                Assert.True(GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange, new Partie(compteB, persoB), new Partie(compteA, perso), Array.Empty<ObjetTransfere>(), 1)).Permis);
                Dire($"2. Avant : un échange du compte {compteB} est permis.");

                // La copie circule : le compte B la sort de sa banque vers son personnage (la garde publie, la frise cherche).
                GardeTransactions.Conclure(new Transaction(GenreTransaction.Banque, new Partie(compteB, persoB), new Partie(compteB, persoB),
                    new[] { new ObjetTransfere(uid, gid, 1, null) }));
                var gele = Assert.Single(magasin.Doublons(seulementGeles: true));
                Dire($"3. La garde publie le mouvement de banque ; la frise voit l'objet à deux endroits : doublon n° {gele.Id}, lieux {gele.Lieux}, comptes gelés {gele.Comptes}.");
                Dire($"   Alerte du staff : {alertes.Last()}");
                var refus = GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange, new Partie(compteB, persoB), new Partie(compteA, perso), Array.Empty<ObjetTransfere>(), 1), "fr");
                Assert.Equal(MotifRefus.Restriction, refus.Motif);
                Assert.False(Restrictions.Verifier(compteA, ActionControlee.Hdv).Permis);
                Assert.True(Restrictions.Verifier(compteA, ActionControlee.Parler).Permis);
                Dire($"4. Gelé : l'échange est refusé, texte vu par le joueur : « {refus.Texte} » ; HDV refusé au compte {compteA} ; parler reste permis.");
                using (var c = new SqliteConnection(auth))
                {
                    c.Open();
                    using var q = c.CreateCommand();
                    q.CommandText = "SELECT Compte, Genre, Source, Motif FROM Restrictions WHERE Genre = 'DoublonGele' ORDER BY Id;";
                    using var l = q.ExecuteReader();
                    while (l.Read()) Dire($"   Restrictions (auth.db) : compte {l.GetInt64(0)}, {l.GetString(1)}, source {l.GetString(2)}, motif « {l.GetString(3)} »");
                }

                var leve = JA.Doublons!.Lever(gele.Id, "Preuve DP-27 (staff)");
                Assert.True(leve.Fait);
                Assert.True(GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange, new Partie(compteB, persoB), new Partie(compteA, perso), Array.Empty<ObjetTransfere>(), 1)).Permis);
                Assert.Empty(JA.Doublons!.Verifier());
                Dire($"5. Le staff débloque : comptes {string.Join(", ", leve.Comptes)} levés ; l'échange repasse ; une nouvelle recherche ne regèle pas. Les deux copies sont toujours là (rien n'est supprimé).");

                int avant = alertes.Count;
                GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, new Partie(compteA, perso), new Partie(compteB, persoB), Array.Empty<ObjetTransfere>(), 6_000_000));
                Assert.Equal(avant + 1, alertes.Count);
                Dire($"6. Gros transfert : 6 000 000 kamas du compte {compteA} vers {compteB} par échange. Alerte du staff : {alertes.Last()}");

                var frise = magasin.Frise(compteA);
                Dire($"7. Frise du compte {compteA} : {frise.Count} ligne(s) :");
                foreach (var l in frise)
                    Dire($"   n° {l.Id} {l.Quand:dd/MM HH:mm:ss} {l.Genre} compte {l.Compte}/perso {l.Personnage} → compte {l.VersCompte} : objet {l.Gid} (uid {l.Uid}) × {l.Quantite}, kamas {l.Kamas}");
            }
            finally
            {
                JA.Debrancher();
                Restrictions.Actuel = null;
                GardeTransactions.Vider();
                SqliteConnection.ClearAllPools();
                File.WriteAllText(rapport, r.ToString(), new UTF8Encoding(false));
                try { Directory.Delete(dossier, recursive: true); } catch (IOException) { }
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Server.Admin.JournalDesActions;
using Astresang.Server.Ajouts.Commun;
using Microsoft.Data.Sqlite;
using Xunit;
using JA = Astresang.Server.Admin.JournalDesActions.JournalActions;

namespace Astresang.Tests.JournalActions
{
    /// <summary>
    /// La preuve de DP-27b sur une <b>copie</b> des vraies bases (celles de l'atelier) : un piratage simulé (deux vrais objets
    /// et 2 000 000 kamas passent d'un compte à un autre par la garde, puis le receveur en revend un à un tiers et dépense
    /// 500 000 kamas), puis le mode piratage sur la soirée. Ne tourne que si <c>DP27B_PREUVE</c> = « dossier des bases|rapport ».
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class AnnulationPreuveTests
    {
        [Fact]
        public void Preuve_piratage_simule_puis_restaure_sur_une_copie_des_vraies_bases()
        {
            string? demande = Environment.GetEnvironmentVariable("DP27B_PREUVE");
            if (string.IsNullOrWhiteSpace(demande)) return;
            var parts = demande.Split('|');
            string dossier = Path.Combine(Path.GetTempPath(), "dp27b-preuve-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            var r = new StringBuilder();
            try
            {
                foreach (string n in new[] { "world", "auth" })
                {
                    using var s = new SqliteConnection($"Data Source={Path.Combine(parts[0], n + ".db").Replace('\\', '/')};Mode=ReadOnly;Pooling=False");
                    using var d = new SqliteConnection($"Data Source={Path.Combine(dossier, n + ".db").Replace('\\', '/')};Pooling=False");
                    s.Open(); d.Open(); s.BackupDatabase(d);
                }
                string monde = $"Data Source={Path.Combine(dossier, "world.db").Replace('\\', '/')};Pooling=False";
                string auth = $"Data Source={Path.Combine(dossier, "auth.db").Replace('\\', '/')};Pooling=False";
                r.AppendLine($"Preuve DP-27b, {DateTime.Now:dd/MM/yyyy HH:mm}, sur une copie des bases de {parts[0]} (API de sauvegarde SQLite, dossier temporaire).");

                using var c = new SqliteConnection(monde);
                c.Open();
                long Un(string sql) { using var q = c.CreateCommand(); q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar() ?? 0L); }
                void Faire(string sql) { using var q = c.CreateCommand(); q.CommandText = sql; q.ExecuteNonQuery(); }
                Faire(@"CREATE TABLE IF NOT EXISTS BanqueObjets (Uid INTEGER PRIMARY KEY, Compte INTEGER NOT NULL, Gid INTEGER NOT NULL, Quantite INTEGER NOT NULL DEFAULT 1, Effets TEXT);
                        CREATE TABLE IF NOT EXISTS BanqueKamas (Compte INTEGER PRIMARY KEY, Kamas INTEGER NOT NULL DEFAULT 0);");
                // Trois comptes qui ont des personnages (les numéros des données d origine, sans compte au site : aucun pseudo dans le rapport).
                var comptes = new System.Collections.Generic.List<(long Compte, long Perso)>();
                using (var q = c.CreateCommand())
                {
                    q.CommandText = "SELECT AccountId, MIN(Id) FROM Characters GROUP BY AccountId ORDER BY AccountId DESC LIMIT 3;";
                    using var l = q.ExecuteReader();
                    while (l.Read()) comptes.Add((l.GetInt64(0), l.GetInt64(1)));
                }
                var (v, pv) = comptes[0]; var (b, pb) = comptes[1]; var (t, pt) = comptes[2];
                var objets = new System.Collections.Generic.List<(long Uid, int Gid)>();
                using (var q = c.CreateCommand())
                {
                    q.CommandText = $"SELECT Uid, Gid FROM CharacterItems WHERE CharacterId = {pv} AND Position = 63 ORDER BY Uid LIMIT 2;";
                    using var l = q.ExecuteReader();
                    while (l.Read()) objets.Add((l.GetInt64(0), l.GetInt32(1)));
                }
                Assert.Equal(2, objets.Count);
                Faire($"UPDATE Characters SET Kamas = 2000000 WHERE Id = {pv};");
                r.AppendLine($"Victime : compte {v} (perso {pv}), pirate : compte {b} (perso {pb}), tiers : compte {t} (perso {pt}). Objets de la victime : {string.Join(", ", objets.Select(o => $"{o.Gid} (uid {o.Uid})"))} ; kamas de la victime : 2 000 000.");

                var magasin = new MagasinActions(Path.Combine(dossier, "journaux.db"));
                JA.Brancher(magasin, monde, auth, new Doublons(monde, magasin, () => null, (_, _) => { }), null);
                JA.Alerter = (_, _) => { };
                JA.CouleurSuspect = _ => null;
                JA.Regles = () => new ReglesJournalActions { GelDoublons = false };

                // Le soir du piratage : l'échange (écrit en base comme le fait Echange, puis publié par la garde).
                Faire($"UPDATE CharacterItems SET CharacterId = {pb} WHERE Uid IN ({objets[0].Uid}, {objets[1].Uid});" +
                      $"UPDATE Characters SET Kamas = 0 WHERE Id = {pv}; UPDATE Characters SET Kamas = 0 WHERE AccountId = {b}; UPDATE Characters SET Kamas = 2000000 WHERE Id = {pb};");
                GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, new Partie(v, pv), new Partie(b, pb),
                    objets.Select(o => new ObjetTransfere(o.Uid, o.Gid, 1, null)).ToList(), 2_000_000));
                // Le pirate revend le second objet à un tiers et dépense 500 000 kamas.
                long kamasPirate = Un($"SELECT Kamas FROM Characters WHERE Id = {pb};");
                Faire($"UPDATE CharacterItems SET CharacterId = {pt} WHERE Uid = {objets[1].Uid}; UPDATE Characters SET Kamas = Kamas - 500000 WHERE Id = {pb};");
                Faire($"UPDATE Characters SET Kamas = 0 WHERE AccountId = {b} AND Id <> {pb};");
                r.AppendLine($"1. Piratage simulé : 2 objets et 2 000 000 kamas passent de {v} à {b} (frise : {magasin.Frise(v).Count} lignes) ; {b} revend l'objet {objets[1].Gid} au compte {t} et dépense 500 000 kamas.");

                var plan = JA.Annulation!.Piratage(v, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1));
                r.AppendLine($"2. Mode piratage sur l'heure : {plan.Etapes.Count} lignes cochées ; bilan : {plan.Objets} objet(s), {plan.KamasRendus:N0} kamas rendus, {plan.KamasManquants:N0} manquants, à sanctionner : {string.Join(", ", plan.ASanctionner)}.");
                foreach (var e in plan.Etapes) r.AppendLine($"   - [{e.Geste}] {e.Texte}");
                Assert.True(plan.Possible);

                var (fait, erreur) = JA.Annulation!.Appliquer(plan, "Preuve DP-27b (staff)");
                Assert.Equal("", erreur);
                r.AppendLine($"3. Validé (un seul bouton). Après : banque de la victime = {Un($"SELECT COUNT(*) FROM BanqueObjets WHERE Compte = {v}")} objet(s) et {Un($"SELECT IFNULL(SUM(Kamas),0) FROM BanqueKamas WHERE Compte = {v}"):N0} kamas ; " +
                             $"objet {objets[0].Gid} encore chez le pirate : {Un($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = {objets[0].Uid}")} ; objet {objets[1].Gid} toujours chez le tiers : {Un($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = {objets[1].Uid} AND CharacterId = {pt}")} ; " +
                             $"kamas du pirate : {Un($"SELECT IFNULL(SUM(Kamas),0) FROM Characters WHERE AccountId = {b}"):N0}.");
                foreach (var m in magasin.Manquants(b)) r.AppendLine($"   Manquant sur la fiche du compte {b} : {m.Genre} {(m.Genre == "kamas" ? m.Kamas.ToString("N0") + " kamas" : "objet " + m.Gid)} (ligne {m.Ligne}).");
                Assert.All(magasin.Frise(v).Where(l => l.Compte == v), l => Assert.NotNull(l.RestaureeLe));
                var encore = JA.Annulation!.Piratage(v, null, null);
                Assert.Empty(encore.Etapes);
                r.AppendLine($"4. Lignes marquées « restaurée » ; un second mode piratage ne trouve plus rien ({encore.Etapes.Count} ligne) : jamais deux fois.");
                Assert.Equal(2, Un($"SELECT COUNT(*) FROM BanqueObjets WHERE Compte = {v}"));
                Assert.Equal(1_500_000, Un($"SELECT IFNULL(SUM(Kamas),0) FROM BanqueKamas WHERE Compte = {v}"));
            }
            finally
            {
                JA.Debrancher();
                GardeTransactions.Vider();
                SqliteConnection.ClearAllPools();
                File.WriteAllText(parts[1], r.ToString(), new UTF8Encoding(false));
                try { Directory.Delete(dossier, recursive: true); } catch (IOException) { }
            }
        }
    }
}

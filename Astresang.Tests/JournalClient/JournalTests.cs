using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using AstresangJournal.Noyau;
using Xunit;

namespace Astresang.Tests.JournalClient
{
    /// <summary>
    /// Le journal entier, avec son vrai fil d'écriture : une session normale, une erreur, une
    /// fermeture, un plantage (session restée « en cours »), la rotation, la file pleine.
    /// </summary>
    public class JournalTests
    {
        private static readonly ReglagesJournal Rapide = new ReglagesJournal
        {
            Passage = TimeSpan.FromMilliseconds(20),
            Resume = TimeSpan.FromMilliseconds(50),
            Vivant = TimeSpan.FromMilliseconds(100),
        };
        private static readonly DateTime Instant = new(2026, 10, 25, 9, 0, 0);

        private static Journal Nouveau(DossierTemporaire d, ReglagesJournal r = null) =>
            new Journal(d.Chemin, new Nettoyage("Bobette", "PC-ESSAI"), null, r ?? Rapide);

        private static JsonElement Resume(string chemin)
        {
            using JsonDocument doc = JsonDocument.Parse(DossierTemporaire.LirePartage(chemin));
            return doc.RootElement.Clone();
        }

        /// <summary>Attend (borné) qu'une condition sur le fichier soit vraie.</summary>
        private static string Attendre(string chemin, Func<string, bool> condition, int ms = 15000)
        {
            var sw = Stopwatch.StartNew();
            string t = "";
            while (sw.ElapsedMilliseconds < ms)
            {
                t = DossierTemporaire.LirePartage(chemin);
                if (condition(t)) return t;
                Thread.Sleep(10);
            }
            return t;
        }

        [Fact]
        public void Session_normale_erreur_et_fermeture()
        {
            using var d = new DossierTemporaire();
            DateTime debut = Instant.AddSeconds(-30);
            using (Journal j = new Journal(d.Chemin, new Nettoyage("Bobette", "PC-ESSAI"), () => Instant, Rapide))
            {
                Assert.Null(j.Ouvrir(debut, 4242, "1.0.0"));
                j.Demarrer();
                j.Etape("mods_initialises", Categories.Lancement, "Il2Cpp prêt");
                j.Entrer(LigneUnity.Lire(Instant, @"ERROR (Inventaire:12) - fichier C:\Us" + @"ers\Bobette\AppData\x.json introuvable - 10:00:00.000", null, LigneUnity.TypeErreur));
                j.Carte = 154010883;
                for (int i = 0; i < 5; i++)
                    j.Entrer(LigneUnity.Lire(Instant, $"ERROR [chat:TcpConnectionLayer#{i}] (TcpConnectionLayer:203) - Unable to write: current state is Disconnected. - 10:00:0{i}.000", null, LigneUnity.TypeErreur));
                j.Effet(r => r.VersionClient = "3.6.10.11");
                j.Etape("fermeture_demandee", Categories.Fermeture, "fermeture demandée");
                j.DebutFermeture();
                j.Etape("fin_definitive", Categories.Fermeture, "la fermeture ne peut plus être annulée");
                j.FinNormale("fermeture normale");
                Assert.True(j.ViderMaintenant(15000));

                string log = DossierTemporaire.LirePartage(j.CheminJournal);
                Assert.StartsWith("# AstresangJournal 1.0.0 | session-", log);
                Assert.Contains("| ETAPE | lancement | Il2Cpp prêt", log);
                Assert.Contains(@"| ERREUR | jeu | Inventaire : fichier C:\Us" + @"ers\<utilisateur>\AppData\x.json introuvable", log);
                Assert.DoesNotContain("Bobette", log);
                Assert.Contains("| ERREUR | reseau | chat : Unable to write: current state is Disconnected. | carte=154010883", log);
                Assert.Contains("(x5 depuis", log);
                Assert.Contains("| ETAPE | fermeture | la fermeture ne peut plus être annulée", log);

                JsonElement r = Resume(j.CheminResume);
                Assert.Equal("normale", r.GetProperty("fin").GetString());
                Assert.Equal(6, r.GetProperty("erreurs").GetProperty("ERREUR").GetInt32());
                Assert.Equal(5, r.GetProperty("erreurs_par_categorie").GetProperty("reseau").GetInt32());
                Assert.Equal("3.6.10.11", r.GetProperty("versions").GetProperty("client").GetString());
                Assert.Equal(30, r.GetProperty("lancement").GetProperty("mods_initialises").GetDouble());
                Assert.True(r.TryGetProperty("fermeture_s", out _));
                Assert.Equal(DossierTemporaire.LirePartage(j.CheminResume), DossierTemporaire.LirePartage(j.CheminDerniere));
            }
        }

        [Fact]
        public void Une_erreur_grave_est_ecrite_tout_de_suite()
        {
            using var d = new DossierTemporaire();
            var lent = new ReglagesJournal { Passage = TimeSpan.FromSeconds(30) };
            using Journal j = Nouveau(d, lent);
            j.Ouvrir(DateTime.Now, 1, "1.0.0");
            j.Demarrer();
            j.Entrer(LigneUnity.Lire(DateTime.Now, "EXCEPTION (TcpConnectionLayer:395) - System.ArgumentException: Message size (1953658213) exceeds maximum allowed size (131072).", null, LigneUnity.TypeException));
            string log = Attendre(j.CheminJournal, t => t.Contains("| EXCEPTION |"), 15000);
            Assert.Contains("| EXCEPTION | reseau | TcpConnectionLayer : System.ArgumentException", log);
        }

        [Fact]
        public void Toujours_vivant_apres_la_demande_de_fermeture()
        {
            using var d = new DossierTemporaire();
            using Journal j = Nouveau(d);
            j.Ouvrir(DateTime.Now, 1, "1.0.0");
            j.Demarrer();
            j.DebutFermeture();
            string log = Attendre(j.CheminJournal, t => t.Split("toujours vivant").Length >= 3);
            Assert.Contains("| INFO | fermeture | toujours vivant +", log);
            Assert.True(log.Split("toujours vivant").Length >= 3);
        }

        [Fact]
        public void Plantage_la_session_suivante_le_dit()
        {
            using var d = new DossierTemporaire();
            string premiere;
            // « Plantage » : le journal n'est jamais fermé normalement.
            using (var j1 = new Journal(d.Chemin, null, () => Instant, Rapide))
            {
                j1.Ouvrir(Instant, 1, "1.0.0");
                j1.Demarrer();
                j1.Entrer(LigneUnity.Lire(Instant, "boom", "A:B()", LigneUnity.TypeException));
                Assert.True(j1.ViderMaintenant(15000));
                premiere = j1.CheminResume;
            } // ferme le fichier, mais le résumé reste « en_cours »
            Assert.Equal("en_cours", Resume(premiere).GetProperty("fin").GetString());

            DateTime prochain = Instant.AddSeconds(1);
            using var j2 = new Journal(d.Chemin, null, () => prochain, Rapide);
            string phrase = j2.Ouvrir(prochain, 2, "1.0.0");
            Assert.NotNull(phrase);
            Assert.Contains("ne s'est pas fermée normalement", phrase);
            Assert.Equal("anormale", Resume(premiere).GetProperty("fin").GetString());
            Assert.Equal("en_cours", Resume(j2.CheminDerniere).GetProperty("fin").GetString());
        }

        [Fact]
        public void Douze_lancements_dix_sessions_gardees()
        {
            using var d = new DossierTemporaire();
            DateTime t = new DateTime(2026, 10, 25, 9, 0, 0);
            for (int i = 0; i < 12; i++)
            {
                DateTime h = t.AddMinutes(i);
                using Journal j = new Journal(d.Chemin, null, () => h, Rapide);
                j.Ouvrir(h, i, "1.0.0");
                j.FinNormale("ok");
                j.ViderMaintenant(500);
            }
            var sessions = Rotation.Sessions(d.Chemin);
            Assert.Equal(10, sessions.Count);
            Assert.Equal("session-20261025-090200", sessions[0]);
            Assert.Equal(10, Directory.GetFiles(d.Chemin, "session-*.json").Length);
        }

        [Fact]
        public void File_pleine_les_lignes_perdues_sont_comptees()
        {
            using var d = new DossierTemporaire();
            using Journal j = Nouveau(d, new ReglagesJournal { PlafondFile = 10 });
            j.Ouvrir(DateTime.Now, 1, "1.0.0");
            for (int i = 0; i < 50; i++) j.Ligne(Niveaux.Info, Categories.Contexte, "ligne " + i); // fil pas lancé
            j.ViderMaintenant(500);
            string log = DossierTemporaire.LirePartage(j.CheminJournal);
            Assert.Equal(10, log.Split('\n').Count(l => l.Contains("| contexte | ligne ")));
            Assert.Contains("40 ligne(s) perdue(s)", log);
            Assert.Equal(40, Resume(j.CheminResume).GetProperty("lignes_perdues").GetInt32());
        }

        [Fact]
        public void Ecritures_de_plusieurs_fils_a_la_fois()
        {
            using var d = new DossierTemporaire();
            using Journal j = Nouveau(d);
            j.Ouvrir(DateTime.Now, 1, "1.0.0");
            j.Demarrer();
            var fils = Enumerable.Range(0, 8).Select(f => new Thread(() =>
            {
                for (int i = 0; i < 200; i++) j.Ligne(Niveaux.Avert, Categories.Jeu, $"fil {f} n° {i}");
            })).ToList();
            fils.ForEach(f => f.Start());
            fils.ForEach(f => Assert.True(f.Join(15000)));
            Assert.True(j.ViderMaintenant(15000));
            string log = DossierTemporaire.LirePartage(j.CheminJournal);
            Assert.Equal(1600, log.Split('\n').Count(l => l.Contains("| AVERT | jeu | fil ")));
            Assert.Equal(1600, Resume(j.CheminResume).GetProperty("erreurs").GetProperty("AVERT").GetInt32());
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AstresangJournal.Noyau;
using Xunit;

namespace Astresang.Tests.JournalClient
{
    /// <summary>Un dossier temporaire par test, retiré à la fin.</summary>
    internal sealed class DossierTemporaire : IDisposable
    {
        public string Chemin { get; } = Path.Combine(Path.GetTempPath(), "astresang-journal-" + Guid.NewGuid().ToString("N"));
        public DossierTemporaire() => Directory.CreateDirectory(Chemin);
        public string this[string nom] => Path.Combine(Chemin, nom);
        public void Dispose() { try { Directory.Delete(Chemin, true); } catch { } }

        /// <summary>
        /// Lu comme le ferait un outil de lecture ou le launcher pendant que le jeu écrit. Le résumé est remplacé d'un
        /// coup par le fil d'écriture : l'instant du remplacement refuse l'ouverture, on la redemande
        /// (étape D1b-123, « being used by another process » quand le PC est chargé).
        /// </summary>
        public static string LirePartage(string chemin)
        {
            for (int essai = 1; ; essai++)
            {
                try
                {
                    using var fs = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs, Encoding.UTF8);
                    return sr.ReadToEnd();
                }
                catch (Exception ex) when (essai < 100 && ex is IOException or UnauthorizedAccessException)
                {
                    System.Threading.Thread.Sleep(10);
                }
            }
        }
    }

    /// <summary>Le fichier plafonné, la rotation sur 10 sessions et le résumé JSON (cahier 11.3).</summary>
    public class FichiersJournalTests
    {
        [Fact]
        public void Sous_le_plafond_tout_est_ecrit_et_lisible_pendant_l_ecriture()
        {
            using var d = new DossierTemporaire();
            using var f = new FichierSession(d["s.log"], 1000, 400);
            f.Ecrire("première ligne");
            f.Ecrire("é deuxième");
            f.Vider(false);
            Assert.Equal("première ligne\r\né deuxième\r\n", DossierTemporaire.LirePartage(d["s.log"]));
            Assert.False(f.Plafonne);
        }

        [Fact]
        public void Au_dela_du_plafond_le_debut_et_la_fin_restent()
        {
            using var d = new DossierTemporaire();
            long sautees;
            using (var f = new FichierSession(d["s.log"], 1000, 400))
            {
                for (int i = 0; i < 500; i++) f.Ecrire($"ligne {i:000} ----------");
                f.Vider(true);
                Assert.True(f.Plafonne);
                Assert.True(f.LignesSautees > 0);
                Assert.True(f.Taille <= 1000 + 200, "taille " + f.Taille);
                sautees = f.LignesSautees;
            }
            string[] lignes = File.ReadAllLines(d["s.log"]);
            Assert.Equal("ligne 000 ----------", lignes[0]);
            Assert.Equal("ligne 499 ----------", lignes[^1]);
            string marque = Assert.Single(lignes, l => l.StartsWith("# …"));
            Assert.Contains("sautée", marque);
            // Rien en double ni dans le désordre.
            var nums = lignes.Where(l => l.StartsWith("ligne ")).Select(l => int.Parse(l.Substring(6, 3))).ToList();
            Assert.Equal(nums.OrderBy(n => n), nums);
            Assert.Equal(nums.Distinct().Count(), nums.Count);
            Assert.Equal(500, nums.Count + sautees);
        }

        [Fact]
        public void Plafond_de_cinq_mega_par_defaut()
        {
            using var d = new DossierTemporaire();
            string l = new string('x', 1000);
            using (var f = new FichierSession(d["s.log"]))
            {
                for (int i = 0; i < 8000; i++) f.Ecrire(l);    // ~8 Mo
                f.Vider(true);
            }
            long taille = new FileInfo(d["s.log"]).Length;
            Assert.InRange(taille, 4_900_000, 5L * 1024 * 1024 + 4096);
        }

        [Fact]
        public void Rotation_garde_les_dix_dernieres_sessions()
        {
            using var d = new DossierTemporaire();
            for (int i = 1; i <= 12; i++)
            {
                File.WriteAllText(d[$"session-20261025-1000{i:00}.log"], "x");
                File.WriteAllText(d[$"session-20261025-1000{i:00}.json"], "{}");
            }
            File.WriteAllText(d["essai-fluidite-2026-10-16.log"], "à garder");
            File.WriteAllText(d["derniere-session.json"], "{}");

            Assert.Equal(3, Rotation.Tourner(d.Chemin)); // 9 gardées + la nouvelle = 10
            var restent = Rotation.Sessions(d.Chemin);
            Assert.Equal(9, restent.Count);
            Assert.Equal("session-20261025-100004", restent[0]);
            Assert.False(File.Exists(d["session-20261025-100003.json"]));
            Assert.True(File.Exists(d["essai-fluidite-2026-10-16.log"]));
            Assert.True(File.Exists(d["derniere-session.json"]));
        }

        [Fact]
        public void Nom_libre_si_deux_lancements_dans_la_meme_seconde()
        {
            using var d = new DossierTemporaire();
            var t = new DateTime(2026, 10, 25, 14, 5, 9);
            Assert.Equal("session-20261025-140509", Rotation.NomLibre(d.Chemin, t));
            File.WriteAllText(d["session-20261025-140509.log"], "");
            Assert.Equal("session-20261025-140509-2", Rotation.NomLibre(d.Chemin, t));
        }

        private static ResumeSession Exemple()
        {
            var r = new ResumeSession
            {
                Session = "session-20261025-143020",
                DebutProcessus = new DateTime(2026, 10, 25, 14, 30, 20, 0),
                Processus = 1234,
                VersionClient = "3.6.10.11",
                VersionMod = "1.0.0",
                Langue = "fr",
                DernierSigneDeVie = new DateTime(2026, 10, 25, 14, 35, 0, 500),
            };
            r.NoterEtape("processus", r.DebutProcessus, false);
            r.NoterEtape("mods_initialises", r.DebutProcessus.AddSeconds(12.5), false);
            r.NoterEtape("donnees_chargees", r.DebutProcessus.AddSeconds(20), true);
            r.NoterEtape("donnees_chargees", r.DebutProcessus.AddSeconds(21), true);
            r.NoterEtape("mods_initialises", r.DebutProcessus.AddSeconds(99), false); // la première compte
            r.CompterErreur(Niveaux.Erreur, Categories.Reseau, "chat : Unable to write");
            r.CompterErreur(Niveaux.Erreur, Categories.Reseau, "chat : autre", 2);
            r.CompterErreur(Niveaux.Avert, Categories.Jeu, "avert");
            return r;
        }

        [Fact]
        public void Resume_json()
        {
            using JsonDocument doc = JsonDocument.Parse(Exemple().EnJson());
            JsonElement j = doc.RootElement;
            Assert.Equal(2, j.GetProperty("format").GetInt32());
            Assert.Equal("3.6.10.11", j.GetProperty("versions").GetProperty("client").GetString());
            Assert.Equal(12.5, j.GetProperty("lancement").GetProperty("mods_initialises").GetDouble());
            Assert.Equal(21, j.GetProperty("lancement").GetProperty("donnees_chargees").GetDouble());
            Assert.Equal(3, j.GetProperty("erreurs").GetProperty("ERREUR").GetInt32());
            Assert.Equal(1, j.GetProperty("erreurs").GetProperty("AVERT").GetInt32());
            Assert.Equal(3, j.GetProperty("erreurs_par_categorie").GetProperty("reseau").GetInt32());
            Assert.Equal("chat : Unable to write", j.GetProperty("premiere_erreur").GetString());
            Assert.Equal("en_cours", j.GetProperty("fin").GetString());
            Assert.Equal(280.5, j.GetProperty("duree_s").GetDouble());
            Assert.Equal(JsonValueKind.Null, j.GetProperty("carte").ValueKind);
        }

        [Fact]
        public void Session_restee_en_cours_marquee_anormale_au_lancement_suivant()
        {
            using var d = new DossierTemporaire();
            ResumeSession.EcrireFichier(d["s.json"], Exemple().EnJson());

            string phrase = ResumeSession.MarquerAnormale(d["s.json"]);
            Assert.Contains("session-20261025-143020", phrase);
            Assert.Contains("plantage", phrase);
            Assert.Contains("14:35:00.500", phrase);
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(d["s.json"])))
            {
                Assert.Equal("anormale", doc.RootElement.GetProperty("fin").GetString());
                Assert.Equal(1234, doc.RootElement.GetProperty("processus").GetInt32()); // le reste ne bouge pas
            }
            Assert.Null(ResumeSession.MarquerAnormale(d["s.json"])); // une seule fois
            Assert.Null(ResumeSession.MarquerAnormale(d["absent.json"]));
        }

        [Fact]
        public void Fige_pendant_la_fermeture()
        {
            using var d = new DossierTemporaire();
            ResumeSession r = Exemple();
            r.FermetureDemandee = r.DernierSigneDeVie.AddSeconds(-30);
            ResumeSession.EcrireFichier(d["s.json"], r.EnJson());
            Assert.Contains("figé pendant la fermeture", ResumeSession.MarquerAnormale(d["s.json"]));
        }

        [Fact]
        public void Session_fermee_normalement_inchangee()
        {
            using var d = new DossierTemporaire();
            ResumeSession r = Exemple();
            r.Fin = ResumeSession.FinNormale;
            string json = r.EnJson();
            ResumeSession.EcrireFichier(d["s.json"], json);
            Assert.Null(ResumeSession.MarquerAnormale(d["s.json"]));
            Assert.Equal(json, File.ReadAllText(d["s.json"]));
        }
    }
}

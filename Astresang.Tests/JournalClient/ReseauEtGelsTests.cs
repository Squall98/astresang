using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using AstresangJournal.Noyau;
using Xunit;

namespace Astresang.Tests.JournalClient
{
    /// <summary>
    /// L'étape 2 du journal du client : les derniers messages réseau, les connexions, la veille des
    /// gels et la copie des messages de Unity par session.
    /// </summary>
    public class ReseauEtGelsTests
    {
        private static readonly ReglagesJournal Rapide = new ReglagesJournal
        {
            Passage = TimeSpan.FromMilliseconds(20),
            Resume = TimeSpan.FromMilliseconds(50),
            Vivant = TimeSpan.FromMilliseconds(100),
        };

        private static string Attendre(string chemin, Func<string, bool> condition, int ms = 15000)
        {
            var sw = Stopwatch.StartNew();
            string t = "";
            while (sw.ElapsedMilliseconds < ms)
            {
                if (File.Exists(chemin)) t = DossierTemporaire.LirePartage(chemin);
                if (condition(t)) return t;
                Thread.Sleep(10);
            }
            return t;
        }

        // ------------------------------------------------------------------ nom d'une trame

        /// <summary>Une enveloppe comme celles du jeu : champ 2 → champ 1 → Any(type_url, value).</summary>
        private static byte[] Trame(string lettres, int corps = 10)
        {
            byte[] url = Encoding.ASCII.GetBytes("type.ankama.com/" + lettres);
            var any = new System.Collections.Generic.List<byte> { 0x0A, (byte)url.Length };
            any.AddRange(url);
            any.Add(0x12); any.Add((byte)corps); any.AddRange(new byte[corps]);
            var un = new System.Collections.Generic.List<byte> { 0x0A, (byte)any.Count }; un.AddRange(any);
            var deux = new System.Collections.Generic.List<byte> { 0x12, (byte)un.Count }; deux.AddRange(un);
            return deux.ToArray();
        }

        [Fact]
        public void Nom_du_message_lu_dans_la_trame()
        {
            byte[] t = Trame("kvi");
            Assert.Equal("kvi", DerniersMessages.NomDuMessage(t, t.Length));
            Assert.Equal("?", DerniersMessages.NomDuMessage(new byte[] { 8, 1, 16, 2 }, 4));     // battement de cœur
            Assert.Equal("?", DerniersMessages.NomDuMessage(null, 0));
            // Coupée avant les lettres : pas de nom inventé.
            Assert.Equal("?", DerniersMessages.NomDuMessage(t, 6 + "type.ankama.com/".Length));
        }

        // ------------------------------------------------------------------ file circulaire

        [Fact]
        public void La_file_garde_les_200_derniers()
        {
            var f = new DerniersMessages();
            DateTime t = new DateTime(2026, 10, 28, 12, 0, 0);
            for (int i = 1; i <= 250; i++) f.Noter(t.AddMilliseconds(i), i % 2 == 0 ? DerniersMessages.Recu : DerniersMessages.Envoye, "m" + i, i, "jeu");
            var tout = f.Depuis(0);
            Assert.Equal(200, tout.Count);
            Assert.Equal(51, tout[0].Numero);
            Assert.Equal("m250", tout[^1].Nom);
            // Depuis la dernière recopie : seulement les nouveaux, mais au moins N si demandé.
            Assert.Equal(new long[] { 249, 250 }, f.Depuis(248).Select(m => m.Numero));
            Assert.Empty(f.Depuis(250));
            Assert.Equal(20, f.Depuis(250, 20).Count);
            Assert.Equal("12:00:00.250 ← m250 250 o (jeu)", tout[^1].ToString());
        }

        // ------------------------------------------------------------------ connexions

        [Fact]
        public void Connexion_reussie_puis_fermee()
        {
            var c = new SuiviConnexions();
            DateTime t = new DateTime(2026, 10, 28, 12, 0, 0);
            Assert.Equal("connexion « jeu » vers 127.0.0.1:5555", c.Ouvrir(1, "jeu:TcpConnectionLayer#123", "127.0.0.1", 5555, false, t));
            Assert.Null(c.Lire(1, SuiviConnexions.Connexion, t.AddMilliseconds(5), out _));
            Assert.Equal("« jeu » connectée à 127.0.0.1:5555 en 42 ms", c.Lire(1, SuiviConnexions.Connecte, t.AddMilliseconds(42), out bool e1));
            Assert.False(e1);
            Assert.Equal("« jeu » fermée (déconnectée) après 90.0 s de connexion", c.Lire(1, SuiviConnexions.Deconnecte, t.AddSeconds(90), out bool e2));
            Assert.False(e2);
            Assert.Equal(0, c.Ouvertes);
        }

        [Fact]
        public void Connexion_ratee()
        {
            var c = new SuiviConnexions();
            DateTime t = new DateTime(2026, 10, 28, 12, 0, 0);
            c.Ouvrir(7, "chat:TcpConnectionLayer#9", "127.0.0.1", 6337, true, t);
            string l = c.Lire(7, SuiviConnexions.Deconnecte, t.AddSeconds(2.5), out bool echec);
            Assert.True(echec);
            Assert.Equal("« chat » : connexion à 127.0.0.1:6337 ratée après 2.5 s (déconnectée)", l);
            Assert.Null(c.Lire(7, SuiviConnexions.Connecte, t.AddSeconds(3), out _)); // plus suivie
        }

        [Fact]
        public void Nom_court_de_la_connexion()
        {
            Assert.Equal("chat", SuiviConnexions.NomCourt("chat:TcpConnectionLayer#2585223712"));
            Assert.Equal("TcpConnectionLayer", SuiviConnexions.NomCourt("TcpConnectionLayer#1"));
            Assert.Equal("?", SuiviConnexions.NomCourt(null));
        }

        // ------------------------------------------------------------------ gels

        [Fact]
        public void Gel_signale_une_fois_puis_sa_fin()
        {
            var v = new VeilleGels();
            DateTime t = new DateTime(2026, 10, 28, 12, 0, 0);
            Assert.Null(v.Verifier(t)); // pas encore de première image
            v.Battement(t);
            Assert.Null(v.Verifier(t.AddSeconds(4.9)));
            Gel g = v.Verifier(t.AddSeconds(6));
            Assert.NotNull(g);
            Assert.False(g.Fin);
            Assert.Equal(6, g.Secondes, 3);
            Assert.False(g.PendantChargement);
            Assert.Null(v.Verifier(t.AddSeconds(8))); // une seule fois
            v.Battement(t.AddSeconds(9.5));
            Gel f = v.Verifier(t.AddSeconds(9.6));
            Assert.True(f.Fin);
            Assert.Equal(9.5, f.Secondes, 3);
            Assert.Null(v.Verifier(t.AddSeconds(10)));
        }

        [Fact]
        public void Pas_de_gel_sans_le_focus()
        {
            var v = new VeilleGels();
            DateTime t = new DateTime(2026, 10, 28, 12, 0, 0);
            v.Battement(t);
            v.Focus(false, t.AddSeconds(1));
            Assert.Null(v.Verifier(t.AddSeconds(30)));
            // Au retour du focus, l'horloge repart de là : pas de faux gel de 30 s.
            v.Focus(true, t.AddSeconds(31));
            Assert.Null(v.Verifier(t.AddSeconds(32)));
            Assert.NotNull(v.Verifier(t.AddSeconds(37)));
            // Jeu en fond : on veille même sans focus.
            var w = new VeilleGels { SansFocusAussi = true };
            w.Battement(t);
            w.Focus(false, t);
            Assert.NotNull(w.Verifier(t.AddSeconds(6)));
        }

        [Fact]
        public void Gel_pendant_un_chargement()
        {
            var v = new VeilleGels();
            DateTime t = new DateTime(2026, 10, 28, 12, 0, 0);
            v.Battement(t);
            v.Chargement(t.AddSeconds(0.5));
            Assert.True(v.Verifier(t.AddSeconds(7)).PendantChargement);
        }

        // ------------------------------------------------------------------ dans le journal

        [Fact]
        public void Les_messages_sont_recopies_sous_une_erreur_et_un_gel()
        {
            using var d = new DossierTemporaire();
            using (var j = new Journal(d.Chemin, new Nettoyage("Bobette", "PC-ESSAI"), null, Rapide))
            {
                j.Ouvrir(DateTime.Now, 1, "2.0.0");
                j.Demarrer();
                DateTime t = DateTime.Now;
                j.Messages.Noter(t, DerniersMessages.Envoye, "kqu", 30, "jeu");
                j.Messages.Noter(t, DerniersMessages.Recu, "kvi", 812, null);
                j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Erreur, Categorie = Categories.Reseau, Texte = "« jeu » : connexion ratée", Cle = "x" });
                j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Erreur, Categorie = Categories.Reseau, Texte = "« jeu » : connexion ratée", Cle = "x" });
                j.Ligne(Niveaux.Info, Categories.Reseau, "sans recopie");
                j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Gel, Categorie = Categories.Gel, Texte = "le jeu ne répond plus", Messages = 20 });
                j.Entrer(new Entree { Heure = t, Niveau = Niveaux.Avert, Categorie = Categories.Gel, Texte = "fin du gel : 7.0 s", Messages = -1, Effet = r => r.NoterGel(7, false) });
                string texte = Attendre(j.CheminJournal, s => s.Contains("fin du gel"));
                string[] l = texte.Split(new[] { "\r\n" }, StringSplitOptions.None);

                int err = Array.FindIndex(l, x => x.Contains("connexion ratée"));
                Assert.Contains("2 dernier(s) message(s) réseau (n° 1 à 2)", l[err + 1]);
                Assert.EndsWith("→ kqu 30 o (jeu)", l[err + 2]);
                Assert.EndsWith("← kvi 812 o", l[err + 3]);
                Assert.DoesNotContain("connexion ratée", l[err + 4]); // la répétition est regroupée, sans recopie
                int gel = Array.FindIndex(l, x => x.Contains("| GEL | gel |"));
                Assert.Contains("2 dernier(s) message(s)", l[gel + 1]); // au moins les 20 derniers, même déjà recopiés
                Assert.Equal(2, texte.Split("┌").Length - 1);
                j.ViderMaintenant(500);
            }
            using JsonDocument doc = JsonDocument.Parse(DossierTemporaire.LirePartage(d[Rotation.Resume]));
            JsonElement g = doc.RootElement.GetProperty("gels");
            Assert.Equal(1, g.GetProperty("nombre").GetInt32());
            Assert.Equal(7, g.GetProperty("plus_long_s").GetDouble());
        }

        [Fact]
        public void Compteurs_du_reseau_dans_le_resume()
        {
            var r = new ResumeSession { Session = "session-x", DebutProcessus = DateTime.Now };
            r.Compter("connexions"); r.Compter("connexions"); r.Compter("echecs_authentification");
            using JsonDocument doc = JsonDocument.Parse(r.EnJson());
            JsonElement reseau = doc.RootElement.GetProperty("reseau");
            Assert.Equal(2, reseau.GetProperty("connexions").GetInt32());
            Assert.Equal(1, reseau.GetProperty("echecs_authentification").GetInt32());
            Assert.Equal(0, doc.RootElement.GetProperty("gels").GetProperty("nombre").GetInt32());
        }

        [Fact]
        public void Copie_de_Unity_par_session_nettoyee_et_tournee()
        {
            using var d = new DossierTemporaire();
            string unity;
            using (var j = new Journal(d.Chemin, new Nettoyage("Bobette", "PC-ESSAI"), null, Rapide))
            {
                j.Ouvrir(DateTime.Now, 1, "2.0.0");
                j.Demarrer();
                unity = j.CheminUnity;
                Assert.Equal(Rotation.NomUnity(j.Session), Path.GetFileName(unity));
                j.EntrerUnity(DateTime.Now, LigneUnity.TypeLog, "Loading ItemsDataRoot synchronously", "pile ignorée");
                j.EntrerUnity(DateTime.Now, LigneUnity.TypeErreur, @"ERROR (X:1) - C:\Us" + @"ers\Bobette\a.json sur PC-ESSAI", "Foo.Bar()\nBaz.Qux()");
                string t = Attendre(unity, s => s.Contains("Baz.Qux"));
                Assert.Contains("[Log] Loading ItemsDataRoot synchronously", t);
                Assert.DoesNotContain("pile ignorée", t);
                Assert.Contains("[Error] ERROR (X:1)", t);
                Assert.DoesNotContain("Bobette", t);
                Assert.DoesNotContain("PC-ESSAI", t);
            }
            Assert.True(File.Exists(unity));
            // La rotation retire la copie avec sa session.
            string session = Path.GetFileNameWithoutExtension(Rotation.Sessions(d.Chemin).Single());
            Rotation.Tourner(d.Chemin, 0);
            Assert.False(File.Exists(unity));
            Assert.Empty(Rotation.Sessions(d.Chemin));
            Assert.StartsWith(Rotation.Prefixe, session);
        }
    }
}

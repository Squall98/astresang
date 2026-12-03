using System;
using System.Collections.Generic;
using System.Linq;
using AstresangJournal.Noyau;
using Xunit;

namespace Astresang.Tests.JournalClient
{
    /// <summary>Les erreurs identiques à la suite sont regroupées avec un compteur (cahier 11.3).</summary>
    public class RegroupeurTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 10, 25, 16, 45, 50, 0);

        private static Entree Chat(DateTime t) => LigneUnity.Lire(t,
            $"ERROR [chat:TcpConnectionLayer#{t.Ticks % 1000}] (TcpConnectionLayer:203) - Unable to write: current state is Disconnected. - {t:HH:mm:ss.fff}",
            null, LigneUnity.TypeErreur);

        [Fact]
        public void Trente_sept_fois_la_meme_erreur_puis_une_autre()
        {
            var g = new Regroupeur(TimeSpan.FromMinutes(5));
            var lignes = new List<string>();
            for (int i = 0; i < 37; i++) lignes.AddRange(g.Ajouter(Chat(T0.AddMilliseconds(i * 600))));
            lignes.AddRange(g.Ajouter(Entree.Ligne(T0.AddSeconds(30), Niveaux.Info, Categories.Contexte, "autre chose")));
            lignes.AddRange(g.Vider(T0.AddSeconds(31), true));

            Assert.Equal(3, lignes.Count);
            Assert.Equal("16:45:50.000 | ERREUR | reseau | chat : Unable to write: current state is Disconnected.", lignes[0]);
            Assert.EndsWith("autre chose", lignes[1]);
            Assert.Equal("16:46:11.600 | ERREUR | reseau | chat : Unable to write: current state is Disconnected. (x37 depuis 16:45:50)", lignes[2]);
        }

        /// <summary>La boucle du chat vue en vrai : deux erreurs qui alternent.</summary>
        [Fact]
        public void Deux_erreurs_qui_alternent()
        {
            var g = new Regroupeur(TimeSpan.FromSeconds(10));
            var lignes = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                DateTime t = T0.AddMilliseconds(i * 100);
                lignes.AddRange(g.Ajouter(Chat(t)));
                lignes.AddRange(g.Ajouter(LigneUnity.Lire(t, "ERROR [SpinConnection`2] (SpinConnection:357) - Failed to send application message eru - 16:45:50.000", null, 0)));
            }
            Assert.Equal(2, lignes.Count);
            lignes.AddRange(g.Vider(T0.AddSeconds(15), false)); // 10 s sans répétition : les séries se ferment
            Assert.Equal(4, lignes.Count);
            Assert.EndsWith("chat : Unable to write: current state is Disconnected. (x20 depuis 16:45:50)", lignes[2]);
            Assert.EndsWith("SpinConnection : Failed to send application message eru (x20 depuis 16:45:50)", lignes[3]);
            // Plus tard, la même erreur ouvre une nouvelle série : elle est réécrite.
            Assert.Single(g.Ajouter(Chat(T0.AddSeconds(20))));
        }

        [Fact]
        public void Trop_de_series_la_plus_ancienne_se_ferme()
        {
            var g = new Regroupeur(TimeSpan.FromMinutes(1));
            var lignes = new List<string>();
            lignes.AddRange(g.Ajouter(Chat(T0)));
            lignes.AddRange(g.Ajouter(Chat(T0.AddSeconds(1))));
            for (int i = 0; i < Regroupeur.SeriesMax; i++)
                lignes.AddRange(g.Ajouter(Entree.Ligne(T0.AddSeconds(2), Niveaux.Erreur, Categories.Jeu, "erreur " + i).AvecCle("e" + i)));
            Assert.Contains(lignes, l => l.EndsWith("(x2 depuis 16:45:50)"));
        }

        [Fact]
        public void Une_seule_fois_pas_de_compte()
        {
            var g = new Regroupeur();
            Assert.Single(g.Ajouter(Chat(T0)));
            Assert.Empty(g.Vider(T0.AddHours(1), true));
        }

        [Fact]
        public void Longue_serie_compte_cumule_toutes_les_dix_secondes()
        {
            var g = new Regroupeur(TimeSpan.FromSeconds(10));
            var lignes = new List<string>();
            for (int i = 0; i < 31; i++) lignes.AddRange(g.Ajouter(Chat(T0.AddSeconds(i))));   // 30 s d'erreurs
            lignes.AddRange(g.Vider(T0.AddSeconds(31), true));

            var comptes = lignes.Where(l => l.Contains("(x")).ToList();
            Assert.Equal(new[] { "(x11 depuis 16:45:50)", "(x21 depuis 16:45:50)", "(x31 depuis 16:45:50)" },
                comptes.Select(l => l.Substring(l.IndexOf("(x", StringComparison.Ordinal))).ToArray());
        }

        [Fact]
        public void Serie_qui_ne_bouge_plus_ecrit_son_compte_au_passage_suivant()
        {
            var g = new Regroupeur(TimeSpan.FromSeconds(10));
            g.Ajouter(Chat(T0));
            g.Ajouter(Chat(T0.AddSeconds(1)));
            Assert.Empty(g.Vider(T0.AddSeconds(5), false));
            string compte = Assert.Single(g.Vider(T0.AddSeconds(12), false));
            Assert.EndsWith("(x2 depuis 16:45:50)", compte);
            Assert.Empty(g.Vider(T0.AddSeconds(30), true)); // déjà écrit
        }

        [Fact]
        public void La_pile_n_est_ecrite_qu_une_fois()
        {
            var g = new Regroupeur(TimeSpan.FromMinutes(1));
            Entree a = Chat(T0); a.Pile = new[] { "hci:Envoyer()", "hci:Boucle()" };
            Entree b = Chat(T0.AddSeconds(1)); b.Pile = a.Pile;
            var lignes = g.Ajouter(a).Concat(g.Ajouter(b)).Concat(g.Vider(T0.AddSeconds(2), true)).ToList();
            Assert.Equal(4, lignes.Count);
            Assert.Equal("    à hci:Envoyer()", lignes[1]);
            Assert.Contains("(x2 depuis", lignes[3]);
        }

        [Fact]
        public void Lignes_sans_cle_jamais_regroupees()
        {
            var g = new Regroupeur();
            Entree e = Entree.Ligne(T0, Niveaux.Etape, Categories.Lancement, "première image");
            Assert.Single(g.Ajouter(e));
            Assert.Single(g.Ajouter(e));
        }
    }
}

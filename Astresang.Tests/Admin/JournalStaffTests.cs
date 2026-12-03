using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server.Admin.JournalDuStaff;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Une base du journal jetable, et de quoi la falsifier comme le ferait quelqu'un qui a le fichier.</summary>
    internal sealed class JournalJetable : IDisposable
    {
        public string Dossier { get; } = Path.Combine(Path.GetTempPath(), "journal-staff-" + Path.GetRandomFileName());
        public string Chemin => Path.Combine(Dossier, "journal-staff.db");
        public MagasinJournalStaff Magasin { get; }
        public DateTime Quand { get; set; } = new DateTime(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

        public JournalJetable() => Magasin = new MagasinJournalStaff(Chemin);

        public void Ajouter(int combien, string action = "annonce")
        {
            for (int i = 0; i < combien; i++)
                Magasin.Ajouter(Quand, "panel", 7, "Modo", action, "", "{\"i\":" + i + "}");
        }

        /// <summary>Exécute du SQL sur le fichier, en retirant d'abord les gardes.</summary>
        public void Falsifier(string sql)
        {
            Sql("DROP TRIGGER Lignes_pas_de_modification; DROP TRIGGER Lignes_pas_d_effacement;" +
                "DROP TRIGGER Ancres_pas_de_modification; DROP TRIGGER Ancres_pas_d_effacement;" + sql);
            // Les gardes reviennent à l'identique : seule la chaîne peut trahir le faussaire.
            _ = new MagasinJournalStaff(Chemin);
        }

        public void Sql(string sql)
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Chemin, Pooling = false }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public void Dispose()
        {
            try { Directory.Delete(Dossier, recursive: true); } catch { }
        }
    }

    /// <summary>Le journal du staff : impossible à modifier, et toute falsification se voit [S2.15, D1].</summary>
    public class JournalStaffChaineTests
    {
        [Fact]
        public void Les_lignes_s_accrochent_les_unes_aux_autres()
        {
            using var j = new JournalJetable();
            j.Ajouter(3);

            var lignes = j.Magasin.Dernieres(10).OrderBy(l => l.N).ToList();
            Assert.Equal(new long[] { 1, 2, 3 }, lignes.Select(l => l.N));
            Assert.Equal(MagasinJournalStaff.Origine, lignes[0].Precedente);
            Assert.Equal(lignes[0].Empreinte, lignes[1].Precedente);
            Assert.Equal(lignes[1].Empreinte, lignes[2].Precedente);

            var c = j.Magasin.Controler();
            Assert.True(c.Ok, c.Raison);
            Assert.Equal(3, c.Lignes);
            Assert.Equal(lignes[2].Empreinte, c.Empreinte);
        }

        [Fact]
        public void La_chaine_continue_apres_une_reouverture()
        {
            using var j = new JournalJetable();
            j.Ajouter(2);
            var rouverte = new MagasinJournalStaff(j.Chemin);
            var l = rouverte.Ajouter(j.Quand, "jeu", 1, "x", "commande", "", "{}");

            Assert.Equal(3, l.N);
            Assert.True(rouverte.Controler().Ok);
        }

        [Fact]
        public void Un_journal_vide_est_intact()
        {
            using var j = new JournalJetable();
            var c = j.Magasin.Controler();
            Assert.True(c.Ok);
            Assert.Equal(0, c.Lignes);
            Assert.Equal(MagasinJournalStaff.Origine, c.Empreinte);
        }

        [Theory]
        [InlineData("UPDATE Lignes SET Details = '{}' WHERE N = 1;")]
        [InlineData("DELETE FROM Lignes WHERE N = 1;")]
        [InlineData("DELETE FROM Lignes;")]
        public void La_base_refuse_de_modifier_ou_d_effacer_une_ligne(string sql)
        {
            using var j = new JournalJetable();
            j.Ajouter(2);

            var erreur = Assert.Throws<SqliteException>(() => j.Sql(sql));
            Assert.Contains("journal du staff", erreur.Message);
            Assert.True(j.Magasin.Controler().Ok);
        }

        [Fact]
        public void Une_ancre_ne_se_modifie_pas_non_plus()
        {
            using var j = new JournalJetable();
            j.Ajouter(1);
            j.Magasin.AjouterAncre("2026-10-31", 1, j.Magasin.Controler().Empreinte, j.Quand);

            Assert.Throws<SqliteException>(() => j.Sql("UPDATE Ancres SET N = 2;"));
            Assert.Throws<SqliteException>(() => j.Sql("DELETE FROM Ancres;"));
        }

        [Fact]
        public void Une_ligne_falsifiee_est_detectee()
        {
            using var j = new JournalJetable();
            j.Ajouter(5);
            j.Falsifier("UPDATE Lignes SET Details = '{\"kamas\":0}' WHERE N = 3;");

            var c = j.Magasin.Controler();
            Assert.False(c.Ok);
            Assert.Equal(3, c.PremiereFausse);
            Assert.Contains("contenu", c.Raison);
        }

        [Fact]
        public void Un_auteur_change_est_detecte()
        {
            using var j = new JournalJetable();
            j.Ajouter(2);
            j.Falsifier("UPDATE Lignes SET Compte = 99, Nom = 'Quelqu''un' WHERE N = 2;");

            var c = j.Magasin.Controler();
            Assert.False(c.Ok);
            Assert.Equal(2, c.PremiereFausse);
        }

        [Fact]
        public void Une_ligne_retiree_au_milieu_est_detectee()
        {
            using var j = new JournalJetable();
            j.Ajouter(5);
            j.Falsifier("DELETE FROM Lignes WHERE N = 2;");

            var c = j.Magasin.Controler();
            Assert.False(c.Ok);
            Assert.Equal(2, c.PremiereFausse);
            Assert.Contains("disparu", c.Raison);
        }

        [Fact]
        public void Une_ligne_recalculee_mais_decrochee_de_la_suivante_est_detectee()
        {
            using var j = new JournalJetable();
            j.Ajouter(3);
            var l = j.Magasin.Dernieres(10).Single(x => x.N == 2);
            string faux = MagasinJournalStaff.Calculer(l.Precedente, l.N, l.Quand, l.Origine, l.Compte, l.Nom, l.Action, l.Cible, "{}");
            j.Falsifier($"UPDATE Lignes SET Details = '{{}}', Empreinte = '{faux}' WHERE N = 2;");

            var c = j.Magasin.Controler();
            Assert.False(c.Ok);
            Assert.Equal(3, c.PremiereFausse);
        }

        [Fact]
        public void La_fin_coupee_n_est_vue_que_grace_a_l_ancre()
        {
            using var j = new JournalJetable();
            j.Ajouter(4);
            var c = j.Magasin.Controler();
            j.Magasin.AjouterAncre("2026-10-31", c.Lignes, c.Empreinte, j.Quand);

            j.Falsifier("DELETE FROM Lignes WHERE N >= 3;");

            var apres = j.Magasin.Controler();
            Assert.False(apres.Ok);
            Assert.Contains("ligne 4", apres.Raison);
        }

        [Fact]
        public void Toute_la_chaine_refaite_a_la_main_ne_colle_plus_avec_l_ancre()
        {
            using var j = new JournalJetable();
            j.Ajouter(3);
            var c = j.Magasin.Controler();
            j.Magasin.AjouterAncre("2026-10-31", c.Lignes, c.Empreinte, j.Quand);

            // Le faussaire recalcule toutes les empreintes : la chaîne seule n'y verrait rien.
            var lignes = j.Magasin.Dernieres(10).OrderBy(l => l.N).ToList();
            string precedente = MagasinJournalStaff.Origine;
            string sql = "";
            foreach (var l in lignes)
            {
                string details = l.N == 2 ? "{}" : l.Details;
                string e = MagasinJournalStaff.Calculer(precedente, l.N, l.Quand, l.Origine, l.Compte, l.Nom, l.Action, l.Cible, details);
                sql += $"UPDATE Lignes SET Details = '{details}', Precedente = '{precedente}', Empreinte = '{e}' WHERE N = {l.N};";
                precedente = e;
            }
            j.Falsifier(sql);

            var apres = j.Magasin.Controler();
            Assert.False(apres.Ok);
            Assert.Contains("ancre", apres.Raison);
        }

        [Fact]
        public void Une_garde_retiree_se_voit()
        {
            using var j = new JournalJetable();
            j.Ajouter(1);
            j.Sql("DROP TRIGGER Lignes_pas_d_effacement;");

            var c = j.Magasin.Controler();
            Assert.False(c.Ok);
            Assert.Contains("garde", c.Raison);
        }

        [Fact]
        public void Deux_ecrivains_ne_cassent_pas_la_chaine()
        {
            using var j = new JournalJetable();
            Parallel.For(0, 40, i => j.Magasin.Ajouter(j.Quand, "jeu", i, "x", "commande", "", "{}"));

            var c = j.Magasin.Controler();
            Assert.True(c.Ok, c.Raison);
            Assert.Equal(40, c.Lignes);
        }
    }

    /// <summary>L'ancre quotidienne.</summary>
    public class AncrageStaffTests
    {
        private sealed class Banc : IDisposable
        {
            public JournalJetable J { get; } = new();
            public List<string> Envoyes { get; } = new();
            public bool Reussir { get; set; } = true;
            public bool Permis { get; set; } = true;
            public DateTime Maintenant { get; set; } = new DateTime(2026, 10, 31, 8, 0, 0, DateTimeKind.Utc);
            public AncrageStaff A { get; }

            public Banc() => A = new AncrageStaff(J.Magasin, t =>
            {
                Envoyes.Add(t);
                return Task.FromResult(Reussir);
            }, () => Maintenant, () => Permis);

            public void Dispose() => J.Dispose();
        }

        [Fact]
        public async Task L_ancre_part_une_fois_par_jour_avec_l_empreinte_de_la_derniere_ligne()
        {
            using var b = new Banc();
            b.J.Ajouter(2);

            Assert.True(await b.A.TicAsync());
            Assert.False(await b.A.TicAsync());
            b.J.Ajouter(1);
            Assert.False(await b.A.TicAsync());

            string empreinte = b.J.Magasin.Dernieres(1).Single(l => l.N == 3).Precedente;
            Assert.Single(b.Envoyes);
            Assert.Equal(AncrageStaff.TexteAncre("2026-10-31", 2, empreinte), b.Envoyes[0]);

            b.Maintenant = b.Maintenant.AddDays(1);
            Assert.True(await b.A.TicAsync());
            Assert.Equal(2, b.Envoyes.Count);
            Assert.Contains("2026-11-01 · ligne 3", b.Envoyes[1]);
            Assert.True(b.J.Magasin.Controler().Ok);
        }

        [Fact]
        public async Task Sans_rien_de_nouveau_rien_ne_part()
        {
            using var b = new Banc();
            Assert.False(await b.A.TicAsync());
            Assert.Empty(b.Envoyes);

            b.J.Ajouter(1);
            await b.A.TicAsync();
            b.Maintenant = b.Maintenant.AddDays(3);
            Assert.False(await b.A.TicAsync());
            Assert.Single(b.Envoyes);
        }

        [Fact]
        public async Task Un_envoi_rate_se_retente_au_tour_suivant()
        {
            using var b = new Banc { Reussir = false };
            b.J.Ajouter(1);

            Assert.False(await b.A.TicAsync());
            Assert.Null(b.J.Magasin.DerniereAncre());

            b.Reussir = true;
            Assert.True(await b.A.TicAsync());
            Assert.Equal(1, b.J.Magasin.DerniereAncre()!.N);
        }

        [Fact]
        public async Task Une_chaine_cassee_ne_s_ancre_pas_et_ca_se_dit_une_fois()
        {
            using var b = new Banc();
            b.J.Ajouter(3);
            b.J.Falsifier("UPDATE Lignes SET Details = '{}' WHERE N = 2;");

            Assert.False(await b.A.TicAsync());
            Assert.False(await b.A.TicAsync());

            Assert.Single(b.Envoyes);
            Assert.StartsWith("🚨", b.Envoyes[0]);
            Assert.Contains("ligne 2", b.Envoyes[0]);
            Assert.Null(b.J.Magasin.DerniereAncre());
        }

        [Fact]
        public async Task Une_copie_d_essai_ne_contacte_rien()
        {
            using var b = new Banc { Permis = false };
            b.J.Ajouter(1);

            Assert.False(await b.A.TicAsync());
            Assert.Empty(b.Envoyes);
        }

        [Fact]
        public void L_ancre_ne_dit_ni_nom_ni_compte()
        {
            string t = AncrageStaff.TexteAncre("2026-10-31", 12, new string('a', 64));
            Assert.DoesNotContain("Modo", t);
            Assert.DoesNotContain("compte", t, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Quand un don alerte le Discord du staff [S2.15].</summary>
    public class AlertesStaffTests
    {
        private static readonly ReglesAlertes Regles = new(1_000_000, 100, 1);

        private static string? Motif(DonStaff d, bool test = false, bool lies = false)
            => AlertesStaff.Motif(d, Regles, _ => test, (_, _) => lies);

        private static DonStaff Don(long staff = 5, long cible = 9, long kamas = 0, long quantite = 0)
            => new(staff, "MJ", cible, "Joueur", kamas, quantite > 0 ? 123 : 0, quantite, "panel");

        [Fact]
        public void Un_petit_don_reste_au_journal()
        {
            Assert.Null(Motif(Don(kamas: 5000)));
            Assert.Null(Motif(Don(quantite: 99)));
        }

        [Fact]
        public void Au_dessus_du_seuil_ca_alerte()
        {
            Assert.Equal("au-dessus du seuil de kamas", Motif(Don(kamas: 1_000_000)));
            Assert.Equal("au-dessus du seuil d'objets", Motif(Don(quantite: 100)));
        }

        [Fact]
        public void Tout_don_a_soi_meme_alerte()
            => Assert.Equal("don à soi-même", Motif(Don(cible: 5, kamas: 1)));

        [Fact]
        public void Tout_don_a_un_compte_lie_alerte()
            => Assert.Equal("don à un compte lié", Motif(Don(kamas: 1), lies: true));

        [Fact]
        public void Le_fondateur_et_les_comptes_de_test_n_alertent_pas()
        {
            Assert.Null(Motif(Don(staff: 1, cible: 1, kamas: 50_000_000)));
            Assert.Null(Motif(Don(cible: 5, kamas: 50_000_000), test: true));
        }

        [Fact]
        public void Rien_de_donne_rien_a_dire()
            => Assert.Null(Motif(Don(cible: 5)));

        [Fact]
        public void L_alerte_dit_qui_quoi_et_pourquoi()
        {
            string t = AlertesStaff.Texte(Don(kamas: 2_000_000, quantite: 3), "don à soi-même");
            Assert.Contains("MJ → Joueur", t);
            Assert.Contains("don à soi-même", t);
            Assert.Contains("kamas", t);
            Assert.Contains("objet 123 × 3", t);
        }

        [Theory]
        [InlineData("90.1.2.3", "90.1.2.3", true)]
        [InlineData("90.1.2.3", "90.1.2.4", false)]
        [InlineData("127.0.0.1", "127.0.0.1", false)]
        [InlineData("::1", "::1", false)]
        [InlineData("", "", false)]
        public void Comptes_lies_par_la_meme_adresse(string a, string b, bool attendu)
            => Assert.Equal(attendu, AlertesStaff.MemeAdresse(new[] { a }, new[] { b }));
    }

    /// <summary>Ce qu'on tire d'une commande écrite en jeu.</summary>
    public class CommandesDuStaffTests
    {
        [Theory]
        [InlineData(".kamas", "5000", 5000, 0, 0)]
        [InlineData(".kamas", "-5000", null, 0, 0)]
        [InlineData(".kamas", "beaucoup", null, 0, 0)]
        [InlineData(".item", "123", 0, 123, 1)]
        [InlineData(".item", "123 7", 0, 123, 7)]
        [InlineData(".item", "123 0", null, 0, 0)]
        [InlineData(".itemset", "12", 0, 0, 1)]
        [InlineData(".level", "200", null, 0, 0)]
        public void Don_d_une_commande(string commande, string arguments, int? kamas, int gid, int quantite)
        {
            var don = JournalStaff.DonDeLaCommande(5, "Moi", commande, arguments);
            if (kamas == null)
            {
                Assert.Null(don);
                return;
            }
            Assert.NotNull(don);
            Assert.Equal(5, don!.Staff);
            Assert.Equal(5, don.Cible);
            Assert.Equal((long)kamas.Value, don.Kamas);
            Assert.Equal(gid, don.Gid);
            Assert.Equal(quantite, don.Quantite);
        }
    }

    /// <summary>L'adresse d'envoi ne sort jamais et ne va que chez Discord.</summary>
    public class EnvoiDiscordTests
    {
        [Theory]
        [InlineData("https://discord.com/api/webhooks/1/abc", true)]
        [InlineData("https://discordapp.com/api/webhooks/1/abc", true)]
        [InlineData("http://discord.com/api/webhooks/1/abc", false)]
        [InlineData("https://discord.com.ailleurs.net/api/webhooks/1/abc", false)]
        [InlineData("https://ailleurs.net/", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Seul_un_webhook_de_discord_en_https_passe(string? adresse, bool attendu)
            => Assert.Equal(attendu, EnvoiDiscord.AdresseValide(adresse));

        [Fact]
        public void Le_message_ne_mentionne_personne()
        {
            string corps = EnvoiDiscord.Corps("@everyone salut");
            Assert.Contains("\"allowed_mentions\":{\"parse\":[]}", corps);
        }

        [Fact]
        public void Un_message_trop_long_est_coupe_avant_la_limite_de_discord()
        {
            string corps = EnvoiDiscord.Corps(new string('x', 5000));
            Assert.True(corps.Length < 2000);
        }
    }

    /// <summary>Le port de l'API suit l'instance, comme les autres.</summary>
    public class PortAdminTests
    {
        [Fact]
        public void Le_port_est_8889_et_suit_le_decalage()
        {
            Assert.Equal(8889, Instancia.DeSiempre().PuertoAdmin);
            Assert.Equal(8989, Instancia.Leer("{ \"desfase\": 100 }").PuertoAdmin);
            Assert.Equal(9100, Instancia.Leer("{ \"desfase\": 100, \"puertos\": { \"admin\": 9100 } }").PuertoAdmin);
        }

        [Fact]
        public void Le_port_ne_peut_pas_reprendre_celui_d_un_autre_service()
            => Assert.ThrowsAny<Exception>(() => Instancia.Leer("{ \"puertos\": { \"admin\": 8888 } }"));
    }
}

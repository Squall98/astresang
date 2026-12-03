using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AstresangFix.Astresang;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Ajouts.Percepteurs;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Percepteurs
{
    /// <summary>
    /// Étape D1b-221 (DV.168, DV.172, DV.173) : le percepteur s'améliore avec le niveau de sa guilde, prend sa part de
    /// l'XP donnée à la guilde (Dofus 2.x), se lit dans l'onglet Percepteurs de la fenêtre de guilde (vue du serveur lue
    /// par le mod), et la guilde reçoit ses maisons (jjs).
    /// </summary>
    public sealed class PercepteursGuildeTests
    {
        // ─── Les boosts selon le niveau de la guilde ────────────────────────────────────────────

        [Fact]
        public void Les_paliers_se_lisent_ranges_et_les_couples_faux_sont_ignores()
        {
            var p = BoostsPercepteurs.Lire("20:5000, x:3, 1:1000, 5:-2, 10, 1:1200");
            Assert.Equal(new List<(int, long)> { (1, 1200), (20, 5000) }, p);
            Assert.Empty(BoostsPercepteurs.Lire(null));
            Assert.Empty(BoostsPercepteurs.Lire(""));
        }

        [Fact]
        public void La_valeur_monte_en_ligne_droite_entre_deux_paliers_et_reste_aux_bouts()
        {
            var p = BoostsPercepteurs.Lire(BoostsPercepteurs.PodsDofus2);
            Assert.Equal(1000, BoostsPercepteurs.Valeur(p, 1, 0));
            Assert.Equal(5000, BoostsPercepteurs.Valeur(p, 20, 0));
            Assert.Equal(5000, BoostsPercepteurs.Valeur(p, 200, 0));   // après le dernier palier
            Assert.Equal(1000, BoostsPercepteurs.Valeur(p, 0, 0));     // avant le premier
            Assert.Equal(1000 + (long)Math.Floor(4000.0 * 9 / 19), BoostsPercepteurs.Valeur(p, 10, 0));
            Assert.Equal(77, BoostsPercepteurs.Valeur(new List<(int, long)>(), 10, 77));   // pas de paliers : la valeur fixe
        }

        [Fact]
        public void Les_regles_d_une_guilde_suivent_son_niveau_sauf_si_les_boosts_sont_coupes()
        {
            var fixes = new ReglesPercepteurs();
            var n1 = BoostsPercepteurs.PourNiveau(fixes, 1, true, BoostsPercepteurs.PodsDofus2, BoostsPercepteurs.ProspectionDofus2,
                                                  BoostsPercepteurs.SagesseDofus2, BoostsPercepteurs.NombreDofus2);
            Assert.Equal((1000, 100, 0, 1), (n1.Pods, n1.Prospection, n1.Sagesse, n1.MaxParGuilde));
            var n20 = BoostsPercepteurs.PourNiveau(fixes, 20, true, BoostsPercepteurs.PodsDofus2, BoostsPercepteurs.ProspectionDofus2,
                                                   BoostsPercepteurs.SagesseDofus2, BoostsPercepteurs.NombreDofus2);
            Assert.Equal((5000, 500, 400, 50), (n20.Pods, n20.Prospection, n20.Sagesse, n20.MaxParGuilde));
            // Coupés : les valeurs fixes d'avant (3 000 pods, 300 prospection, 10 par guilde).
            var coupes = BoostsPercepteurs.PourNiveau(fixes, 20, false, "1:1", "1:1", "1:1", "1:1");
            Assert.Equal((3000, 300, 0, 10), (coupes.Pods, coupes.Prospection, coupes.Sagesse, coupes.MaxParGuilde));
            // Un palier vide garde la valeur fixe de cette ligne.
            Assert.Equal(3000, BoostsPercepteurs.PourNiveau(fixes, 5, true, "", "1:1", "1:1", "1:1").Pods);
        }

        [Fact]
        public void Les_defauts_sont_ceux_de_Dofus_2_et_la_fenetre_du_percepteur()
        {
            Assert.Equal(5, new ReglesPercepteurs().PartXpPourcent);
            Assert.Equal(5, ReglagesPercepteurs.PartXpDofus2);
            Assert.Equal(16, ReglagesPercepteurs.GenrePercepteur);   // 18 = module du prisme (vu en jeu le 26/11)
            var decl = new ReglagesPercepteurs().Declarer().Select(r => r.Cle).ToList();
            foreach (var cle in new[] { BoostsPercepteurs.Actifs, BoostsPercepteurs.Pods, BoostsPercepteurs.Prospection, BoostsPercepteurs.Sagesse, BoostsPercepteurs.Nombre })
                Assert.Contains(cle, decl);
        }

        // ─── L'XP du percepteur ─────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_percepteur_prend_5_pourcent_du_don_et_sa_sagesse_multiplie_ce_qu_il_garde()
        {
            Assert.Equal((5000L, 5000L), CollectePercepteurs.PartXp(100_000, 5, 0));
            Assert.Equal((5000L, 25000L), CollectePercepteurs.PartXp(100_000, 5, 400));   // +400 % à 400 de sagesse
            Assert.Equal((0L, 0L), CollectePercepteurs.PartXp(100_000, 0, 400));          // réglage à 0 : pas d'XP
            Assert.Equal((0L, 0L), CollectePercepteurs.PartXp(0, 5, 0));
            Assert.Equal((100L, 100L), CollectePercepteurs.PartXp(100, 250, -3));           // jamais plus que le don
        }
    }

    /// <summary>Étape D1b-221 : la part du percepteur sort du don ; la guilde du joueur reçoit le reste (vraie base).</summary>
    [Collection("guild raids")]
    public sealed class PercepteurXpDonTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "xp-percepteur-" + Guid.NewGuid().ToString("N"));
        private const long Alice = 101;

        public PercepteurXpDonTests()
        {
            Directory.CreateDirectory(_dossier);
            GuildStore.ConnectionStringOverride = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        [Fact]
        public void La_guilde_recoit_le_don_moins_la_part_du_percepteur()
        {
            var guilde = GuildStore.Create(Alice, "Les Essais", 1, 1, 0, 0);
            MagasinXpGuilde.FixerPourcent(Alice, 10);
            long vu = 0;
            var r = ServiceXpGuilde.Donner(Alice, guilde.Id, 1_000_000, 1, new ReglesXpGuilde(), long.MaxValue,
                                           d => { vu = d; return CollectePercepteurs.PartXp(d, 5, 0).Prise; });
            Assert.Equal(100_000, vu);            // le percepteur voit le don entier
            Assert.Equal(100_000, r.Donnee);      // le joueur donne toujours ses 10 %
            Assert.Equal(9_500, GuildStore.GuildOf(Alice).Experience);   // la guilde : 10 % de 95 000

            // Sans percepteur dans la sous-zone : rien n'est pris.
            var sans = ServiceXpGuilde.Donner(Alice, guilde.Id, 1_000_000, 1, new ReglesXpGuilde(), long.MaxValue, _ => 0);
            Assert.Equal(100_000, sans.Donnee);
            Assert.Equal(19_500, GuildStore.GuildOf(Alice).Experience);
        }
    }

    /// <summary>Étape D1b-221 : la vue de l'onglet Percepteurs, du serveur au mod.</summary>
    public sealed class VueOngletPercepteursTests
    {
        private static Percepteur P(long id, long kamas = 0, long xp = 0) => new(id, 7, 1000 + id, 10, 200, 1, 1, 1, 101, 0, kamas, xp);

        [Fact]
        public void Sans_guilde_la_vue_le_dit_et_n_a_pas_de_lignes()
        {
            var v = VuePercepteurs.De("fr", null, null);
            Assert.False(v.Guilde);
            Assert.Equal("Vous n'avez pas de guilde.", v.Vide);
            Assert.Empty(v.Lignes);
            Assert.Equal("Défendre", v.Defendre);
        }

        [Fact]
        public void Une_guilde_sans_percepteur_a_le_texte_vide_et_son_resume()
        {
            var r = new ReglesPercepteurs { MaxParGuilde = 3, Pods = 1210, Prospection = 121, Sagesse = 21 };
            var v = VuePercepteurs.De("fr", r, Array.Empty<VuePercepteurs.Entree>());
            Assert.True(v.Guilde);
            Assert.Contains("Aucun percepteur", v.Vide);
            Assert.Equal("0/3 percepteur(s) · chacun porte 1210 pods · prospection 121 · sagesse 21", v.Resume);
        }

        [Fact]
        public void Le_percepteur_attaque_passe_en_tete_avec_son_bouton_defendre()
        {
            var r = new ReglesPercepteurs { Pods = 1000 };
            var v = VuePercepteurs.De("fr", r, new[]
            {
                new VuePercepteurs.Entree(P(1, 50, 7), "Amakna", 4, -2, 3, 120, false, false, 0),
                new VuePercepteurs.Entree(P(2), "Bonta", null, null, 0, 0, true, false, 33),
                new VuePercepteurs.Entree(P(3), "Cania", 1, 1, 0, 0, true, true, 0),
            });
            Assert.Equal(new long[] { 2, 3, 1 }, v.Lignes.Select(l => l.Id));
            Assert.True(v.Lignes[0].PeutDefendre);
            Assert.Equal("ATTAQUÉ : 33 s pour venir le défendre", v.Lignes[0].Etat);
            Assert.Equal("", v.Lignes[0].Position);
            Assert.Equal("En combat", v.Lignes[1].Etat);
            Assert.Equal("[4,-2]", v.Lignes[2].Position);
            Assert.Equal("3 objet(s) · 120/1000 pods · 50 kamas · 7 XP", v.Lignes[2].Detail);
            Assert.Equal("Au calme", v.Lignes[2].Etat);
            Assert.False(v.Lignes[2].PeutDefendre);
        }

        [Fact]
        public void Le_mod_relit_ce_que_le_serveur_ecrit()
        {
            var r = new ReglesPercepteurs { Pods = 1000 };
            var serveur = VuePercepteurs.De("fr", r, new[]
            {
                new VuePercepteurs.Entree(P(2), "Bonta", 3, 5, 0, 0, true, false, 10),
                new VuePercepteurs.Entree(P(1, 50, 7), "Amakna", 4, -2, 3, 120, false, false, 0),
            }, "Vous rejoignez la défense.");
            var mod = VueOngletPercepteurs.Lire(PercepteursMod.Ecrire(serveur));
            Assert.True(mod.Guilde);
            Assert.Equal(serveur.Titre, mod.Titre);
            Assert.Equal(serveur.Resume, mod.Resume);
            Assert.Equal("Vous rejoignez la défense.", mod.Message);
            Assert.Equal(2, mod.Lignes.Count);
            Assert.Equal("Bonta [3,5]", mod.Lignes[0].Titre);
            Assert.True(mod.Lignes[0].PeutDefendre);
            Assert.Equal("defendre?id=2", VueOngletPercepteurs.RequeteDefendre(mod.Lignes[0]));
            Assert.Null(VueOngletPercepteurs.RequeteDefendre(mod.Lignes[1]));
            Assert.Equal(1001, mod.Lignes[1].Carte);
            Assert.Equal(serveur.Lignes[1].Detail, mod.Lignes[1].Detail);
            // Le panneau ne se redessine que si la vue change.
            Assert.Equal(mod.Empreinte(), VueOngletPercepteurs.Lire(PercepteursMod.Ecrire(serveur)).Empreinte());
            Assert.NotEqual(mod.Empreinte(), VueOngletPercepteurs.Lire(PercepteursMod.Ecrire(serveur with { Message = "" })).Empreinte());
        }

        [Fact]
        public void Une_vue_sans_champs_se_lit_sans_planter()
        {
            var v = VueOngletPercepteurs.Lire("{}");
            Assert.False(v.Guilde);
            Assert.Empty(v.Lignes);
            Assert.Equal("", v.Titre);
            Assert.Equal("serveur muet", VueOngletPercepteurs.Muette("serveur muet").Vide);
        }

        [Fact]
        public async Task Les_routes_refusent_sans_cle_une_action_inconnue_ou_sans_personnage()
        {
            Assert.Equal(401, (await PercepteursMod.RepondreAsync(0, "GET", "vue.json", 0)).Code);
            Assert.Equal(404, (await PercepteursMod.RepondreAsync(42, "GET", "autre", 0)).Code);
            Assert.Equal(404, (await PercepteursMod.RepondreAsync(42, "GET", "defendre", 1)).Code);   // défendre : POST seulement
            Assert.Equal(404, (await PercepteursMod.RepondreAsync(987654321, "GET", "vue.json", 0)).Code);
            Assert.Equal(404, (await PercepteursMod.RepondreAsync(987654321, "POST", "defendre", 1)).Code);
        }
    }

    /// <summary>Étape D1b-221 : l'onglet Maisons de la fenêtre de guilde (jjs), lu dans le client.</summary>
    public sealed class MaisonsDeGuildeProtocoleTests
    {
        private static ProtoField Seul(IEnumerable<ProtoField> champs, int n) => champs.Single(f => f.FieldNumber == n);
        private static List<ProtoField> Champs(byte[] b) => ProtoMessage.Parse(b).Fields.ToList();

        [Fact]
        public void Une_maison_de_guilde_porte_sa_plaque_ses_droits_et_sa_place()
        {
            var plaque = ProtocoleMaisons.Lnx(3, 0, "Alice", "alice", false);
            var lpx = Champs(ProtocoleMaisons.MaisonDeLaGuilde(3, 388, 154132, -45, 20, 466, 9, plaque).Build());
            Assert.Equal(3, Seul(lpx, 2).VarIntValue);
            Assert.Equal(388, Seul(lpx, 4).VarIntValue);
            var lpv = Champs(Seul(lpx, 5).BytesValue);            // le cas 5, le seul que lit iw.Update
            Assert.Equal(9, Seul(lpv, 3).VarIntValue);
            Assert.NotEmpty(Seul(lpv, 2).BytesValue);
            var lgl = Champs(Seul(lpv, 5).BytesValue);
            Assert.Equal(154132, Seul(lgl, 1).VarIntValue);
            Assert.Equal(-45, (int)Seul(lgl, 2).VarIntValue);
            Assert.Equal(466, Seul(lgl, 4).VarIntValue);
            Assert.Equal(20, Seul(lgl, 5).VarIntValue);
        }

        [Fact]
        public void La_liste_de_la_guilde_repete_f2_et_une_guilde_sans_maison_est_vide()
        {
            var plaque = ProtocoleMaisons.Lnx(3, 0, "Alice", "alice", false);
            var une = ProtocoleMaisons.MaisonDeLaGuilde(3, 388, 1, 0, 0, 1, 1, plaque);
            var deux = ProtocoleMaisons.MaisonDeLaGuilde(4, 388, 2, 0, 0, 1, 1, plaque);
            var jjs = Champs(ProtocoleMaisons.ListeDeLaGuildeDe(new[] { une, deux }));
            Assert.Equal(2, jjs.Count(f => f.FieldNumber == 2));
            Assert.Empty(ProtocoleMaisons.ListeDeLaGuildeDe(Array.Empty<Astresang.Server.Network.Pb>()));
            Assert.Equal("jjs", ProtocoleMaisons.ListeDeLaGuilde);
        }
    }
}

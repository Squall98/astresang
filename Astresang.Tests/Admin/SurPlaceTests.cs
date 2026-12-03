using System;
using System.IO;
using System.Linq;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Les commandes « agir sur place » du staff (étape DP-13b) : catalogue, droits, recherche.</summary>
    public sealed class CommandesSurPlaceTests
    {
        [Theory]
        [InlineData(".monstre", "monstres.poser")]
        [InlineData(".mob", "monstres.poser")]
        [InlineData(".vider", "monstres.repeupler")]
        [InlineData(".repeupler", "monstres.repeupler")]
        [InlineData(".repop", "monstres.repeupler")]
        [InlineData(".pnj", "pnj.modifier")]
        [InlineData(".carte", "cartes.consulter")]
        [InlineData(".chercher", "cartes.consulter")]
        [InlineData(".soigner", "soins.hors_combat")]
        [InlineData(".rejoindre", "deplacements.soi")]
        [InlineData(".amener", "deplacements.joueur")]
        [InlineData(".case", "deplacements.soi")]
        [InlineData(".incarnam", "deplacements.soi")]
        [InlineData(".retour", "deplacements.soi")]
        [InlineData(".lieu", "deplacements.soi")]
        [InlineData(".quete", "quetes.modifier")]
        [InlineData(".quête", "quetes.modifier")]
        public void Chaque_commande_demande_le_droit_de_son_geste(string commande, string droit)
        {
            Assert.NotNull(CommandHandler.DuCatalogue(commande));
            Assert.Equal(droit, RegistreCommandes.Droit(CommandHandler.Canonique(commande), "poser 784"));
        }

        [Theory]
        [InlineData(".monstre", false)]
        [InlineData(".pnj", false)]
        [InlineData(".amener", false)]
        [InlineData(".lieu", false)]
        [InlineData(".quete", true)]
        [InlineData(".soigner", true)]
        [InlineData(".incarnam", true)]
        [InlineData(".carte", true)]
        public void Sur_place_en_jeu_le_reste_aussi_depuis_la_console(string commande, bool console)
            => Assert.Equal(console, CommandHandler.DuCatalogue(commande)!.Console);

        [Fact]
        public void Chercher_ignore_accents_et_majuscules_et_met_le_nom_exact_en_tete()
        {
            var tous = new[] { (1, "Bouftou Royal"), (2, "Bouftou"), (3, "Chef de Guerre Bouftou"), (4, "Tofu"), (5, "Bouftoû noir") };
            var trouves = CommandesSurPlace.Trouver(tous, new[] { CommandesSurPlace.Simplifier("BOUFTOU") }).ToList();
            Assert.Equal(new[] { 2, 5, 1, 3 }, trouves.Select(t => t.Id).ToArray());
            Assert.Empty(CommandesSurPlace.Trouver(tous, new[] { "bouftou", "tofu" }));
        }
    }

    /// <summary>
    /// Les PNJ posés par le staff durent (DP-13b-02) : écrits dans content/npcs/poses-mj.json et
    /// retrouvés au démarrage suivant (ici : un nouveau <see cref="Npcs.Initialize"/>), même retirés
    /// quand ils viennent du jeu de base.
    /// </summary>
    [Collection("MapManager")]
    public sealed class PnjDurablesTests : IDisposable
    {
        private const int Draconiros = 4638;
        private const long SaCarte = 238553348;
        private const int SaCase = 206;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp13b-" + Guid.NewGuid().ToString("N"));
        private readonly Func<string> _avant = Npcs.CheminPosesMj;

        public PnjDurablesTests()
        {
            Directory.CreateDirectory(_dossier);
            string fichier = Path.Combine(_dossier, "poses-mj.json");
            Npcs.CheminPosesMj = () => fichier;
        }

        public void Dispose()
        {
            Npcs.CheminPosesMj = _avant;
            Npcs.Initialize();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        [Fact]
        public void Le_fichier_se_relit_tel_quil_a_ete_ecrit()
        {
            string f = Npcs.CheminPosesMj();
            Npcs.EcrirePoses(f, new[]
            {
                new Npcs.PoseMj(SaCarte, 784, 300, 3, false, "MJ (compte 2)", "2026-11-04 03:00:00 UTC"),
                new Npcs.PoseMj(SaCarte, Draconiros, SaCase, 0, true, "MJ (compte 2)", "2026-11-04 03:01:00 UTC"),
            });
            var lues = Npcs.LirePoses(f);
            Assert.Equal(2, lues.Count);
            Assert.Contains(lues, p => p.Pnj == 784 && p.Case == 300 && p.Orientation == 3 && !p.Retire && p.Par == "MJ (compte 2)");
            Assert.Contains(lues, p => p.Pnj == Draconiros && p.Retire);
            Assert.False(File.Exists(f + ".ecriture"));
        }

        [Fact]
        public void Un_fichier_absent_ou_casse_ne_pose_rien()
        {
            Assert.Empty(Npcs.LirePoses(Npcs.CheminPosesMj()));
            File.WriteAllText(Npcs.CheminPosesMj(), "{ pas du json");
            Assert.Empty(Npcs.LirePoses(Npcs.CheminPosesMj()));
        }

        [Fact]
        public void Un_PNJ_pose_puis_un_PNJ_du_jeu_retire_se_retrouvent_au_redemarrage()
        {
            Npcs.Initialize();
            Assert.Contains(Npcs.OnMap(SaCarte), s => s.NpcId == Draconiros && s.Cell == SaCase);

            var pose = Npcs.PoserDurable(SaCarte, 784, 300, 3, "MJ d'essai", out string motif);
            Assert.NotNull(pose);
            Assert.Equal("", motif);
            Assert.Null(Npcs.PoserDurable(SaCarte, 784, 300, 3, "MJ d'essai", out motif));
            Assert.Equal("deja-la", motif);
            Assert.Null(Npcs.PoserDurable(SaCarte, -5, 300, 3, "MJ d'essai", out motif));
            Assert.Equal("pnj-inconnu", motif);

            var draconiros = Npcs.OnMap(SaCarte).First(s => s.NpcId == Draconiros && s.Cell == SaCase);
            Assert.True(Npcs.RetirerDurable(SaCarte, draconiros, "MJ d'essai"));
            Assert.DoesNotContain(Npcs.OnMap(SaCarte), s => s.NpcId == Draconiros);

            // Les ids des PNJ de la carte restent uniques après un retrait et une pose.
            var ids = Npcs.OnMap(SaCarte).Select(s => s.ContextualId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());

            // « Redémarrage » : tout est relu depuis la base et les fichiers.
            Npcs.Initialize();
            var apres = Npcs.OnMap(SaCarte);
            var revenu = Assert.Single(apres, s => s.NpcId == 784 && s.Cell == 300);
            Assert.True(revenu.PoseParMj);
            Assert.Equal(3, revenu.Orientation);
            Assert.NotEqual(0, revenu.Bones);   // il a son aspect, pas le point d'interrogation
            Assert.DoesNotContain(apres, s => s.NpcId == Draconiros);

            // Retirer le PNJ posé efface sa ligne ; remettre Draconiros efface la ligne « retiré ».
            Assert.True(Npcs.RetirerDurable(SaCarte, revenu, "MJ d'essai"));
            Assert.NotNull(Npcs.PoserDurable(SaCarte, Draconiros, SaCase, 3, "MJ d'essai", out _));
            var lignes = Npcs.LirePoses(Npcs.CheminPosesMj());
            Assert.DoesNotContain(lignes, p => p.Pnj == 784);
            Assert.DoesNotContain(lignes, p => p.Pnj == Draconiros && p.Retire);
        }

        /// <summary>
        /// Essayé en jeu le 08/11/2026 : un PNJ du jeu de base retiré, remis à sa case, puis retiré à
        /// nouveau revenait au redémarrage ; et tourné, il reprenait son orientation d'origine.
        /// </summary>
        [Fact]
        public void Un_PNJ_du_jeu_tourne_ou_remis_puis_retire_garde_son_etat_au_redemarrage()
        {
            Npcs.Initialize();
            var draconiros = Npcs.OnMap(SaCarte).First(s => s.NpcId == Draconiros && s.Cell == SaCase);
            int autre = (draconiros.Orientation + 4) % 8;

            // Tourner = retirer puis reposer à la même case (comme .pnj tourner).
            Assert.True(Npcs.RetirerDurable(SaCarte, draconiros, "MJ d'essai"));
            var tourne = Npcs.PoserDurable(SaCarte, Draconiros, SaCase, autre, "MJ d'essai", out _);
            Assert.NotNull(tourne);
            Assert.False(tourne!.PoseParMj);   // toujours le PNJ du jeu

            Npcs.Initialize();
            var apres = Assert.Single(Npcs.OnMap(SaCarte), s => s.NpcId == Draconiros && s.Cell == SaCase);
            Assert.Equal(autre, apres.Orientation);
            Assert.False(apres.PoseParMj);

            // Retiré ensuite : une ligne « retiré », et il ne revient pas.
            Assert.True(Npcs.RetirerDurable(SaCarte, apres, "MJ d'essai"));
            Assert.Contains(Npcs.LirePoses(Npcs.CheminPosesMj()), p => p.Pnj == Draconiros && p.Retire);
            Npcs.Initialize();
            Assert.DoesNotContain(Npcs.OnMap(SaCarte), s => s.NpcId == Draconiros && s.Cell == SaCase);
        }
    }

    /// <summary>Les monstres posés, une carte vidée puis repeuplée (DP-13b-01).</summary>
    [Collection("MapManager")]
    public sealed class MonstresDuStaffTests
    {
        /// <summary>Une carte qui n'existe pas : rien d'autre n'y touche.</summary>
        private const long Carte = 999_000_013;

        [Fact]
        public void Un_groupe_pose_est_du_staff_et_une_carte_videe_reste_vide()
        {
            MobSpawnManager.EnsureMonsterData();
            var monstre = MobSpawnManager.Monstres.First(m => m.Grades.Count >= 2);

            var groupe = MobSpawnManager.PoserDelStaff(Carte, 300, Enumerable.Repeat((monstre.Id, 1), 3));
            Assert.NotNull(groupe);
            Assert.True(MobSpawnManager.EsDelStaff(groupe!.MobId));
            Assert.Equal(300, groupe.CellId);
            Assert.Equal(3, groupe.Members.Count);
            Assert.All(groupe.Members, m => Assert.Equal(1, m.GradeIndex));
            Assert.Contains(MobSpawnManager.GetMobsForMap(Carte), g => g.MobId == groupe.MobId);

            var retires = MobSpawnManager.ViderDelStaff(Carte);
            Assert.Contains(retires, g => g.MobId == groupe.MobId);
            Assert.True(MobSpawnManager.VaciadoPorStaff(Carte));
            Assert.Empty(MobSpawnManager.GetMobsForMap(Carte));
            Assert.Null(MobSpawnManager.RespawnOneGroup(Carte));

            var (retires2, poses) = MobSpawnManager.RepoblarDelStaff(Carte);
            Assert.Empty(retires2);
            Assert.False(MobSpawnManager.VaciadoPorStaff(Carte));
            Assert.DoesNotContain(poses, g => MobSpawnManager.EsDelStaff(g.MobId));
        }

        [Fact]
        public void Un_monstre_inconnu_ne_pose_rien()
        {
            MobSpawnManager.EnsureMonsterData();
            Assert.Null(MobSpawnManager.PoserDelStaff(Carte + 1, 300, new[] { (-1, 0) }));
        }
    }
}

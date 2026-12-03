using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>Les entrées du lot J02 (étape D1b-121) : gardien, case, réplique, sortie, accès.</summary>
    public class EntreesDeDonjonTests
    {
        private static Dictionary<int, DungeonManager.Dungeon> Donjons()
        {
            var donjons = new Dictionary<int, DungeonManager.Dungeon>();
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.DungeonsJson));
            foreach (var e in doc.RootElement.EnumerateObject())
            {
                var d = new DungeonManager.Dungeon
                {
                    Id = int.Parse(e.Name),
                    EntranceMapId = e.Value.GetProperty("entrance").GetInt64(),
                    ExitMapId = e.Value.GetProperty("exit").GetInt64(),
                };
                foreach (var r in e.Value.GetProperty("rooms").EnumerateArray()) d.Rooms.Add(r.GetInt64());
                donjons[d.Id] = d;
            }

            return donjons;
        }

        [Theory]
        [InlineData(86, 144707846L, 2660, 304)]
        [InlineData(93, 161742848L, 3097, 233)]
        [InlineData(133, 210633732L, 6020, 289)]
        [InlineData(134, 210765572L, 6021, 245)]
        [InlineData(163, 235668239L, 7669, 344)]
        [InlineData(164, 235147011L, 7699, 386)]
        [InlineData(165, 235405571L, 7701, 157)]
        public void Le_gardien_est_pose_sur_la_carte_d_entree(int donjon, long carte, int pnj, int cellule)
        {
            var poses = DungeonEntrances.Poses(Donjons());

            Assert.Contains(poses, p => p.Carte == carte && p.Pnj == pnj && p.Case == cellule);
            Assert.Equal(pnj, DungeonEntrances.Fiches[donjon].Gardien);
        }

        [Fact]
        public void L_Expedition_162_n_a_pas_de_gardien_invente()
        {
            Assert.False(DungeonEntrances.Fiches.ContainsKey(162));
        }

        [Fact]
        public void Chaque_position_du_fichier_dit_sa_source()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.Resolve(DungeonEntrances.Fichier)));
            foreach (var d in doc.RootElement.GetProperty("donjons").EnumerateObject())
            {
                foreach (string nom in new[] { "gardien", "gardien_de_sortie" })
                {
                    if (!d.Value.TryGetProperty(nom, out var g)) continue;
                    Assert.False(string.IsNullOrWhiteSpace(g.GetProperty("source_case").GetString()), d.Name);
                    Assert.False(string.IsNullOrWhiteSpace(g.GetProperty("source_carte").GetString()), d.Name);
                }

                if (d.Value.TryGetProperty("case_arrivee", out _))
                    Assert.False(string.IsNullOrWhiteSpace(d.Value.GetProperty("source_cases").GetString()), d.Name);
                if (d.Value.TryGetProperty("combats", out _))
                    Assert.False(string.IsNullOrWhiteSpace(d.Value.GetProperty("source_combats").GetString()), d.Name);
            }
        }

        [Theory]
        [InlineData(79792L, 79789L)]   // Gros Balebz
        [InlineData(79929L, 79926L)]   // Arctalante
        [InlineData(79937L, 79934L)]   // Félindrama
        public void Les_portes_d_Osavora_ne_sont_plus_prises_pour_des_Expeditions(long clef, long reprise)
        {
            var options = DungeonDoor.Pick(new[] { reprise, clef }, new[] { 3L, 2L },
                                           new HashSet<long> { 1 }, new HashSet<long> { 2 }, new HashSet<long> { 3 });

            Assert.NotNull(options);
            Assert.Equal(clef, options!.Key);
            Assert.Equal(reprise, options.Resume);
        }

        [Theory]
        [InlineData(74000L)]
        [InlineData(74088L)]   // Lorkos
        [InlineData(74382L)]
        [InlineData(74999L)]
        public void Une_replique_d_Expedition_n_ouvre_toujours_pas_le_donjon_de_base(long clef)
        {
            Assert.Null(DungeonDoor.Pick(new[] { clef }, new[] { 2L }, new HashSet<long> { 1 }, new HashSet<long> { 2 }));
        }

        [Fact]
        public void Le_gardien_connu_est_seul_a_ouvrir_sa_porte()
        {
            Assert.True(DungeonHandler.PeutOuvrir(6020, 6020));
            Assert.False(DungeonHandler.PeutOuvrir(6020, 5966));   // le PNJ de quête de la même carte
            Assert.False(DungeonHandler.PeutOuvrir(6020, 0));      // aucune conversation
            Assert.True(DungeonHandler.PeutOuvrir(0, 5966));       // pas de gardien connu : l'ancienne règle
        }

        [Fact]
        public void On_ne_sort_que_par_le_gardien_de_la_sortie_sur_sa_carte()
        {
            const long salle = 161744896;

            Assert.NotNull(DungeonHandler.SortieDemandee(3097, salle, salle, 27271));
            Assert.Null(DungeonHandler.SortieDemandee(3097, salle, 154010883, 27271));   // il a quitté la carte
            Assert.Null(DungeonHandler.SortieDemandee(3097, salle, salle, 27270));       // une autre réplique
            Assert.Null(DungeonHandler.SortieDemandee(3115, salle, salle, 27271));       // un autre PNJ
            Assert.Null(DungeonHandler.SortieDemandee(3097, 161742848, 161742848, 27271));
        }

        [Fact]
        public void Le_staff_qui_a_retire_un_gardien_a_le_dernier_mot()
        {
            var pose = new DungeonEntrances.Pose(161742848, 3097, 233, 3);
            var retire = new Npcs.PoseMj(161742848, 3097, 233, 3, true, "staff", "2026-11-22");

            Assert.True(DungeonEntrances.APoser(pose, Array.Empty<int>(), Array.Empty<Npcs.PoseMj>()));
            Assert.False(DungeonEntrances.APoser(pose, new[] { 3097 }, Array.Empty<Npcs.PoseMj>()));
            Assert.False(DungeonEntrances.APoser(pose, Array.Empty<int>(), new[] { retire }));
        }

        [Theory]
        [InlineData(133, 211551232L, 210633732L)]
        [InlineData(134, 211813376L, 210765572L)]
        public void Orukam_et_Imagiro_n_ont_qu_un_combat_et_ressortent_devant_le_gardien(int id, long combat, long entree)
        {
            var donjon = Donjons()[id];

            Assert.True(DungeonEntrances.Appliquer(donjon));
            Assert.Equal(new[] { combat }, donjon.Rooms);
            Assert.Equal(entree, donjon.ExitMapId);
        }

        [Theory]
        [InlineData(86, 395, 318)]
        [InlineData(93, 491, 246)]
        [InlineData(163, 505, 357)]
        [InlineData(164, 353, 400)]
        [InlineData(165, 330, 172)]
        public void La_porte_pose_sur_les_cases_du_client(int id, int dedans, int devant)
        {
            var donjon = Donjons()[id];

            Assert.Equal(dedans, DungeonEntrances.CaseSur(donjon, donjon.FirstRoom));
            Assert.Equal(devant, DungeonEntrances.CaseSur(donjon, donjon.EntranceMapId));
        }

        [Theory]
        [InlineData(93, 491)]
        [InlineData(163, 505)]
        public void La_case_d_arrivee_au_bord_est_dans_la_liste_complete_des_cases_de_marche(int id, int dedans)
        {
            if (!File.Exists(Paths.Resolve("map_marche_cells.json"))) return;

            using var doc = JsonDocument.Parse(File.ReadAllText(Paths.Resolve("map_marche_cells.json")));
            long salle = Donjons()[id].FirstRoom;
            var marche = Astresang.Server.MapManager.DecodificarCasillas(doc.RootElement.GetProperty(salle.ToString()).GetString()!);

            // Absente de la liste rognée (GetNearestWalkableCell la déplaçait), présente dans la liste complète.
            Assert.Contains(dedans, marche);
        }

        [Fact]
        public void Un_donjon_sans_case_connue_garde_le_milieu_de_la_carte()
        {
            var donjon = Donjons()[1];

            Assert.Equal(0, DungeonEntrances.CaseSur(donjon, donjon.FirstRoom));
        }

        [Fact]
        public void La_tour_des_Kabombz_mene_au_poste_de_controle_et_en_redescend()
        {
            var passages = Astresang.World.Content.TeleportContent
                .Load(Paths.ContentFile(Astresang.World.Content.TeleportContent.AuthoredFile))
                .Rows.Select(r => r.Value.Value).ToList();

            foreach (var (de, element, vers) in new[]
            {
                (234620929L, 539031L, 235667968L), (235668227L, 539225L, 235668233L),
                (235668233L, 539016L, 235668236L), (235668236L, 539017L, 235668239L),
                (235668239L, 539018L, 235668233L), (235668233L, 539227L, 235668227L),
            })
            {
                Assert.Contains(passages,
                                p => p.SourceMapId == de && p.ElementId == element && p.DestinationMapId == vers);
            }
        }
    }
}

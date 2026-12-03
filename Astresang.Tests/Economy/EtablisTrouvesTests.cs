using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Economy
{
    [CollectionDefinition("Etablis de quete", DisableParallelization = true)]
    public class EtablisDeQueteCollection { }

    /// <summary>
    /// Étape D1b-69 : les établis de quête trouvés dans les données du client (objectif de quête
    /// qui donne la carte, seul élément inexpliqué de la carte), posés par la section « etablis »
    /// de datos/etablis_quete.json.
    /// </summary>
    [Collection("Etablis de quete")]
    public class EtablisTrouvesTests
    {
        [Fact]
        public void La_section_etablis_du_catalogue_pose_un_etabli_par_element()
        {
            Workshops.ResetPlaced();
            string fichier = Path.Combine(Path.GetTempPath(), $"etablis-{System.Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(fichier, @"{ ""etablis"": { ""214435844:521470"": { ""tipo"": -1, ""habilidades"": [332, 337] },
                                                              ""sans-carte"": { ""habilidades"": [1] } },
                                               ""competences"": { ""421"": { ""raison"": ""introuvable"" } } }");
                Workshops.LoadUnplaced(fichier);
                Assert.Equal(1, Workshops.PlacedCount);
                Assert.True(Workshops.TryGetPlaced(214435844L, 521470, out var etabli));
                Assert.Equal(new[] { 332, 337 }, etabli.Skills);
                Assert.Equal(-1, etabli.Type);
                Assert.Contains(421, Workshops.Unplaced.Keys);
                var (connues, inconnues) = Workshops.SkillsWithoutStation(new[] { 332, 337, 421 });
                Assert.Equal(new[] { 421 }, connues);
                Assert.Empty(inconnues);
            }
            finally
            {
                Workshops.ResetPlaced();
                File.Delete(fichier);
            }
        }

        [Fact]
        public void Les_etablis_trouves_sont_cliquables_dans_le_jeu()
        {
            string catalogue = Paths.Resolve(Workshops.UnplacedFile);
            if (!File.Exists(catalogue) || !File.Exists(Paths.WorkshopsJson) || !File.Exists(Paths.InteractiveElementsJson)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(catalogue));
            var poses = new List<(long Map, int Element, int[] Skills)>();
            foreach (var e in doc.RootElement.GetProperty("etablis").EnumerateObject())
            {
                var parts = e.Name.Split(':');
                poses.Add((long.Parse(parts[0]), int.Parse(parts[1]),
                           e.Value.GetProperty("habilidades").EnumerateArray().Select(x => x.GetInt32()).ToArray()));
            }
            Assert.Equal(60, poses.Count);    // D1b-69 : 16 (14 compétences, 19 recettes) ; D1b-42 : +16 (21 compétences, 22 recettes) ; D1b-103 : +7 (12 compétences, 299 recettes) ; D1b-235 lot 16 : +21 (9 compétences, 12 recettes, supposés)

            try
            {
                Interactives.Initialize();
                Workshops.Initialize();
                TeleportManager.Initialize();
                InteractiveRegistry.Initialize();
                foreach (var (map, element, skills) in poses)
                {
                    // L'élément existe dans les cartes du client et rien d'autre ne l'a déjà pris.
                    Assert.Contains(Interactives.ElementsOf(map), x => x.Id == element);
                    var declare = InteractiveRegistry.OnMap(map).SingleOrDefault(x => x.Element.Id == element);
                    Assert.NotNull(declare);
                    foreach (int skill in skills)
                        Assert.Contains(declare!.Actions, a => a.Kind == InteractiveActionKind.Workshop && a.SkillId == skill);
                }
                // Plus aucune des compétences posées n'est dans la liste des introuvables.
                var offertes = Workshops.OfferedSkills();
                Assert.DoesNotContain(Workshops.Unplaced.Keys, s => offertes.Contains(s));
                Assert.Equal(15, Workshops.Unplaced.Count);   // D1b-103 : 7 établis posés, cautions non fabricables ; D1b-235 lot 16 : 9 compétences posées
            }
            finally { Workshops.Initialize(); }
        }

        /// <summary>
        /// D1b-235 lot 16 : la brasserie de la quête 2200 (compétence 390, supposée) est posée sur les deux éléments que
        /// les objectifs 16983 et 16991 font aussi cliquer : le jss garde l'atelier au lieu de le redéclarer en « Utiliser ».
        /// </summary>
        [Fact]
        public void Un_atelier_de_quete_garde_sa_competence_sur_un_element_que_la_quete_fait_cliquer()
        {
            if (!File.Exists(Paths.Resolve(Workshops.UnplacedFile)) || !File.Exists(Paths.InteractiveElementsJson)) return;
            try
            {
                Interactives.Initialize();
                Workshops.Initialize();
                TeleportManager.Initialize();
                InteractiveRegistry.Initialize();
                Assert.True(Astresang.Server.Network.ConnectionProtocol.AtelierDeclare(211295234, 520706));
                Assert.True(Astresang.Server.Network.ConnectionProtocol.AtelierDeclare(211295234, 520707));
                Assert.False(Astresang.Server.Network.ConnectionProtocol.AtelierDeclare(234619137, 539058));   // piège de 2525, pas d'atelier
            }
            finally { Workshops.Initialize(); }
        }

        /// <summary>
        /// Étape D1b-42 : les dix ateliers des quêtes d'artisan de la Bourgade de Frigost sont les éléments
        /// 480501 à 480510, un par bâtiment, avec le type du client au nom de l'atelier (209 à 218), à la
        /// position que les guides donnent au donneur de chaque quête.
        /// </summary>
        [Fact]
        public void Les_dix_ateliers_de_la_Bourgade_sont_poses_avec_leur_type()
        {
            if (!File.Exists(Paths.Resolve(Workshops.UnplacedFile))) return;
            try
            {
                Workshops.Initialize();
                var attendus = new (long Map, int Element, int Type, int[] Skills)[]
                {
                    (54531093L, 480501, 209, new[] { 217 }),
                    (54531101L, 480502, 210, new[] { 218 }),
                    (54531091L, 480503, 211, new[] { 219 }),
                    (54531097L, 480504, 212, new[] { 220 }),
                    (54531105L, 480505, 213, new[] { 221 }),
                    (54531087L, 480506, 214, new[] { 222, 224, 225, 226, 227 }),
                    (54532111L, 480507, 215, new[] { 223 }),
                    (54531103L, 480508, 216, new[] { 228 }),
                    (54531095L, 480509, 217, new[] { 229, 230, 231 }),
                    (54531099L, 480510, 218, new[] { 232 }),
                };
                foreach (var (map, element, type, skills) in attendus)
                {
                    Assert.True(Workshops.TryGetPlaced(map, element, out var etabli), $"{map}:{element}");
                    Assert.Equal(type, etabli.Type);
                    Assert.Equal(skills, etabli.Skills);
                }
                Assert.True(Workshops.TryGetPlaced(88088322L, 517686, out var fortune));   // 5e atelier de fortune
                Assert.Equal(new[] { 378 }, fortune.Skills);
            }
            finally { Workshops.Initialize(); }
        }
    }
}

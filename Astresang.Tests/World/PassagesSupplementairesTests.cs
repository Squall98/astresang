using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.World.Maps;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Étape D1b-256 (cartes sans entrée) : les passages de plus du graphe du client (liste <c>supplements</c>) :
    /// condition jugée et toute lue, une carte par compétence, sens unique seulement sur réglage, rien d'écrasé.
    /// </summary>
    [Collection("MapManager")]
    public sealed class PassagesSupplementairesTests
    {
        private sealed class Faits : IQuestFacts
        {
            public HashSet<int> Finies { get; init; } = new();
            public int Level { get; init; } = 100;
            public long MapId => 0;
            public bool Finished(int questId) => Finies.Contains(questId);
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
        }

        [Fact]
        public void Une_condition_de_quete_remplie_et_toute_lue_ouvre_le_passage()
        {
            Assert.True(TeleportManager.ConditionRemplie("Qf=1440", new Faits { Finies = { 1440 } }));
            Assert.False(TeleportManager.ConditionRemplie("Qf=1440", new Faits()));
            Assert.True(TeleportManager.ConditionRemplie("PL>50&Qf=7", new Faits { Finies = { 7 } }));
            Assert.False(TeleportManager.ConditionRemplie("PL>150&Qf=7", new Faits { Finies = { 7 } }));
        }

        [Fact]
        public void Une_lettre_que_le_serveur_ne_lit_pas_garde_le_passage_ferme()
        {
            // SC/Sc (arènes de Goultard), MI, HP : le moteur les laisserait passer ; un passage, non.
            Assert.False(TeleportManager.ConditionRemplie("(SC=3&Sc=628)", new Faits()));
            Assert.False(TeleportManager.ConditionRemplie("Qf=1440|SC=3", new Faits()));
            Assert.False(TeleportManager.ConditionRemplie("Qf=1440&", new Faits { Finies = { 1440 } }));
        }

        private const string Catalogue = @"{ ""supplements"": [
  {""sourceMapId"":1,""elementId"":10,""sourceCellId"":100,""gfxId"":5,""interactiveType"":-1,""skillId"":450,""destinationMapId"":2,""destinationCellId"":200,""criterion"":"""",""byCell"":false,""assumedLanding"":false,""bySkill"":true,""oneWay"":false},
  {""sourceMapId"":1,""elementId"":10,""sourceCellId"":100,""gfxId"":5,""interactiveType"":-1,""skillId"":451,""destinationMapId"":3,""destinationCellId"":201,""criterion"":"""",""byCell"":false,""assumedLanding"":false,""bySkill"":true,""oneWay"":false},
  {""sourceMapId"":1,""elementId"":-1,""sourceCellId"":300,""gfxId"":0,""interactiveType"":0,""skillId"":0,""destinationMapId"":4,""destinationCellId"":280,""criterion"":""Qf=9"",""byCell"":true,""assumedLanding"":true,""bySkill"":false,""oneWay"":false},
  {""sourceMapId"":1,""elementId"":11,""sourceCellId"":301,""gfxId"":5,""interactiveType"":-1,""skillId"":184,""destinationMapId"":5,""destinationCellId"":202,""criterion"":"""",""byCell"":false,""assumedLanding"":false,""bySkill"":false,""oneWay"":true}
] }";

        [Fact]
        public void Le_catalogue_se_lit_et_le_sens_unique_attend_son_reglage()
        {
            using var doc = JsonDocument.Parse(Catalogue);
            var sans = TeleportManager.LireLesSupplements(doc.RootElement, sensUnique: false);
            Assert.Equal(3, sans.Count);
            Assert.DoesNotContain(sans, r => r.DestinationMapId == 5);
            var au_sol = sans.Single(r => r.DestinationMapId == 4);
            Assert.Equal(-1, au_sol.ElementId);
            Assert.Equal("Qf=9", au_sol.Criterion);
            Assert.Equal("arrivee-supposee", au_sol.Confidence);
            Assert.Equal(4, TeleportManager.LireLesSupplements(doc.RootElement, sensUnique: true).Count);
        }

        [Fact]
        public void Un_element_garde_une_carte_par_competence_et_rien_n_est_ecrase()
        {
            using var doc = JsonDocument.Parse(Catalogue);
            var lignes = TeleportManager.LireLesSupplements(doc.RootElement, sensUnique: true);
            var deja = new InteractiveTeleport { SourceMapId = 1, ElementId = 11, SourceCellId = 301, DestinationMapId = 99 };
            var byElement = new Dictionary<(long, int), InteractiveTeleport> { [(1, 11)] = deja };
            var byCell = new Dictionary<(long, int), InteractiveTeleport> { [(1, 301)] = deja };
            var byMap = new Dictionary<long, List<InteractiveTeleport>>();
            var parCompetence = new Dictionary<(long, int, int), InteractiveTeleport>();
            var poses = lignes.Count(r => TeleportManager.Poser(r, byElement, byMap, byCell, parCompetence));

            Assert.Equal(3, poses);                                   // l'élément 11 garde sa porte
            Assert.Same(deja, byElement[(1, 11)]);
            Assert.Equal(3, parCompetence[(1, 10, 451)].DestinationMapId);
            Assert.Equal(2, parCompetence[(1, 10, 450)].DestinationMapId);
            Assert.False(byElement.ContainsKey((1, 10)));             // pas d'index par élément ni par case : le clic choisit
            Assert.Equal(4, byCell[(1, 300)].DestinationMapId);
        }

        [Fact]
        public void Les_passages_par_competence_du_vrai_catalogue_se_resolvent_et_se_declarent()
        {
            string fichier = Paths.Resolve(TeleportManager.ClientGraphFile);
            if (!File.Exists(fichier)) return;
            MapManager.Initialize();
            Interactives.Initialize();
            Merkasako.Initialize();
            Zaapis.Initialize();
            Bins.Initialize();
            Houses.Initialize();
            Workshops.Initialize();
            Resources.Initialize();
            TeleportManager.Initialize();
            var parCompetence = TeleportManager.ParCompetence.ToList();
            using (var doc = JsonDocument.Parse(File.ReadAllText(fichier)))
            {
                bool attendu = TeleportManager.LireLesSupplements(doc.RootElement, sensUnique: false).Any(x => x.ParCompetence);
                if (!attendu) return;   // catalogue sans passage par compétence
            }
            Assert.NotEmpty(parCompetence);

            var r = parCompetence[0];
            Assert.True(TeleportManager.TryGet(r.SourceMapId, r.ElementId, r.SkillId, out var trouve));
            Assert.Same(r, trouve);
            InteractiveRegistry.Initialize();
            var inter = InteractiveRegistry.OnMap(r.SourceMapId).Single(e => e.Element.Id == r.ElementId);
            Assert.Contains(inter.Actions, a => a.SkillId == r.SkillId && a.Kind == InteractiveActionKind.Teleport);
            RegressionGuardTests.AssertInteractiveRegistry();
        }
    }
}

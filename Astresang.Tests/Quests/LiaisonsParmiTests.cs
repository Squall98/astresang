using System.Collections.Generic;
using System.IO;
using Astresang.Launcher;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 : les liaisons « un parmi N » (plusieurs PNJ, éléments ou monstres, un seul suffit) et « N différents »
    /// (N cibles distinctes d'une liste, comptées par personnage dans la ligne de sa quête).
    /// </summary>
    public class LiaisonsParmiTests
    {
        private static QuestBindingBook Lire(string json, List<string>? plaintes = null)
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"liaisons-parmi-{System.Guid.NewGuid():N}.json");
            File.WriteAllText(fichier, json);
            try { return QuestBindingContent.Load(fichier, m => plaintes?.Add(m)); }
            finally { File.Delete(fichier); }
        }

        [Fact]
        public void Un_parmi_N_se_lit_pour_les_pnj_et_les_monstres()
        {
            var livre = Lire(@"{""bindings"": [
                {""objective"": 1, ""quest"": 10, ""kind"": ""talk"", ""npcs"": [{""npc"": 100, ""map"": 5}, {""npc"": 101, ""map"": 0}]},
                {""objective"": 2, ""quest"": 10, ""kind"": ""beat"", ""monsters"": [200, 201, 200], ""map"": 7},
                {""objective"": 3, ""quest"": 10, ""kind"": ""talk"", ""npc"": 102, ""map"": 9}
            ]}");

            var parler = livre.Of(1)!;
            Assert.Equal(new[] { (100, 5L), (101, 0L) }, parler.Npcs);
            Assert.Equal(100, parler.NpcId);
            Assert.True(parler.WantsNpc(100, 5));
            Assert.False(parler.WantsNpc(100, 6));      // sur sa carte seulement
            Assert.True(parler.WantsNpc(101, 123));     // carte 0 : partout
            Assert.False(parler.WantsNpc(999, 5));
            Assert.Equal(1, parler.Needed);

            var vaincre = livre.Of(2)!;
            Assert.Equal(new[] { 200, 201 }, vaincre.Monsters);   // le doublon ne compte qu'une fois
            Assert.Equal(new[] { 201 }, vaincre.BeatenAmong(new HashSet<int> { 201, 300 }, 7));
            Assert.Empty(vaincre.BeatenAmong(new HashSet<int> { 201 }, 8));   // pas sur la carte de la liaison

            // L'ancienne forme reste une liste d'un seul PNJ.
            Assert.Equal(new[] { (102, 9L) }, livre.Of(3)!.Npcs);
        }

        [Fact]
        public void Une_liaison_faite_dans_le_code_garde_son_pnj_et_son_monstre()
        {
            var parler = new QuestBinding { ObjectiveId = 1, Kind = QuestBindingKind.Talk, NpcId = 4, MapId = 8 };
            Assert.Equal(new[] { (4, 8L) }, parler.Npcs);
            var vaincre = new QuestBinding { ObjectiveId = 2, Kind = QuestBindingKind.Beat, MonsterId = 3 };
            Assert.Equal(new[] { 3 }, vaincre.Monsters);
        }

        [Fact]
        public void N_differents_se_lit_et_un_N_impossible_est_refuse()
        {
            var plaintes = new List<string>();
            var livre = Lire(@"{""bindings"": [
                {""objective"": 1, ""quest"": 10, ""kind"": ""click"", ""distinct"": 3,
                 ""elements"": [{""map"": 5, ""element"": 11}, {""map"": 5, ""element"": 12}, {""map"": 6, ""element"": 13}]},
                {""objective"": 2, ""quest"": 10, ""kind"": ""click"", ""distinct"": 3,
                 ""elements"": [{""map"": 5, ""element"": 21}, {""map"": 5, ""element"": 22}]},
                {""objective"": 3, ""quest"": 10, ""kind"": ""enter"", ""map"": 5, ""distinct"": 2}
            ]}", plaintes);

            Assert.Equal(3, livre.Of(1)!.Needed);
            Assert.Null(livre.Of(2));   // 3 différents parmi 2 : ne se fermerait jamais
            Assert.Null(livre.Of(3));   // « N différents » n'a pas de sens pour une arrivée
            Assert.Equal(2, plaintes.Count);
        }

        [Fact]
        public void La_colonne_garde_les_cibles_deja_comptees()
        {
            var run = new QuestRun(1, 2);
            run.Done.Add(4);
            run.Seen[9] = new HashSet<int> { 5, 6 };
            Assert.Equal("4||9:5.6", QuestLog.Pack(run));

            run.Counted[7] = 3;
            string packed = QuestLog.Pack(run);
            Assert.Equal("4|7:3|9:5.6", packed);

            var back = new QuestRun(1, 2);
            QuestLog.Unpack(packed, back);
            Assert.Equal(new[] { 4 }, back.Done);
            Assert.Equal(3, back.Counted[7]);
            Assert.True(back.Seen[9].SetEquals(new[] { 5, 6 }));

            var abime = new QuestRun(1, 2);
            QuestLog.Unpack("4||x:1,9:a.5..0,8:", abime);
            Assert.True(abime.Seen[9].SetEquals(new[] { 5 }));
            Assert.Single(abime.Seen);
        }

        private static (QuestLog Log, QuestStep Step)? EtapeAUnObjectif()
        {
            if (!File.Exists(Paths.QuestsJson)) return null;
            var book = new QuestCatalogue();
            foreach (var quest in book.All())
                foreach (var step in quest.Steps)
                    if (step.Objectives.Count == 1 && step.Objectives[0].Needed <= 1)
                        return (new QuestLog(book, () => 200, () => 0), step);
            return null;
        }

        [Fact]
        public void N_differents_ne_se_ferme_qu_a_la_N_ieme_cible_nouvelle()
        {
            var trouve = EtapeAUnObjectif();
            if (trouve == null) return;
            var (log, step) = trouve.Value;
            int objectif = step.Objectives[0].Id;
            var run = log.Restore(step.QuestId, step.Id, "", finished: false);

            var premier = log.Tick(step.QuestId, objectif, cible: 11, distinctes: 3);
            Assert.True(premier.ObjectiveTicked);
            Assert.False(premier.StepFinished);
            Assert.False(run.Done.Contains(objectif));

            Assert.True(log.Tick(step.QuestId, objectif, cible: 11, distinctes: 3).Nothing);   // la même ne compte pas deux fois
            Assert.Single(run.Seen[objectif]);

            Assert.False(log.Tick(step.QuestId, objectif, cible: 12, distinctes: 3).StepFinished);
            Assert.Equal("|" + "|" + objectif + ":11.12", QuestLog.Pack(run));

            var dernier = log.Tick(step.QuestId, objectif, cible: 13, distinctes: 3);
            Assert.True(dernier.StepFinished);
            Assert.Empty(run.Seen);
        }

        [Fact]
        public void Une_ecriture_refusee_ne_compte_pas_la_cible()
        {
            var trouve = EtapeAUnObjectif();
            if (trouve == null) return;
            var (log, step) = trouve.Value;
            int objectif = step.Objectives[0].Id;
            var run = log.Restore(step.QuestId, step.Id, "", finished: false);

            Assert.True(log.Tick(step.QuestId, objectif, enregistrer: (_, _) => false, cible: 11, distinctes: 2).Nothing);
            Assert.Empty(run.Seen);

            Assert.False(log.Tick(step.QuestId, objectif, enregistrer: (_, apres) => apres.Seen.ContainsKey(objectif),
                cible: 11, distinctes: 2).Nothing);
            Assert.True(run.Seen[objectif].SetEquals(new[] { 11 }));
        }

        [Fact]
        public void La_derniere_cible_est_celle_qui_porte_les_objets()
        {
            var liaison = new QuestBinding { ObjectiveId = 9, QuestId = 1, Kind = QuestBindingKind.Click, Distinct = 2,
                Elements = new[] { (5L, 11), (5L, 12) } };
            var run = new QuestRun(1, 2);
            Assert.False(Server.Managers.Quests.DerniereCible(run, liaison));
            run.Seen[9] = new HashSet<int> { 11 };
            Assert.True(Server.Managers.Quests.DerniereCible(run, liaison));
        }
    }
}

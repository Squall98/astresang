using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-150 : une quête se donne sur sa phrase (le dialogId de sa première étape) chez son
    /// donneur, prise parmi toutes les phrases que le client donne au PNJ (dialogMessages), et plus
    /// seulement s'il se trouve que c'est l'ouverture du modèle.
    /// </summary>
    public class PhrasesDesDonneursTests
    {
        private readonly ITestOutputHelper _sortie;

        public PhrasesDesDonneursTests(ITestOutputHelper sortie) => _sortie = sortie;

        /// <summary>Mesuré le 23/11/2026 avant la correction : quêtes données par un arbre écrit ou par l'ouverture du modèle.</summary>
        private const int DonneesAvant = 95;

        private static string BaseDuMonde => Path.Combine(Paths.Root, "bases", "world.db");

        private static Dictionary<int, Npcs.Template> Modeles()
        {
            var modeles = new Dictionary<int, Npcs.Template>();
            var connexion = new SqliteConnectionStringBuilder { DataSource = BaseDuMonde, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, Data FROM NpcTemplates;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int id = r.GetInt32(0);
                modeles[id] = Npcs.DepuisDonnees(id, r.IsDBNull(1) ? "" : r.GetString(1));
            }
            return modeles;
        }

        private static Dictionary<int, NpcDialogue> Arbres()
        {
            var arbres = new Dictionary<int, NpcDialogue>();
            foreach (var row in NpcDialogueContent.Load(Paths.ContentFile(NpcDialogueContent.AuthoredFile)).Rows)
            {
                var arbre = row.Value.Value;
                if (arbre.MapId == 0 || !arbres.ContainsKey(arbre.NpcId)) arbres[arbre.NpcId] = arbre;
            }
            return arbres;
        }

        private static bool ArbreLaDonne(NpcDialogue? arbre, int quete)
            => arbre != null && arbre.Lines.Any(l => l.Choices.Any(c => c.StartsQuest == quete));

        private static Quest Quete(int id, long phrase)
            => new Quest { Id = id, Steps = new[] { new QuestStep { Id = 1, QuestId = id, DialogId = phrase } } };

        private static NpcDialogue Arbre(long phrase, int donne = 0)
            => new NpcDialogue
            {
                NpcId = 7,
                Lines = new[]
                {
                    new DialogueLine { Message = phrase, Choices = new[] { new DialogueChoice { Reply = 1, StartsQuest = donne } } },
                },
            };

        [Fact]
        public void Le_modele_lit_toutes_les_phrases_du_PNJ()
        {
            var modele = Npcs.DepuisDonnees(7,
                "{\"dialogData\":{\"Array\":[{\"id\":1,\"messageId\":10}]}," +
                "\"dialogMessages\":{\"Array\":[{\"values\":{\"Array\":[10,500]}},{\"values\":{\"Array\":[20,501]}}]}}");
            Assert.Equal(10, modele.DialogMessageId);
            Assert.Equal(new long[] { 10, 20 }, modele.DialogMessages);
            Assert.True(modele.Says(20));
            Assert.False(modele.Says(30));
        }

        [Fact]
        public void La_phrase_de_la_quete_suffit_si_le_PNJ_l_a()
        {
            var modele = Npcs.DepuisDonnees(7,
                "{\"dialogData\":{\"Array\":[{\"id\":1,\"messageId\":10}]}," +
                "\"dialogMessages\":{\"Array\":[{\"values\":{\"Array\":[10,500]}},{\"values\":{\"Array\":[20,501]}}]}}");

            Assert.Equal(20, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 20), modele, null));
            Assert.Equal(10, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 10), modele, null));
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 30), modele, null));
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 0), modele, null));
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 20), null, null));
        }

        [Fact]
        public void Un_arbre_ecrit_garde_la_main_sur_ce_qu_il_ecrit()
        {
            var modele = Npcs.DepuisDonnees(7,
                "{\"dialogMessages\":{\"Array\":[{\"values\":{\"Array\":[10,500]}},{\"values\":{\"Array\":[20,501]}}]}}");

            // L'arbre écrit la phrase de la quête : ses réponses décident, rien n'est ajouté.
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 20), modele, Arbre(20)));
            // L'arbre donne déjà la quête par une réponse.
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 20), modele, Arbre(10, donne: 5)));
            // L'arbre ne connaît ni la phrase ni la quête : la phrase du PNJ la donne.
            Assert.Equal(20, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 20), modele, Arbre(10)));
        }

        /// <summary>Le compte de toute la famille : quêtes qu'un dialogue de leur donneur peut donner.</summary>
        [Fact]
        public void Les_quetes_donnees_par_un_dialogue_de_leur_donneur()
        {
            if (!File.Exists(BaseDuMonde) || !File.Exists(Paths.QuestsJson))
            {
                _sortie.WriteLine($"Données absentes ({BaseDuMonde}) : compte non fait.");
                return;
            }

            var cat = new QuestCatalogue();
            Assert.True(cat.Ready);
            var modeles = Modeles();
            var arbres = Arbres();

            int parArbre = 0, parPhrase = 0, avant = 0;
            foreach (var q in cat.All())
            {
                bool arbre = false, phrase = false, ouverture = false;
                foreach (var g in q.Givers)
                {
                    arbres.TryGetValue(g.NpcId, out var ecrit);
                    modeles.TryGetValue(g.NpcId, out var modele);
                    if (ArbreLaDonne(ecrit, q.Id)) arbre = true;
                    else if (Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q, modele, ecrit) != 0) phrase = true;
                    long declaree = q.Steps.Count > 0 ? q.Steps[0].DialogId : 0;
                    if (ecrit == null && modele != null && declaree > 0 && modele.DialogMessageId == declaree) ouverture = true;
                }
                if (arbre) parArbre++;
                else if (phrase) parPhrase++;
                if (arbre || ouverture) avant++;
            }

            _sortie.WriteLine($"Données par un dialogue : avant {avant}, maintenant {parArbre + parPhrase} (arbre écrit {parArbre}, phrase du donneur {parPhrase}) sur {cat.All().Count()}.");

            // Sans filtre « posé sur sa carte » (le monde n'est pas chargé ici) : un peu plus que
            // les 654 mesurées sur les PNJ posés.
            // D1b-235 : « avant » compte aussi les arbres écrits depuis (75 donneurs) ; la borne de 23/11 ne vaut plus.
            // Ce qui compte : les quêtes données par un dialogue ne baissent pas (1 126 mesurées le 29/11).
            _sortie.WriteLine($"(avant le 23/11 : {DonneesAvant})");
            Assert.True(parArbre + parPhrase >= 1100, $"arbre {parArbre} + phrase {parPhrase}");
        }
    }
}

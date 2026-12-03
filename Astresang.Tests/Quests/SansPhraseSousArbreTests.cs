using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Content;
using Xunit;
using QuetesServeur = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235 (lot 5, 30/11) : une quête dont l'étape 0 n'a aucune phrase s'offre aussi chez un donneur à arbre
    /// écrit, si l'arbre ne la donne pas (réglage <see cref="QuetesServeur.ReglageSansPhraseSousArbre"/>). Cas du PNJ 5583 :
    /// son arbre donne 2184 et 2185, et 2181-2183, 2186, 2188-2191 ne s'offraient jamais (KO 2188 du lot 4).
    /// </summary>
    public class SansPhraseSousArbreTests
    {
        private static NpcDialogue Arbre(int donne)
            => new NpcDialogue
            {
                NpcId = 7,
                Lines = new[]
                {
                    new DialogueLine { Message = 10, Choices = new[] { new DialogueChoice { Reply = 1, Next = 11 } } },
                    new DialogueLine { Message = 11, Choices = new[] { new DialogueChoice { Reply = 2, StartsQuest = donne } } },
                },
            };

        [Fact]
        public void Un_arbre_qui_donne_la_quete_garde_la_main()
        {
            Assert.True(QuetesServeur.ArbreLaDonne(Arbre(2184), 2184));
            Assert.False(QuetesServeur.ArbreLaDonne(Arbre(2184), 2188));
            Assert.False(QuetesServeur.ArbreLaDonne(Arbre(0), 2188));
        }

        [Fact]
        public void Le_reglage_est_declare_et_allume_au_depart()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal("true", s.Valeur(QuetesServeur.ReglageSansPhraseSousArbre));
        }

        [Fact]
        public void L_arbre_du_PNJ_5583_ne_donne_ni_2188_ni_les_autres_quetes_sans_phrase()
        {
            var arbres = NpcDialogueContent.Load(Paths.ContentFile(NpcDialogueContent.AuthoredFile)).Rows
                .Select(r => r.Value.Value).Where(a => a.NpcId == 5583).ToList();
            Assert.NotEmpty(arbres);
            foreach (int q in new[] { 2181, 2182, 2183, 2186, 2188, 2189, 2190, 2191 })
                Assert.DoesNotContain(arbres, a => QuetesServeur.ArbreLaDonne(a, q));
            Assert.Contains(arbres, a => QuetesServeur.ArbreLaDonne(a, 2184));
        }
    }
}

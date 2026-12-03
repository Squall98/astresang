using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// D1b-236 : salles annexes des donjons (relevé des cartes D1b-256) : les 4 salles thématiques du Kolosso
    /// (portes de la Première salle) et les 4 salles royales du Clos des Blops (dialogue de Bibiblop).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SallesAnnexesTests
    {
        private static readonly long[] Kolosso = { 61998082, 61998084, 61998338, 61998340 };
        private static readonly long[] BlopsRoyaux = { 166985730, 166986754, 166987778, 166988802 };

        [Fact]
        public void Les_huit_salles_de_combat_sont_declarees_et_les_royales_menent_a_la_sortie_du_Clos()
        {
            var salles = SallesAnnexes.Toutes;
            foreach (long c in Kolosso.Concat(BlopsRoyaux)) Assert.True(salles.ContainsKey(c), $"salle {c}");
            foreach (long c in BlopsRoyaux) Assert.Equal(166989826L, SallesAnnexes.ApresVictoire(c));
            foreach (long c in Kolosso) Assert.Equal(0L, SallesAnnexes.ApresVictoire(c));
            if (!DungeonManager.IsLoaded) DungeonManager.Initialize();
            Assert.Equal(166989826L, DungeonHandler.AfterAWinIn(166988802));
        }

        [Fact]
        public void Les_salles_de_combat_annexes_ont_leurs_monstres()
        {
            MobSpawnManager.InitializeAndSpawnAll();
            foreach (long c in Kolosso.Concat(BlopsRoyaux))
                Assert.True(MobSpawnManager.GetMobsForMap(c).Count > 0, $"aucun groupe en {c}");
        }

        [Fact]
        public void Bibiblop_en_Cinquieme_salle_mene_aux_quatre_salles_royales()
        {
            var store = NpcDialogueContent.Load(Paths.ContentFile(NpcDialogueContent.AuthoredFile));
            var arbre = NpcDialogueContent.For(store, 1034, 166990848);
            Assert.NotNull(arbre);
            var vers = arbre!.Lines.SelectMany(l => l.Choices).Where(c => c.TeleportsTo != 0).Select(c => c.TeleportsTo).OrderBy(x => x);
            Assert.Equal(BlopsRoyaux.OrderBy(x => x), vers);
            var sortie = NpcDialogueContent.For(store, 1034, 166989826);
            Assert.Equal(166985728L, sortie!.Line(18307)!.Choice(4540)!.TeleportsTo);
        }
    }
}

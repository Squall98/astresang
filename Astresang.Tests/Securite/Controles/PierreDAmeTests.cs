using System;
using Astresang.Server.Managers;
using Astresang.Server.Securite.Controles;
using Xunit;

namespace Astresang.Tests.Securite.Controles
{
    /// <summary>
    /// La pierre d'âme (type 83) et le filet de capture (type 99) vont en position 31, comme dans le client 3.6
    /// (super-type 70), et y sont « portés » : la capture d'âme en fin de combat la trouve (étape D1b-233,
    /// rejeu de D1b-120 : la fiche la posait à l'arme et le serveur, à juste titre, refusait).
    /// </summary>
    public class PierreDAmeTests
    {
        [Fact]
        public void La_pierre_d_ame_se_pose_en_31()
            => Assert.True(ControleEquipement.Poser(31, 83, 9686, Array.Empty<(int, int)>(), enCombat: false).Accepte);

        [Fact]
        public void Le_filet_de_capture_se_pose_aussi_en_31()
            => Assert.True(ControleEquipement.Poser(31, 99, 1, Array.Empty<(int, int)>(), enCombat: false).Accepte);

        [Fact]
        public void Une_arme_ne_va_pas_en_31()
            => Assert.False(ControleEquipement.Poser(31, 2, 1, Array.Empty<(int, int)>(), enCombat: false).Accepte);

        [Fact]
        public void La_pierre_d_ame_ne_va_pas_a_l_arme()
            => Assert.False(ControleEquipement.Poser(1, 83, 9686, Array.Empty<(int, int)>(), enCombat: false).Accepte);

        [Fact]
        public void La_place_31_compte_comme_portee()
        {
            Assert.True(Equipment.IsWorn(Equipment.SoulStoneSlot));
            Assert.True(Equipment.IsWorn(15));
            Assert.False(Equipment.IsWorn(16));
            Assert.False(Equipment.IsWorn(Equipment.Bag));
        }
    }
}

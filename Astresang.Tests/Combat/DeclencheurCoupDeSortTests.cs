using System;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-120, point 6 du tri des donjons : « CDS » (le porteur blesse avec un sort) ne partait jamais.
    /// Le sort 15528 du catalogue donne l'état 1651 sous CDS, par 15529.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class DeclencheurCoupDeSortTests
    {
        private const int SousCDS = 15528, Etat = 1651;

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]     // un coup qui n'est pas d'un sort
        public async Task CDS_part_quand_le_porteur_blesse_avec_un_sort(bool deSort, bool part)
        {
            var fight = new FightInstance(1, 1);
            var porteur = new Fighter { Id = -1, CellId = 300, IsMonster = true, Level = 100, MaxHP = 5000, CurrentHP = 5000 };
            var cible = new Fighter { Id = 10, CellId = 330, Level = 100, MaxHP = 5000, CurrentHP = 5000 };
            fight.AddOpponent(porteur);
            fight.AddPlayer(cible);
            await (Task)typeof(FightHandler).GetMethod("LanzarPorOrdenAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[]
                {
                    null!, fight, porteur, SousCDS, 1, porteur, porteur.CellId, EffectEngine.AlLanzar,
                    SpellEffects.De(SousCDS, 1), false, -1, false, false,
                })!;
            Assert.False(porteur.Buffs.TieneEstado(Etat));

            var duCoup = typeof(FightHandler).GetMethod("DispararLosDelGolpeAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var parametres = duCoup.GetParameters();
            var valeurs = new object?[parametres.Length];
            for (int i = 0; i < parametres.Length; i++)
            {
                valeurs[i] = parametres[i].Name switch
                {
                    "stream" => null,
                    "fight" => fight,
                    "caster" => porteur,
                    "target" => cible,
                    "elemento" => 1,
                    "deCerca" => false,
                    "deHechizo" => deSort,
                    "dano" => 10,
                    _ => parametres[i].DefaultValue,
                };
                if (valeurs[i] == null && parametres[i].ParameterType.IsValueType)
                    valeurs[i] = Activator.CreateInstance(parametres[i].ParameterType);
            }
            await (Task)duCoup.Invoke(null, valeurs)!;

            Assert.Equal(part, porteur.Buffs.TieneEstado(Etat));
        }
    }
}

using System.Collections.Generic;
using Astresang.Server.Reglages.Demarrage;

namespace Astresang.Server.Managers
{
    /// <summary>
    /// Étape D1b-214 : les groupes de monstres sont posés au démarrage AVANT les PNJ, les interactifs et les passages
    /// (module « MobSpawn », placé tôt pour l'ordre historique). Ce module repasse derrière eux et écarte chaque groupe
    /// posé sur l'un d'eux (au Cimetière d'Incarnam, un groupe de Chafers cachait Klasmor).
    /// </summary>
    internal sealed class ModuleEcartDesPnj : IFournitModules
    {
        public IEnumerable<ModuleDemarrage> Modules()
        {
            yield return new ModuleDemarrage("EcartDesPnj",
                "les groupes de monstres écartés des PNJ, des interactifs et des passages",
                () => MobSpawnManager.EcarterDesPnj())
            {
                Essentiel = true,
                Apres = new[] { "MobSpawn", "Npcs", "DungeonDoor", "Interactives", "InteractiveRegistry", "Teleports" },
            };
        }
    }
}

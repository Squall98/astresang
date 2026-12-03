using System.Collections.Generic;
using System.Linq;
using Astresang.World.Achievements;

namespace Astresang.Server.Ajouts.Succes
{
    /// <summary>Ce que les succès retiennent d'un combat gagné contre des monstres.</summary>
    /// <param name="Monstres">Les monstres battus, invocations exclues : un par combattant.</param>
    /// <param name="DefisReussis">Les défis réussis, ceux que le donjon impose compris.</param>
    /// <param name="NiveauDuGroupe">La somme des niveaux des monstres, celle que le client affiche sur le groupe.</param>
    /// <param name="NiveauDuPersonnage">Son niveau avant l'expérience de ce combat.</param>
    /// <param name="IntensiteDuReve">L'intensité du songe (1 à 10), ou 0 hors des songes.</param>
    internal sealed record VictoireSucces(IReadOnlyList<int> Monstres, IReadOnlyList<int> DefisReussis,
                                          bool EnDonjon, int NiveauDuGroupe, int NiveauDuPersonnage,
                                          int IntensiteDuReve, int GardiensDuReve);

    /// <summary>
    /// Ce qu'une victoire ajoute aux compteurs (étape D1b-135), sans session ni base.
    ///
    ///   EM id         monstre vaincu (« Vaincre X. ») ; EMd id : dans son donjon (« ,d »).
    ///   Ef id         défis réussis contre ce monstre (« Vaincre … en réussissant un challenge », « Réussir 5 challenges contre … »).
    ///   EH défi       le défi validé (« Vaincre … en validant le challenge »).
    ///   EA / Ea       défis réussis contre un groupe de niveau supérieur au sien, partout / en donjon.
    ///   Et / Ez       monstres / gardiens vaincus dans les songes, par intensité.
    /// </summary>
    internal static class ComptageCombat
    {
        internal static Dictionary<(string Genre, int Cle), long> Compter(VictoireSucces victoire)
        {
            var ajouts = new Dictionary<(string, int), long>();
            void Plus(string genre, int cle, long combien)
            {
                if (combien <= 0) return;
                ajouts[(genre, cle)] = (ajouts.TryGetValue((genre, cle), out long deja) ? deja : 0) + combien;
            }

            foreach (int monstre in victoire.Monstres)
            {
                Plus(AchievementCounters.Beaten, monstre, 1);
                if (victoire.EnDonjon) Plus(AchievementCounters.BeatenInDungeon, monstre, 1);
            }

            int defis = victoire.DefisReussis.Count;
            if (defis > 0)
            {
                // Par espèce et non par combattant : trois Bouftous et un défi font un défi contre le Bouftou.
                foreach (int monstre in victoire.Monstres.Distinct()) Plus(AchievementCounters.ChallengeAgainst, monstre, defis);
                foreach (int defi in victoire.DefisReussis) Plus(AchievementCounters.Challenge, defi, 1);

                if (victoire.NiveauDuGroupe > victoire.NiveauDuPersonnage)
                {
                    Plus(AchievementCounters.HardChallenge, AchievementCounters.Any, defis);
                    if (victoire.EnDonjon) Plus(AchievementCounters.HardDungeonChallenge, AchievementCounters.Any, defis);
                }
            }

            if (victoire.IntensiteDuReve > 0)
            {
                Plus(AchievementCounters.DreamMonsters, victoire.IntensiteDuReve, victoire.Monstres.Count);
                Plus(AchievementCounters.DreamBosses, victoire.IntensiteDuReve, victoire.GardiensDuReve);
            }

            return ajouts;
        }
    }
}

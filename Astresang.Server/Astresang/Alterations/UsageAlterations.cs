using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>
    /// Les objets qui posent ou retirent une altération (étape D1b-287, DV.210) : effet 2892 « ajoute l'altération »
    /// (DiceNum = l'altération, 275 modèles du client : bonbons et chiquettes, perlequins, éclats, élixirs uchroniques,
    /// reliques…), effet 2893 « retire l'altération » (les trois élixirs uchroniques s'excluent : 20962 pose 50 et
    /// retire 51 et 52). La durée est celle du client (<see cref="CatalogueAlterations.DureeParDefaut"/>).
    /// </summary>
    /// <remarks>
    /// Avant, 2892 et 2893 étaient « descriptifs » (<c>UsageObjets.Descriptifs</c>) : l'objet partait sans rien poser.
    /// Un traitement inscrit passe devant la liste des descriptifs. La condition « HA!n » des bonbons (on ne reprend
    /// pas celui qui agit encore) est lue par <c>Criteres.Alteration</c>, posé par le module.
    /// </remarks>
    internal sealed class UsageAlterations : IDeclareEffetsUsage
    {
        internal const int Ajoute = 2892, Retire = 2893;
        internal const string SourceObjet = "objet";

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(Ajoute, "pose une altération", (e, etat, t) => PrevoirAjout(e), AppliquerAjoutAsync);
            yield return new EffetUsage(Retire, "retire une altération", (e, etat, t) => PrevoirRetrait(e), AppliquerRetraitAsync);
        }

        /// <summary>Une altération du catalogue, altérations actives : l'objet sert ; sinon il reste.</summary>
        internal static Prevision PrevoirAjout(Equipment.ItemEffect e)
            => ServiceAlterations.Actif && CatalogueAlterations.De((int)e.DiceNum) != null
                ? new Prevision(1)
                : Prevision.Rien(MessageJeu.PasLesConditions);

        /// <summary>Le retrait accompagne toujours un ajout : il sert même si le personnage n'a pas l'altération.</summary>
        internal static Prevision PrevoirRetrait(Equipment.ItemEffect e)
            => (int)e.DiceNum > 0 ? new Prevision(1) : Prevision.Rien();

        private static long Personnage(ContexteUsage c) => c.Session?.CharacterId is > 0 and var p ? p : GameState.CharacterId;

        private static Task AppliquerAjoutAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            long perso = Personnage(c);
            var r = ServiceAlterations.Donner(perso, (int)e.DiceNum, source: SourceObjet);
            Console.WriteLine($"[Alterations] Objet {c.Objet.Template} utilisé par {perso} : altération {e.DiceNum} " +
                              (r.Ok ? "posée." : $"refusée ({r.Raison})."));
            return Task.CompletedTask;
        }

        private static Task AppliquerRetraitAsync(ContexteUsage c, Equipment.ItemEffect e, long n)
        {
            long perso = Personnage(c);
            if (ServiceAlterations.Retirer(perso, (int)e.DiceNum, $"objet {c.Objet.Template}"))
                Console.WriteLine($"[Alterations] Objet {c.Objet.Template} utilisé par {perso} : altération {e.DiceNum} retirée.");
            return Task.CompletedTask;
        }

        /// <summary>La réponse à « ha » d'un objet : le personnage servi a-t-il une altération de cette catégorie ?</summary>
        internal static bool? ACategorie(int categorie)
        {
            long p = GameState.CharacterId;
            if (p <= 0) return null;
            foreach (var a in ServiceAlterations.De(p))
                if (CatalogueAlterations.De(a.Alteration)?.Categorie == categorie) return true;
            return false;
        }

        /// <summary>La réponse à « HA » (objet, butin) : le personnage de la session servie a-t-il l'altération ?</summary>
        internal static bool? AAlteration(int alteration)
        {
            long p = GameState.CharacterId;
            return p <= 0 ? null : ServiceAlterations.A(p, alteration);
        }
    }
}

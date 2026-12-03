using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Transformations
{
    /// <summary>
    /// « Qu'y a-t-il là-dedans ? » (effet 221, étape D1b-304) : la Potion d'aspect aléatoire 20133 porte quatre 221 dont
    /// la Value est un modèle d'aspect (Martoguiz 20200, Sherpoguiz 20201, Gremoguiz 20202, Pinchoguiz 20203, type 31).
    /// Chacun de ces modèles porte lui-même 149 (une apparence) et 811 (1 combat). Lecture du client : la potion tire UN
    /// de ces aspects au hasard et le pose comme une potion de transformation (D1b-288) ; durée lue dans le modèle tiré.
    /// </summary>
    /// <remarks>
    /// Comportement supposé (client : texte « Tant que vous restez immobile, vous ressemblerez à autre chose », effet
    /// 221 « Qu'y a-t-il là-dedans ? ») ; le web n'en dit pas plus. L'immobilité n'est pas gérée : l'aspect dure les
    /// combats du modèle tiré (811), comme les autres transformations. Un seul tirage par usage, même si les quatre 221
    /// sont dans le plan (le premier appliqué tire, les autres ne font rien).
    /// </remarks>
    internal sealed class EffetAspectAleatoire : IDeclareEffetsUsage
    {
        public const int QuYATIlDedans = 221;

        /// <summary>Le tirage d'un rang parmi n ; remplacé dans les tests.</summary>
        internal static Func<int, int> Hasard { get; set; } = n => Random.Shared.Next(n);

        private static readonly ConditionalWeakTable<ContexteUsage, object> DejaTire = new();

        public IEnumerable<EffetUsage> Effets()
        {
            yield return new EffetUsage(QuYATIlDedans, "pose un aspect tiré au hasard parmi ceux de l'objet (hors combat)",
                (e, _, _) => AspectValable((int)e.Value) ? new Prevision(e.Value) : Prevision.Rien(MessageJeu.PasLesConditions),
                Appliquer);
        }

        /// <summary>Un modèle d'aspect qui sert : il change l'apparence (149) ou transforme en monstre (197).</summary>
        internal static bool AspectValable(int modele)
        {
            if (modele <= 0) return false;
            foreach (var l in ServiceTransformations.LignesDuModele(modele))
            {
                var e = new Equipment.ItemEffect(l.Effet, l.Value, l.DiceNum, l.DiceSide);
                if (l.Effet == ReglesTransformation.ChangeApparence && EffetsTransformation.PrevoirApparence(e).Montant > 0) return true;
                if (l.Effet == ReglesTransformation.SeTransformeEn && EffetsTransformation.PrevoirMonstre(modele, e).Montant > 0) return true;
            }
            return false;
        }

        /// <summary>Les aspects possibles d'un objet : les Value de ses 221 qui servent, dans l'ordre du modèle.</summary>
        internal static List<int> Aspects(int objet)
            => ServiceTransformations.LignesDuModele(objet)
                .Where(l => l.Effet == QuYATIlDedans)
                .Select(l => l.Value)
                .Where(AspectValable)
                .ToList();

        /// <summary>L'état posé pour l'aspect tiré : durée, monstre ou apparence lus dans le modèle de l'aspect.</summary>
        internal static EtatTransformation EtatPour(long personnage, int aspect, long maintenant, int combatsParDefaut)
        {
            var lignes = ServiceTransformations.LignesDuModele(aspect);
            var etat = ReglesTransformation.Nouveau(personnage, aspect, lignes, maintenant, combatsParDefaut);
            int monstre = ReglesTransformation.MonstreDe(lignes);
            if (monstre > 0) return etat with { Monstre = monstre };
            var a = lignes.FirstOrDefault(l => l.Effet == ReglesTransformation.ChangeApparence);
            return etat with { Apparence = a.Value };
        }

        private static Task Appliquer(ContexteUsage c, Equipment.ItemEffect e, long montant)
        {
            if (DejaTire.TryGetValue(c, out _)) return Task.CompletedTask;
            DejaTire.Add(c, new object());
            var aspects = Aspects(c.Objet.Template);
            int aspect = aspects.Count > 0 ? aspects[Math.Clamp(Hasard(aspects.Count), 0, aspects.Count - 1)] : (int)montant;
            long perso = ServiceTransformations.PersonnageDe(c);
            Console.WriteLine($"[Objets] Aspect aléatoire : le personnage {perso} prend l'aspect {aspect} (objet {c.Objet.Template}, {aspects.Count} possibles).");
            ServiceTransformations.Poser(c, perso, _ => EtatPour(perso, aspect, ServiceTransformations.Maintenant(),
                                                                 ServiceTransformations.CombatsParDefaut()));
            return Task.CompletedTask;
        }
    }
}

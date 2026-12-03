using System;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Familiers
{
    /// <summary>
    /// Les familiers et montiliers ne s'empilent pas (étape D1b-75, suite de D1b-68) : chacun porte son
    /// niveau et son XP (effets 2821 et 2819), alors deux familiers ne peuvent pas partager une ligne du
    /// sac. Avant, le sac empilait par modèle : un familier neuf (niveau de départ) qui tombait sur un
    /// ancien identique s'y ajoutait et restait complet, et l'XP ne montait qu'une ligne pour deux.
    /// </summary>
    /// <remarks>
    /// Ce qui empile demande ici : le butin et la récolte (<c>DatabaseManager.AddItemToInventory</c> et
    /// <c>AddItemsToInventory</c>), l'atelier et <c>.receta</c> (<c>Forgemagic.Stacks</c>), les cadeaux en
    /// nombre (<c>Equipment.GrantAsync</c>) et l'achat au PNJ. Un modèle qui n'évolue pas s'empile comme
    /// avant. Rien n'est relu ni migré : une pile de familiers déjà en base reste telle quelle.
    /// Réglage <c>familiers.empiler</c> (module « Familiers : XP ») : non au départ ; oui = comme avant.
    /// </remarks>
    public static class EmpilageFamiliers
    {
        /// <summary>Le type du modèle ; pour les tests, une table donnée remplace la base.</summary>
        internal static Func<int, int?>? TypePourTests { get; set; }

        /// <summary>Le réglage ; pour les tests, une valeur donnée remplace celle du serveur.</summary>
        internal static Func<bool>? EmpilerPourTests { get; set; }

        /// <summary>
        /// Si plusieurs objets de ce modèle peuvent partager une ligne du sac : oui pour tout ce qui
        /// n'évolue pas, non pour un familier ou montilier évolutif (sauf réglage <c>familiers.empiler</c>).
        /// </summary>
        public static bool Empilable(int gid)
        {
            // Le modèle d'abord (en mémoire) : la plupart des objets ne sont pas des familiers.
            if (DonneesFamiliers.ProgressionsDe(gid).Count == 0) return true;
            var type = TypeDe(gid);
            return Empilable(gid, type, Empiler());
        }

        /// <summary>La règle, sans base : le modèle, son type (null : inconnu) et le réglage.</summary>
        internal static bool Empilable(int gid, int? type, bool empiler)
        {
            if (empiler) return true;
            if (type == null) return true;
            return !ReglesFamiliers.EstEvolutif(gid, type.Value);
        }

        /// <summary>
        /// En combien de lignes ranger <paramref name="quantite"/> objets de ce modèle qui arrivent
        /// ensemble : une seule s'il s'empile, une par objet sinon (chaque familier sa ligne).
        /// </summary>
        public static int Lignes(int gid, int quantite)
            => quantite <= 1 ? Math.Max(0, quantite) : (Empilable(gid) ? 1 : quantite);

        private static bool Empiler()
        {
            if (EmpilerPourTests != null) return EmpilerPourTests();
            return ReglagesFamiliers.Actuelles().Empiler;
        }

        private static int? TypeDe(int gid)
        {
            if (TypePourTests != null) return TypePourTests(gid);
            try { return Forgemagic.TemplateOf(gid)?.Type; }
            catch { return null; }
        }
    }
}

using System.Collections.Generic;
using System.Linq;

namespace Astresang.Server.Ajouts.Alterations
{
    /// <summary>La sorte de durée d'une altération : l'énumération <c>lzt</c> du client (f4 de <c>lzv</c>).</summary>
    /// <remarks>
    /// Lu par REA (<c>ba.mno</c>, <c>developpement\DL-21-…\essais\rea\alteration.c</c>) : 0 et 1 n'expirent jamais,
    /// 2 expire quand l'heure de fin (f5, en ms) est passée, 3 à 5 quand le compte (f5) tombe à zéro.
    /// </remarks>
    public enum SorteDuree
    {
        Aucune = 0,
        Permanente = 1,
        Heure = 2,
        Combats = 3,
        Victoires = 4,
        Defaites = 5,
    }

    /// <summary>Un effet possible d'une altération, tel que le client le déclare.</summary>
    public readonly record struct EffetAlteration(int Effet, int Des, int Faces, int Valeur);

    /// <summary>Une altération du client (<c>AlterationsDataRoot</c>).</summary>
    public sealed record FicheAlteration(int Id, int Categorie, bool Visible, IReadOnlyList<EffetAlteration> Effets);

    /// <summary>
    /// Le catalogue des altérations du client 3.6.10.11 (étape D1b-286) : 520 altérations, 49 catégories.
    /// La table est fabriquée par <c>essais\faire_catalogue.py</c> de l'étape ; ici, seulement la lecture.
    /// </summary>
    /// <remarks>
    /// La durée par défaut d'une altération se lit dans ses effets : 2833 « Expiration » (valeur en minutes),
    /// 811 « combats restants », 817 « victoires restantes », 818 « défaites restantes » ; sans aucun d'eux,
    /// elle est permanente (sorte 1).
    /// </remarks>
    internal static partial class CatalogueAlterations
    {
        internal const int EffetExpiration = 2833, EffetCombats = 811, EffetVictoires = 817, EffetDefaites = 818;
        internal const int EffetBonusXp = 2867, EffetBonusButin = 3797, EffetBonusXpMetier = 2869;

        // Paresseux : la table est dans l'autre moitié de la classe, et l'ordre des initialiseurs entre deux fichiers
        // n'est pas garanti.
        private static readonly System.Lazy<Dictionary<int, FicheAlteration>> _parId = new(() => TableAlterations.ToDictionary(
            t => t.Id,
            t => new FicheAlteration(t.Id, t.Categorie, t.Visible, Decouper(t.Effets))));

        private static readonly System.Lazy<Dictionary<int, int>> _parents = new(() => TableCategories.ToDictionary(t => t.Id, t => t.Parent));

        private static Dictionary<int, FicheAlteration> ParId => _parId.Value;
        private static Dictionary<int, int> Parents => _parents.Value;

        private static IReadOnlyList<EffetAlteration> Decouper(int[] e)
        {
            var l = new List<EffetAlteration>(e.Length / 4);
            for (int i = 0; i + 3 < e.Length; i += 4) l.Add(new EffetAlteration(e[i], e[i + 1], e[i + 2], e[i + 3]));
            return l;
        }

        internal static int Nombre => ParId.Count;
        internal static int NombreCategories => Parents.Count;

        internal static FicheAlteration? De(int id) => ParId.TryGetValue(id, out var f) ? f : null;

        internal static bool CategorieExiste(int id) => Parents.ContainsKey(id);

        /// <summary>Le parent d'une catégorie (0 : racine ou inconnue).</summary>
        internal static int Parent(int categorie) => Parents.TryGetValue(categorie, out int p) ? p : 0;

        /// <summary>Si l'effet dit la durée de l'altération (il ne fait rien d'autre).</summary>
        internal static bool EstUneDuree(int effet)
            => effet is EffetExpiration or EffetCombats or EffetVictoires or EffetDefaites;

        /// <summary>La durée que le client donne à cette altération : sa sorte et sa valeur (minutes ou nombre).</summary>
        internal static (SorteDuree Sorte, long Valeur) DureeParDefaut(FicheAlteration fiche)
        {
            foreach (var e in fiche.Effets)
            {
                switch (e.Effet)
                {
                    case EffetExpiration: return (SorteDuree.Heure, e.Valeur);
                    case EffetCombats: return (SorteDuree.Combats, e.Valeur);
                    case EffetVictoires: return (SorteDuree.Victoires, e.Valeur);
                    case EffetDefaites: return (SorteDuree.Defaites, e.Valeur);
                }
            }
            // Étape D1b-287 : sans effet de durée, un bonus limité dans le temps (2867, 3797, 2869 : « (#1 minutes) »,
            // ex. 129 des chiquettes) fait la durée de l'altération, au lieu d'une icône permanente sans effet.
            long minutes = 0;
            foreach (var e in fiche.Effets)
                if (e.Effet is EffetBonusXp or EffetBonusButin or EffetBonusXpMetier && e.Des > minutes) minutes = e.Des;
            return minutes > 0 ? (SorteDuree.Heure, minutes) : (SorteDuree.Permanente, 0);
        }
    }
}

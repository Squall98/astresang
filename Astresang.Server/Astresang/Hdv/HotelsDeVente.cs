using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Managers;

namespace Astresang.Server.Ajouts.Hdv
{
    /// <summary>
    /// Les hôtels de vente du monde (étape D1b-12) : quels éléments de carte en sont, et ce que
    /// chacun vend.
    ///
    /// Décodé dans le client 3.6.10.11, sans capture :
    /// - les sept HDV de Dofus 3 sont dans <c>AuctionHousesDataRoot</c> : id 1261 à 1267, un par
    ///   famille (<c>AuctionHouseType</c> : 1 équipements … 7 âmes), lots 1, 10, 100, 1000 ;
    /// - quel élément est quel HDV : <c>datos\hdv_elements.json</c> (étape D1b-129), les 45 HDV que
    ///   le client marque sur sa carte du monde (<c>HintsDataRoot</c>). Le dessin seul ne suffit pas :
    ///   à Brâkmar cinq familles partagent le même. Hors de cette table, le type d'interactif (313 à
    ///   320 et 381) mesuré par dessin dans les captures (<see cref="Interactives.TypeOfGfx"/>) sert de repli ;
    /// - ses deux compétences sont 97 « Acheter » et 98 « Vendre » (<c>SkillsDataRoot</c> ; même
    ///   numéros que Dofus 2, source : recherche web, RoleplayContextFrame.as).
    ///
    /// Les types d'objets de chaque HDV (le champ 9 du descripteur, qui fait les catégories de
    /// l'onglet Acheter) sont dans <c>HotelsDeVente.Types.cs</c>, fabriqué depuis le client (étape D1b-136) :
    /// la catégorie de chaque type (<c>ItemTypesDataRoot.categoryId</c>), seulement les types qui ont un
    /// objet échangeable (<c>ItemsDataRoot.m_flags</c>) ; forgemagie et âmes à part. Règles et écarts :
    /// <c>developpement\D1b-136-nettoyage-des-sources\essais\faire_hdv.py</c> et <c>docs/hdv.md</c>.
    /// </summary>
    public static partial class HotelsDeVente
    {
        public const int CompetenceAcheter = 97;
        public const int CompetenceVendre = 98;

        /// <summary>Un hôtel de vente du client, et ce qu'il vend.</summary>
        public sealed record Hdv(int Id, int Famille, int TypeInteractif, string Nom, IReadOnlyList<int> TypesObjets);

        /// <summary>Par type d'interactif du client.</summary>
        public static readonly IReadOnlyDictionary<int, Hdv> ParTypeInteractif = new Dictionary<int, Hdv>
        {
            [313] = new Hdv(1261, 2, 313, "Hôtel de vente des ressources", TypesParHdv.Ressources),
            [314] = new Hdv(1262, 1, 314, "Hôtel de vente des équipements", TypesParHdv.Equipements),
            [315] = new Hdv(1263, 3, 315, "Hôtel de vente des consommables", TypesParHdv.Consommables),
            [318] = new Hdv(1264, 6, 318, "Hôtel de vente des runes", TypesParHdv.Runes),
            [319] = new Hdv(1265, 4, 319, "Hôtel de vente des créatures", TypesParHdv.Creatures),
            [320] = new Hdv(1266, 7, 320, "Hôtel de vente des âmes", TypesParHdv.Ames),
            [381] = new Hdv(1267, 5, 381, "Hôtel de vente des cosmétiques", TypesParHdv.Cosmetiques),
        };

        public static Hdv? ParId(int id) => ParTypeInteractif.Values.FirstOrDefault(h => h.Id == id);

        /// <summary>Lots du client (<c>allowedQuantities</c>), les mêmes pour les sept.</summary>
        public static readonly IReadOnlyList<int> Lots = new[] { 1, 10, 100, 1000 };

        /// <summary>La table des HDV, dans <c>datos</c>.</summary>
        public const string Fichier = "hdv_elements.json";

        private static readonly Lazy<IReadOnlyDictionary<(int Element, int Gfx), Hdv>> _places = new(() => LireLaTable(Fichier));

        /// <summary>
        /// Les HDV placés par la table : (élément, dessin) vers l'HDV. Un fichier absent ou illisible ne
        /// ferme rien : restent les dessins mesurés.
        /// </summary>
        internal static IReadOnlyDictionary<(int Element, int Gfx), Hdv> LireLaTable(string fichier)
        {
            var places = new Dictionary<(int, int), Hdv>();
            try
            {
                string chemin = Path.IsPathRooted(fichier) ? fichier : Astresang.Launcher.Paths.Resolve(fichier);
                using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
                foreach (var e in doc.RootElement.GetProperty("elements").EnumerateArray())
                {
                    if (ParTypeInteractif.TryGetValue(e.GetProperty("type").GetInt32(), out var hdv))
                        places[(e.GetProperty("element").GetInt32(), e.GetProperty("gfx").GetInt32())] = hdv;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[HDV] {fichier} illisible : {ex.Message} (HDV reconnus par leur seul dessin).");
            }
            return places;
        }

        /// <summary>L'HDV de cet élément : la table d'abord, sinon le type mesuré de son dessin.</summary>
        internal static Hdv? De(Interactives.Element element)
        {
            if (_places.Value.TryGetValue((element.Id, element.Gfx), out var place)) return place;
            return ParTypeInteractif.TryGetValue(Interactives.TypeOfGfx(element.Gfx), out var mesure) ? mesure : null;
        }

        /// <summary>Les HDV posés sur une carte : élément et HDV.</summary>
        public static IEnumerable<(Interactives.Element Element, Hdv Hdv)> Sur(long mapId)
        {
            foreach (var element in Interactives.ElementsOf(mapId))
            {
                if (De(element) is { } hdv) yield return (element, hdv);
            }
        }

        /// <summary>L'HDV d'un élément de carte, ou null.</summary>
        public static Hdv? DeElement(long mapId, int elementId)
        {
            foreach (var (element, hdv) in Sur(mapId))
                if (element.Id == elementId) return hdv;
            return null;
        }

        /// <summary>L'HDV qui vend ce type d'objet (le premier trouvé), ou null.</summary>
        public static Hdv? QuiVend(int typeObjet)
            => ParTypeInteractif.Values.FirstOrDefault(h => h.TypesObjets.Contains(typeObjet));
    }
}

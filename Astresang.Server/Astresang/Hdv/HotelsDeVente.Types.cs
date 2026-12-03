namespace Astresang.Server.Ajouts.Hdv
{
    // Fabriqué par developpement\D1b-136-nettoyage-des-sources\essais\faire_hdv.py depuis le client 3.6.10.11
    // (ItemTypesDataRoot, ItemsDataRoot, AuctionHousesDataRoot). Ne pas modifier à la main : changer les règles du script.
    public static partial class HotelsDeVente
    {
        // Classe à part : ses tableaux sont prêts avant ParTypeInteractif, quel que soit l'ordre des fichiers.
        private static class TypesParHdv
        {
            /// <summary>HDV de la famille 1 (equipements) : 22 types.</summary>
            public static readonly int[] Equipements =
            {
                1, 2, 3, 4, 5, 6,                   // Amulette, Arc, Baguette, Bâton, Dague, Épée
                7, 8, 9, 10, 11, 16,                // Marteau, Pelle, Anneau, Ceinture, Bottes, Chapeau
                17, 19, 20, 21, 22, 23,             // Cape, Hache, Outil, Pioche, Faux, Dofus
                82, 151, 217, 271,                  // Bouclier, Trophée, Prysmaradite, Lance
            };

            /// <summary>HDV de la famille 2 (ressources) : 69 types.</summary>
            public static readonly int[] Ressources =
            {
                15, 34, 35, 36, 38, 39,             // Ressource diverse, Céréale, Fleur, Plante, Bois, Minerai
                40, 41, 46, 47, 48, 50,             // Alliage, Poisson, Fruit, Os, Poudre, Pierre précieuse
                51, 53, 54, 55, 56, 57,             // Pierre brute, Plume, Poil, Étoffe, Cuir, Laine
                58, 59, 60, 61, 63, 65,             // Graine, Peau, Huile, Peluche, Viande, Queue
                66, 68, 70, 71, 84, 95,             // Métaria, Légume, Teinture, Matériel d'alchimie, Clef, Planche
                96, 98, 103, 104, 105, 106,         // Écorce, Racine, Patte, Aile, Œuf, Oreille
                107, 108, 109, 110, 111, 119,       // Carapace, Bourgeon, Œil, Gelée, Coquille, Champignon
                125, 152, 153, 154, 164, 167,       // Souvenir, Galet, Nowel, Emballage, Vêtement, Essence de gardien de donjon
                174, 175, 179, 183, 185, 195,       // Carte, Fragment de carte, Préparation, Substrat, Sève, Matériel d'exploration
                197, 209, 219, 228, 229, 231,       // Caution, Nourriture pour familier, Ressource des Songes, Liquide, Ressource de combat, Rabmablague
                232, 241, 266, 278, 309, 312,       // Haïku, Ressource de Temporis, Ressource des Anomalies Temporelles, Ressource de Percepteur, Pierre d'âme spéciale non transformée, Ressource de quête
                315, 323, 326,                      // Ressource de raid, Makina, Carburant d'enclos
            };

            /// <summary>HDV de la famille 3 (consommables) : 51 types.</summary>
            public static readonly int[] Consommables =
            {
                12, 13, 14, 25, 28, 33,             // Potion, Parchemin d'expérience, Objet de dons, Document, Nourriture boost, Pain
                37, 42, 43, 49, 69, 74,             // Bière, Friandise, Potion de téléportation, Poisson comestible, Viande comestible, Fée d'artifice
                75, 76, 79, 80, 83, 89,             // Parchemin de sortilège, Parchemin de caractéristique, Boisson, Objet de mission, Pierre d'âme, Cadeau
                94, 99, 100, 112, 157, 165,         // Objet utilisable, Filet de capture, Sac de ressources, Prisme, Figurine, Potion de conquête
                166, 172, 173, 176, 184, 187,       // Mimibiote, Coffre, Parchemin d'attitude, Boîte de fragments, Conteneur, Viande primitive
                188, 200, 206, 214, 216, 218,       // Parchemin d'émoticônes, Parchemin de titre, Potion de monture, Potion d'attitude, Bourse, Popoche de Havre-Sac
                222, 226, 236, 259, 284, 301,       // Parchemin d'ornement, Objet utilisable de Temporis, Mots de haïku, Bouataklône, Relique d'Incarnation, Monture domptée
                302, 303, 304, 306, 310, 314,       // Tatouage de la Foire du Trool, Ballon, Panoplie d'apparat, Visage, Éklâme, Consommable obsolète des Songes
                322, 329, 330,                      // Éclats, Corps, Poses
            };

            /// <summary>HDV de la famille 4 (creatures) : 5 types.</summary>
            public static readonly int[] Creatures =
            {
                18, 121, 331, 332, 333,             // Familier, Montilier, Dragodinde, Muldo, Volkorne
            };

            /// <summary>HDV de la famille 5 (cosmetiques) : 12 types.</summary>
            public static readonly int[] Cosmetiques =
            {
                113, 199, 246, 247, 248, 249,       // Objet vivant, Costume, Chapeau d'apparat, Cape d'apparat, Bouclier d'apparat, Familier d'apparat
                250, 251, 252, 299, 300, 324,       // Montilier d'apparat, Arme d'apparat, Objet divers d'apparat, Épaulière, Ailes, Monture d'apparat
            };

            /// <summary>HDV de la famille 6 (runes) : 6 types.</summary>
            public static readonly int[] Runes =
            {
                26, 78, 189, 211, 233, 258,         // Potion de forgemagie, Rune de forgemagie, Orbe de forgemagie, Rune de transcendance, Rune astrale, Gravure de forgemagie
            };

            /// <summary>HDV de la famille 7 (ames) : 3 types.</summary>
            public static readonly int[] Ames =
            {
                85, 327, 328,                       // Pierre d'âme pleine, Âme de gardien de donjon, Âme d'archimonstre
            };
        }
    }
}

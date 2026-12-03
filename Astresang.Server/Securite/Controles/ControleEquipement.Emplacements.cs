namespace Astresang.Server.Securite.Controles;

// Fabriqué par developpement\D1b-136-nettoyage-des-sources\essais\faire_hdv.py depuis le client 3.6.10.11
// (ItemSuperTypesDataRoot.possiblePositions, ItemTypesDataRoot.superTypeId). Ne pas modifier à la main.
public static partial class ControleEquipement
{
    /// <summary>Emplacement (0-15) → types d'objet qui y vont.</summary>
    private static Dictionary<int, HashSet<int>> Construire() => new()
    {
        // Amulette
        [0] = new() { 1 },
        // Arc, Baguette, Bâton, Dague, Épée, Marteau, Pelle, Hache, Outil, Pioche, Faux, Arme magique, Lance
        [1] = new() { 2, 3, 4, 5, 6, 7, 8, 19, 20, 21, 22, 114, 271 },
        // Anneau
        [2] = new() { 9 },
        // Ceinture
        [3] = new() { 10 },
        // Anneau
        [4] = new() { 9 },
        // Bottes
        [5] = new() { 11 },
        // Chapeau
        [6] = new() { 16 },
        // Cape
        [7] = new() { 17 },
        // Familier, Certificat de Dragodinde, Montilier, Certificat de Muldo, Certificat de Volkorne, Monture, Dragodinde, Muldo, Volkorne
        [8] = new() { 18, 97, 121, 196, 207, 311, 331, 332, 333 },
        // Dofus, Trophée, Prysmaradite
        [9] = new() { 23, 151, 217 },
        // Dofus, Trophée, Prysmaradite
        [10] = new() { 23, 151, 217 },
        // Dofus, Trophée, Prysmaradite
        [11] = new() { 23, 151, 217 },
        // Dofus, Trophée, Prysmaradite
        [12] = new() { 23, 151, 217 },
        // Dofus, Trophée, Prysmaradite
        [13] = new() { 23, 151, 217 },
        // Dofus, Trophée, Prysmaradite
        [14] = new() { 23, 151, 217 },
        // Bouclier
        [15] = new() { 82 },
    };
}

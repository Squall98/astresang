using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang : plus de recherche de CartographyManager au démarrage.
    /// </summary>
    /// <remarks>
    /// Recopié à la main de l'essai L6 (branche launcher-rapide, enregistrement f3042a2 ; cahier 11.2).
    /// AstresangFix parcourait TOUS les types de TOUS les assemblages (0,47 s à chaque lancement, sur le
    /// fil principal) pour trouver « eud » / « CartographyManager » et patcher bcnn, bcku, bckp et
    /// bcoh. En 3.6.10.11 ces noms n'existent plus (Ankama les renomme à chaque mise à jour) : « eud »
    /// est une classe imbriquée de « eui » sans aucune de ces méthodes, et aucun journal depuis le
    /// 25/09 ne montre un patch posé. Le parcours est retiré de Class1.cs ; les patchs EudBcnnPatch
    /// et suivants y restent, au cas où on refait la correspondance.
    ///
    /// Journal : « [Astresang] Carte : parcours CartographyManager retiré… ».
    /// </remarks>
    internal static class Carte
    {
        public static void Noter(MelonLogger.Instance log)
            => log.Msg("Carte : parcours CartographyManager retiré (≈ 0,5 s de moins au lancement).");
    }
}

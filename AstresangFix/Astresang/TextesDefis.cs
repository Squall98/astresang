using System;
using System.Collections.Generic;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1a-27) : la description de deux défis revus [S10.55]. Le jeu dit « avec une
    /// arme » pour Barbare et « les combattants alliés » pour Intouchable ; le serveur juge le corps à
    /// corps et le personnage. Remplacées par clé de texte, dans la langue du joueur.
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] TextesDefis : description du défi 9 remplacée » (une fois par défi).
    /// </remarks>
    public static class TextesDefis
    {
        private sealed record Texte(int Defi, string Fr, string En, string Es);

        private static readonly Dictionary<int, Texte> ParCle = new Dictionary<int, Texte>
        {
            [1008212] = new Texte(9,
                "Les personnages alliés doivent achever chaque ennemi au corps à corps, depuis une case voisine.",
                "Allied characters must finish off each enemy in melee, from an adjacent cell.",
                "Los personajes aliados deben rematar a cada enemigo cuerpo a cuerpo, desde una casilla contigua."),
            [1050824] = new Texte(17,
                "Les personnages alliés ne doivent perdre aucun point de vie.",
                "Allied characters must not lose any health points.",
                "Los personajes aliados no deben perder puntos de vida."),
        };

        private static readonly HashSet<int> _vus = new HashSet<int>();

        internal static void Remplacer(int cle, ref string texte)
        {
            if (!ParCle.TryGetValue(cle, out var defi)) return;
            texte = AstresangLanguage.Current switch
            {
                "en" => defi.En,
                "es" => defi.Es,
                _ => defi.Fr,
            };
            if (_vus.Add(cle)) MelonLogger.Msg($"TextesDefis : description du défi {defi.Defi} remplacée.");
        }
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(int) })]
    public static class TextesDefisIntPatch
    {
        public static void Postfix(int key, ref string __result) => TextesDefis.Remplacer(key, ref __result);
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(uint) })]
    public static class TextesDefisUIntPatch
    {
        public static void Postfix(uint key, ref string __result) => TextesDefis.Remplacer(unchecked((int)key), ref __result);
    }
}

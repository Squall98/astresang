using System;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang.AideDonjons
{
    /// <summary>
    /// Pose le texte de <see cref="TexteAideDonjons"/> par sa clé, sur les chemins par lesquels le
    /// client lit un texte. Décision : D1a-23, trousseau à 48 h. Au journal du jeu, une fois :
    /// « [Astresang] AideDonjons : texte du trousseau corrigé » (ou « phrase introuvable »).
    /// </summary>
    internal static class AideDonjons
    {
        private static bool _dit;

        internal static void Remplacer(int cle, ref string texte)
        {
            if (!TexteAideDonjons.Actif || cle != TexteAideDonjons.Cle) return;

            try
            {
                string corrige = TexteAideDonjons.Corriger(texte);
                if (!_dit)
                {
                    _dit = true;
                    MelonLogger.Msg(corrige == texte
                        ? "AideDonjons : phrase introuvable, texte laissé tel quel"
                        : "AideDonjons : texte du trousseau corrigé");
                }

                texte = corrige;
            }
            catch (Exception ex) { MelonLogger.Warning($"AideDonjons : {ex.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.Utils.LocalizationAccessor), "TryGetLocalization", new Type[] { typeof(int), typeof(string) }, new ArgumentType[] { ArgumentType.Normal, ArgumentType.Out })]
    public static class AideDonjonsAccessorPatch
    {
        public static void Postfix(int key, ref string localization, bool __result)
        {
            if (__result) AideDonjons.Remplacer(key, ref localization);
        }
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(int) })]
    public static class AideDonjonsGetLocalizedPatch
    {
        public static void Postfix(int key, ref string __result) => AideDonjons.Remplacer(key, ref __result);
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(uint) })]
    public static class AideDonjonsGetLocalizedUIntPatch
    {
        public static void Postfix(uint key, ref string __result) => AideDonjons.Remplacer(unchecked((int)key), ref __result);
    }
}

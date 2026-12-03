using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-279b) : l'onglet « Récompenses » de la fenêtre Kolizéum ne plante plus après la
    /// dernière saison connue du client.
    /// </summary>
    /// <remarks>
    /// Lu dans le client 3.6.10.11 par REA (<c>developpement\D1b-279-…\essais\rea\rec_ctor.c</c>,
    /// <c>rec_currency.c</c>) : <c>PvpArenaRewardsTabUi..ctor</c> prend la saison par
    /// <c>ArenaLeagueSeasonsDataRoot.GetCurrentSeason(maintenant)</c> (la saison dont les dates couvrent
    /// maintenant) et <c>UpdateCurrencyAmount</c> lit sa monnaie (<c>flagObjectId</c>, 34478) sans tester le
    /// null : après la fin de la saison 71 (06/10/2026), il n'y a plus de saison « courante » et l'onglet lève
    /// NullReferenceException. Le serveur, lui, fait continuer la dernière saison (D1b-278) : ce patch fait
    /// pareil côté client. Après <c>GetCurrentSeason</c>, s'il n'a rien trouvé : la dernière saison déjà
    /// commencée (<c>ArenaLeagueSeasonData.GetAllSeasons</c>). Rien d'autre n'est touché.
    ///
    /// Journal, une fois : « [Astresang] SaisonKolizeum : pas de saison en cours, la saison N continue ».
    /// </remarks>
    [HarmonyPatch]
    public static class SaisonKolizeum
    {
        private static MethodBase _cible;
        private static bool _dit;

        private static MethodBase Chercher()
        {
            if (_cible != null) return _cible;
            try
            {
                _cible = AccessTools.Method(typeof(Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonsDataRoot), "GetCurrentSeason");
            }
            catch (Exception ex) { MelonLogger.Warning($"[Astresang] SaisonKolizeum : cible introuvable ({ex.Message})."); }
            return _cible;
        }

        public static bool Prepare()
        {
            bool ok = Chercher() != null;
            if (!ok) MelonLogger.Warning("[Astresang] SaisonKolizeum : ArenaLeagueSeasonsDataRoot.GetCurrentSeason absent, patch non posé.");
            return ok;
        }

        public static MethodBase TargetMethod() => Chercher();

        public static void Postfix(double __0, ref Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonData __result)
        {
            if (__result != null) return;
            try
            {
                double maintenant = __0;
                Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonData derniere = null;
                foreach (var s in Saisons())
                {
                    if (s == null || s.beginning > maintenant) continue;
                    if (derniere == null || s.beginning > derniere.beginning) derniere = s;
                }
                if (derniere == null) return;
                __result = derniere;
                if (!_dit)
                {
                    _dit = true;
                    MelonLogger.Msg($"[Astresang] SaisonKolizeum : pas de saison en cours, la saison {derniere.uid} continue.");
                }
            }
            catch (Exception ex)
            {
                if (!_dit) { _dit = true; MelonLogger.Warning($"[Astresang] SaisonKolizeum : comportement du jeu gardé ({ex.Message})."); }
            }
        }

        /// <summary>Toutes les saisons d'arène du client, quel que soit le type de collection rendu.</summary>
        private static System.Collections.Generic.IEnumerable<Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonData> Saisons()
        {
            var m = typeof(Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonData)
                .GetMethod("GetAllSeasons", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            object liste = m?.Invoke(null, null);
            if (liste == null) yield break;
            if (liste is IEnumerable ie)
            {
                foreach (var o in ie) yield return o as Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonData;
                yield break;
            }
            var t = liste.GetType();
            var compte = t.GetProperty("Count") ?? t.GetProperty("Length");
            var item = t.GetProperty("Item");
            if (compte == null || item == null) yield break;
            int n = Convert.ToInt32(compte.GetValue(liste));
            for (int i = 0; i < n; i++)
                yield return item.GetValue(liste, new object[] { i }) as Il2CppCore.DataCenter.Metadata.Seasons.ArenaLeagueSeasonData;
        }
    }
}

using System;
using System.Collections.Generic;
using HarmonyLib;
using MelonLoader;
using Il2CppCore.DataCenter.Metadata.Server;

namespace AstresangFix.Astresang.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : la liste des serveurs (nom, description, illustration,
    /// infobulle d'état), servie par le serveur [VJ.8, S8.6]. Sorti de Class1.cs (règle 23).
    /// </summary>
    /// <remarks>
    /// Le client tire le nom, la description et l'illustration de ses propres données
    /// (<c>ServerData</c>), par id de serveur ; le réseau ne donne que l'id, le type et l'état.
    /// On écrit donc, pour chaque serveur servi : le nom dans <c>m_name</c> (le cache de
    /// <c>get_name</c>, incrusté chez ses appelants par IL2CPP) et sous sa clé de texte
    /// (<c>nameId</c>) ; la description sous sa clé (<c>commentId</c>, absente de <c>fr.bin</c> pour
    /// 22 serveurs) ; l'illustration dans <c>illus</c> (une des 14 du client). Le client montrait
    /// « En ligne » dans l'infobulle d'un serveur fermé ou en maintenance : <see cref="ServerCardBindPatch"/>
    /// remplace ce texte par celui de l'état réel, servi lui aussi.
    ///
    /// Journal : « [Astresang] Serveur 290 : … », « [Astresang] Infobulle du serveur … ».
    /// </remarks>
    internal static class ListeServeurs
    {
        private static readonly Dictionary<int, Identite.Serveur> _parId = new Dictionary<int, Identite.Serveur>();
        private static readonly HashSet<int> _journalises = new HashSet<int>();
        private static float _prochain;
        private static bool _erreurVue;

        internal static void Preparer()
        {
            _parId.Clear();
            foreach (var s in Identite.Serveurs) _parId[s.Id] = s;
        }

        internal static void Appliquer(ServerData donnees)
        {
            if (donnees == null || !_parId.TryGetValue(donnees.id, out var servi)) return;
            string avant = donnees.m_name;

            if (servi.Nom.Length > 0)
            {
                if (donnees.m_name != servi.Nom) donnees.m_name = servi.Nom;
                AstresangRenames.AddName(donnees.nameId, servi.Nom);
            }
            if (servi.Description.Length > 0 && int.TryParse(donnees.commentId, out int cleDescription) && cleDescription != 0)
                AstresangRenames.AddName(cleDescription, servi.Description);
            if (!string.IsNullOrEmpty(servi.Illustration) && donnees.illus != servi.Illustration)
                donnees.illus = servi.Illustration;

            if (_journalises.Add(donnees.id))
                MelonLogger.Msg($"Serveur {donnees.id} ({servi.Role}) : « {avant} » -> « {donnees.m_name} », " +
                                $"description sous la clé {donnees.commentId}, illustration « {donnees.illus} ».");
        }

        /// <summary>Dès que les données du client sont chargées, puis toutes les 2 s (il peut les recharger).</summary>
        internal static void TryApply()
        {
            if (UnityEngine.Time.realtimeSinceStartup < _prochain) return;
            _prochain = UnityEngine.Time.realtimeSinceStartup + 2f;
            try
            {
                var racine = Il2CppCore.DataCenter.DataCenterModule.serversDataRoot;
                if (racine == null) return;
                foreach (int id in _parId.Keys) Appliquer(racine.GetServerById(id));
            }
            catch (Exception ex)
            {
                if (!_erreurVue) { _erreurVue = true; MelonLogger.Warning($"Liste des serveurs pas encore prête : {ex.Message}"); }
            }
        }

        /// <summary>Le texte de l'état, ou null pour garder celui du client (serveur ouvert).</summary>
        internal static string TexteEtat(int etat)
            => etat != 0 && Identite.Etats.TryGetValue(etat, out string texte) ? texte : null;
    }

    [HarmonyPatch(typeof(ServersDataRoot), "GetServerById")]
    public static class ServerByIdPatch
    {
        public static void Postfix(ServerData __result)
        {
            try { ListeServeurs.Appliquer(__result); }
            catch (Exception ex) { MelonLogger.Error($"GetServerById : {ex.Message}"); }
        }
    }

    /// <summary>
    /// L'infobulle du point d'état d'une carte de serveur. Pendant <c>ServerCard.Bind</c> d'un serveur
    /// fermé ou en maintenance, le texte « En ligne » demandé par clé est remplacé par celui de l'état
    /// (<see cref="TexteEnCours"/>, lu par <see cref="LocalizedKeyPatch"/>) ; et l'infobulle native
    /// de l'icône d'état reçoit le même texte.
    /// </summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Auth.ServerCard), "Bind")]
    public static class ServerCardBindPatch
    {
        [ThreadStatic] internal static string TexteEnCours;
        private static readonly HashSet<int> _vus = new HashSet<int>();

        public static void Prefix(Il2CppCore.UILogic.Auth.ServerInformation serverInformation)
        {
            TexteEnCours = null;
            try
            {
                if (serverInformation?.serverWrapper == null) return;
                TexteEnCours = ListeServeurs.TexteEtat((int)serverInformation.serverWrapper.dbnm);
            }
            catch { }
        }

        public static void Postfix(Il2CppCore.UILogic.Auth.ServerCard __instance, Il2CppCore.UILogic.Auth.ServerInformation serverInformation)
        {
            string texte = TexteEnCours;
            TexteEnCours = null;
            if (texte == null) return;
            try
            {
                var icone = __instance.m_binding?.icon_status;
                if (icone != null) icone.tooltip = texte;
                if (_vus.Add(serverInformation.id))
                    MelonLogger.Msg($"Infobulle du serveur {serverInformation.id} : « {texte} ».");
            }
            catch (Exception ex) { MelonLogger.Warning($"Infobulle du serveur : {ex.Message}"); }
        }
    }

    /// <summary>Les textes d'interface demandés par clé pendant <see cref="ServerCardBindPatch"/>.</summary>
    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(string) })]
    public static class LocalizedKeyPatch
    {
        public static void Postfix(string key, ref string __result)
        {
            if (ServerCardBindPatch.TexteEnCours != null && key != null && key.StartsWith("ui.server.state.", StringComparison.Ordinal))
                __result = ServerCardBindPatch.TexteEnCours;
        }
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "Localized", new Type[] { typeof(string) })]
    public static class LocalizedKeyPatch2
    {
        public static void Postfix(string key, ref string __result) => LocalizedKeyPatch.Postfix(key, ref __result);
    }

    /// <summary>
    /// L'interface traduit ses textes par <c>LocalizedStringUtilities.GetLocalized</c> sans repasser
    /// par <c>ServerData.name</c> ni par l'accessor : on y remplace les clés de AstresangRenames.NameByTextKey
    /// (noms et descriptions des serveurs, monnaie, marchands). Venu de Class1.cs.
    /// </summary>
    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(int) })]
    public static class GetLocalizedIntPatch
    {
        public static void Postfix(int key, ref string __result) => TextesParCle.Remplacer(key, ref __result);
    }

    [HarmonyPatch(typeof(Il2CppCore.Localization.LocalizedStringUtilities), "GetLocalized", new Type[] { typeof(uint) })]
    public static class GetLocalizedUIntPatch
    {
        public static void Postfix(uint key, ref string __result) => TextesParCle.Remplacer(unchecked((int)key), ref __result);
    }

    public static class TextesParCle
    {
        private static bool _erreurVue;

        public static void Remplacer(int key, ref string texte)
        {
            try
            {
                if (AstresangRenames.NameByTextKey.TryGetValue(key, out string nouveau) && !string.IsNullOrEmpty(nouveau))
                    texte = nouveau;
            }
            catch (Exception ex)
            {
                if (!_erreurVue) { _erreurVue = true; MelonLogger.Error($"GetLocalized : {ex.Message}"); }
            }
        }
    }
}

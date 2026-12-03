using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D4-13, IV.16, S7.5) : « Voir le profil » du menu d'un joueur ouvre son profil sur le site d'Astresang.
    /// Ce que ça change : le clic sur « Voir le profil » (<c>PlayerMenuMaker.OnShowProfile</c>, clic droit sur un joueur) ouvre
    /// dans le navigateur <c>&lt;adresse du site&gt;/profil/&lt;nom du personnage&gt;</c> au lieu de la page d'Ankama. Le profil
    /// garde les réglages de confidentialité du joueur : c'est le site qui choisit ce qui se montre.
    /// L'adresse vient du serveur (canal du mod, sujet <c>voir-profil</c> : <c>{actif, adresse}</c>, module <c>Profil</c>), jamais
    /// écrite ici. Serveur muet ou interrupteur coupé : le jeu garde son geste d'origine (vers Ankama, bloqué par ZeroAnkama).
    /// Le lien passe par <c>Application.OpenURL</c>, donc par la garde de ZeroAnkama (l'hôte du site doit y être permis).
    /// Journal : « [Astresang] VoirProfil : patch posé » / « … : profil ouvert : &lt;nom&gt; » / la raison d'un refus.
    /// La vraie fenêtre en jeu (Maj + P) viendra plus tard (IV.16).
    /// Pas encore vu en jeu (D4-13 tourne sans le jeu) : ligne « avec-jeu » dans developpement\ESSAIS-BETA.md.
    /// </summary>
    internal static class VoirProfil
    {
        private const string TypeMenu = "Il2CppCore.UILogic.Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker";
        private const string Methode = "OnShowProfile";

        private static MelonLogger.Instance _log;
        private static volatile ReglagesVoirProfil _r = new ReglagesVoirProfil();
        private static int _branche;

        /// <summary>Appelé une fois au démarrage du mod (une ligne dans <c>Class1.cs</c>).</summary>
        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            _log = log;
            var menu = AccessTools.TypeByName(TypeMenu);
            var cible = menu == null ? null : AccessTools.Method(menu, Methode);
            if (cible == null)
            {
                Commun.RegistrePatchs.Noter("VoirProfil", "PlayerMenuMaker." + Methode, false, menu == null ? "type absent" : "méthode absente");
                log.Msg("VoirProfil : rien posé (menu du joueur introuvable).");
                return;
            }
            try
            {
                harmony.Patch(cible, prefix: new HarmonyMethod(typeof(VoirProfil).GetMethod(nameof(AvantVoirProfil), BindingFlags.Static | BindingFlags.NonPublic)));
                Commun.RegistrePatchs.Noter("VoirProfil", "PlayerMenuMaker." + Methode, true);
                log.Msg("VoirProfil : patch posé.");
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("VoirProfil", "PlayerMenuMaker." + Methode, false, ex.Message);
                log.Warning($"VoirProfil : patch refusé ({ex.GetType().Name}).");
                return;
            }
            Task.Run(LireReglages);
        }

        private static void LireReglages()
        {
            string json = null;
            for (int essai = 1; essai <= 3 && json == null; essai++)
            {
                json = Commun.CanalServeur.Lire(ReglagesVoirProfil.Sujet, frais: true);
                if (json == null) Thread.Sleep(5000);
            }
            var r = ReglagesVoirProfil.Lire(json);
            _r = r;
            _log?.Msg($"VoirProfil : {(r.Actif ? "ouvre le profil du site (" + r.Adresse + ")" : "coupé (geste d'origine du jeu)")}" +
                      $" ({(r.DuServeur ? "réglages du serveur" : "serveur muet")}).");
        }

        /// <summary>Le clic « Voir le profil » : ouvre le profil du site ; le geste d'origine ne part pas.</summary>
        private static bool AvantVoirProfil(object __instance)
        {
            try
            {
                var t = Traverse.Create(__instance);
                string nom = (t.Property("m_playerName").GetValue() ?? t.Field("m_playerName").GetValue()) as string;
                string adresse = _r.AdresseDe(nom);
                if (adresse == null) return true;
                UnityEngine.Application.OpenURL(adresse);
                _log?.Msg($"VoirProfil : profil ouvert : {nom}");
                return false;
            }
            catch (Exception ex)
            {
                _log?.Warning($"VoirProfil : clic non intercepté ({ex.GetType().Name}) ; geste d'origine laissé.");
                return true;
            }
        }
    }
}

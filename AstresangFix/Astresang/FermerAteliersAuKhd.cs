using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-107) : quand le serveur ferme l'échange (message <c>khd</c>), le jeu ferme aussi pour de vrai
    /// les fenêtres d'atelier qui n'ont pas de croix (table de forgemagie surtout).
    /// <para>Pourquoi : sur un <c>khd</c>, ce client remet seulement à zéro son état d'atelier (<c>emc.zpa</c>, rétro-ingénierie
    /// de l'étape D1b-106) ; la fenêtre SmithMagic, elle, ne s'abonne pas à la fin d'échange (contrairement au concasseur,
    /// à l'échange, aux coffres ou à la boutique) : elle reste affichée, le jeu la croit ouverte et n'en rouvre plus d'autre.
    /// Le patch suit les fenêtres d'atelier ouvertes (<c>OnEnable</c> / <c>OnDisable</c>) et, peu après un <c>khd</c>, ferme
    /// celles qui sont encore ouvertes comme le jeu le fait lui-même (<c>Toggle(false)</c>, ce qu'appelle la forge à deux
    /// sur la même fin d'échange).</para>
    /// <para>Réglages : <c>UserData\MelonPreferences.cfg</c>, catégorie <c>[FermerAteliers]</c> (Actif, Fenetres, Accroches,
    /// DelaiMs, Methode). Chaque accroche se pose dans un <c>try</c> : une cible absente est notée, le reste du mod continue.
    /// Aucun texte n'est montré au joueur.</para>
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] FermerAteliers : prêt (n fenêtre(s) suivie(s), m accroche(s) au khd). », puis à chaque
    /// fermeture « [Astresang] FermerAteliers : khd reçu : fenêtre SmithMagicUi encore ouverte, fermée (Toggle). »
    /// </remarks>
    internal static class FermerAteliersAuKhd
    {
        // Valeurs de repli (les vraies sont dans MelonPreferences.cfg, catégorie FermerAteliers).
        private const string FenetresParDefaut =
            "Il2CppCore.UILogic.SmithMagic.SmithMagicUi|Il2CppCore.UILogic.Crafting.CraftUi|Il2CppCore.UILogic.Crafting.RuneMakerUi";
        private const string AccrochesParDefaut = "Il2Cpp.emc:zpa|Il2Cpp.emr:zta|Il2Cpp.fsm:el";
        private const string MethodeParDefaut = "Toggle";

        private static MelonPreferences_Entry<bool> _actif;
        private static MelonPreferences_Entry<string> _fenetres, _accroches, _methode;
        private static MelonPreferences_Entry<int> _delaiMs;

        private sealed class Ouverte
        {
            public Il2CppObjectBase Ui;
            public long Numero;
        }

        private static readonly Dictionary<IntPtr, Ouverte> Ouvertes = new Dictionary<IntPtr, Ouverte>();
        private static long _numero;     // chaque ouverture reçoit un numéro croissant
        private static long _khdJusqua = -1; // un khd vu : fermer les fenêtres ouvertes jusqu'à ce numéro
        private static float _fermerA;
        private static bool _branche;

        /// <summary>Étape D1b-117 : vrai le temps de fermer une fenêtre dont le serveur a déjà fini l'échange (voir <see cref="AtelierResteOuvert"/>).</summary>
        internal static bool EnFermeture { get; private set; }

        internal static void Brancher()
        {
            if (_branche) return;
            _branche = true;
            try
            {
                var c = MelonPreferences.CreateCategory("FermerAteliers", "Astresang : fermer les fenêtres d'atelier quand le serveur ferme l'échange (khd)");
                _actif = c.CreateEntry("Actif", true, "Étape D1b-107 : fermer à l'écran les fenêtres d'atelier encore ouvertes après un khd du serveur.");
                _fenetres = c.CreateEntry("Fenetres", FenetresParDefaut, "Types des fenêtres d'atelier suivies (nom complet du type du mod, séparés par |).");
                _accroches = c.CreateEntry("Accroches", AccrochesParDefaut, "Gestionnaires de fin d'échange du jeu écoutés (Type:méthode, séparés par |) : khd de l'atelier, de l'échange, fin d'échange des métiers.");
                _delaiMs = c.CreateEntry("DelaiMs", 150, "Attente après le khd avant de fermer (ms) : le jeu ferme d'abord lui-même ce qu'il sait fermer.");
                _methode = c.CreateEntry("Methode", MethodeParDefaut, "Méthode de la fenêtre appelée avec « false » pour la fermer.");

                var harmony = new HarmonyLib.Harmony("AstresangFix.Astresang.FermerAteliers");
                int suivies = 0, accroches = 0;
                foreach (string nom in Liste(_fenetres.Value, FenetresParDefaut))
                {
                    if (Poser(harmony, nom, "OnEnable", nameof(ApresOuverture))) suivies++;
                    Poser(harmony, nom, "OnDisable", nameof(ApresFermeture));
                }
                foreach (string a in Liste(_accroches.Value, AccrochesParDefaut))
                {
                    int i = a.IndexOf(':');
                    if (i <= 0) continue;
                    if (Poser(harmony, a.Substring(0, i), a.Substring(i + 1), nameof(ApresKhd))) accroches++;
                }
                MelonEvents.OnUpdate.Subscribe(ChaqueImage);
                MelonLogger.Msg($"FermerAteliers : prêt ({suivies} fenêtre(s) suivie(s), {accroches} accroche(s) au khd, {(_actif.Value ? "actif" : "coupé")}).");
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("FermerAteliers", "branchement", false, ex.Message);
                MelonLogger.Warning($"FermerAteliers : pas branché ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        private static IEnumerable<string> Liste(string valeur, string repli)
        {
            foreach (string s in (string.IsNullOrWhiteSpace(valeur) ? repli : valeur).Split('|', StringSplitOptions.RemoveEmptyEntries))
                if (s.Trim().Length > 0) yield return s.Trim();
        }

        /// <summary>Un postfix sur une méthode du jeu, dans un try : une cible absente est notée, rien d'autre ne casse.</summary>
        private static bool Poser(HarmonyLib.Harmony harmony, string type, string methode, string postfix)
        {
            string cible = type + "." + methode;
            try
            {
                var t = AccessTools.TypeByName(type) ?? throw new Exception("type absent");
                var m = AccessTools.DeclaredMethod(t, methode) ?? throw new Exception("méthode absente");
                harmony.Patch(m, postfix: new HarmonyMethod(typeof(FermerAteliersAuKhd), postfix));
                Commun.RegistrePatchs.Noter("FermerAteliers", cible, true);
                return true;
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("FermerAteliers", cible, false, ex.Message);
                MelonLogger.Warning($"FermerAteliers : {cible} pas accroché ({ex.Message}).");
                return false;
            }
        }

        private static void ApresOuverture(Il2CppObjectBase __instance)
        {
            try
            {
                if (__instance == null) return;
                Ouvertes[__instance.Pointer] = new Ouverte { Ui = __instance, Numero = ++_numero };
            }
            catch { }
        }

        private static void ApresFermeture(Il2CppObjectBase __instance)
        {
            try { if (__instance != null) Ouvertes.Remove(__instance.Pointer); }
            catch { }
        }

        /// <summary>Étape D1b-117 : le jeu remplit de nouveau cette fenêtre restée affichée (pas de OnEnable) : le khd d'avant ne la concerne plus.</summary>
        internal static void Rouverte(Il2CppObjectBase fenetre)
        {
            if (fenetre != null && Ouvertes.TryGetValue(fenetre.Pointer, out var o)) o.Numero = ++_numero;
        }

        private static void ApresKhd()
        {
            try
            {
                if (_actif == null || !_actif.Value || Ouvertes.Count == 0) return;
                _khdJusqua = _numero; // une fenêtre rouverte après ce khd n'est pas concernée
                _fermerA = Time.realtimeSinceStartup + Math.Max(0, _delaiMs.Value) / 1000f;
            }
            catch { }
        }

        /// <summary>Sur le fil du jeu : le délai passé, ferme les fenêtres d'atelier encore ouvertes au moment du khd.</summary>
        private static void ChaqueImage()
        {
            if (_khdJusqua < 0 || Time.realtimeSinceStartup < _fermerA) return;
            long jusqua = _khdJusqua;
            _khdJusqua = -1;
            foreach (var o in new List<Ouverte>(Ouvertes.Values))
            {
                if (o.Numero > jusqua) continue;
                string nom = o.Ui.GetType().Name;
                try
                {
                    string methode = string.IsNullOrWhiteSpace(_methode.Value) ? MethodeParDefaut : _methode.Value;
                    var m = AccessTools.Method(o.Ui.GetType(), methode, new[] { typeof(bool) })
                            ?? throw new Exception("méthode " + methode + "(bool) absente");
                    EnFermeture = true;
                    try { m.Invoke(o.Ui, new object[] { false }); }
                    finally { EnFermeture = false; }
                    bool fermee = !Ouvertes.ContainsKey(o.Ui.Pointer);
                    Ouvertes.Remove(o.Ui.Pointer);
                    MelonLogger.Msg($"FermerAteliers : khd reçu : fenêtre {nom} encore ouverte, fermée ({methode}{(fermee ? "" : ", sans OnDisable")}).");
                }
                catch (Exception ex)
                {
                    var e = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    Ouvertes.Remove(o.Ui.Pointer);
                    MelonLogger.Warning($"FermerAteliers : khd reçu : fenêtre {nom} pas fermée ({e.GetType().Name} : {e.Message}).");
                }
            }
        }
    }

    /// <summary>
    /// Branche <see cref="FermerAteliersAuKhd"/> au démarrage du mod sans ligne dans <c>Class1.cs</c> : Harmony appelle
    /// <c>Prepare</c> ; elle pose les accroches à la main (chacune dans un try) et répond « non ».
    /// </summary>
    [HarmonyPatch]
    public static class FermerAteliersBranchement
    {
        public static bool Prepare()
        {
            FermerAteliersAuKhd.Brancher();
            return false;
        }
    }
}

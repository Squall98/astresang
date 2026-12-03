using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-50) : un niveau plus bas (commande du staff « .level ») se pose sans ouvrir la
    /// fenêtre de montée.
    /// </summary>
    /// <remarks>
    /// Lu dans le client 3.6.10.11 (dossier de l'étape, <c>essais\b2\wum.c</c>) : le message de montée
    /// <c>kua { f1 niveau }</c> arrive dans <c>ees.nep</c>, qui appelle <c>ees.wum(short niveau)</c>. Celle-ci
    /// écrit le niveau dans le personnage joué (<c>ees.dmkt</c> → <c>eet.dmnk</c> → <c>bb.daty</c>, celui que lit
    /// la jauge d'XP), puis calcule les gains (nouveau − ancien) et ouvre la fenêtre de montée. En baissant, les
    /// gains sont négatifs (« +9494294967 », D1a-19). Ce patch, avant <c>ees.wum</c> : si le niveau reçu est plus
    /// bas que le niveau courant, il pose seulement le niveau et saute le reste (pas de fenêtre). Le serveur
    /// envoie <c>kua</c> en baissant quand le réglage <c>commandes.level_baisse_envoie_kua</c> est à oui ;
    /// le <c>kub</c> qui suit rafraîchit la jauge.
    ///
    /// Journal : « [Astresang] NiveauBaisse : posé (ees.wum) » au démarrage, puis
    /// « [Astresang] NiveauBaisse : niveau 50 → 49 posé sans la fenêtre de montée. » à chaque baisse.
    /// Noms brouillés : relus par réflexion, dans un <c>try</c> ; s'ils manquent, rien n'est patché.
    /// </remarks>
    internal static class NiveauBaisse
    {
        private const string Sujet = "NiveauBaisse";
        private const string Assemblee = "Il2CppCore";
        private const string TypeGestionnaire = "Il2Cpp.ees"; // les types sans espace de noms sont rangés sous Il2Cpp
        private const string Methode = "wum";
        private const string ChampService = "dmkt";   // ees → eet (personnage joué)
        private const string ChampFiche = "dmnk";     // eet → bb (fiche de base)
        private const string ChampNiveau = "daty";    // bb → int niveau

        private static MelonLogger.Instance _log;
        private static PropertyInfo _service, _fiche, _niveau;

        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            _log = log;
            string cible = $"ees.{Methode}";
            try
            {
                var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == Assemblee)
                          ?? throw new InvalidOperationException($"assemblée {Assemblee} absente");
                // Par son nom complet (sans espace de noms) : GetTypes() plante sur les assemblées interop
                // (un type qui ne se charge pas fait tout tomber, vu le 21/11/2026).
                var t = asm.GetType(TypeGestionnaire, false)
                        ?? throw new InvalidOperationException($"type {TypeGestionnaire} absent");
                var m = t.GetMethod(Methode, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                                    new[] { typeof(short) }, null)
                        ?? throw new InvalidOperationException($"méthode {cible}(short) absente");
                _service = Prop(t, ChampService);
                _fiche = Prop(_service.PropertyType, ChampFiche);
                _niveau = Prop(_fiche.PropertyType, ChampNiveau);

                var avant = new HarmonyMethod(typeof(NiveauBaisse).GetMethod(nameof(Avant), BindingFlags.Static | BindingFlags.NonPublic));
                harmony.Patch(m, prefix: avant);   // relevé ensuite par RegistrePatchs.Relever
                _log?.Msg($"[Astresang] {Sujet} : posé ({cible}).");
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter(Sujet, cible, false, ex.Message);
                _log?.Warning($"[Astresang] {Sujet} : pas posé ({ex.Message}).");
            }
        }

        private static PropertyInfo Prop(Type t, string nom)
            => t.GetProperty(nom, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
               ?? throw new InvalidOperationException($"champ {t.Name}.{nom} absent");

        /// <summary>Avant ees.wum : en baissant, pose le niveau et saute la fenêtre de montée.</summary>
        private static bool Avant(object __instance, short __0)
        {
            try
            {
                object service = _service?.GetValue(__instance);
                object fiche = service == null ? null : _fiche.GetValue(service);
                if (fiche == null) return true;
                int ancien = (int)_niveau.GetValue(fiche);
                int nouveau = __0;
                if (nouveau >= ancien) return true;   // montée (ou même niveau) : le jeu fait comme d'habitude
                _niveau.SetValue(fiche, nouveau);
                _log?.Msg($"[Astresang] {Sujet} : niveau {ancien} → {nouveau} posé sans la fenêtre de montée.");
                return false;
            }
            catch (Exception ex)
            {
                _log?.Warning($"[Astresang] {Sujet} : {ex.Message} (le jeu fait comme d'habitude).");
                return true;
            }
        }
    }
}

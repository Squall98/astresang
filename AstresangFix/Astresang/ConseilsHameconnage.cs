using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
#if NET6_0 // Les tests .NET 10 compilent la sélection des clés sans charger le client.
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppCore.DataCenter.Metadata.Communication;
using Il2CppCore.Localization;
using MelonLoader;
#endif

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Cache les conseils de sécurité qui dirigent vers Ankama, par clé de localisation.
    /// Retire aussi ces conseils du tirage périodique, avant la création de leur ligne de chat.
    /// Source des clés numériques : InfoMessagesDataRoot et I18n du client 3.6.10.11.
    /// Journal : « [Astresang] ConseilsHameconnage : premier conseil masqué. » et
    /// « [Astresang] ConseilsHameconnage : conseils périodiques écartés du chat (… sur …). »
    /// </summary>
    internal static class ConseilsHameconnage
    {
        private static readonly HashSet<uint> ClesNumeriques = new();
        private static readonly HashSet<string> ClesNommees = new(StringComparer.Ordinal);
        private static readonly Dictionary<int, uint> ClesDesConseilsPeriodiques = new();

        static ConseilsHameconnage()
        {
            using var flux = typeof(ConseilsHameconnage).Assembly.GetManifestResourceStream("conseils-hameconnage.json");
            using var json = JsonDocument.Parse(flux);
            foreach (var conseil in json.RootElement.GetProperty("conseilsPeriodiques").EnumerateObject())
            {
                int id = int.Parse(conseil.Name, CultureInfo.InvariantCulture);
                uint cle = conseil.Value.GetUInt32();
                ClesDesConseilsPeriodiques.Add(id, cle);
                ClesNumeriques.Add(cle);
            }
            foreach (var cle in json.RootElement.GetProperty("clesNommees").EnumerateArray())
                ClesNommees.Add(cle.GetString());
        }

        internal static bool Masquer(uint cle) => ClesNumeriques.Contains(cle);

        internal static bool Masquer(string cle)
            => ClesNommees.Contains(cle)
                || (uint.TryParse(cle, NumberStyles.None, CultureInfo.InvariantCulture, out uint numero) && Masquer(numero));

        internal static List<int> FiltrerConseilsPeriodiques(IEnumerable<int> candidats)
        {
            var permis = new List<int>();
            foreach (int id in candidats)
            {
                if (!ClesDesConseilsPeriodiques.TryGetValue(id, out uint cle) || !Masquer(cle))
                    permis.Add(id);
            }
            return permis;
        }

#if NET6_0
        private static int _premier;

        private static bool Avant(bool masquer, ref string resultat)
        {
            if (!masquer) return true;
            resultat = string.Empty;
            if (Interlocked.Exchange(ref _premier, 1) == 0)
                MelonLogger.Msg("[Astresang] ConseilsHameconnage : premier conseil masqué.");
            return false;
        }

        private static MethodBase[] Localisations(Type typeCle)
        {
            try
            {
                return AccessTools.GetDeclaredMethods(typeof(LocalizedStringUtilities))
                    .Where(m => m.Name == nameof(LocalizedStringUtilities.GetLocalized) && m.IsStatic
                        && m.ReturnType == typeof(string) && m.GetParameters().FirstOrDefault()?.ParameterType == typeCle)
                    .Cast<MethodBase>()
                    .ToArray();
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"[Astresang] ConseilsHameconnage : localisation introuvable ({ex.Message}).");
                return Array.Empty<MethodBase>();
            }
        }

        [HarmonyPatch]
        private static class LocalisationEntiere
        {
            private static readonly MethodBase[] Cibles = Localisations(typeof(int));
            [HarmonyPrepare] private static bool Preparer() => Cibles.Length > 0;
            [HarmonyTargetMethods] private static IEnumerable<MethodBase> Methodes() => Cibles;
            [HarmonyPrefix] private static bool Prefixe(int __0, ref string __result)
                => Avant(__0 > 0 && Masquer((uint)__0), ref __result);
        }

        [HarmonyPatch]
        private static class LocalisationNonSignee
        {
            private static readonly MethodBase[] Cibles = Localisations(typeof(uint));
            [HarmonyPrepare] private static bool Preparer() => Cibles.Length > 0;
            [HarmonyTargetMethods] private static IEnumerable<MethodBase> Methodes() => Cibles;
            [HarmonyPrefix] private static bool Prefixe(uint __0, ref string __result)
                => Avant(Masquer(__0), ref __result);
        }

        [HarmonyPatch]
        private static class LocalisationNommee
        {
            private static readonly MethodBase[] Cibles = Localisations(typeof(string));
            [HarmonyPrepare] private static bool Preparer() => Cibles.Length > 0;
            [HarmonyTargetMethods] private static IEnumerable<MethodBase> Methodes() => Cibles;
            [HarmonyPrefix] private static bool Prefixe(string __0, ref string __result)
                => Avant(Masquer(__0), ref __result);
        }

        // Ce getter sert aussi le texte déjà en cache, sans repasser par GetLocalized.
        [HarmonyPatch]
        private static class TexteDeLInfo
        {
            private static MethodBase _cible;

            [HarmonyPrepare]
            private static bool Preparer()
            {
                try { return (_cible = AccessTools.PropertyGetter(typeof(InfoMessageData), "text")) != null; }
                catch (Exception ex)
                {
                    MelonLogger.Warning($"[Astresang] ConseilsHameconnage : texte d’information introuvable ({ex.Message}).");
                    return false;
                }
            }

            [HarmonyTargetMethod] private static MethodBase Methode() => _cible;
            [HarmonyPrefix] private static bool Prefixe(InfoMessageData __instance, ref string __result)
                => Avant(Masquer(__instance.textId), ref __result);
        }

        [HarmonyPatch]
        private static class ConseilsPeriodiques
        {
            private static MethodBase[] _cibles;
            private static int _premiereExclusion;

            [HarmonyPrepare]
            private static bool Preparer()
            {
                try
                {
                    // ruq contient une copie native intégrée de Start dans le client 3.6.10.11.
                    var lancement = AccessTools.DeclaredMethod(typeof(hbc), "ruq", Type.EmptyTypes);
                    var demarrage = AccessTools.DeclaredMethod(typeof(hbn), "Start", Type.EmptyTypes);
                    _cibles = new MethodBase[] { lancement, demarrage }
                        .Where(methode => methode != null)
                        .ToArray();

                    if (lancement == null || demarrage == null)
                        MelonLogger.Warning("[Astresang] ConseilsHameconnage : démarrage des conseils périodiques partiellement ou totalement introuvable.");
                    return _cibles.Length > 0;
                }
                catch (Exception ex)
                {
                    MelonLogger.Warning($"[Astresang] ConseilsHameconnage : démarrage des conseils périodiques introuvable ({ex.Message}).");
                    return false;
                }
            }

            [HarmonyTargetMethods] private static IEnumerable<MethodBase> Methodes() => _cibles;

            [HarmonyPrefix]
            private static void Prefixe(out Il2CppStructArray<float> __state)
            {
                __state = null;
                // Le préfixe précède aussi la vérification native du constructeur statique.
                IL2CPP.il2cpp_runtime_class_init(Il2CppClassPointerStore<hbn>.NativeClassPtr);
                var candidats = hbn.eatf;
                if (candidats == null || candidats.Length == 0) return;

                // Le tirage ne contient que des identifiants d'avertissement de type 1.
                var permis = FiltrerConseilsPeriodiques(candidats);
                int exclus = candidats.Length - permis.Count;
                if (exclus == 0) return;

                if (permis.Count == 0)
                {
                    // Start et ruq comparent le compteur au nombre de délais avant tout tirage.
                    // Aucun lancement durant cet appel, puis le finaliseur restitue les délais.
                    __state = hbn.eate;
                    hbn.eate = new Il2CppStructArray<float>(0);
                }
                else
                {
                    hbn.eatf = new Il2CppStructArray<int>(permis.ToArray());
                }

                if (Interlocked.Exchange(ref _premiereExclusion, 1) == 0)
                    MelonLogger.Msg($"[Astresang] ConseilsHameconnage : conseils périodiques écartés du chat ({exclus} sur {candidats.Length}).");
            }

            [HarmonyFinalizer]
            private static void Finaliser(Il2CppStructArray<float> __state)
            {
                if (__state != null) hbn.eate = __state;
            }
        }
#endif
    }
}

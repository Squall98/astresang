using System;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang.Identite
{
    /// <summary>
    /// Astresang (étape D1a-21) : une astuce sur l'écran de chargement, tirée au hasard parmi celles
    /// que sert le serveur [S3.8 ; textes validés en D1a-09].
    /// </summary>
    /// <remarks>
    /// L'écran de chargement de Dofus 3.6 n'a pas de place pour un texte (une image et des lignes de
    /// journal, BILAN de D1a-09) : on lui ajoute un <c>Label</c> (UI Toolkit), en bas et au milieu,
    /// changé à chaque affichage. Le serveur ne sert que les astuces vraies aujourd'hui
    /// (réglage <c>identite.astuces.moments</c>).
    ///
    /// Journal : « [Astresang] Astuce : … ».
    /// </remarks>
    // ShowLoadingScreen (appelé par le jeu) passe par SetLoadingScreenVisible ; Display ne sert pas (vu en jeu).
    [HarmonyPatch(typeof(Il2CppCore.UILogic.LoadingScreen.LoadingScreenUI), "SetLoadingScreenVisible")]
    public static class Astuces
    {
        internal const string NomDuTexte = "astresang-astuce";
        private static readonly System.Random _hasard = new System.Random();
        private static int _derniere = -1;

        public static void Postfix(Il2CppCore.UILogic.LoadingScreen.LoadingScreenUI __instance, bool visible)
        {
            if (!visible) return;
            try
            {
                int nombre = Identite.AstucesServies.Count;
                var racine = __instance?.m_root;
                if (nombre == 0 || racine == null) return;

                var texte = racine.Q<Label>(NomDuTexte, (string)null);
                if (texte == null)
                {
                    texte = new Label { name = NomDuTexte, pickingMode = PickingMode.Ignore };
                    var style = texte.style;
                    style.position = new StyleEnum<Position>(Position.Absolute);
                    style.left = new StyleLength(new Length(10f, LengthUnit.Percent));
                    style.right = new StyleLength(new Length(10f, LengthUnit.Percent));
                    style.bottom = new StyleLength(new Length(9f, LengthUnit.Percent));
                    style.unityTextAlign = new StyleEnum<TextAnchor>(TextAnchor.MiddleCenter);
                    style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
                    style.fontSize = new StyleLength(20f);
                    style.color = new StyleColor(new Color(0.96f, 0.92f, 0.82f, 1f));
                    style.unityTextOutlineColor = new StyleColor(new Color(0f, 0f, 0f, 0.85f));
                    style.unityTextOutlineWidth = new StyleFloat(0.15f);
                    racine.Add(texte);
                }

                int i = _hasard.Next(nombre);
                if (nombre > 1 && i == _derniere) i = (i + 1) % nombre;
                _derniere = i;
                texte.text = Identite.AstucesServies[i];
                texte.BringToFront();
                MelonLogger.Msg($"Astuce : {texte.text}");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"Astuce : {ex.Message}");
            }
        }
    }
}

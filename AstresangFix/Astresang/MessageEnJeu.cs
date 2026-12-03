using System;
using System.Collections.Concurrent;
using System.Threading;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape DL-21) : un bandeau qui dit au joueur ce que le mod ne pouvait dire qu'au journal (signalement
    /// refusé, serveur muet). Marche partout, aussi avant l'entrée dans le monde, où le chat n'existe pas.
    /// </summary>
    /// <remarks>
    /// Se dit depuis n'importe quel fil (<see cref="Dire"/> par clé de texte, <see cref="Montrer"/> pour une phrase du
    /// serveur) ; il est posé et retiré sur le fil de l'image, par-dessus l'interface, sans prendre les clics.
    /// Journal : « [Astresang] MessageEnJeu : affiché « … » ».
    /// </remarks>
    internal static class MessageEnJeu
    {
        private const string Nom = "astresang-message";

        private static readonly ConcurrentQueue<(string Cle, string Phrase)> EnAttente = new ConcurrentQueue<(string, string)>();
        private static MelonLogger.Instance _log;
        private static VisualElement _bandeau;
        private static DateTime _fin;
        private static bool _ditErreur;
        private static int _branche;

        public static void Brancher(MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            _log = log;
            try
            {
                MelonEvents.OnUpdate.Subscribe(ChaqueImage);
                Commun.RegistrePatchs.Noter("MessageEnJeu", "bandeau (à chaque image)", true);
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("MessageEnJeu", "bandeau (à chaque image)", false, ex.Message);
            }
        }

        public static void Dire(string cle) => EnAttente.Enqueue((cle, null));

        /// <summary>La phrase du serveur si elle existe, sinon le texte de la clé.</summary>
        public static void Montrer(string phrase, string cleSinon)
            => EnAttente.Enqueue((cleSinon, string.IsNullOrWhiteSpace(phrase) ? null : phrase.Trim()));

        private static void ChaqueImage()
        {
            try
            {
                if (_bandeau != null && DateTime.UtcNow >= _fin)
                {
                    _bandeau.RemoveFromHierarchy();
                    _bandeau = null;
                }
                if (EnAttente.IsEmpty) return;
                var racine = Racine();
                if (racine == null) return; // pas encore d'interface : le message attend
                if (!EnAttente.TryDequeue(out var m)) return;

                var r = Commun.ClientServi.Actuels;
                string phrase = m.Phrase ?? r.Texte(m.Cle, Commun.ClientServi.Langue());
                _bandeau?.RemoveFromHierarchy();
                _bandeau = Fabriquer(phrase);
                racine.Add(_bandeau);
                _bandeau.BringToFront();
                _fin = DateTime.UtcNow.AddSeconds(r.SecondesMessage);
                _log?.Msg($"MessageEnJeu : affiché « {phrase} ».");
            }
            catch (Exception ex)
            {
                if (_ditErreur) return;
                _ditErreur = true;
                _log?.Warning($"MessageEnJeu : affichage impossible ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        /// <summary>La racine du panneau le plus haut de l'interface du jeu.</summary>
        private static VisualElement Racine()
        {
            VisualElement meilleure = null;
            float haut = float.MinValue;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<UIDocument>()))
            {
                var doc = o?.TryCast<UIDocument>();
                var arbre = doc?.rootVisualElement?.panel?.visualTree;
                if (arbre == null) continue;
                var reglages = doc.panelSettings;
                float ordre = reglages != null ? reglages.sortingOrder : 0f;
                if (meilleure != null && ordre <= haut) continue;
                meilleure = arbre;
                haut = ordre;
            }
            return meilleure;
        }

        private static VisualElement Fabriquer(string phrase)
        {
            var cadre = new VisualElement { name = Nom };
            cadre.pickingMode = PickingMode.Ignore;
            cadre.style.position = new StyleEnum<Position>(Position.Absolute);
            cadre.style.left = new StyleLength(0f);
            cadre.style.right = new StyleLength(0f);
            cadre.style.top = new StyleLength(90f);
            cadre.style.alignItems = new StyleEnum<Align>(Align.Center);

            var l = new Label { name = Nom + "-texte", text = phrase };
            l.pickingMode = PickingMode.Ignore;
            l.style.maxWidth = new StyleLength(760f);
            l.style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
            l.style.fontSize = new StyleLength(18f);
            l.style.unityTextAlign = new StyleEnum<TextAnchor>(TextAnchor.MiddleCenter);
            l.style.color = new StyleColor(new Color(1f, 0.95f, 0.86f, 1f));
            l.style.backgroundColor = new StyleColor(new Color(0.10f, 0.07f, 0.09f, 0.94f));
            l.style.paddingTop = new StyleLength(12f);
            l.style.paddingBottom = new StyleLength(12f);
            l.style.paddingLeft = new StyleLength(20f);
            l.style.paddingRight = new StyleLength(20f);
            cadre.Add(l);
            return cadre;
        }
    }
}

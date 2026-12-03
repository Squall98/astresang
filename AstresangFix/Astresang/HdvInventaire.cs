using System;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-22, décisions IV.3 et RF.3) : l'inventaire s'ouvre pendant que l'hôtel de
    /// vente est ouvert, et un double-clic sur un objet de l'inventaire le met dans l'HDV (fenêtre
    /// « Vendre » : l'objet est choisi pour la vente ; fenêtre « Acheter » : l'objet est cherché),
    /// exactement comme un clic sur l'objet dans la liste de l'HDV.
    /// </summary>
    /// <remarks>
    /// <para>Le jeu refuse l'inventaire sans rien dire quand une fenêtre de commerce ou de stockage est
    /// ouverte : règle <c>fwy.bdns</c> (RVA 0x1D3DFC0, carte du client, mission 7). Le patch ne lève le
    /// refus que si les seules fenêtres ouvertes sont celles de l'HDV ; banque, coffre, échange, boutique,
    /// etc. gardent le refus du jeu.</para>
    /// <para>Double-clic : <c>EquipmentBehavior.OnSelectItem</c> (équiper ou utiliser) est
    /// détourné, HDV ouvert seulement, vers <c>BidHouseBehavior.OnSelectItem</c> de l'inventaire intégré
    /// à l'HDV (il envoie au bus du jeu le message que l'HDV écoute).</para>
    /// <para>Place (suite du 20/11/2026) : le sac ouvert pendant l'HDV se pose à côté de lui au lieu de le
    /// recouvrir (<see cref="HdvInventairePlace"/> : à droite, sinon à gauche), et reprend sa place quand il se
    /// ferme. Réglages : <c>UserData\MelonPreferences.cfg</c>, catégorie <c>[HdvInventaire]</c> (<c>ACote</c>,
    /// <c>Marge</c>).</para>
    /// <para>Journal du jeu, une fois chacun : « [Astresang] HdvInventaire : inventaire ouvert avec
    /// l'HDV », « [Astresang] HdvInventaire : double-clic envoyé à l'HDV » et « [Astresang] HdvInventaire :
    /// sac posé à côté de l'HDV (décalage N) ».</para>
    /// </remarks>
    public static class HdvInventaire
    {
        /// <summary>Le comportement de l'inventaire intégré à l'HDV, tant que l'HDV est ouvert.</summary>
        internal static Il2CppCore.UILogic.Inventory.Behaviours.BidHouseBehavior Hdv;

        /// <summary>Le hub des fenêtres de stockage (vu à la dernière ouverture d'inventaire).</summary>
        internal static Il2Cpp.fwy Hub;

        /// <summary>La fenêtre de l'HDV, tant qu'elle est ouverte (pour sa place à l'écran).</summary>
        internal static Il2CppCore.UILogic.TradeCenter.AuctionHouseUI FenetreHdv;

        private static bool _ditInventaire, _ditDoubleClic, _ditErreur, _ditPlace;

        // ─── Réglages (valeurs de repli ; les vraies sont dans MelonPreferences.cfg) ─────────────
        private const bool ACoteRepli = true;
        private const float MargeRepli = 8f;
        private const int ImagesMaxRepli = 120, ImagesStablesRepli = 3;

        private static MelonPreferences_Entry<bool> _aCote;
        private static MelonPreferences_Entry<float> _marge;
        private static bool _reglagesLus;

        private static void LireReglages()
        {
            if (_reglagesLus) return;
            _reglagesLus = true;
            try
            {
                var c = MelonPreferences.CreateCategory("HdvInventaire", "Astresang : inventaire ouvert avec l'hôtel de vente");
                _aCote = c.CreateEntry("ACote", ACoteRepli, "Poser le sac à côté de l'HDV (au lieu de par-dessus) quand il s'ouvre avec lui.");
                _marge = c.CreateEntry("Marge", MargeRepli, "Écart entre l'HDV et le sac, en points de l'écran du jeu.");
            }
            catch (Exception ex) { Erreur("réglages", ex); }
        }

        private static bool ACote { get { LireReglages(); return _aCote?.Value ?? ACoteRepli; } }
        private static float Marge { get { float m = _marge?.Value ?? MargeRepli; return m < 0f || float.IsNaN(m) ? MargeRepli : m; } }

        // ─── Place du sac ─────────────────────────────────────────────────────────────────────

        private static VisualElement _sacAPlacer, _sacPlace;
        private static StyleLength _gaucheDuJeu;
        private static int _images, _stables;
        private static float _dernierX = float.NaN;
        private static bool _abonne;

        /// <summary>Le sac vient de s'ouvrir : s'il s'ouvre avec l'HDV, on le placera quand sa taille sera connue.</summary>
        internal static void SacOuvert(VisualElement racine)
        {
            if (racine == null || !ACote) return;
            if (Hdv == null || FenetreHdv == null) return;
            if (Hub != null && !SeulementHdv(Hub)) return;
            _sacAPlacer = racine;
            _images = 0;
            _stables = 0;
            _dernierX = float.NaN;
            if (!_abonne)
            {
                _abonne = true;
                MelonEvents.OnUpdate.Subscribe(ChaqueImage);
            }
        }

        /// <summary>Le sac ou l'HDV se ferme : le sac reprend la place que le jeu lui donnait.</summary>
        internal static void Rendre()
        {
            _sacAPlacer = null;
            var sac = _sacPlace;
            _sacPlace = null;
            if (sac == null) return;
            try { sac.style.left = _gaucheDuJeu; }
            catch (Exception ex) { Erreur("place rendue", ex); }
        }

        /// <summary>Chaque image, tant qu'un sac attend : on attend que le jeu ait fini de le poser, puis on le décale.</summary>
        private static void ChaqueImage()
        {
            var sac = _sacAPlacer;
            if (sac == null) return;
            try
            {
                if (++_images > ImagesMaxRepli || FenetreHdv == null) { _sacAPlacer = null; return; }
                var hdv = FenetreHdv.fktr;
                if (hdv == null || sac.panel == null || hdv.panel == null) return;
                Rect s = sac.worldBound, h = hdv.worldBound;
                if (float.IsNaN(s.x) || s.width <= 0f || h.width <= 0f) return;
                // Le jeu pose la fenêtre après coup (SetUiPosition est asynchrone) : attendre qu'elle ne bouge plus.
                if (s.x == _dernierX) _stables++; else { _stables = 0; _dernierX = s.x; }
                if (_stables < ImagesStablesRepli) return;
                _sacAPlacer = null;

                float ecran = sac.panel.visualTree.worldBound.width;
                float dx = HdvInventairePlace.Decalage(h.x, h.width, s.x, s.width, ecran, Marge);
                if (dx == 0f) return;

                // Le décalage est dans les coordonnées de l'écran ; style.left dans celles du parent.
                var parent = sac.parent;
                float dxLocal = parent == null ? dx
                    : parent.WorldToLocal(new Vector2(s.x + dx, s.y)).x - parent.WorldToLocal(new Vector2(s.x, s.y)).x;
                float gauche = sac.resolvedStyle.left;
                if (float.IsNaN(gauche)) gauche = sac.layout.x;
                if (float.IsNaN(gauche) || float.IsNaN(dxLocal)) return;

                _gaucheDuJeu = sac.style.left;
                _sacPlace = sac;
                sac.style.left = new StyleLength(gauche + dxLocal);
                if (!_ditPlace)
                {
                    _ditPlace = true;
                    MelonLogger.Msg($"HdvInventaire : sac posé à côté de l'HDV (décalage {dx:0}).");
                }
            }
            catch (Exception ex)
            {
                _sacAPlacer = null;
                Erreur("place du sac", ex);
            }
        }

        /// <summary>Fenêtres de commerce qui font partie de l'HDV.</summary>
        internal static bool EstHdv(Il2Cpp.fdq.TradeUi ui)
        {
            switch (ui)
            {
                case Il2Cpp.fdq.TradeUi.AuctionHouse:
                case Il2Cpp.fdq.TradeUi.AuctionHouseSell:
                case Il2Cpp.fdq.TradeUi.AuctionHouseConfirmPurchase:
                case Il2Cpp.fdq.TradeUi.AuctionHouseItemsList1:
                case Il2Cpp.fdq.TradeUi.AuctionHouseItemsList2:
                case Il2Cpp.fdq.TradeUi.AuctionHouseItemsList3:
                case Il2Cpp.fdq.TradeUi.AuctionHouseEffectFilter:
                case Il2Cpp.fdq.TradeUi.MarketPrice:
                case Il2Cpp.fdq.TradeUi.DescriptionPopup:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Vrai si une fenêtre de l'HDV est ouverte et aucune autre fenêtre de commerce ni de stockage
        /// (celles que le jeu refuse avec l'inventaire). Faux dans le doute.
        /// </summary>
        internal static bool SeulementHdv(Il2Cpp.fwy hub)
        {
            if (hub == null) return false;

            var stockages = Il2Cpp.fwy.dvzv;
            if (stockages != null)
                foreach (var ui in stockages)
                    if (hub.bdck(ui)) return false;

            var commerce = hub.dvzo?.TryCast<Il2Cpp.fxw>();
            if (commerce == null) return false;
            var fenetres = Il2Cpp.fxw.dwdv;
            if (fenetres == null) return false;

            bool hdv = false;
            foreach (var ui in fenetres)
            {
                if (!commerce.bdck(ui)) continue;
                if (!EstHdv(ui)) return false;
                hdv = true;
            }
            return hdv;
        }

        internal static void Erreur(string ou, Exception ex)
        {
            if (_ditErreur) return;
            _ditErreur = true;
            MelonLogger.Warning($"HdvInventaire : {ou} ({ex.Message}), comportement du jeu gardé.");
        }

        internal static void DireInventaire()
        {
            if (_ditInventaire) return;
            _ditInventaire = true;
            MelonLogger.Msg("HdvInventaire : inventaire ouvert avec l'HDV.");
        }

        internal static void DireDoubleClic()
        {
            if (_ditDoubleClic) return;
            _ditDoubleClic = true;
            MelonLogger.Msg("HdvInventaire : double-clic envoyé à l'HDV.");
        }
    }

    /// <summary>
    /// La règle qui refuse l'inventaire (<c>bdns</c>, accesseur de la propriété <c>fkkd</c> dans le mod) :
    /// levée quand seule l'HDV est ouverte.
    /// </summary>
    [HarmonyPatch(typeof(Il2Cpp.fwy), nameof(Il2Cpp.fwy.fkkd), MethodType.Getter)]
    public static class HdvInventaireReglePatch
    {
        public static void Postfix(Il2Cpp.fwy __instance, ref bool __result)
        {
            try
            {
                HdvInventaire.Hub = __instance;
                if (!__result) return;
                if (!HdvInventaire.SeulementHdv(__instance)) return;
                __result = false;
                HdvInventaire.DireInventaire();
            }
            catch (Exception ex) { HdvInventaire.Erreur("règle de l'inventaire", ex); }
        }
    }

    /// <summary>L'inventaire intégré à l'HDV s'attache : on le garde pour le double-clic.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Inventory.Behaviours.BidHouseBehavior), "Attach")]
    public static class HdvInventaireAttachPatch
    {
        public static void Postfix(Il2CppCore.UILogic.Inventory.Behaviours.BidHouseBehavior __instance)
        {
            HdvInventaire.Hdv = __instance;
        }
    }

    /// <summary>L'HDV se ferme : plus de détour du double-clic.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Inventory.Behaviours.BidHouseBehavior), "Detach")]
    public static class HdvInventaireDetachPatch
    {
        public static void Postfix(Il2CppCore.UILogic.Inventory.Behaviours.BidHouseBehavior __instance)
        {
            if (HdvInventaire.Hdv != null && HdvInventaire.Hdv.Pointer == __instance.Pointer) HdvInventaire.Hdv = null;
        }
    }

    /// <summary>
    /// Double-clic dans l'inventaire du personnage (<c>EquipmentBehavior.OnSelectItem</c>, qui équipe ou
    /// utilise ; un simple clic ne passe pas par là), HDV ouvert : l'objet va à l'HDV.
    /// </summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Inventory.Behaviours.EquipmentBehavior), "OnSelectItem")]
    public static class HdvInventaireDoubleClicPatch
    {
        public static bool Prefix(Il2Cpp.ly target, Il2Cpp.dxh selectMethod)
        {
            try
            {
                var hdv = HdvInventaire.Hdv;
                if (hdv == null || target == null) return true;
                if (HdvInventaire.Hub != null && !HdvInventaire.SeulementHdv(HdvInventaire.Hub)) return true;
                hdv.OnSelectItem(target, selectMethod);
                HdvInventaire.DireDoubleClic();
                return false;
            }
            catch (Exception ex)
            {
                HdvInventaire.Erreur("double-clic", ex);
                return true;
            }
        }
    }

    /// <summary>La fenêtre du sac s'ouvre : à côté de l'HDV s'il est ouvert.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Inventory.Uis.PlayerInventory.PlayerInventoryUi), "OnEnable")]
    public static class HdvInventaireSacOuvertPatch
    {
        public static void Postfix(Il2CppCore.UILogic.Inventory.Uis.PlayerInventory.PlayerInventoryUi __instance)
        {
            try { HdvInventaire.SacOuvert(__instance.fktr); }
            catch (Exception ex) { HdvInventaire.Erreur("ouverture du sac", ex); }
        }
    }

    /// <summary>La fenêtre du sac se ferme : elle reprend sa place.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.Inventory.Uis.PlayerInventory.PlayerInventoryUi), "OnDisable")]
    public static class HdvInventaireSacFermePatch
    {
        public static void Prefix()
        {
            HdvInventaire.Rendre();
        }
    }

    /// <summary>La fenêtre de l'HDV s'ouvre : on la garde pour sa place à l'écran.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.TradeCenter.AuctionHouseUI), "OnEnable")]
    public static class HdvInventaireFenetreOuvertePatch
    {
        public static void Postfix(Il2CppCore.UILogic.TradeCenter.AuctionHouseUI __instance)
        {
            HdvInventaire.FenetreHdv = __instance;
        }
    }

    /// <summary>La fenêtre de l'HDV se ferme : le sac reprend sa place.</summary>
    [HarmonyPatch(typeof(Il2CppCore.UILogic.TradeCenter.AuctionHouseUI), "OnDisable")]
    public static class HdvInventaireFenetreFermeePatch
    {
        public static void Postfix(Il2CppCore.UILogic.TradeCenter.AuctionHouseUI __instance)
        {
            var f = HdvInventaire.FenetreHdv;
            if (f != null && f.Pointer == __instance.Pointer) HdvInventaire.FenetreHdv = null;
            HdvInventaire.Rendre();
        }
    }
}
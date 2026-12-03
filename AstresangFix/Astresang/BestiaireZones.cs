using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using MelonLoader;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-23, décision IV.5 / RF.3) : la fiche d'un monstre du bestiaire dit où il vit.
    /// Le survol du bouton « localiser » de la ligne du monstre (l'épingle, <c>btn_monsterLocation</c>)
    /// montre, sous le titre du jeu, le nom de chaque sous-zone du monstre et de sa région.
    /// </summary>
    /// <remarks>
    /// <para>Tout vient des données du client, rien n'est demandé au serveur : sous-zones
    /// <c>MonsterData.subareas</c>, noms <c>SubAreaData.name</c> et <c>AreaData.name</c>, que le jeu tire
    /// de leur clé de texte (<c>nameId</c>) dans la langue du joueur. Le titre de l'infobulle reste celui du
    /// jeu (sa clé, lue par <c>LocalizedStringUtilities</c> dans <c>BindBestiaryItem</c>).</para>
    /// <para>Comment (client 3.6.10.11, carte du client et REA, <c>developpement\D1b-23-…\essais\rea</c>) :
    /// <c>BestiaryTabUI.BindBestiaryItem</c> (RVA 0x2CA3CB0) vide les manipulateurs du bouton
    /// (<c>UIUtils.pbg</c>), lui pose une infobulle texte (<c>TooltipManipulator</c> à six arguments, dont le
    /// texte est gardé dans <c>&lt;&gt;c__DisplayClass3_0.text</c>) et le clic qui ouvre la carte du monde sur
    /// les sous-zones (message <c>ccd</c>), seulement si le monstre a au moins une sous-zone. Le patch,
    /// après coup, retrouve cette infobulle dans le registre <c>UIUtils.ddmb</c> et complète son texte.
    /// Le clic du jeu n'est pas touché.</para>
    /// <para>Réglages : <c>UserData\MelonPreferences.cfg</c>, catégorie <c>[BestiaireZones]</c> (actif,
    /// nombre de lignes, formats). Journal, une fois : « [Astresang] BestiaireZones : zones ajoutées à la
    /// fiche (monstre N, k sous-zones) » ; en cas de souci « … comportement du jeu gardé ».</para>
    /// </remarks>
    public static class BestiaireZones
    {
        // Valeurs de repli (les vraies sont dans MelonPreferences.cfg).
        private const int ZonesMaxRepli = 12;
        private const string FormatLigneRepli = "• {0} ({1})";
        private const string FormatLigneSansRegionRepli = "• {0}";
        private const string FormatResteRepli = "… (+{0})";

        private static MelonPreferences_Entry<bool> _actif;
        private static MelonPreferences_Entry<int> _zonesMax;
        private static MelonPreferences_Entry<bool> _avecRegion;
        private static MelonPreferences_Entry<string> _formatLigne;
        private static MelonPreferences_Entry<string> _formatLigneSansRegion;
        private static MelonPreferences_Entry<string> _formatReste;
        private static bool _reglagesLus, _ditOk, _ditErreur, _ditSansInfobulle;

        private static void LireReglages()
        {
            if (_reglagesLus) return;
            _reglagesLus = true;
            try
            {
                var c = MelonPreferences.CreateCategory("BestiaireZones", "Astresang : zones du monstre dans le bestiaire");
                _actif = c.CreateEntry("Actif", true, "Montrer les sous-zones du monstre au survol de l'épingle.");
                _zonesMax = c.CreateEntry("ZonesMax", ZonesMaxRepli, "Nombre de sous-zones écrites au plus (les autres sont comptées).");
                _avecRegion = c.CreateEntry("AvecRegion", true, "Écrire la région (zone) après la sous-zone.");
                _formatLigne = c.CreateEntry("FormatLigne", FormatLigneRepli, "Une ligne : {0} = sous-zone, {1} = région.");
                _formatLigneSansRegion = c.CreateEntry("FormatLigneSansRegion", FormatLigneSansRegionRepli, "Une ligne sans région : {0} = sous-zone.");
                _formatReste = c.CreateEntry("FormatReste", FormatResteRepli, "Dernière ligne quand il en reste : {0} = nombre de sous-zones non écrites.");
            }
            catch (Exception ex) { Erreur("réglages", ex); }
        }

        internal static bool Actif { get { LireReglages(); return _actif?.Value ?? true; } }
        private static int ZonesMax { get { int n = _zonesMax?.Value ?? ZonesMaxRepli; return n < 1 ? ZonesMaxRepli : n; } }
        private static bool AvecRegion => _avecRegion?.Value ?? true;
        private static string FormatLigne => Format(_formatLigne?.Value, FormatLigneRepli);
        private static string FormatLigneSansRegion => Format(_formatLigneSansRegion?.Value, FormatLigneSansRegionRepli);
        private static string FormatReste => Format(_formatReste?.Value, FormatResteRepli);
        private static string Format(string v, string repli) => string.IsNullOrWhiteSpace(v) ? repli : v;

        /// <summary>Une sous-zone : son nom et celui de sa région (vide si inconnue).</summary>
        internal readonly struct Zone
        {
            public readonly string Nom;
            public readonly string Region;
            public Zone(string nom, string region) { Nom = nom ?? ""; Region = region ?? ""; }
        }

        /// <summary>
        /// Le texte de l'infobulle : le titre du jeu, puis une ligne par sous-zone (sans doublon, dans l'ordre
        /// des données), au plus <paramref name="max"/> lignes, puis le nombre de celles qui restent.
        /// Sans aucune DLL du jeu : se relit et se vérifie à part.
        /// </summary>
        internal static string Texte(string titre, IList<Zone> zones, int max, bool avecRegion,
                                     string formatLigne, string formatSansRegion, string formatReste)
        {
            var sb = new StringBuilder(titre ?? "");
            var vues = new HashSet<string>(StringComparer.Ordinal);
            int ecrites = 0, reste = 0;
            foreach (var z in zones)
            {
                if (string.IsNullOrWhiteSpace(z.Nom)) continue;
                if (!vues.Add(z.Nom + "\u0001" + z.Region)) continue;
                if (ecrites >= max) { reste++; continue; }
                string ligne = avecRegion && !string.IsNullOrWhiteSpace(z.Region) && z.Region != z.Nom
                    ? SafeFormat(formatLigne, FormatLigneRepli, z.Nom, z.Region)
                    : SafeFormat(formatSansRegion, FormatLigneSansRegionRepli, z.Nom);
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(ligne);
                ecrites++;
            }
            if (reste > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(SafeFormat(formatReste, FormatResteRepli, reste));
            }
            return sb.ToString();
        }

        private static string SafeFormat(string format, string repli, params object[] args)
        {
            try { return string.Format(format, args); }
            catch (FormatException) { return string.Format(repli, args); }
        }

        /// <summary>Les sous-zones d'un monstre, lues dans les données du client.</summary>
        internal static List<Zone> ZonesDu(Il2CppCore.DataCenter.Metadata.Monster.MonsterData monstre)
        {
            var zones = new List<Zone>();
            var ids = monstre?.subareas;
            if (ids == null || ids.Count == 0) return zones;
            var racine = Il2CppCore.DataCenter.DataCenterModule.subAreasDataRoot;
            if (racine == null) return zones;
            for (int i = 0; i < ids.Count; i++)
            {
                var sz = racine.GetSubAreaById((int)ids[i]);
                if (sz == null || sz.Pointer == IntPtr.Zero) continue;
                string region = "";
                try { region = sz.GetArea()?.name ?? ""; } catch { }
                zones.Add(new Zone(sz.name, region));
            }
            return zones;
        }

        /// <summary>Après <c>BindBestiaryItem</c> : complète l'infobulle de l'épingle de la ligne.</summary>
        internal static void Completer(Il2CppCore.UILogic.Bestiary.BestiaryTabUI ui,
                                       UnityEngine.UIElements.VisualElement element, int index)
        {
            if (!Actif || ui == null || element == null) return;
            var liste = ui.m_monsters;
            if (liste == null || index < 0 || index >= liste.Count) return;
            var monstre = liste[index]?.monster;
            if (monstre == null) return;

            var zones = ZonesDu(monstre);
            if (zones.Count == 0) return; // le jeu cache l'épingle : rien à dire

            var ligne = new Il2CppCore.UILogic.Bindings.BestiaryTabItemBinding(element);
            // La ligne est bien celle de ce monstre (liste virtuelle : on ne complète jamais une autre ligne).
            string affiche = ligne.lbl_monsterName?.text;
            if (!string.IsNullOrEmpty(affiche) && !string.IsNullOrEmpty(monstre.name) && !affiche.Contains(monstre.name)) return;

            var bouton = ligne.btn_monsterLocation;
            if (bouton == null) return;
            var registre = Il2CppCore.UI.UIUtils.ddmb;
            if (registre == null || !registre.ContainsKey(bouton)) { DireSansInfobulle(); return; }

            bool fait = false;
            foreach (var m in registre[bouton])
            {
                var infobulle = m?.TryCast<Il2CppCore.UILogic.Components.Tooltips.TooltipManipulator>();
                var cible = infobulle?.m_tooltipBuilder?.m_target
                    ?.TryCast<Il2CppCore.UILogic.Components.Tooltips.TooltipManipulator.__c__DisplayClass3_0>();
                if (cible == null) continue;
                cible.text = Texte(cible.text, zones, ZonesMax, AvecRegion, FormatLigne, FormatLigneSansRegion, FormatReste);
                fait = true;
            }
            if (!fait) { DireSansInfobulle(); return; }
            if (!_ditOk)
            {
                _ditOk = true;
                MelonLogger.Msg($"BestiaireZones : zones ajoutées à la fiche (monstre {monstre.id}, {zones.Count} sous-zones).");
            }
        }

        private static void DireSansInfobulle()
        {
            if (_ditSansInfobulle) return;
            _ditSansInfobulle = true;
            MelonLogger.Warning("BestiaireZones : infobulle de l'épingle introuvable, comportement du jeu gardé.");
        }

        internal static void Erreur(string ou, Exception ex)
        {
            if (_ditErreur) return;
            _ditErreur = true;
            MelonLogger.Warning($"BestiaireZones : {ou} ({ex.Message}), comportement du jeu gardé.");
        }
    }

    /// <summary>
    /// Après la mise en place d'une ligne du bestiaire. Cible cherchée à part (<see cref="Prepare"/>) :
    /// absente dans un autre client, le patch n'est pas posé et le reste du mod tourne.
    /// </summary>
    [HarmonyPatch]
    public static class BestiaireZonesLignePatch
    {
        private static MethodBase _cible;

        private static MethodBase Chercher()
        {
            if (_cible != null) return _cible;
            try
            {
                _cible = AccessTools.Method(typeof(Il2CppCore.UILogic.Bestiary.BestiaryTabUI), "BindBestiaryItem",
                    new[] { typeof(UnityEngine.UIElements.VisualElement), typeof(int) });
            }
            catch (Exception ex) { BestiaireZones.Erreur("cible BindBestiaryItem", ex); }
            return _cible;
        }

        public static bool Prepare()
        {
            bool ok = Chercher() != null;
            if (!ok) MelonLogger.Warning("BestiaireZones : BestiaryTabUI.BindBestiaryItem absent, patch non posé.");
            return ok;
        }

        public static MethodBase TargetMethod() => Chercher();

        public static void Postfix(Il2CppCore.UILogic.Bestiary.BestiaryTabUI __instance,
                                   UnityEngine.UIElements.VisualElement element, int index)
        {
            try { BestiaireZones.Completer(__instance, element, index); }
            catch (Exception ex) { BestiaireZones.Erreur("ligne du bestiaire", ex); }
        }
    }
}

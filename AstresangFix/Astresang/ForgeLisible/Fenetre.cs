using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppCore.UILogic.SmithMagic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang.ForgeLisible
{
    /// <summary>
    /// Astresang (étape D1b-26, cahier 6.6, décisions S10.59, S10.85, RF.31) : la forge lisible dans
    /// la VRAIE fenêtre de forgemagie du jeu. Le serveur calcule tout (<c>Astresang\Forge</c>) ; le mod
    /// lit sa vue (<see cref="VueForge"/>) et l'écrit dans la fenêtre :
    /// <list type="bullet">
    /// <item>sous chaque rune de chaque ligne (colonnes normale, Pa, Ra) : sa chance (« 90 % », « sûre », « — ») ;</item>
    /// <item>après le nom de la ligne : la ligne qui baissera si la rune rate (« si ça rate : Force −2 ») ;</item>
    /// <item>le reliquat du jeu (en haut) : celui du serveur, sur 101 ; au-dessus du tableau : reliquat,
    /// chaleur, exos (chance, essai n/30) ;</item>
    /// <item>au-dessus du tableau : ce qui baisse si une exo rate, le conseil (« garde-le », « passe l'exo
    /// en dernier »), et les cases « Utiliser le reliquat », « S'arrêter si une ligne baisse » (« Fusionner
    /// tout », branché sur le serveur à l'étape D1b-64) et « Poids » (mode avancé) ;</item>
    /// <item>D1b-64 : le stabilisant et les orbes du sac (ce qu'ils font, ou pourquoi ils ne servent pas) ;
    /// en mode avancé, le poids de chaque rune sous sa chance, le poids d'un point et l'over de chaque
    /// ligne, le poids de l'objet et l'over sur la limite.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// La vue est lue sur <c>/astresang/forge/vue.json</c> du HAAPI de la copie, avec la clé du compte
    /// (le jeton de jeu, <see cref="CleDuCompte"/>), à l'ouverture de la fenêtre, après
    /// chaque rune, et toutes les 3 s tant qu'elle est ouverte. Serveur muet : la fenêtre reste celle du jeu.
    /// Journal : « [Astresang] ForgeLisible : … ».
    /// </remarks>
    internal static class Fenetre
    {
        private const string NomChance = "astresang-chance", NomBloc = "astresang-forge", Marque = "​";

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        private static SmithMagicUi _ui;
        private static volatile bool _ouverte, _sale, _aAppliquer, _abonne;
        private static volatile VueForge _vue;
        private static int _boucle;
        private static bool _ditVue, _ditColonnes, _ditErreur;
        private static string _dernierRefus;

        // ─── La fenêtre ─────────────────────────────────────────────────────────────────────

        internal static void Ouverte(SmithMagicUi ui)
        {
            _ui = ui;
            _ouverte = true;
            _sale = true;
            if (!_abonne)
            {
                _abonne = true;
                MelonEvents.OnUpdate.Subscribe(ChaqueImage);
            }
            if (Interlocked.Exchange(ref _boucle, 1) == 0) Task.Run(Boucle);
        }

        internal static void Fermee()
        {
            _ouverte = false;
            _vue = null;
        }

        internal static void ARelire() => _sale = true;

        /// <summary>En fond : relit la vue quand la fenêtre change, et toutes les 3 s.</summary>
        private static void Boucle()
        {
            try
            {
                DateTime derniere = DateTime.MinValue;
                while (_ouverte)
                {
                    if (_sale || (DateTime.UtcNow - derniere).TotalSeconds >= 3)
                    {
                        _sale = false;
                        derniere = DateTime.UtcNow;
                        Demander("vue.json", null);
                    }
                    Thread.Sleep(120);
                }
            }
            finally { Interlocked.Exchange(ref _boucle, 0); }
        }

        /// <summary>Demande la vue (GET), ou coche une case puis la reçoit (POST).</summary>
        private static void Demander(string action, string requete)
        {
            string cle = CleDuCompte.Cle;
            if (string.IsNullOrEmpty(cle))
            {
                Dire("pas encore de clé du compte ; la fenêtre reste celle du jeu.");
                return;
            }
            try
            {
                using var msg = new HttpRequestMessage(requete == null ? HttpMethod.Get : HttpMethod.Post,
                    Ports.HaapiUrl + "/astresang/forge/" + action + (requete == null ? "" : "?" + requete));
                msg.Headers.TryAddWithoutValidation("apikey", cle);
                using var rep = Http.SendAsync(msg).GetAwaiter().GetResult();
                string json = rep.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!rep.IsSuccessStatusCode)
                {
                    Dire($"le serveur répond {(int)rep.StatusCode} {json}");
                    return;
                }
                var vue = VueForge.Lire(json);
                if (!_ouverte) return;
                _vue = vue;
                _aAppliquer = true;
                if (!_ditVue && vue.Ouverte)
                {
                    _ditVue = true;
                    MelonLogger.Msg($"ForgeLisible : vue reçue (objet {vue.Objet}, {vue.Lignes.Count} lignes, reliquat {vue.Reliquat}, chaleur {vue.Chaleur}).");
                }
            }
            catch (Exception ex) { Dire("serveur injoignable (" + ex.Message + ")."); }
        }

        private static void Dire(string refus)
        {
            if (refus == _dernierRefus) return;
            _dernierRefus = refus;
            MelonLogger.Warning("ForgeLisible : " + refus);
        }

        /// <summary>Sur le fil du jeu : écrit la dernière vue reçue dans la fenêtre.</summary>
        private static void ChaqueImage()
        {
            if (!_aAppliquer) return;
            _aAppliquer = false;
            var ui = _ui;
            if (ui == null || !_ouverte) return;
            try
            {
                var lignes = ui.m_effectsLine;
                if (lignes != null)
                    for (int i = 0; i < lignes.Count; i++) lignes[i]?.SetText(); // le postfix de SetText décore la ligne
                Panneau(ui);
            }
            catch (Exception ex) { Erreur(ex); }
        }

        private static void Erreur(Exception ex)
        {
            if (_ditErreur) return;
            _ditErreur = true;
            MelonLogger.Warning($"ForgeLisible : affichage impossible ({ex.GetType().Name} : {ex.Message}).");
        }

        // ─── Une ligne : chances sous les runes, ligne qui baisse après le nom ──────────────────

        internal static void DecorerLigne(SmithMagicItemEffectLine ligne)
        {
            try
            {
                var b = ligne.m_binding;
                var nom = b.lbl_effectName;
                if (nom == null) return;
                string texte = nom.text ?? "";
                int m = texte.IndexOf(Marque, StringComparison.Ordinal);
                if (m >= 0) texte = texte.Substring(0, m);

                var vue = _vue;
                VueForge.Ligne l = null;
                if (vue != null && vue.Ouverte && ligne.m_lineData != null)
                {
                    var effet = ligne.m_lineData.m_itemEffect ?? ligne.m_lineData.m_originalEffect;
                    if (effet != null) l = vue.LigneDe((int)effet.effectId);
                }

                bool colonnes = Colonne(b.slotRune, l, 0) & Colonne(b.slotRunePa, l, 1) & Colonne(b.slotRuneRa, l, 2);
                if (!_ditColonnes && l != null)
                {
                    _ditColonnes = true;
                    MelonLogger.Msg($"ForgeLisible : chances {(colonnes ? "sous les runes" : "après le nom (colonnes indisponibles)")}.");
                }
                string suffixe = l == null ? "" : VueForge.SuffixeNom(l, avecChances: !colonnes) + (vue?.SuffixePoids(l) ?? "");
                nom.text = suffixe.Length == 0 ? texte : texte + Marque + suffixe;
            }
            catch (Exception ex) { Erreur(ex); }
        }

        /// <summary>La chance d'une rune, écrite sur sa case. Faux si la case ne peut pas l'afficher.</summary>
        private static bool Colonne(Il2CppCore.UILogic.Components.Slots.Slot caseRune, VueForge.Ligne l, int k)
        {
            if (caseRune == null) return false;
            try
            {
                var lab = caseRune.Q<Label>(NomChance);
                VueForge.Rune r = l != null && k < l.Runes.Count ? l.Runes[k] : null;
                if (lab == null)
                {
                    if (r == null) return true;
                    lab = new Label { name = NomChance };
                    lab.pickingMode = PickingMode.Ignore;
                    lab.style.position = new StyleEnum<Position>(Position.Absolute);
                    lab.style.left = new StyleLength(0f);
                    lab.style.right = new StyleLength(0f);
                    lab.style.bottom = new StyleLength(-1f);
                    lab.style.fontSize = new StyleLength(11f);
                    lab.style.unityTextAlign = new StyleEnum<TextAnchor>(TextAnchor.LowerCenter);
                    lab.style.backgroundColor = new StyleColor(new Color(0f, 0f, 0f, 0.6f));
                    lab.style.color = new StyleColor(Color.white);
                    caseRune.Add(lab);
                }
                var vue = _vue;
                lab.text = r == null ? "" : vue != null ? vue.ChanceAvecPoids(r) : VueForge.Chance(r);
                lab.style.display = new StyleEnum<DisplayStyle>(r == null ? DisplayStyle.None : DisplayStyle.Flex);
                return true;
            }
            catch (Exception ex)
            {
                Erreur(ex);
                return false;
            }
        }

        // ─── Le reliquat, le conseil, les cases ────────────────────────────────────────────

        internal static void Panneau(SmithMagicUi ui)
        {
            var vue = _vue;
            if (vue == null || !vue.Ouverte) return;
            try
            {
                // Au-dessus du tableau des lignes : reliquat et chaleur en entier, exos, conseil, cases.
                // Le tableau est retrouvé en remontant depuis une ligne : les champs de SmithMagicBinding
                // (ui.dwpp) sont décalés dans l'interop (ctr_stats y rend ctr_droparea, vu le 08/11/2026).
                var zone = Tableau(ui);
                if (zone == null) return;

                // Le reliquat du jeu, en haut (« reliquat : 0 » après une reconnexion) : la valeur du serveur, sur 101.
                var fenetre = zone;
                for (int n = 0; fenetre != null && n < 8 && fenetre.Q<Label>("lbl_relicats") == null; n++) fenetre = fenetre.parent;
                var reliquat = fenetre?.Q<Label>("lbl_relicats");
                if (reliquat != null) reliquat.text = vue.TexteReliquatCourt().ToLowerInvariant();
                var bloc = zone.Q<VisualElement>(NomBloc);
                if (bloc == null)
                {
                    bloc = new VisualElement { name = NomBloc };
                    bloc.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Column);
                    bloc.style.flexShrink = new StyleFloat(0f);
                    bloc.style.paddingTop = new StyleLength(6f);
                    bloc.style.paddingBottom = new StyleLength(6f);
                    bloc.style.paddingLeft = new StyleLength(10f);
                    bloc.style.paddingRight = new StyleLength(10f);
                    bloc.style.backgroundColor = new StyleColor(new Color(0.08f, 0.09f, 0.16f, 0.85f));
                    bloc.Add(Texte(NomBloc + "-etat", 13f));
                    bloc.Add(Texte(NomBloc + "-conseil", 12f));
                    bloc.Add(Texte(NomBloc + "-outils", 12f));
                    bloc.Add(Texte(NomBloc + "-poids", 12f));
                    var cases = new VisualElement();
                    cases.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
                    cases.style.marginTop = new StyleLength(4f);
                    cases.Add(Case(NomBloc + "-reliquat", () => "reliquat=" + (_vue != null && _vue.UtiliserReliquat ? "non" : "oui")));
                    cases.Add(Case(NomBloc + "-arret", () => "arret=" + (_vue != null && _vue.Arret ? "non" : "oui")));
                    cases.Add(Case(NomBloc + "-avance", () => "poids=" + (_vue != null && _vue.Avance ? "non" : "oui")));
                    bloc.Add(cases);
                    zone.Insert(0, bloc);
                    MelonLogger.Msg("ForgeLisible : bloc de la forge et cases « Utiliser le reliquat », « S'arrêter si une ligne baisse », « Poids » posés au-dessus du tableau.");
                }
                var e = bloc.Q<Label>(NomBloc + "-etat");
                if (e != null) e.text = vue.TexteReliquat();
                var c = bloc.Q<Label>(NomBloc + "-conseil");
                if (c != null)
                {
                    string conseil = vue.TexteConseil();
                    c.text = conseil;
                    c.style.display = new StyleEnum<DisplayStyle>(conseil.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex);
                }
                Remplir(bloc.Q<Label>(NomBloc + "-outils"), vue.TexteOutils());
                Remplir(bloc.Q<Label>(NomBloc + "-poids"), vue.TextePoids());
                var br = bloc.Q<Button>(NomBloc + "-reliquat");
                if (br != null) br.text = VueForge.TexteCase("Utiliser le reliquat", vue.UtiliserReliquat);
                var ba = bloc.Q<Button>(NomBloc + "-arret");
                if (ba != null) ba.text = VueForge.TexteCase("« Fusionner tout » s'arrête si une ligne baisse", vue.Arret);
                var bp = bloc.Q<Button>(NomBloc + "-avance");
                if (bp != null) bp.text = VueForge.TexteCase("Poids", vue.Avance);
            }
            catch (Exception ex) { Erreur(ex); }
        }



        /// <summary>Un texte du bloc, caché quand il est vide.</summary>
        private static void Remplir(Label l, string texte)
        {
            if (l == null) return;
            l.text = texte;
            l.style.display = new StyleEnum<DisplayStyle>(string.IsNullOrEmpty(texte) ? DisplayStyle.None : DisplayStyle.Flex);
        }

        /// <summary>Le tableau des lignes (#ctr_stats), parent d'une ligne de la fenêtre.</summary>
        private static VisualElement Tableau(SmithMagicUi ui)
        {
            var lignes = ui.m_effectsLine;
            if (lignes == null || lignes.Count == 0 || lignes[0] == null) return null;
            VisualElement e = lignes[0].m_binding.lbl_effectName;
            for (int n = 0; e != null && n < 40; n++, e = e.parent)
                if (e.name == "ctr_stats") return e;
            return null;
        }

        private static Label Texte(string nom, float taille)
        {
            var l = new Label { name = nom };
            l.style.fontSize = new StyleLength(taille);
            l.style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
            l.style.color = new StyleColor(new Color(0.88f, 0.88f, 0.92f, 1f));
            return l;
        }
        private static Button Case(string nom, Func<string> requete)
        {
            var b = new Button { name = nom };
            b.style.fontSize = new StyleLength(12f);
            b.style.marginRight = new StyleLength(6f);
            b.style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
            b.style.unityTextAlign = new StyleEnum<TextAnchor>(TextAnchor.MiddleLeft);
            b.add_clicked(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() =>
            {
                string q = requete();
                Task.Run(() => Demander("cases", q));
            })));
            return b;
        }
    }

    // ─── Les accroches dans la fenêtre du jeu ──────────────────────────────────────────────

    [HarmonyPatch(typeof(SmithMagicUi), nameof(SmithMagicUi.OnEnable))]
    public static class ForgeLisibleOuverture
    {
        public static void Postfix(SmithMagicUi __instance) => Fenetre.Ouverte(__instance);
    }

    [HarmonyPatch(typeof(SmithMagicUi), nameof(SmithMagicUi.OnDisable))]
    public static class ForgeLisibleFermeture
    {
        public static void Postfix() => Fenetre.Fermee();
    }

    /// <summary>L'objet posé, retiré, ou changé par une rune : la vue est à relire.</summary>
    [HarmonyPatch(typeof(SmithMagicUi), nameof(SmithMagicUi.DisplayItem))]
    public static class ForgeLisibleObjet
    {
        public static void Postfix() => Fenetre.ARelire();
    }

    [HarmonyPatch(typeof(SmithMagicUi), nameof(SmithMagicUi.OnItemMagedResult))]
    public static class ForgeLisibleRune
    {
        public static void Postfix() => Fenetre.ARelire();
    }

    [HarmonyPatch(typeof(SmithMagicUi), nameof(SmithMagicUi.OnExchangeObjectRemoved))]
    public static class ForgeLisibleRetrait
    {
        public static void Postfix() => Fenetre.ARelire();
    }

    [HarmonyPatch(typeof(SmithMagicUi), nameof(SmithMagicUi.SetLeftoversText))]
    public static class ForgeLisibleReliquat
    {
        public static void Postfix(SmithMagicUi __instance) => Fenetre.Panneau(__instance);
    }

    [HarmonyPatch(typeof(SmithMagicItemEffectLine), nameof(SmithMagicItemEffectLine.SetText))]
    public static class ForgeLisibleLigne
    {
        public static void Postfix(SmithMagicItemEffectLine __instance) => Fenetre.DecorerLigne(__instance);
    }
}

using System;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppCore.UILogic.Components.Figma;
using Il2CppCore.UILogic.Social.Guild;
using MelonLoader;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1b-221, DV.168) : l'onglet Percepteurs de la fenêtre de guilde.
    /// Ce que ça change : la fenêtre de guilde du jeu (<c>GuildUI</c>) a encore son onglet « Percepteurs »
    /// (<c>btn_taxCollector</c>), caché et sans contenu depuis que les percepteurs sont passés à l'alliance. Le mod le
    /// montre ; son clic (<c>GuildUI.SelectTab</c>) ouvre, par-dessus le contenu de la fenêtre (<c>ctr_content</c>), un
    /// panneau avec la liste des percepteurs de la guilde (zone, position, objets, pods, kamas, XP, état) et un bouton
    /// « Défendre » sur celui qui est attaqué. Les autres onglets referment le panneau. Si le jeu n'a pas cet onglet, un
    /// bouton « Percepteurs » dans l'en-tête ouvre le même panneau (le repli de l'étude).
    /// Données : <c>GET /astresang/percepteurs/vue.json</c> et <c>POST /astresang/percepteurs/defendre?id=N</c> du HAAPI de
    /// la copie, avec la clé du compte (<see cref="ForgeLisible.CleDuCompte"/>), toutes les 5 s tant que le panneau est
    /// ouvert. Tous les textes viennent du serveur (<c>datos\textes_percepteurs.json</c>) ; serveur muet : le panneau le dit.
    /// Journal : « [Astresang] OngletPercepteurs : … ».
    /// </summary>
    internal static class OngletPercepteurs
    {
        private const string NomPanneau = "astresang-percepteurs", NomBouton = "astresang-percepteurs-bouton";
        private static readonly string[] NomsOnglet = { "btn_taxCollector", "_btn_taxCollector" };

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

        private static MelonLogger.Instance _log;
        private static int _branche, _boucle;
        private static GuildUI _ui;
        private static int _indexOnglet = -1;
        private static volatile bool _visible, _sale, _aAppliquer, _abonne;
        private static volatile VueOngletPercepteurs _vue;
        private static string _dessinee, _dernierRefus;
        private static bool _ditOnglet, _ditVue, _ditErreur;

        /// <summary>Appelé une fois au démarrage du mod (une ligne dans <c>Class1.cs</c>).</summary>
        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            _log = log;
            int poses = 0;
            poses += Poser(harmony, nameof(GuildUI.OnEnable), postfix: nameof(ApresOuverture));
            poses += Poser(harmony, nameof(GuildUI.OnDisable), postfix: nameof(ApresFermeture));
            poses += Poser(harmony, nameof(GuildUI.SelectTab), prefix: nameof(AvantOnglet));
            log.Msg($"OngletPercepteurs : {poses}/3 patchs posés sur la fenêtre de guilde.");
        }

        private static int Poser(HarmonyLib.Harmony harmony, string methode, string prefix = null, string postfix = null)
        {
            try
            {
                var cible = AccessTools.Method(typeof(GuildUI), methode);
                if (cible == null)
                {
                    Commun.RegistrePatchs.Noter("OngletPercepteurs", "GuildUI." + methode, false, "méthode absente");
                    return 0;
                }
                HarmonyMethod M(string n) => n == null ? null : new HarmonyMethod(typeof(OngletPercepteurs).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                harmony.Patch(cible, prefix: M(prefix), postfix: M(postfix));
                Commun.RegistrePatchs.Noter("OngletPercepteurs", "GuildUI." + methode, true);
                return 1;
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("OngletPercepteurs", "GuildUI." + methode, false, ex.Message);
                _log?.Warning($"OngletPercepteurs : patch GuildUI.{methode} refusé ({ex.GetType().Name}).");
                return 0;
            }
        }

        // ─── Les accroches ──────────────────────────────────────────────────────────────────

        private static void ApresOuverture(GuildUI __instance)
        {
            try
            {
                _ui = __instance;
                if (!_abonne)
                {
                    _abonne = true;
                    MelonEvents.OnUpdate.Subscribe(ChaqueImage);
                }
                MontrerOnglet(__instance);
            }
            catch (Exception ex) { Erreur(ex); }
        }

        private static void ApresFermeture()
        {
            try { Cacher(); } catch { }
            _ui = null;
        }

        /// <summary>Le clic sur un onglet : le nôtre ouvre le panneau (le jeu n'a rien à y mettre), les autres le referment.</summary>
        private static bool AvantOnglet(GuildUI __instance, int selectedIndex)
        {
            try
            {
                if (_indexOnglet >= 0 && selectedIndex == _indexOnglet)
                {
                    _ui = __instance;
                    Montrer();
                    return false;
                }
                Cacher();
            }
            catch (Exception ex) { Erreur(ex); }
            return true;
        }

        /// <summary>Montre l'onglet caché du jeu, ou à défaut pose un bouton dans l'en-tête.</summary>
        private static void MontrerOnglet(GuildUI ui)
        {
            var racine = ui.fktr;
            if (racine == null) return;
            _indexOnglet = -1;
            var groupe = racine.Q<VisualElement>("ctr_guildTabs")?.TryCast<DofusTabGroup>();
            var onglets = groupe?.tabs;
            if (onglets != null)
                for (int i = 0; i < onglets.Count; i++)
                {
                    var t = onglets[i];
                    if (t == null || Array.IndexOf(NomsOnglet, t.name) < 0) continue;
                    t.style.display = new StyleEnum<DisplayStyle>(DisplayStyle.Flex);
                    t.SetEnabled(true);
                    _indexOnglet = i;
                    break;
                }
            if (_indexOnglet < 0 && racine.Q<Button>(NomBouton) == null)
            {
                // Le client 3.6.10.11 n'a plus l'onglet dans sa mise en page (vu en jeu le 26/11/2026 : Membres, Missions,
                // Raids, Journal, Maisons, Annuaire) : un bouton à l'allure d'un onglet, au bout de la rangée des onglets.
                var b = new Button { name = NomBouton, text = _vue?.Onglet is { Length: > 0 } o ? o : "Percepteurs" };
                b.style.fontSize = new StyleLength(15f);
                b.style.marginLeft = new StyleLength(4f);
                b.style.paddingLeft = new StyleLength(10f);
                b.style.paddingRight = new StyleLength(10f);
                b.style.backgroundColor = new StyleColor(new Color(0f, 0f, 0f, 0f));
                b.style.borderTopWidth = new StyleFloat(0f);
                b.style.borderLeftWidth = new StyleFloat(0f);
                b.style.borderRightWidth = new StyleFloat(0f);
                b.style.borderBottomWidth = new StyleFloat(2f);
                StyleBouton(b, false);
                b.add_clicked(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => { if (_visible) Cacher(); else Montrer(); })));
                var lieu = groupe ?? racine.Q<VisualElement>("subHeader") ?? racine;
                lieu.Add(b);
                _log?.Msg($"OngletPercepteurs : bouton « Percepteurs » posé {(groupe != null ? "au bout des onglets" : "dans l'en-tête")} ({onglets?.Count ?? 0} onglets du jeu, pas d'onglet Percepteurs).");
            }
            else if (_indexOnglet >= 0 && !_ditOnglet)
            {
                _ditOnglet = true;
                _log?.Msg($"OngletPercepteurs : onglet du jeu montré ({onglets.Count} onglets, le nôtre au rang {_indexOnglet}).");
            }
        }

        /// <summary>Le bouton allumé (panneau ouvert) ou éteint, comme un onglet du jeu.</summary>
        private static void StyleBouton(Button b, bool actif)
        {
            if (b == null) return;
            var c = actif ? new Color(0.84f, 0.92f, 0.33f, 1f) : new Color(0.78f, 0.79f, 0.85f, 1f);
            b.style.color = new StyleColor(c);
            var bord = new StyleColor(actif ? c : new Color(0f, 0f, 0f, 0f));
            b.style.borderBottomColor = bord;
        }

        // ─── Le panneau ─────────────────────────────────────────────────────────────────────

        private static void Montrer()
        {
            _visible = true;
            _sale = true;
            _dessinee = null;
            var p = Panneau(creer: true);
            if (p != null) p.style.display = new StyleEnum<DisplayStyle>(DisplayStyle.Flex);
            try { StyleBouton(_ui?.fktr?.Q<Button>(NomBouton), true); } catch { }
            if (_vue == null) _vue = VueOngletPercepteurs.Muette("…");
            _aAppliquer = true;
            if (Interlocked.Exchange(ref _boucle, 1) == 0) Task.Run(Boucle);
        }

        private static void Cacher()
        {
            if (!_visible) return;
            _visible = false;
            var p = Panneau(creer: false);
            if (p != null) p.style.display = new StyleEnum<DisplayStyle>(DisplayStyle.None);
            try { StyleBouton(_ui?.fktr?.Q<Button>(NomBouton), false); } catch { }
        }

        /// <summary>Le panneau, par-dessus le contenu de la fenêtre de guilde.</summary>
        private static VisualElement Panneau(bool creer)
        {
            var racine = _ui?.fktr;
            if (racine == null) return null;
            var p = racine.Q<VisualElement>(NomPanneau);
            if (p != null || !creer) return p;
            var lieu = racine.Q<VisualElement>("ctr_content") ?? racine;
            p = new VisualElement { name = NomPanneau };
            p.style.position = new StyleEnum<Position>(Position.Absolute);
            p.style.left = new StyleLength(0f);
            p.style.top = new StyleLength(0f);
            p.style.right = new StyleLength(0f);
            p.style.bottom = new StyleLength(0f);
            p.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Column);
            p.style.paddingTop = new StyleLength(10f);
            p.style.paddingBottom = new StyleLength(10f);
            p.style.paddingLeft = new StyleLength(14f);
            p.style.paddingRight = new StyleLength(14f);
            p.style.backgroundColor = new StyleColor(new Color(0.07f, 0.08f, 0.12f, 1f));
            p.Add(Texte(NomPanneau + "-titre", 20f));
            p.Add(Texte(NomPanneau + "-resume", 15f));
            p.Add(Texte(NomPanneau + "-message", 15f));
            var liste = new ScrollView { name = NomPanneau + "-liste" };
            liste.style.flexGrow = new StyleFloat(1f);
            liste.style.marginTop = new StyleLength(8f);
            p.Add(liste);
            lieu.Add(p);
            _log?.Msg($"OngletPercepteurs : panneau posé dans {(lieu == racine ? "la fenêtre" : "ctr_content")}.");
            return p;
        }

        /// <summary>En fond : relit la vue à l'ouverture, après un clic, et toutes les 5 s.</summary>
        private static void Boucle()
        {
            try
            {
                DateTime derniere = DateTime.MinValue;
                while (_visible)
                {
                    if (_sale || (DateTime.UtcNow - derniere).TotalSeconds >= 5)
                    {
                        _sale = false;
                        derniere = DateTime.UtcNow;
                        Demander("vue.json", post: false);
                    }
                    Thread.Sleep(150);
                }
            }
            finally { Interlocked.Exchange(ref _boucle, 0); }
        }

        private static void Demander(string action, bool post)
        {
            string cle = ForgeLisible.CleDuCompte.Cle;
            if (string.IsNullOrEmpty(cle))
            {
                Refus("pas encore de clé du compte.");
                return;
            }
            try
            {
                using var msg = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, Ports.HaapiUrl + "/astresang/percepteurs/" + action);
                msg.Headers.TryAddWithoutValidation("apikey", cle);
                using var rep = Http.SendAsync(msg).GetAwaiter().GetResult();
                string json = rep.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!rep.IsSuccessStatusCode)
                {
                    Refus($"le serveur répond {(int)rep.StatusCode} {json}");
                    return;
                }
                var vue = VueOngletPercepteurs.Lire(json);
                _vue = vue;
                _aAppliquer = true;
                if (!_ditVue)
                {
                    _ditVue = true;
                    _log?.Msg($"OngletPercepteurs : vue reçue ({vue.Lignes.Count} percepteurs{(vue.Guilde ? "" : ", sans guilde")}).");
                }
            }
            catch (Exception ex) { Refus("serveur injoignable (" + ex.Message + ")."); }
        }

        private static void Refus(string raison)
        {
            if (raison == _dernierRefus) return;
            _dernierRefus = raison;
            _log?.Warning("OngletPercepteurs : " + raison);
            if (_vue == null || !_vue.Guilde) { _vue = VueOngletPercepteurs.Muette(raison); _aAppliquer = true; }
        }

        /// <summary>Sur le fil du jeu : redessine le panneau si la vue a changé.</summary>
        private static void ChaqueImage()
        {
            if (!_aAppliquer) return;
            _aAppliquer = false;
            if (!_visible) return;
            var vue = _vue;
            if (vue == null) return;
            try
            {
                var p = Panneau(creer: true);
                if (p == null) return;
                string empreinte = vue.Empreinte();
                if (empreinte == _dessinee) return;
                _dessinee = empreinte;
                Remplir(p.Q<Label>(NomPanneau + "-titre"), vue.Titre);
                Remplir(p.Q<Label>(NomPanneau + "-resume"), vue.Resume);
                Remplir(p.Q<Label>(NomPanneau + "-message"), vue.Message);
                var liste = p.Q<ScrollView>(NomPanneau + "-liste");
                if (liste == null) return;
                liste.Clear();
                if (vue.Lignes.Count == 0)
                {
                    var vide = Texte(NomPanneau + "-vide", 15f);
                    vide.text = vue.Vide;
                    liste.Add(vide);
                }
                foreach (var l in vue.Lignes) liste.Add(Rangee(l, vue));
            }
            catch (Exception ex) { Erreur(ex); }
        }

        /// <summary>Une rangée : zone et position, détail, état ; « Défendre » si on peut.</summary>
        private static VisualElement Rangee(VueOngletPercepteurs.Ligne l, VueOngletPercepteurs vue)
        {
            var r = new VisualElement();
            r.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Row);
            r.style.alignItems = new StyleEnum<Align>(Align.Center);
            r.style.marginBottom = new StyleLength(6f);
            r.style.paddingTop = new StyleLength(4f);
            r.style.paddingBottom = new StyleLength(4f);
            r.style.paddingLeft = new StyleLength(6f);
            r.style.backgroundColor = new StyleColor(l.Attaque ? new Color(0.35f, 0.08f, 0.08f, 0.8f) : new Color(1f, 1f, 1f, 0.05f));
            var textes = new VisualElement();
            textes.style.flexGrow = new StyleFloat(1f);
            textes.style.flexDirection = new StyleEnum<FlexDirection>(FlexDirection.Column);
            var t = Texte(null, 17f); t.text = l.Titre; textes.Add(t);
            var d = Texte(null, 15f); d.text = l.Detail; textes.Add(d);
            var e = Texte(null, 15f); e.text = l.Etat; textes.Add(e);
            r.Add(textes);
            string requete = VueOngletPercepteurs.RequeteDefendre(l);
            if (requete != null)
            {
                var b = new Button { text = string.IsNullOrEmpty(vue.Defendre) ? "Défendre" : vue.Defendre };
                b.style.fontSize = new StyleLength(15f);
                b.style.marginRight = new StyleLength(6f);
                b.add_clicked(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() =>
                {
                    _log?.Msg($"OngletPercepteurs : « Défendre » sur le percepteur {l.Id}.");
                    Task.Run(() => { Demander(requete, post: true); });
                })));
                r.Add(b);
            }
            return r;
        }

        private static void Remplir(Label l, string texte)
        {
            if (l == null) return;
            l.text = texte ?? "";
            l.style.display = new StyleEnum<DisplayStyle>(string.IsNullOrEmpty(texte) ? DisplayStyle.None : DisplayStyle.Flex);
        }

        private static Label Texte(string nom, float taille)
        {
            var l = nom == null ? new Label() : new Label { name = nom };
            l.style.fontSize = new StyleLength(taille);
            l.style.whiteSpace = new StyleEnum<WhiteSpace>(WhiteSpace.Normal);
            l.style.color = new StyleColor(new Color(0.9f, 0.9f, 0.94f, 1f));
            return l;
        }

        private static void Erreur(Exception ex)
        {
            if (_ditErreur) return;
            _ditErreur = true;
            _log?.Warning($"OngletPercepteurs : affichage impossible ({ex.GetType().Name} : {ex.Message}).");
        }
    }
}

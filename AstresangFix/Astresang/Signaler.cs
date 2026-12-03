using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape DL-05, C9, S4.26, S5.68, cahier 11.9) : les boutons « Signaler » du jeu arrivent au panel.
    /// Ce que ça change : le clic droit « Signaler » que le jeu met déjà sur un joueur (pseudo du chat, joueur croisé
    /// dans le monde, joueur de la fenêtre de fin de combat) ouvre sa petite fenêtre ; à « Envoyer », le signalement part
    /// au serveur de la copie (<c>POST /api/lanceur/v1/signalements</c>, <c>Network\LauncherApi\Signalements.cs</c>) au
    /// lieu du message du jeu d'origine : même entrée que <c>.signaler</c> et le site. Le joueur ne choisit pas de catégorie : l'endroit du
    /// clic classe le signalement (<c>chat</c>, <c>monde</c>, <c>combat</c>), les catégories de la fenêtre sont cachées
    /// (réglage <c>signalements_jeu.cacher_categories</c>). Le serveur répond au joueur dans le chat du jeu.
    /// </summary>
    /// <remarks>
    /// Le jeu a deux fenêtres « Signaler » (lu par REA en DL-21, <c>essais\rea\signaler-envois.c</c>) : la grande
    /// (<c>ReportUI</c> : catégories + description, <c>SendReport</c> puis <c>OnReportValidation</c>), qu'ouvre le clic
    /// droit sur un joueur, et la petite (<c>LightReportPopup</c>, description seule), qui ne sert qu'aux annonces de
    /// la recherche de groupe (<c>LobbyTab.SendReport(string)</c> ; DL-05 la cherchait à tort sur <c>PlayerMenuMaker</c>).
    /// D'origine, les deux envoient un message du jeu (<c>hvk</c>) au serveur de jeu. Les deux sont interceptées et
    /// cet envoi d'origine ne part jamais, même en cas d'erreur ou de boutons coupés : le joueur lit alors pourquoi.
    /// Une annonce de groupe n'a pas de joueur cible : elle n'est pas envoyée, le joueur est renvoyé vers .signaler.
    /// Le lieu est lu dans le menu au moment du clic (<see cref="PaquetSignaler.Lieu"/>, REA
    /// <c>essais\rea\menu-joueur.c</c>) : <c>m_context</c> = un lien de joueur, du chat s'il porte l'heure de son
    /// message (<c>timestamp</c>) ; un lien sans heure (noms du résumé de fin de combat, listes) ou
    /// <c>m_includeFightMenu</c> (combattant) = combat, que le serveur range « monde » sans combat commun ; sinon le monde. Les constructeurs ne servent pas : vu en jeu,
    /// leur après-coup ne rendait rien et tout était rangé « monde ».
    /// Tout est posé par réflexion, chaque patch dans son <c>try</c> : une méthode absente ne fait rien planter.
    /// Qui signale : la clé du compte donnée par le launcher (relevée par ForgeLisible) ; le serveur prend le personnage
    /// de la session, jamais un nom envoyé par le jeu.
    /// Journal : « [Astresang] Signaler : N patch(s) posé(s) », « … : signalement envoyé (lieu) : n° N » ou le refus.
    /// </remarks>
    internal static class Signaler
    {
        private const string TypeMenu = "Il2CppCore.UILogic.Components.ContextMenu.ContextMenuFactory.PlayerMenuMaker";
        private const string TypeFenetre = "Il2CppCore.UILogic.GameUICore.ReportUI";
        private const string GesteMenuFinDeCombat = "CreateContextMenuForEnemy";
        private const string ChampLien = "m_context";
        private const string ChampHeureDuLien = "timestamp";
        private const string ChampEnCombat = "m_includeFightMenu";
        /// <summary>Le geste du bouton de fermeture de la fenêtre (le jeu ne la ferme qu'à la réponse du serveur).</summary>
        private const string GesteFermer = "__ctor_b__11_0";
        private const string NomCategories = "ctr_choices";
        private const string NomDescription = "inp_description";
        private const string NomConsigne = "lbl_content";
        /// <summary>La racine de la fenêtre chez le client (<c>fzy&lt;T&gt;.dwpq</c>), posée avant sa première ouverture.</summary>
        private const string ChampRacine = "dwpq";
        /// <summary>La catégorie posée quand elles sont cachées : le bouton du jeu attend une catégorie ; elle ne part pas
        /// (l'endroit du clic classe).</summary>
        private const int CategorieCachee = 0;
        private const int GardesMax = 64;

        // Le délai d'un envoi est réglé par le serveur (sujet « client ») : il est posé à chaque envoi.
        private static readonly HttpClient Http = TransportSignalement.Creer(Timeout.InfiniteTimeSpan);
        private static readonly object Verrou = new object();

        /// <summary>Le lieu de chaque menu de joueur construit (par adresse de l'objet du jeu).</summary>
        private static readonly Dictionary<IntPtr, string> LieuxDesMenus = new Dictionary<IntPtr, string>();
        /// <summary>La racine et la dernière description de chaque grande fenêtre ouverte.</summary>
        private static readonly Dictionary<IntPtr, VisualElement> Racines = new Dictionary<IntPtr, VisualElement>();
        private static readonly Dictionary<IntPtr, string> Descriptions = new Dictionary<IntPtr, string>();

        /// <summary>Le dernier « Signaler » cliqué dans un menu : qui, d'où, quand (pour la grande fenêtre).</summary>
        private static (long Cible, string Lieu, DateTime Quand) _attente;

        private static MelonLogger.Instance _log;
        private static volatile ReglagesSignalerJoueur _r = new ReglagesSignalerJoueur();
        private static int _branche;
        /// <summary>Plus que 0 pendant que la fenêtre de fin de combat fabrique un menu de joueur.</summary>
        private static int _menuDeFinDeCombat;

        /// <summary>Appelé une fois au démarrage du mod (une ligne dans <c>Class1.cs</c>).</summary>
        public static void Brancher(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
        {
            if (Interlocked.Exchange(ref _branche, 1) == 1) return;
            _log = log;
            int poses = 0;

            var menu = AccessTools.TypeByName(TypeMenu);
            var fenetre = AccessTools.TypeByName(TypeFenetre);
            if (menu == null) Commun.RegistrePatchs.Noter("Signaler", "PlayerMenuMaker", false, "type absent");
            else
            {
                poses += Poser(harmony, AccessTools.Method(menu, "CreateMenu"), "PlayerMenuMaker.CreateMenu", prefix: nameof(AvantMenu));
                var finDeCombat = typeof(Il2CppCore.UILogic.Fight.FightResultCharacterTab);
                poses += Poser(harmony, AccessTools.Method(finDeCombat, GesteMenuFinDeCombat), "FightResultCharacterTab." + GesteMenuFinDeCombat,
                               prefix: nameof(AvantMenuDeFinDeCombat), postfix: nameof(ApresMenuDeFinDeCombat));
                poses += Poser(harmony, AccessTools.Method(menu, "OnReportPlayer"), "PlayerMenuMaker.OnReportPlayer", prefix: nameof(AvantClicSignaler));
            }
            // Par le type compilé : TypeByName parcourt tout le client et remplit le journal d'avertissements.
            var annonce = typeof(Il2CppCore.UILogic.GroupSearch.Lobbies.LobbyTab);
            poses += Poser(harmony, AccessTools.Method(annonce, "SendReport", new[] { typeof(string) }), "LobbyTab.SendReport", prefix: nameof(AvantPetiteFenetre));
            if (fenetre == null) Commun.RegistrePatchs.Noter("Signaler", "ReportUI", false, "type absent");
            else
            {
                foreach (var ctor in AccessTools.GetDeclaredConstructors(fenetre).Where(c => !c.IsStatic && c.GetParameters().Length > 0))
                    poses += Poser(harmony, ctor, "ReportUI..ctor", postfix: nameof(ApresFenetre));
                poses += Poser(harmony, AccessTools.Method(fenetre, "OnEnable"), "ReportUI.OnEnable", postfix: nameof(ApresOuverture));
                poses += Poser(harmony, AccessTools.Method(fenetre, "OnDescriptionValueChanged"), "ReportUI.OnDescriptionValueChanged", postfix: nameof(ApresDescription));
                poses += Poser(harmony, AccessTools.Method(fenetre, "OnReportValidation"), "ReportUI.OnReportValidation", prefix: nameof(AvantGrandeFenetre));
                poses += Poser(harmony, AccessTools.Method(fenetre, "SendReport", Type.EmptyTypes), "ReportUI.SendReport", prefix: nameof(AvantGrandeFenetre));
            }
            log.Msg($"Signaler : {poses} patch(s) posé(s).");
            Task.Run(LireReglages);
        }

        private static int Poser(HarmonyLib.Harmony harmony, MethodBase cible, string nom, string prefix = null, string postfix = null)
        {
            if (cible == null)
            {
                Commun.RegistrePatchs.Noter("Signaler", nom, false, "méthode absente");
                return 0;
            }
            try
            {
                HarmonyMethod Lien(string m) => m == null ? null
                    : new HarmonyMethod(typeof(Signaler).GetMethod(m, BindingFlags.Static | BindingFlags.NonPublic));
                harmony.Patch(cible, prefix: Lien(prefix), postfix: Lien(postfix));
                Commun.RegistrePatchs.Noter("Signaler", nom, true);
                return 1;
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("Signaler", nom, false, ex.Message);
                return 0;
            }
        }

        /// <summary>Les réglages du serveur (canal du mod), en fond : 3 essais, sinon les valeurs de repli.</summary>
        private static void LireReglages()
        {
            string json = null;
            for (int essai = 1; essai <= 3 && json == null; essai++)
            {
                json = Commun.CanalServeur.Lire(ReglagesSignalerJoueur.Sujet, frais: true);
                if (json == null) Thread.Sleep(5000);
            }
            var r = ReglagesSignalerJoueur.Lire(json);
            _r = r;
            _log?.Msg($"Signaler : {(r.Actif ? "boutons branchés au serveur" : "coupés par le serveur (le joueur est prévenu, rien ne part)")}" +
                      $" ({(r.DuServeur ? "réglages du serveur" : "valeurs de repli, serveur muet")}).");
        }

        // ─── Le menu du joueur ──────────────────────────────────────────────────────────────

        private static void AvantMenuDeFinDeCombat() => _menuDeFinDeCombat = 1;

        private static void ApresMenuDeFinDeCombat() => _menuDeFinDeCombat = 0;

        /// <summary>Le jeu fabrique le menu d'un joueur : on note où, tant qu'on le sait.</summary>
        private static void AvantMenu(object __instance)
        {
            try
            {
                if (!(__instance is Il2CppObjectBase o) || o.Pointer == IntPtr.Zero) return;
                object lien = Lire<object>(__instance, ChampLien);
                // Le chat met l'heure du message dans son lien ; les noms de la fin de combat n'en ont pas (vu en jeu).
                bool duChat = lien != null && Lire<long>(lien, ChampHeureDuLien) != 0;
                string lieu = PaquetSignaler.Lieu(
                    lienDuChat: duChat,
                    combattant: Lire<bool>(__instance, ChampEnCombat),
                    finDeCombat: _menuDeFinDeCombat > 0 || (lien != null && !duChat));
                lock (Verrou)
                {
                    if (LieuxDesMenus.Count >= GardesMax) LieuxDesMenus.Clear(); // les menus vivent quelques secondes
                    LieuxDesMenus[o.Pointer] = lieu;
                }
            }
            catch (Exception ex)
            {
                _log?.Warning($"Signaler : lieu du menu illisible ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        private static void AvantClicSignaler(object __instance)
        {
            try
            {
                long cible = Lire<long>(__instance, "m_playerId");
                string lieu = LieuDe(__instance);
                _attente = (cible, lieu, DateTime.UtcNow);
                _log?.Msg($"Signaler : clic « Signaler » ({lieu}).");
            }
            catch (Exception ex)
            {
                _log?.Warning($"Signaler : clic illisible ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        /// <summary>La petite fenêtre (annonce de groupe, sans joueur cible) : rien ne part, le joueur sait quoi faire.</summary>
        private static bool AvantPetiteFenetre()
        {
            MessageEnJeu.Dire(_r.Actif ? "signaler.annonce" : "signaler.coupe");
            _log?.Msg("Signaler : annonce de groupe retenue (aucun joueur cible), envoi d'origine bloqué.");
            return false;
        }

        // ─── La grande fenêtre ──────────────────────────────────────────────────────────────

        private static void ApresFenetre(object __instance, object[] __args)
        {
            try
            {
                if (!(__instance is Il2CppObjectBase o) || o.Pointer == IntPtr.Zero) return;
                var racine = __args?.OfType<VisualElement>().FirstOrDefault();
                if (racine == null) return;
                lock (Verrou)
                {
                    if (Racines.Count >= GardesMax) { Racines.Clear(); Descriptions.Clear(); }
                    Racines[o.Pointer] = racine;
                }
            }
            catch (Exception) { }
        }

        /// <summary>À l'ouverture : catégories cachées (l'endroit du clic classe) et bouton « Envoyer » permis.</summary>
        private static void ApresOuverture(object __instance)
        {
            try
            {
                var r = _r;
                if (!r.Actif || !r.CacherCategories) return;
                var racine = RacineDe(__instance);
                var choix = racine?.Q<VisualElement>(NomCategories);
                if (choix == null)
                {
                    _log?.Warning("Signaler : catégories introuvables dans la fenêtre, elles restent affichées.");
                    return;
                }
                // OnEnable vient de remettre la catégorie à -1 ; le jeu n'active « Signaler » qu'avec une catégorie et un texte.
                var poser = AccessTools.Method(__instance.GetType(), "UpdateReportCategory");
                if (poser == null)
                {
                    _log?.Warning("Signaler : UpdateReportCategory absente, les catégories restent affichées.");
                    return;
                }
                poser.Invoke(__instance, new object[] { CategorieCachee });
                choix.style.display = new StyleEnum<DisplayStyle>(DisplayStyle.None);
                var consigne = racine.Q<VisualElement>(NomConsigne)?.TryCast<TextElement>();
                if (consigne != null) consigne.text = Commun.ClientServi.Actuels.Texte("signaler.consigne", Commun.ClientServi.Langue());
                _log?.Msg("Signaler : fenêtre ouverte, catégories cachées.");
            }
            catch (Exception ex)
            {
                _log?.Warning($"Signaler : catégories pas cachées ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        private static void ApresDescription(object __instance, object[] __args)
        {
            try
            {
                if (!(__instance is Il2CppObjectBase o) || __args == null || __args.Length == 0 || __args[0] == null) return;
                string texte = Traverse.Create(__args[0]).Property("newValue").GetValue() as string;
                lock (Verrou) Descriptions[o.Pointer] = texte ?? "";
            }
            catch (Exception) { }
        }

        /// <summary>« Envoyer » de la grande fenêtre (validation ou envoi) : on envoie au serveur, le jeu n'envoie rien.</summary>
        private static bool AvantGrandeFenetre(object __instance)
        {
            try
            {
                if (!_r.Actif)
                {
                    MessageEnJeu.Dire("signaler.coupe");
                    Fermer(__instance);
                    return false;
                }
                long cible = Lire<long>(__instance, "m_playerId");
                var a = _attente;
                string lieu = a.Cible == cible && DateTime.UtcNow - a.Quand <= TimeSpan.FromMinutes(Commun.ClientServi.Actuels.MinutesClic) ? a.Lieu : PaquetSignaler.Monde;
                Envoyer(cible, lieu, DescriptionDe(__instance));
                _attente = default;
                Fermer(__instance);
                return false;
            }
            catch (Exception ex)
            {
                _log?.Warning($"Signaler : envoi raté ({ex.GetType().Name} : {ex.Message}) ; envoi d'origine bloqué.");
                MessageEnJeu.Dire("signaler.envoi_impossible");
                return false;
            }
        }

        private static void Fermer(object fenetre)
        {
            try
            {
                AccessTools.Method(fenetre.GetType(), "CloseCurrentPopup")?.Invoke(fenetre, null);
                var geste = AccessTools.Method(fenetre.GetType(), GesteFermer);
                if (geste != null) geste.Invoke(fenetre, new object[] { null });
                else _log?.Warning("Signaler : geste de fermeture de la fenêtre absent.");
            }
            catch (Exception ex)
            {
                _log?.Warning($"Signaler : fenêtre pas refermée ({ex.GetType().Name} : {ex.Message}).");
            }
            // La racine reste (le jeu réutilise la fenêtre) : seule la description est oubliée.
            OublierDescription(fenetre);
        }

        // ─── L'envoi ────────────────────────────────────────────────────────────────────────

        private static void Envoyer(long cible, string lieu, string raison)
        {
            var r = _r;
            string cle = ForgeLisible.CleDuCompte.Cle;
            string corps = PaquetSignaler.Corps(cle, cible, lieu, raison, "");
            if (string.IsNullOrEmpty(cle))
                _log?.Warning("Signaler : clé du compte pas encore reçue (jeu lancé hors du launcher ?) ; le serveur refusera sans elle.");
            int secondes = Commun.ClientServi.Actuels.SecondesEnvoi;
            Task.Run(() =>
            {
                try
                {
                    using var delai = new CancellationTokenSource(TimeSpan.FromSeconds(secondes));
                    using var contenu = new StringContent(corps, Encoding.UTF8, "application/json");
                    using var reponse = Http.PostAsync(Ports.HaapiUrl + r.Route, contenu, delai.Token).GetAwaiter().GetResult();
                    var lu = PaquetSignaler.LireReponse(reponse.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    if (lu.Bien) _log?.Msg($"Signaler : signalement envoyé ({lu.Lieu}) : n° {lu.Id}.");
                    else
                    {
                        _log?.Warning($"Signaler : refusé par le serveur ({(int)reponse.StatusCode} {lu.Code}).");
                        MessageEnJeu.Montrer(lu.Message, "signaler.refus");
                    }
                }
                catch (Exception ex)
                {
                    _log?.Warning($"Signaler : envoi impossible ({ex.GetType().Name} : {ex.Message}).");
                    MessageEnJeu.Dire("signaler.envoi_impossible");
                }
            });
        }

        // ─── Petits outils ──────────────────────────────────────────────────────────────────

        private static string LieuDe(object menu)
        {
            if (menu is Il2CppObjectBase o)
                lock (Verrou)
                    if (LieuxDesMenus.TryGetValue(o.Pointer, out var lieu)) return lieu;
            return PaquetSignaler.Monde;
        }

        private static VisualElement RacineDe(object fenetre)
        {
            if (!(fenetre is Il2CppObjectBase o)) return null;
            lock (Verrou)
                if (Racines.TryGetValue(o.Pointer, out var r)) return r;
            // À la première ouverture le constructeur n'a pas fini : son après-coup n'est pas encore passé.
            return Traverse.Create(fenetre).Property(ChampRacine).GetValue() as VisualElement;
        }

        private static string DescriptionDe(object fenetre)
        {
            if (fenetre is Il2CppObjectBase o)
                lock (Verrou)
                    if (Descriptions.TryGetValue(o.Pointer, out var d) && !string.IsNullOrWhiteSpace(d)) return d;
            // Repli : le champ de saisie lui-même (TextInput du jeu : « value » ou « text »).
            var champ = RacineDe(fenetre)?.Q<VisualElement>(NomDescription);
            if (champ == null) return "";
            var t = Traverse.Create(champ);
            return t.Property("value").GetValue() as string ?? t.Property("text").GetValue() as string ?? "";
        }

        private static void OublierDescription(object fenetre)
        {
            if (!(fenetre is Il2CppObjectBase o)) return;
            lock (Verrou) Descriptions.Remove(o.Pointer);
        }

        private static T Lire<T>(object o, string nom)
        {
            var t = Traverse.Create(o);
            object v = t.Property(nom).GetValue() ?? t.Field(nom).GetValue();
            return v is T x ? x : default;
        }
    }
}

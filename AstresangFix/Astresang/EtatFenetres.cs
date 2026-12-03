using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HarmonyLib;
using Il2CppInterop.Runtime;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1a-78) : l'état des fenêtres ouvertes, relevé sur demande du bot testeur.
    /// <para>Le bot écrit <c>UserData\Astresang\ecran\demande.json</c> (<c>{"id": 12, "fenetres": null, "capture": false}</c>) ;
    /// à l'image suivante, le mod relève chaque fenêtre du jeu (l'interface est un UIDocument « RootUI » rangé en couches
    /// RootLow, RootMedium, RootMenu, RootPopup… ; chaque enfant nommé d'une couche est une fenêtre : « Chat », « Smiley »…) :
    /// son nom, sa couche, si elle est affichée, sa place, et chaque élément de son arbre d'interface qui a un nom ou un texte (nom, genre,
    /// texte, place dans le panneau, affiché, cliquable, classes de style, chemin des parents nommés « a/b/c ») ; « echelle » = pixels de l'écran par unité du panneau. Il écrit le tout dans
    /// <c>releve-12.json</c> (même dossier, écrit d'un coup) et, si demandé, une capture du jeu <c>capture-12.png</c>.</para>
    /// <para>Rien n'est changé dans le jeu : le mod ne fait que lire (sauf « fermer » : sur demande du bot, étape D1a-79, un
    /// clic sur le bouton « Fermer » d'une fenêtre, voir <see cref="Fermer"/>). Aucun texte n'est montré au joueur.</para>
    /// <para>Réglages : <c>UserData\MelonPreferences.cfg</c>, catégorie <c>[EtatFenetres]</c> (Actif, Dossier, IntervalleMs,
    /// CouchesFenetres, ElementsMax, TexteMax, AvecAnonymes, ProfondeurMax, DossierParCopie, BoutonsFermer).</para>
    /// <para>Étape D1a-85 : chaque enfant nommé d'un conteneur sans nom est une fenêtre (la boîte de quantité « Utilisation
    /// multiple » = TemplateContainer › blockClick + popup), une fenêtre « …Window » (WindowFigma) est son propre cadre, les
    /// fenêtres posées à côté des couches sont relevées, et le diagnostic prend une profondeur (réglages HorsCouches,
    /// HorsCouchesExclues, AnonymesProfondeur, CadrePropre, DiagnosticProfondeur).</para>
    /// <para>Branché sans toucher à <c>Class1.cs</c> : le <c>Prepare</c> du patch <see cref="EtatFenetresBranchement"/>
    /// (appelé par Harmony au démarrage du mod) s'abonne à <c>MelonEvents.OnUpdate</c> et ne pose aucun patch.</para>
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] EtatFenetres : prêt (dossier …) », puis une ligne par demande
    /// « [Astresang] EtatFenetres : demande 12 : 9 fenêtre(s) (Chat, ActionBar1, …), 312 élément(s). »
    /// ou « … demande 12 : erreur … ».
    /// </remarks>
    public static class EtatFenetres
    {
        // Valeurs de repli (les vraies sont dans MelonPreferences.cfg).
        private const string DossierParDefaut = "Astresang\\ecran";
        private const string ClassesParDefaut = "^Root(Low|Medium|High|Top|Menu|Popup|Tooltip|LoadingScreen)$";

        private static MelonPreferences_Entry<bool> _actif;
        private static MelonPreferences_Entry<string> _dossier;
        private static MelonPreferences_Entry<int> _intervalleMs;
        private static MelonPreferences_Entry<string> _classes;
        private static MelonPreferences_Entry<int> _elementsMax;
        private static MelonPreferences_Entry<int> _texteMax;
        private static MelonPreferences_Entry<bool> _avecAnonymes;
        private static MelonPreferences_Entry<int> _profondeurMax;
        private static MelonPreferences_Entry<bool> _parCopie;
        private static MelonPreferences_Entry<string> _boutonsFermer;
        private const string BoutonsParDefaut = "btn_close";
        private static MelonPreferences_Entry<string> _seules;
        private const string SeulesParDefaut = "^contextMenuRoot$";
        private static Regex _motifSeules;
        // étape D1a-85 : fenêtres d'à côté des couches, conteneurs sans nom emboîtés, diagnostic plus profond
        private static MelonPreferences_Entry<bool> _horsCouches;
        private static MelonPreferences_Entry<string> _horsCouchesExclues;
        private static Regex _motifHorsCouchesExclues;
        private static MelonPreferences_Entry<int> _anonymesProfondeur;
        private static MelonPreferences_Entry<int> _diagnosticProfondeur;
        private static MelonPreferences_Entry<bool> _cadrePropre;

        private static bool _branche;
        private static float _prochaine;
        private static string _dernierContenu;
        private static string _dossierPlein;
        private static Regex _motifClasses;

        internal static void Brancher()
        {
            if (_branche) return;
            _branche = true;
            try
            {
                var c = MelonPreferences.CreateCategory("EtatFenetres", "Astresang : état des fenêtres pour le bot testeur");
                _actif = c.CreateEntry("Actif", true, "Répondre aux demandes du bot testeur (lecture seule).");
                _dossier = c.CreateEntry("Dossier", DossierParDefaut, "Dossier des demandes et relevés, sous UserData.");
                _intervalleMs = c.CreateEntry("IntervalleMs", 250, "Tous les combien de ms regarder s'il y a une demande.");
                _classes = c.CreateEntry("CouchesFenetres", ClassesParDefaut, "Expression : les couches de l'interface dont chaque enfant nommé est une fenêtre.");
                _elementsMax = c.CreateEntry("ElementsMax", 4000, "Éléments relevés au plus par fenêtre.");
                _texteMax = c.CreateEntry("TexteMax", 400, "Caractères gardés au plus par texte.");
                _avecAnonymes = c.CreateEntry("AvecAnonymes", false, "Relever aussi les éléments sans nom ni texte.");
                _profondeurMax = c.CreateEntry("ProfondeurMax", 60, "Profondeur maximale de l'arbre relevé.");
                _boutonsFermer = c.CreateEntry("BoutonsFermer", BoutonsParDefaut, "Étape D1a-79 : noms des boutons « Fermer » cliqués par une demande « fermer » du bot (séparés par |).");
                EtatFenetresActions.Brancher(c); // étape D1a-81 : les gestes demandés par le bot
                _seules = c.CreateEntry("FenetresSeules", SeulesParDefaut, "Étape D1a-81 : expression : les éléments hors des couches qui sont eux-mêmes une fenêtre (le menu du clic droit, contextMenuRoot, est à côté des couches).");
                _horsCouches = c.CreateEntry("HorsCouches", true, "Étape D1a-85 : relever aussi chaque fenêtre posée à côté des couches (enfant nommé d'un parent des couches qui n'est ni une couche ni un parent de couche).");
                _horsCouchesExclues = c.CreateEntry("HorsCouchesExclues", "", "Étape D1a-85 : expression : les noms d'à côté des couches qui ne sont pas des fenêtres (vide = aucun).");
                _anonymesProfondeur = c.CreateEntry("AnonymesProfondeur", 4, "Étape D1a-85 : niveaux de conteneurs sans nom traversés pour trouver le nom d'une fenêtre.");
                _diagnosticProfondeur = c.CreateEntry("DiagnosticProfondeur", 7, "Étape D1a-85 : profondeur de l'arbre écrit par une demande « diagnostic » (la demande peut donner \"profondeur\").");
                _cadrePropre = c.CreateEntry("CadrePropre", true, "Étape D1a-85 : une fenêtre dont le genre commence ou finit par « Window » (WindowFigma…) est son propre cadre (sinon : son premier enfant « …Window »).");
                if (!string.IsNullOrWhiteSpace(_horsCouchesExclues.Value)) _motifHorsCouchesExclues = new Regex(_horsCouchesExclues.Value);
                _parCopie = c.CreateEntry("DossierParCopie", true, "Étape D1a-79 : un sous-dossier par jeu lancé par le bot (nom de la copie, variable TitreVariable) : plusieurs jeux d'une même copie ne se répondent plus les uns aux autres.");
                _dossierPlein = Path.Combine(MelonEnvironment.UserDataDirectory, _dossier.Value ?? DossierParDefaut);
                string copie = _parCopie.Value ? EtatFenetresTitre.Copie : null;
                if (!string.IsNullOrEmpty(copie))
                {
                    foreach (char x in Path.GetInvalidFileNameChars()) copie = copie.Replace(x, '_');
                    _dossierPlein = Path.Combine(_dossierPlein, copie);
                }
                Directory.CreateDirectory(_dossierPlein);
                _motifClasses = new Regex(string.IsNullOrWhiteSpace(_classes.Value) ? ClassesParDefaut : _classes.Value);
                _motifSeules = new Regex(string.IsNullOrWhiteSpace(_seules.Value) ? SeulesParDefaut : _seules.Value);
                MelonEvents.OnUpdate.Subscribe(ChaqueImage);
                Commun.RegistrePatchs.Noter("EtatFenetres", "MelonEvents.OnUpdate", true);
                MelonLogger.Msg($"EtatFenetres : prêt (dossier {_dossierPlein}, {(_actif.Value ? "actif" : "coupé")}).");
            }
            catch (Exception ex)
            {
                Commun.RegistrePatchs.Noter("EtatFenetres", "MelonEvents.OnUpdate", false, ex.Message);
                MelonLogger.Warning($"EtatFenetres : pas branché ({ex.GetType().Name} : {ex.Message}).");
            }
        }

        /// <summary>Sur le fil du jeu : une demande nouvelle ? (fichier relu tous les IntervalleMs).</summary>
        private static void ChaqueImage()
        {
            if (_actif == null || !_actif.Value) return;
            EtatFenetresActions.Pas();              // étape D1a-81 : un geste en cours avance d'une étape par image
            if (EtatFenetresActions.Occupe) return; // la demande suivante attend la fin des gestes
            float t = Time.realtimeSinceStartup;
            if (t < _prochaine) return;
            _prochaine = t + Math.Max(50, _intervalleMs.Value) / 1000f;
            string chemin = Path.Combine(_dossierPlein, "demande.json");
            string contenu;
            try
            {
                if (!File.Exists(chemin)) return;
                contenu = File.ReadAllText(chemin, Encoding.UTF8);
            }
            catch { return; } // le bot est en train d'écrire : on relira
            if (contenu == _dernierContenu) return;
            _dernierContenu = contenu;
            Repondre(contenu);
        }

        private static void Repondre(string contenu)
        {
            long id = 0;
            HashSet<string> voulues = null;
            HashSet<string> aFermer = null;
            bool capture = false;
            bool actions = false;
            try
            {
                using var doc = JsonDocument.Parse(contenu);
                var r = doc.RootElement;
                if (r.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number) id = i.GetInt64();
                if (r.TryGetProperty("capture", out var c) && c.ValueKind == JsonValueKind.True) capture = true;
                if (r.TryGetProperty("fenetres", out var f) && f.ValueKind == JsonValueKind.Array)
                {
                    voulues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var n in f.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) voulues.Add(n.GetString());
                }
                if (r.TryGetProperty("fermer", out var fe) && fe.ValueKind == JsonValueKind.Array)
                {
                    aFermer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var n in fe.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) aFermer.Add(n.GetString());
                }
                if (r.TryGetProperty("actions", out var ac) && ac.ValueKind == JsonValueKind.Array)
                {
                    // étape D1a-81 : des gestes à jouer (fermer d'abord ce qui est demandé), le relevé suivra leur fin
                    if (aFermer != null && aFermer.Count > 0) Fermer(id, aFermer);
                    actions = EtatFenetresActions.Prendre(id, r, voulues, capture);
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"EtatFenetres : demande illisible ({ex.Message}).");
                return;
            }
            if (actions) return;
            if (contenu.Contains("\"diagnostic\": true") || contenu.Contains("\"diagnostic\":true"))
            {
                int prof = _diagnosticProfondeur?.Value ?? 7;
                try
                {
                    using var dd = JsonDocument.Parse(contenu);
                    if (dd.RootElement.TryGetProperty("profondeur", out var pr) && pr.ValueKind == JsonValueKind.Number) prof = pr.GetInt32();
                }
                catch { }
                try { Diagnostic(Path.Combine(_dossierPlein, $"arbre-{id}.txt"), prof); MelonLogger.Msg($"EtatFenetres : diagnostic {id} écrit (profondeur {prof})."); }
                catch (Exception ex) { MelonLogger.Warning($"EtatFenetres : diagnostic {id} : erreur ({ex.Message})."); }
            }
            try
            {
                if (aFermer != null && aFermer.Count > 0) Fermer(id, aFermer);
                var releve = Relever(voulues, out int nbElements);
                string sortie = Path.Combine(_dossierPlein, $"releve-{id}.json");
                string capturePng = null;
                if (capture)
                {
                    capturePng = Path.Combine(_dossierPlein, $"capture-{id}.png");
                    ScreenCapture.CaptureScreenshot(capturePng); // écrite par Unity à la fin de l'image
                }
                Ecrire(sortie, id, releve, capturePng);
                var noms = new List<string>();
                foreach (var fe in releve) if (fe.Affichee) noms.Add(fe.Nom);
                MelonLogger.Msg($"EtatFenetres : demande {id} : {noms.Count} fenêtre(s) ({string.Join(", ", noms)}), {nbElements} élément(s)"
                                + (capture ? ", capture demandée." : "."));
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"EtatFenetres : demande {id} : erreur ({ex.GetType().Name} : {ex.Message}).");
                try { Ecrire(Path.Combine(_dossierPlein, $"releve-{id}.json"), id, new List<Fenetre>(), null, ex.Message); } catch { }
            }
        }

        // ─── Pour les gestes du bot (étape D1a-81, EtatFenetresActions) ────────────────────────

        /// <summary>Après les gestes d'une demande : le relevé habituel, avec le compte rendu des gestes.</summary>
        internal static void RepondreApresActions(long id, HashSet<string> voulues, bool capture, Action<Utf8JsonWriter> compteRendu)
        {
            try
            {
                var releve = Relever(voulues, out int nbElements);
                string capturePng = null;
                if (capture)
                {
                    capturePng = Path.Combine(_dossierPlein, $"capture-{id}.png");
                    ScreenCapture.CaptureScreenshot(capturePng);
                }
                Ecrire(Path.Combine(_dossierPlein, $"releve-{id}.json"), id, releve, capturePng, null, compteRendu);
                var noms = new List<string>();
                foreach (var fe in releve) if (fe.Affichee) noms.Add(fe.Nom);
                MelonLogger.Msg($"EtatFenetres : demande {id} (après gestes) : {noms.Count} fenêtre(s) ({string.Join(", ", noms)}), {nbElements} élément(s).");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"EtatFenetres : demande {id} (après gestes) : erreur ({ex.GetType().Name} : {ex.Message}).");
                try { Ecrire(Path.Combine(_dossierPlein, $"releve-{id}.json"), id, new List<Fenetre>(), null, ex.Message, compteRendu); } catch { }
            }
        }

        /// <summary>Les fenêtres du jeu (chaque enfant nommé d'une couche, et celles d'à côté des couches), affichées ou non.</summary>
        internal static List<VisualElement> RacinesPourActions()
        {
            var out_ = new List<VisualElement>();
            var couches = new List<VisualElement>();
            var seules = new List<VisualElement>();
            Panneaux(couches, seules);
            out_.AddRange(seules);
            foreach (var couche in couches)
            {
                int n = couche.hierarchy.childCount;
                for (int i = 0; i < n; i++)
                {
                    foreach (var racine in NommeesSous(couche.hierarchy[i])) out_.Add(racine);
                }
            }
            return out_;
        }

        /// <summary>
        /// Les couches de fenêtres de tous les panneaux du jeu, et les fenêtres hors des couches : celles du motif
        /// FenetresSeules (le menu du clic droit) et, étape D1a-85, avec HorsCouches, chaque enfant nommé d'un parent des
        /// couches qui n'est ni une couche ni un parent de couche (une fenêtre posée à côté de « RootLayer »).
        /// </summary>
        private static void Panneaux(List<VisualElement> couches, List<VisualElement> seules)
        {
            var vues = new HashSet<IntPtr>();
            var docs = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<UIDocument>());
            foreach (var o in docs)
            {
                var arbre = o?.TryCast<UIDocument>()?.rootVisualElement?.panel?.visualTree;
                if (arbre == null || !vues.Add(arbre.Pointer)) continue;
                int avant = couches.Count;
                Couches(arbre, couches, 0, seules);
                if (seules == null || _horsCouches == null || !_horsCouches.Value) continue;
                // les parents des couches de ce panneau, puis leurs autres enfants
                var parents = new HashSet<IntPtr>();
                for (int k = avant; k < couches.Count; k++)
                    for (var x = couches[k].parent; x != null; x = x.parent) parents.Add(x.Pointer);
                var prises = new HashSet<IntPtr>();
                foreach (var s in seules) prises.Add(s.Pointer);
                for (int k = avant; k < couches.Count; k++) prises.Add(couches[k].Pointer);
                var faits = new HashSet<IntPtr>();
                for (int k = avant; k < couches.Count; k++)
                {
                    for (var p = couches[k].parent; p != null; p = p.parent)
                    {
                        if (!faits.Add(p.Pointer)) break;
                        int n = p.hierarchy.childCount;
                        for (int i = 0; i < n; i++)
                        {
                            var enfant = p.hierarchy[i];
                            if (enfant == null || parents.Contains(enfant.Pointer) || prises.Contains(enfant.Pointer)) continue;
                            foreach (var racine in NommeesSous(enfant))
                            {
                                if (!prises.Add(racine.Pointer)) continue;
                                if (_motifHorsCouchesExclues != null && _motifHorsCouchesExclues.IsMatch(racine.name)) continue;
                                seules.Add(racine);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>Une fenêtre affichée, comme dans le relevé (conteneur et cadre affichés, de taille non nulle).</summary>
        internal static bool FenetreAfficheePourActions(VisualElement racine)
        {
            var cadre = CadreDe(racine);
            var r = (cadre ?? racine).worldBound;
            return Affiche(racine) && (cadre == null || Affiche(cadre)) && r.width > 1f && r.height > 1f;
        }

        internal static bool AfficheePourActions(VisualElement e) => Affiche(e);

        /// <summary>
        /// Étape D1a-81 : une fenêtre sans nom dans une couche (une fenêtre de message du jeu : TemplateContainer sans nom,
        /// puis « popup ») prend le nom de son enfant nommé, qui devient la fenêtre.
        /// Étape D1a-85 : TOUS les enfants nommés du premier niveau qui en a deviennent des fenêtres (la boîte de quantité
        /// « Utilisation multiple » : TemplateContainer sans nom › blockClick (fond qui bloque les clics) puis popup
        /// (WindowFigma : btnMin, inputQty, btnMax, btnOk) ; avant, seul blockClick était relevé) ; les conteneurs sans nom
        /// emboîtés sont traversés (largeur d'abord, AnonymesProfondeur niveaux). Aucun nom : liste vide.
        /// </summary>
        private static List<VisualElement> NommeesSous(VisualElement e)
        {
            var r = new List<VisualElement>();
            if (e == null) return r;
            if (!string.IsNullOrEmpty(e.name)) { r.Add(e); return r; }
            int max = Math.Max(1, _anonymesProfondeur?.Value ?? 4);
            var niveau = new List<VisualElement> { e };
            for (int p = 0; p < max && niveau.Count > 0 && r.Count == 0; p++)
            {
                var suivant = new List<VisualElement>();
                foreach (var x in niveau)
                {
                    int n = x.hierarchy.childCount;
                    for (int i = 0; i < n; i++)
                    {
                        var y = x.hierarchy[i];
                        if (y == null) continue;
                        if (!string.IsNullOrEmpty(y.name)) r.Add(y);
                        else suivant.Add(y);
                    }
                }
                niveau = suivant;
            }
            return r;
        }

        internal static string FermerUnePourActions(VisualElement racine) => FermerUne(racine);

        // ─── Le diagnostic (pour qui développe : l'arbre des panneaux) ────────────────────────

        private static void Diagnostic(string chemin, int profondeur)
        {
            var sb = new StringBuilder();
            var docs = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<UIDocument>());
            sb.AppendLine($"UIDocument : {docs.Length}");
            var panneaux = new HashSet<IntPtr>();
            foreach (var o in docs)
            {
                var doc = o?.TryCast<UIDocument>();
                var racine = doc?.rootVisualElement;
                sb.AppendLine($"doc {doc?.name} actif={doc?.isActiveAndEnabled} racine={(racine == null ? "-" : racine.name)}");
                var arbre = racine?.panel?.visualTree;
                if (arbre != null && panneaux.Add(arbre.Pointer)) Arbre(arbre, sb, 0, Math.Max(1, profondeur));
            }
            File.WriteAllText(chemin, sb.ToString(), Encoding.UTF8);
        }

        private static void Arbre(VisualElement e, StringBuilder sb, int p, int max)
        {
            if (e == null || p > max) return;
            bool aff = Affiche(e);
            string t = Texte(e);
            sb.Append(' ', p * 2).Append(GenreDe(e)).Append(" #").Append(e.name).Append(aff ? "" : " (caché)")
              .Append(t == null ? "" : " « " + (t.Length > 40 ? t.Substring(0, 40) : t) + " »");
            try { var r = e.worldBound; sb.Append($" [{r.x:0},{r.y:0},{r.width:0},{r.height:0}]"); } catch { } // étape D1a-85 : la place
            var cl = Classes(e);
            if (cl != null) sb.Append(" .").Append(string.Join(".", cl));
            sb.AppendLine();
            if (!aff) return;
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++) Arbre(e.hierarchy[i], sb, p + 1, max);
        }

        // ─── Le relevé ─────────────────────────────────────────────────────────────────────

        private sealed class Fenetre
        {
            public string Nom = "", Classe = "";
            public bool Affichee;
            public Rect Place;
            public float Echelle = 1f;
            public readonly List<Element> Elements = new List<Element>();
        }

        private sealed class Element
        {
            public string Nom, Genre, Texte, Parent;
            public Rect Place;
            public bool Visible, Actif;
            public List<string> Classes;
        }

        private static List<Fenetre> Relever(HashSet<string> voulues, out int nbElements)
        {
            nbElements = 0;
            var fenetres = new List<Fenetre>();
            // L'interface du jeu (vu le 21/11 dans le client 3.6.10.11) : un UIDocument « RootUI », sous lui
            // « RootLayer » et ses couches (RootLow, RootMedium, RootHigh, RootTop, RootMenu, RootPopup, RootTooltip…) ;
            // chaque enfant nommé d'une couche est une fenêtre (« Chat », « Smiley »…), qui porte une MagneticDragWindow.
            var couches = new List<VisualElement>();
            var seules = new List<VisualElement>();
            Panneaux(couches, seules);
            foreach (var racine in seules)
            {
                if (voulues != null && !voulues.Contains(racine.name)) continue;
                var f = new Fenetre { Nom = racine.name, Classe = (racine.parent?.name ?? "") + "/" + GenreDe(racine) };
                Remplir(f, racine);
                nbElements += f.Elements.Count;
                fenetres.Add(f);
            }
            foreach (var couche in couches)
            {
                int n = couche.hierarchy.childCount;
                for (int i = 0; i < n; i++)
                {
                    foreach (var racine in NommeesSous(couche.hierarchy[i]))
                    {
                        string nom = racine.name;
                        if (voulues != null && !voulues.Contains(nom)) continue;
                        var f = new Fenetre { Nom = nom, Classe = couche.name + "/" + GenreFenetre(racine) };
                        Remplir(f, racine);
                        nbElements += f.Elements.Count;
                        fenetres.Add(f);
                    }
                }
            }
            return fenetres;
        }

        /// <summary>
        /// Étape D1a-79 : ferme les fenêtres nommées dans la demande (« fermer »), seulement sur demande du bot testeur :
        /// la montée de niveau « NIVEAU 200 » que donne la préparation du personnage couvre le chat que le bot lit par
        /// OCR et retient la fin de combat. Clic sur son bouton « Fermer » (<see cref="FermerUne"/>), sinon cachée.
        /// Journal : « [Astresang] EtatFenetres : demande 12 : fenêtre(s) fermée(s) : LevelUp (clic btn_close). »
        /// </summary>
        private static void Fermer(long id, HashSet<string> noms)
        {
            var cachees = new List<string>();
            var couches = new List<VisualElement>();
            var vues = new HashSet<IntPtr>();
            var docs = UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<UIDocument>());
            foreach (var o in docs)
            {
                var arbre = o?.TryCast<UIDocument>()?.rootVisualElement?.panel?.visualTree;
                if (arbre == null || !vues.Add(arbre.Pointer)) continue;
                Couches(arbre, couches, 0);
            }
            foreach (var couche in couches)
            {
                int n = couche.hierarchy.childCount;
                for (int i = 0; i < n; i++)
                {
                    var racine = couche.hierarchy[i];
                    string nom = racine?.name;
                    if (string.IsNullOrEmpty(nom) || !noms.Contains(nom) || !Affiche(racine)) continue;
                    cachees.Add(nom + " (" + FermerUne(racine) + ")");
                }
            }
            MelonLogger.Msg($"EtatFenetres : demande {id} : fenêtre(s) fermée(s) : {(cachees.Count == 0 ? "aucune" : string.Join(", ", cachees))}.");
        }

        /// <summary>
        /// Ferme une fenêtre comme un clic du joueur sur son bouton « Fermer » (nom réglable : BoutonsFermer, vu dans le
        /// jeu : <c>btn_close</c> de LevelUp, un <c>DofusButtonCustom</c>) : le jeu la retire de sa file de fenêtres
        /// (la fin de combat attendait derrière). Sans bouton : la fenêtre est seulement cachée (visible = faux).
        /// </summary>
        private static string FermerUne(VisualElement racine)
        {
            foreach (string nomBouton in (_boutonsFermer?.Value ?? BoutonsParDefaut).Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var b = Chercher(racine, nomBouton.Trim(), 0);
                if (b == null) continue;
                try
                {
                    var custom = b.TryCast<Il2CppCore.UILogic.Components.Figma.DofusButtonCustom>();
                    if (custom != null) { custom.InvokeSimulateSingleClick(new NavigationSubmitEvent()); return "clic " + nomBouton; }
                    var simple = b.TryCast<Il2CppCore.UILogic.Components.DofusButton>();
                    if (simple != null && simple.clickable != null) { simple.clickable.Invoke(new NavigationSubmitEvent()); return "clic " + nomBouton; }
                    var bouton = b.TryCast<Button>();
                    if (bouton != null && bouton.clickable != null) { bouton.clickable.Invoke(new NavigationSubmitEvent()); return "clic " + nomBouton; }
                }
                catch (Exception ex) { MelonLogger.Warning($"EtatFenetres : clic sur {nomBouton} : {ex.GetType().Name} : {ex.Message}"); }
            }
            racine.visible = false;
            return "cachée";
        }

        private static VisualElement Chercher(VisualElement e, string nom, int p)
        {
            if (e == null || p > (_profondeurMax?.Value ?? 60)) return null;
            if (e.name == nom && Affiche(e)) return e;
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++)
            {
                var r = Chercher(e.hierarchy[i], nom, p + 1);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Les couches de fenêtres : les éléments dont le nom suit le motif CouchesFenetres (« Root… »).</summary>
        private static void Couches(VisualElement e, List<VisualElement> couches, int p, List<VisualElement> seules = null)
        {
            if (e == null || p > 6) return;
            if (!string.IsNullOrEmpty(e.name) && _motifClasses.IsMatch(e.name)) { couches.Add(e); return; }
            // étape D1a-81 : une fenêtre hors des couches (le menu du clic droit) est prise elle-même
            if (seules != null && !string.IsNullOrEmpty(e.name) && _motifSeules != null && _motifSeules.IsMatch(e.name)) { seules.Add(e); return; }
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++) Couches(e.hierarchy[i], couches, p + 1, seules);
        }

        /// <summary>La vraie fenêtre sous le conteneur : son premier élément « …Window » (MagneticDragWindow…), ou null.</summary>
        private static VisualElement CadreDe(VisualElement racine)
        {
            // étape D1a-85 : une fenêtre qui est elle-même un cadre (WindowFigma de la boîte de quantité) : son en-tête
            // HeaderWindow, caché quand la boîte n'a pas de titre, n'est pas son cadre
            if (_cadrePropre?.Value ?? true)
            {
                string genre = GenreDe(racine); // WindowFigma, HeaderWindow, MagneticDragWindow…
                if (genre.StartsWith("Window", StringComparison.Ordinal) || genre.EndsWith("Window", StringComparison.Ordinal)) return null;
            }
            int n = racine.hierarchy.childCount;
            for (int i = 0; i < n; i++)
            {
                var e = racine.hierarchy[i];
                if (GenreDe(e).EndsWith("Window", StringComparison.Ordinal)) return e;
            }
            return null;
        }

        private static string GenreFenetre(VisualElement racine) => GenreDe(CadreDe(racine) ?? racine);

        /// <summary>
        /// Une fenêtre : place et visibilité de son cadre (« …Window ») s'il en a un, sinon du conteneur (souvent
        /// plein écran) ; affichée = conteneur et cadre affichés, de taille non nulle. Puis ses éléments.
        /// </summary>
        private static void Remplir(Fenetre f, VisualElement racine)
        {
            var cadre = CadreDe(racine);
            var vue = cadre ?? racine;
            f.Place = vue.worldBound;
            try
            {
                float large = racine.panel.visualTree.worldBound.width;
                if (large > 1f && !float.IsNaN(large)) f.Echelle = Screen.width / large;
            }
            catch { }
            var r = vue.worldBound;
            f.Affichee = Affiche(racine) && (cadre == null || Affiche(cadre)) && r.width > 1f && r.height > 1f;
            Parcourir(racine, f, null, f.Affichee, 0);
        }

        private static bool Affiche(VisualElement e)
        {
            try
            {
                var s = e.resolvedStyle;
                return s.display != DisplayStyle.None && s.visibility != Visibility.Hidden && s.opacity > 0.01f;
            }
            catch { return true; }
        }

        private static void Parcourir(VisualElement e, Fenetre f, string parentNomme, bool parentVisible, int profondeur)
        {
            if (e == null || f.Elements.Count >= _elementsMax.Value || profondeur > _profondeurMax.Value) return;
            bool visible = parentVisible && Affiche(e);
            string nom = e.name;
            string texte = Texte(e);
            if (_avecAnonymes.Value || !string.IsNullOrEmpty(nom) || !string.IsNullOrEmpty(texte))
            {
                var el = new Element
                {
                    Nom = nom ?? "",
                    Genre = GenreDe(e),
                    Texte = texte,
                    Parent = parentNomme ?? "",
                    Place = e.worldBound,
                    Visible = visible,
                    Actif = Actif(e),
                    Classes = Classes(e),
                };
                f.Elements.Add(el);
            }
            string pourEnfants = string.IsNullOrEmpty(nom) ? parentNomme : (string.IsNullOrEmpty(parentNomme) ? nom : parentNomme + "/" + nom);
            int n;
            try { n = e.hierarchy.childCount; } catch { n = e.childCount; }
            for (int i = 0; i < n; i++)
            {
                VisualElement enfant;
                try { enfant = e.hierarchy[i]; } catch { try { enfant = e.ElementAt(i); } catch { continue; } }
                Parcourir(enfant, f, pourEnfants, visible, profondeur + 1);
            }
        }

        private static string GenreDe(VisualElement e)
        {
            try { return e.GetIl2CppType()?.Name ?? "VisualElement"; } catch { return "VisualElement"; }
        }

        private static bool Actif(VisualElement e)
        {
            try { return e.enabledInHierarchy; } catch { return true; }
        }

        private static string Texte(VisualElement e)
        {
            string t = null;
            try
            {
                var champ = e.TryCast<TextField>();
                if (champ != null) t = champ.value;
                else
                {
                    var te = e.TryCast<TextElement>();
                    if (te != null) t = te.text;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(t)) return null;
            int max = Math.Max(20, _texteMax.Value);
            return t.Length > max ? t.Substring(0, max) + "…" : t;
        }

        private static List<string> Classes(VisualElement e)
        {
            try
            {
                var liste = new List<string>();
                var it = e.GetClasses();
                if (it == null) return null;
                var en = it.GetEnumerator();
                var suite = en?.TryCast<Il2CppSystem.Collections.IEnumerator>();
                if (suite == null) return null;
                while (suite.MoveNext()) liste.Add(en.Current);
                return liste.Count == 0 ? null : liste;
            }
            catch { return null; }
        }

        // ─── L'écriture ───────────────────────────────────────────────────────────────────

        private static void Ecrire(string chemin, long id, List<Fenetre> fenetres, string capture, string erreur = null, Action<Utf8JsonWriter> plus = null)
        {
            string tmp = chemin + ".tmp";
            using (var flux = File.Create(tmp))
            using (var w = new Utf8JsonWriter(flux, new JsonWriterOptions { Indented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                w.WriteStartObject();
                w.WriteNumber("id", id);
                w.WriteString("heure", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"));
                w.WriteStartArray("ecran"); w.WriteNumberValue(Screen.width); w.WriteNumberValue(Screen.height); w.WriteEndArray();
                if (erreur != null) w.WriteString("erreur", erreur);
                if (capture != null) w.WriteString("capture", capture);
                plus?.Invoke(w); // étape D1a-81 : le compte rendu des gestes joués
                w.WriteStartArray("fenetres");
                foreach (var f in fenetres)
                {
                    w.WriteStartObject();
                    w.WriteString("nom", f.Nom);
                    w.WriteString("classe", f.Classe);
                    w.WriteBoolean("affichee", f.Affichee);
                    Place(w, "rect", f.Place); w.WriteNumber("echelle", Math.Round(f.Echelle, 4));
                    w.WriteStartArray("elements");
                    foreach (var e in f.Elements)
                    {
                        w.WriteStartObject();
                        w.WriteString("nom", e.Nom);
                        w.WriteString("genre", e.Genre);
                        if (e.Texte != null) w.WriteString("texte", e.Texte);
                        Place(w, "rect", e.Place);
                        w.WriteBoolean("visible", e.Visible);
                        w.WriteBoolean("actif", e.Actif);
                        if (!string.IsNullOrEmpty(e.Parent)) w.WriteString("parent", e.Parent);
                        if (e.Classes != null)
                        {
                            w.WriteStartArray("classes");
                            foreach (var c in e.Classes) w.WriteStringValue(c);
                            w.WriteEndArray();
                        }
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            File.Move(tmp, chemin, true);
        }

        private static void Place(Utf8JsonWriter w, string nom, Rect r)
        {
            w.WriteStartArray(nom);
            foreach (float v in new[] { r.x, r.y, r.width, r.height })
                w.WriteNumberValue(float.IsNaN(v) || float.IsInfinity(v) ? 0 : (int)Math.Round(v));
            w.WriteEndArray();
        }
    }

    /// <summary>
    /// Branche <see cref="EtatFenetres"/> au démarrage du mod sans ligne dans <c>Class1.cs</c> : Harmony appelle
    /// <c>Prepare</c> pour chaque classe de patch ; elle branche le relevé et répond « non » (aucun patch posé).
    /// </summary>
    [HarmonyPatch]
    public static class EtatFenetresBranchement
    {
        public static bool Prepare()
        {
            EtatFenetres.Brancher();
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;
using UnityEngine.UIElements;

namespace AstresangFix.Astresang
{
    /// <summary>
    /// Astresang (étape D1a-81) : le mod joue dans le jeu, sur demande du bot testeur, les gestes d'un joueur sur
    /// l'interface : ouvrir une fenêtre, cliquer (simple, double, droit), survoler, cocher, taper un texte, glisser un objet
    /// d'une case à une autre, fermer ; puis il répond par un relevé (<see cref="EtatFenetres"/>).
    /// <para>Pourquoi : dans le bureau séparé, le jeu ne voit ni les touches ni les clics postés (D1a-80), et la vraie souris
    /// ne sert qu'à un jeu à la fois. Ici, le mod fabrique les événements de pointeur d'UI Toolkit (PointerMove, PointerDown,
    /// PointerUp) à la place de l'élément visé et les envoie au panneau du jeu : ce sont les vrais gestionnaires de
    /// l'interface du jeu qui réagissent (boutons, onglets, glisser-déposer, infobulles), comme pour un clic du joueur.
    /// Le serveur reçoit ensuite les messages que le jeu envoie lui-même.</para>
    /// <para>Demande (écrite par le bot, même fichier que le relevé) :
    /// <c>{"id": 12, "actions": [{"geste": "cliquer", "fenetre": "PlayerInventory", "element": "btnPlus"}, …], "fenetres": null, "capture": false}</c>.
    /// Un élément se vise par <c>fenetre</c> (nom de la fenêtre, « * » = toutes), <c>element</c> (nom, « * » en fin = commence
    /// par), et au besoin <c>dans</c> (un parent nommé), <c>texte</c> (son texte, sans balises), <c>contient</c>, <c>avec</c>
    /// (le texte d'un voisin : la tuile dont le nom est « Essai A »), <c>index</c> (le n-ième, à partir de 0), <c>cache</c>
    /// (accepter un élément caché). Gestes : <c>ouvrir</c> (fenêtre + <c>par</c> : l'élément à cliquer pour l'ouvrir),
    /// <c>cliquer</c> (<c>double</c>, <c>droit</c>, <c>methode</c> pointeur|direct, <c>couvert</c> forcer|refuser),
    /// <c>survoler</c>, <c>cocher</c> (<c>etat</c>), <c>taper</c> (<c>texte_a_taper</c>, <c>valider</c>), <c>glisser</c>
    /// (<c>vers</c> : l'élément d'arrivée), <c>fermer</c>, <c>attendre</c> (<c>ms</c>).</para>
    /// <para>Réponse : le relevé habituel <c>releve-12.json</c>, avec en plus <c>actions</c> : pour chaque geste
    /// <c>{"geste", "ok", "detail", "element", "sous_le_pointeur"}</c>. Rien n'est montré au joueur.</para>
    /// <para>Réglages (<c>UserData\MelonPreferences.cfg</c>, catégorie <c>[EtatFenetres]</c>) : ActionsActives, ActionsPasMs,
    /// ActionsMaxMs, ActionsGlisserPas, ActionsSurvolMs, ActionsAvecProfondeur, ActionsOuvrirMs ; étape D1a-85 :
    /// ActionsCouvertDirect (bouton couvert : clic par sa méthode), ActionsGlisserForcerMouvements (départ couvert d'un glisser).</para>
    /// </summary>
    /// <remarks>
    /// Journal : « [Astresang] EtatFenetres : actions 12 : cliquer PlayerInventory/btnPlus : bon (sous le pointeur : btnPlus). »,
    /// une ligne par geste, puis la ligne habituelle du relevé.
    /// </remarks>
    internal static class EtatFenetresActions
    {
        // Valeurs de repli (les vraies sont dans MelonPreferences.cfg, catégorie EtatFenetres).
        private static MelonPreferences_Entry<bool> _actives;
        private static MelonPreferences_Entry<int> _pasMs, _maxMs, _glisserPas, _survolMs, _avecProfondeur, _ouvrirMs;
        private static MelonPreferences_Entry<string> _sourisCompat, _boutonsFermer;
        private static MelonPreferences_Entry<bool> _glisserForcerMouvements, _couvertDirect; // étape D1a-85
        private const string BoutonsFermerParDefaut = "header_buttonRight|btn_close";
        private const string SourisCompatParDefaut = "droit|double";
        private static readonly Regex Balises = new Regex("</?[a-zA-Z][^<>]*>");

        private sealed class Cible
        {
            public string Fenetre = "*", Element, Dans, Texte, Contient, Avec, Sans;
            public int Index;
            public bool Cache;
            public override string ToString() => (Fenetre ?? "*") + "/" + (Element ?? "?")
                + (Dans != null ? " dans " + Dans : "") + (Avec != null ? " avec « " + Avec + " »" : "") + (Sans != null ? " sans " + Sans : "")
                + (Texte != null ? " « " + Texte + " »" : "") + (Index != 0 ? " #" + Index : "");
        }

        private sealed class Geste
        {
            public string Nom = "", Methode = "pointeur", Couvert = "forcer", ATaper;
            public Cible Cible, Vers, Par;
            public bool Double, Droit, Valider, Souris;
            public bool? Etat;
            public int Ms = -1;
        }

        private sealed class Resultat
        {
            public string Geste, Detail, Element, Sous;
            public bool Ok;
        }

        private sealed class Session
        {
            public long Id;
            public HashSet<string> Voulues;
            public bool Capture;
            public List<Geste> Gestes;
            public readonly List<Resultat> Resultats = new List<Resultat>();
            public IEnumerator<float> Cours;
            public float Prochaine, Fin;
        }

        private static Session _session;

        /// <summary>Un geste est en cours : la demande suivante attend (le bot n'en écrit qu'une à la fois).</summary>
        internal static bool Occupe => _session != null;

        internal static void Brancher(MelonPreferences_Category c)
        {
            _actives = c.CreateEntry("ActionsActives", true, "Étape D1a-81 : jouer les gestes demandés par le bot (ouvrir, cliquer, taper, glisser, fermer).");
            _pasMs = c.CreateEntry("ActionsPasMs", 60, "Étape D1a-81 : pause entre deux événements de pointeur (ms).");
            _maxMs = c.CreateEntry("ActionsMaxMs", 60000, "Étape D1a-81 : durée maximale d'une demande de gestes (ms).");
            _glisserPas = c.CreateEntry("ActionsGlisserPas", 10, "Étape D1a-81 : nombre de mouvements du pointeur pour glisser d'une case à l'autre.");
            _survolMs = c.CreateEntry("ActionsSurvolMs", 900, "Étape D1a-81 : temps passé sur un élément survolé (infobulle), en ms.");
            _avecProfondeur = c.CreateEntry("ActionsAvecProfondeur", 6, "Étape D1a-81 : parents remontés pour trouver le voisin « avec ».");
            _sourisCompat = c.CreateEntry("ActionsSourisCompat", SourisCompatParDefaut, "Étape D1a-81 : clics qui envoient aussi MouseDown/MouseUp (le jeu ouvre le menu du clic droit et reconnaît le double clic sur ces événements) : droit, double, tous ou aucun (séparés par |).");
            _boutonsFermer = c.CreateEntry("ActionsBoutonsFermer", BoutonsFermerParDefaut, "Étape D1a-81 : boutons « Fermer » (croix) cliqués par le geste fermer, le premier trouvé dans la fenêtre (séparés par |) ; sans eux, la demande « fermer » d'avant (BoutonsFermer, sinon cachée).");
            _glisserForcerMouvements = c.CreateEntry("ActionsGlisserForcerMouvements", false, "Étape D1a-85 : quand la case de départ d'un glisser est couverte, envoyer aussi les mouvements et la relâche à la case (sinon seulement l'appui : la relâche va à l'élément sous le pointeur, l'arrivée).");
            _couvertDirect = c.CreateEntry("ActionsCouvertDirect", true, "Étape D1a-85 : un clic simple sur un bouton couvert par une autre fenêtre passe par la méthode de clic du composant (les événements forcés y sont ignorés par le jeu).");
            _ouvrirMs = c.CreateEntry("ActionsOuvrirMs", 5000, "Étape D1a-81 : attente maximale d'une fenêtre ouverte ou fermée (ms).");
        }

        // ─── La demande ───────────────────────────────────────────────────────────────────

        /// <summary>La demande a des « actions » : la session commence (réponse à la fin des gestes). Faux sinon.</summary>
        internal static bool Prendre(long id, JsonElement racine, HashSet<string> voulues, bool capture)
        {
            if (!racine.TryGetProperty("actions", out var a) || a.ValueKind != JsonValueKind.Array) return false;
            var gestes = new List<Geste>();
            foreach (var g in a.EnumerateArray()) if (g.ValueKind == JsonValueKind.Object) gestes.Add(LireGeste(g));
            if (_actives != null && !_actives.Value)
            {
                MelonLogger.Msg($"EtatFenetres : actions {id} : coupées (ActionsActives = false).");
                var s0 = new Session { Id = id, Voulues = voulues, Capture = capture, Gestes = new List<Geste>() };
                foreach (var g in gestes) s0.Resultats.Add(new Resultat { Geste = g.Nom, Ok = false, Detail = "actions coupées" });
                Finir(s0);
                return true;
            }
            var s = new Session { Id = id, Voulues = voulues, Capture = capture, Gestes = gestes };
            s.Fin = Time.realtimeSinceStartup + Math.Max(1000, _maxMs?.Value ?? 60000) / 1000f;
            s.Cours = Tout(s);
            _session = s;
            Pas();
            return true;
        }

        private static Geste LireGeste(JsonElement g)
        {
            var r = new Geste
            {
                Nom = Chaine(g, "geste") ?? "",
                Methode = Chaine(g, "methode") ?? "pointeur",
                Couvert = Chaine(g, "couvert") ?? "forcer",
                ATaper = Chaine(g, "texte_a_taper"),
                Double = Vrai(g, "double"),
                Droit = Vrai(g, "droit"),
                Valider = Vrai(g, "valider"),
                Souris = Vrai(g, "souris"),
                Cible = LireCible(g),
            };
            if (g.TryGetProperty("etat", out var e) && (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False)) r.Etat = e.GetBoolean();
            if (g.TryGetProperty("ms", out var ms) && ms.ValueKind == JsonValueKind.Number) r.Ms = ms.GetInt32();
            if (g.TryGetProperty("vers", out var v) && v.ValueKind == JsonValueKind.Object) r.Vers = LireCible(v, r.Cible.Fenetre);
            if (g.TryGetProperty("par", out var p) && p.ValueKind == JsonValueKind.Object) r.Par = LireCible(p);
            return r;
        }

        private static Cible LireCible(JsonElement g, string fenetreParDefaut = "*")
        {
            var c = new Cible
            {
                Fenetre = Chaine(g, "fenetre") ?? fenetreParDefaut,
                Element = Chaine(g, "element"),
                Dans = Chaine(g, "dans"),
                Texte = Chaine(g, "texte"),
                Contient = Chaine(g, "contient"),
                Avec = Chaine(g, "avec"),
                Sans = Chaine(g, "sans"),
                Cache = Vrai(g, "cache"),
            };
            if (g.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number) c.Index = i.GetInt32();
            return c;
        }

        private static string Chaine(JsonElement g, string cle)
        {
            if (!g.TryGetProperty(cle, out var v)) return null;
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            };
        }

        private static bool Vrai(JsonElement g, string cle) =>
            g.TryGetProperty(cle, out var v) && (v.ValueKind == JsonValueKind.True
                || (v.ValueKind == JsonValueKind.Number && v.GetRawText() != "0")
                || (v.ValueKind == JsonValueKind.String && (v.GetString() == "1" || v.GetString() == "true" || v.GetString() == "oui")));

        // ─── Le déroulé, une étape par image ─────────────────────────────────────────────────

        /// <summary>Appelé à chaque image par <see cref="EtatFenetres"/> : avance la session en cours.</summary>
        internal static void Pas()
        {
            var s = _session;
            if (s == null) return;
            float t = Time.realtimeSinceStartup;
            if (t > s.Fin)
            {
                s.Resultats.Add(new Resultat { Geste = "?", Ok = false, Detail = "temps dépassé (ActionsMaxMs)" });
                MelonLogger.Warning($"EtatFenetres : actions {s.Id} : temps dépassé.");
                Finir(s);
                return;
            }
            if (t < s.Prochaine) return;
            bool encore;
            try { encore = s.Cours.MoveNext(); }
            catch (Exception ex)
            {
                s.Resultats.Add(new Resultat { Geste = "?", Ok = false, Detail = "erreur : " + ex.GetType().Name + " : " + ex.Message });
                MelonLogger.Warning($"EtatFenetres : actions {s.Id} : erreur ({ex.GetType().Name} : {ex.Message}).");
                encore = false;
            }
            if (!encore) { Finir(s); return; }
            s.Prochaine = t + Math.Max(0f, s.Cours.Current);
        }

        private static void Finir(Session s)
        {
            _session = null;
            EtatFenetres.RepondreApresActions(s.Id, s.Voulues, s.Capture, w =>
            {
                w.WriteStartArray("actions");
                foreach (var r in s.Resultats)
                {
                    w.WriteStartObject();
                    w.WriteString("geste", r.Geste);
                    w.WriteBoolean("ok", r.Ok);
                    if (r.Detail != null) w.WriteString("detail", r.Detail);
                    if (r.Element != null) w.WriteString("element", r.Element);
                    if (r.Sous != null) w.WriteString("sous_le_pointeur", r.Sous);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        private static float PasS => Math.Max(0, _pasMs?.Value ?? 60) / 1000f;

        private static IEnumerator<float> Tout(Session s)
        {
            foreach (var g in s.Gestes)
            {
                var r = new Resultat { Geste = g.Nom };
                s.Resultats.Add(r);
                IEnumerator<float> un;
                switch (g.Nom)
                {
                    case "cliquer": un = Cliquer(g, r); break;
                    case "survoler": un = Survoler(g, r); break;
                    case "cocher": un = Cocher(g, r); break;
                    case "taper": un = Taper(g, r); break;
                    case "glisser": un = Glisser(g, r); break;
                    case "ouvrir": un = Ouvrir(g, r); break;
                    case "fermer": un = FermerGeste(g, r); break;
                    case "attendre": un = Attendre(g, r); break;
                    default: r.Detail = "geste inconnu du mod : " + g.Nom; un = null; break;
                }
                if (un != null)
                {
                    while (true)
                    {
                        bool encore;
                        try { encore = un.MoveNext(); }
                        catch (Exception ex) { r.Ok = false; r.Detail = "erreur : " + ex.GetType().Name + " : " + ex.Message; break; }
                        if (!encore) break;
                        yield return un.Current;
                    }
                }
                MelonLogger.Msg($"EtatFenetres : actions {s.Id} : {g.Nom} {g.Cible} : {(r.Ok ? "bon" : "raté")}"
                                + (r.Detail != null ? " (" + r.Detail + ")" : "") + ".");
                if (!r.Ok) yield break;      // un geste raté arrête la suite : le bot juge sur ce qui a été fait
                yield return PasS;
            }
        }

        // ─── Les gestes ───────────────────────────────────────────────────────────────────

        private static IEnumerator<float> Attendre(Geste g, Resultat r)
        {
            r.Ok = true;
            r.Detail = Math.Max(0, g.Ms) + " ms";
            yield return Math.Max(0, g.Ms) / 1000f;
        }

        private static IEnumerator<float> Cliquer(Geste g, Resultat r)
        {
            var e = Trouver(g.Cible, out string pourquoi);
            if (e == null) { r.Detail = pourquoi; yield break; }
            r.Element = Chemin(e);
            if (g.Methode == "direct")
            {
                r.Detail = Direct(e);
                r.Ok = r.Detail != null;
                if (!r.Ok) r.Detail = "aucun clic direct possible sur " + GenreDe(e);
                yield break;
            }
            Vector2 p = Centre(e);
            VisualElement force = Couverture(e, p, g, r, out bool refuse);
            if (refuse) yield break;
            // étape D1a-85 : un bouton couvert par une autre fenêtre ne réagit pas aux événements forcés (vu en jeu : catégories
            // du sac sous la fiche d'ensemble, croix de la fiche) : clic simple → la méthode de clic du composant, signalé
            if (force != null && !g.Droit && !g.Double && (_couvertDirect?.Value ?? true))
            {
                string direct = Direct(e);
                if (direct != null)
                {
                    r.Ok = true;
                    r.Detail = r.Detail.Replace("événements envoyés à l'élément", direct);
                    yield break;
                }
            }
            int bouton = g.Droit ? 1 : 0;
            var compat = new HashSet<string>((_sourisCompat?.Value ?? SourisCompatParDefaut).ToLowerInvariant().Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            bool souris = g.Souris || compat.Contains("tous") || (compat.Contains("droit") && g.Droit) || (compat.Contains("double") && g.Double);
            Pointeur(e, EventType.MouseMove, p, -1, 0, force);
            yield return PasS;
            for (int n = 1; n <= (g.Double ? 2 : 1); n++)
            {
                Pointeur(e, EventType.MouseDown, p, bouton, n, force);
                if (souris) Souris(e, EventType.MouseDown, p, bouton, n, force);
                yield return PasS;
                Pointeur(e, EventType.MouseUp, p, bouton, n, force);
                if (souris) Souris(e, EventType.MouseUp, p, bouton, n, force);
                yield return PasS;
            }
            r.Ok = true;
            r.Detail = (g.Double ? "double clic" : g.Droit ? "clic droit" : "clic") + (r.Detail != null ? " ; " + r.Detail : "");
        }

        private static IEnumerator<float> Survoler(Geste g, Resultat r)
        {
            var e = Trouver(g.Cible, out string pourquoi);
            if (e == null) { r.Detail = pourquoi; yield break; }
            r.Element = Chemin(e);
            Vector2 p = Centre(e);
            VisualElement force = Couverture(e, p, g, r, out bool refuse);
            if (refuse) yield break;
            // deux mouvements : on entre dans l'élément (PointerEnter / PointerOver), puis on y reste
            Pointeur(e, EventType.MouseMove, p + new Vector2(-1f, 0f), -1, 0, force);
            yield return PasS;
            Pointeur(e, EventType.MouseMove, p, -1, 0, force);
            r.Ok = true;
            r.Detail = "survol" + (r.Detail != null ? " ; " + r.Detail : "");
            yield return (g.Ms >= 0 ? g.Ms : Math.Max(0, _survolMs?.Value ?? 900)) / 1000f;
        }

        private static IEnumerator<float> Cocher(Geste g, Resultat r)
        {
            var e = Trouver(g.Cible, out string pourquoi);
            if (e == null) { r.Detail = pourquoi; yield break; }
            r.Element = Chemin(e);
            bool? avant = EtatDe(e);
            if (g.Etat.HasValue && avant.HasValue && avant.Value == g.Etat.Value)
            {
                r.Ok = true;
                r.Detail = "déjà " + (avant.Value ? "cochée" : "décochée");
                yield break;
            }
            var clic = Cliquer(new Geste { Nom = "cliquer", Cible = g.Cible, Methode = g.Methode, Couvert = g.Couvert, Souris = g.Souris }, r);
            while (clic.MoveNext()) yield return clic.Current;
            yield return PasS;
            bool? apres = EtatDe(e);
            r.Ok = r.Ok && (!g.Etat.HasValue || !apres.HasValue || apres.Value == g.Etat.Value);
            r.Detail = $"état {Etat(avant)} → {Etat(apres)}" + (r.Detail != null ? " ; " + r.Detail : "");
        }

        private static IEnumerator<float> Taper(Geste g, Resultat r)
        {
            var e = Trouver(g.Cible, out string pourquoi);
            if (e == null) { r.Detail = pourquoi; yield break; }
            var champ = ChampDe(e);
            if (champ == null) { r.Detail = "pas de champ de texte dans " + Chemin(e); yield break; }
            r.Element = Chemin(champ);
            // un clic dans le champ (le jeu y met le curseur), puis le texte comme une saisie, puis Entrée si demandé
            var p = Centre(champ);
            Pointeur(champ, EventType.MouseDown, p, 0, 1, null);
            yield return PasS;
            Pointeur(champ, EventType.MouseUp, p, 0, 1, null);
            yield return PasS;
            try { champ.Focus(); } catch { }
            yield return PasS;
            champ.value = g.ATaper ?? "";
            yield return PasS;
            if (g.Valider)
            {
                Touche(champ, '\n', KeyCode.Return);
                yield return PasS;
            }
            string lu = champ.value;
            r.Ok = lu == (g.ATaper ?? "");
            r.Detail = "texte « " + lu + " »" + (g.Valider ? " + Entrée" : "");
        }

        private static IEnumerator<float> Glisser(Geste g, Resultat r)
        {
            var de = Trouver(g.Cible, out string pourquoi);
            if (de == null) { r.Detail = "départ : " + pourquoi; yield break; }
            if (g.Vers == null) { r.Detail = "pas d'arrivée (vers)"; yield break; }
            var vers = Trouver(g.Vers, out pourquoi);
            if (vers == null) { r.Detail = "arrivée : " + pourquoi; yield break; }
            r.Element = Chemin(de) + " → " + Chemin(vers);
            Vector2 a = Centre(de), b = Centre(vers);
            // étape D1a-85 : la case de départ couverte par une autre fenêtre (la fiche d'ensemble posée sur le sac) :
            // l'appui partait sur la fenêtre du dessus et rien n'était glissé ; comme un clic, il est envoyé à la case
            // (« couvert=refuser » : geste raté), et signalé
            VisualElement force = Couverture(de, a, g, r, out bool refuse);
            if (refuse) { r.Detail = "départ : " + r.Detail; yield break; }
            string avant = r.Detail;
            bool forcerTout = _glisserForcerMouvements?.Value ?? false;
            Pointeur(de, EventType.MouseMove, a, -1, 0, force);
            yield return PasS;
            Pointeur(de, EventType.MouseDown, a, 0, 1, force);
            yield return PasS;
            int n = Math.Max(2, _glisserPas?.Value ?? 10);
            for (int i = 1; i <= n; i++)
            {
                Pointeur(de, EventType.MouseDrag, Vector2.Lerp(a, b, i / (float)n), -1, 0, forcerTout ? force : null);
                yield return PasS;
            }
            Pointeur(de, EventType.MouseDrag, b, -1, 0, forcerTout ? force : null);
            yield return PasS * 2;
            r.Sous = NomSous(vers, b);
            Pointeur(de, EventType.MouseUp, b, 0, 1, forcerTout ? force : null);
            yield return PasS;
            r.Ok = true;
            r.Detail = "glissé" + (avant != null ? " ; départ " + avant : "");
        }

        private static IEnumerator<float> Ouvrir(Geste g, Resultat r)
        {
            string nom = g.Cible.Fenetre;
            if (FenetreAffichee(nom)) { r.Ok = true; r.Detail = "déjà ouverte"; yield break; }
            if (g.Par == null) { r.Detail = "pas d'élément à cliquer (par) pour ouvrir " + nom; yield break; }
            var clic = Cliquer(new Geste { Nom = "cliquer", Cible = g.Par, Methode = g.Methode, Couvert = g.Couvert, Droit = g.Droit, Double = g.Double, Souris = g.Souris }, r);
            while (clic.MoveNext()) yield return clic.Current;
            if (!r.Ok) yield break;
            float fin = Time.realtimeSinceStartup + (g.Ms >= 0 ? g.Ms : Math.Max(0, _ouvrirMs?.Value ?? 5000)) / 1000f;
            while (!FenetreAffichee(nom))
            {
                if (Time.realtimeSinceStartup > fin) { r.Ok = false; r.Detail = "fenêtre " + nom + " pas ouverte après le clic sur " + g.Par; yield break; }
                yield return 0.1f;
            }
            r.Ok = true;
            r.Detail = "ouverte par " + g.Par;
        }

        private static IEnumerator<float> FermerGeste(Geste g, Resultat r)
        {
            string nom = g.Cible.Fenetre;
            var racine = RacineFenetre(nom);
            if (racine == null || !EtatFenetres.FenetreAfficheePourActions(racine)) { r.Ok = true; r.Detail = "déjà fermée"; yield break; }
            VisualElement croix = null;
            string nomCroix = null;
            foreach (string b in (_boutonsFermer?.Value ?? BoutonsFermerParDefaut).Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                croix = Trouver(new Cible { Fenetre = nom, Element = b.Trim() }, out _);
                if (croix != null) { nomCroix = b.Trim(); break; }
            }
            if (croix != null)
            {
                // la croix de la fenêtre, cliquée comme par le joueur (le jeu ferme lui-même sa fenêtre)
                var clic = Cliquer(new Geste { Nom = "cliquer", Cible = new Cible { Fenetre = nom, Element = nomCroix }, Couvert = g.Couvert }, r);
                while (clic.MoveNext()) yield return clic.Current;
                r.Detail = "clic sur " + nomCroix + (r.Detail != null ? " ; " + r.Detail : "");
            }
            else r.Detail = EtatFenetres.FermerUnePourActions(racine);
            float fin = Time.realtimeSinceStartup + (g.Ms >= 0 ? g.Ms : Math.Max(0, _ouvrirMs?.Value ?? 5000)) / 1000f;
            while (FenetreAffichee(nom))
            {
                if (Time.realtimeSinceStartup > fin) { r.Ok = false; r.Detail += " ; toujours ouverte"; yield break; }
                yield return 0.1f;
            }
            r.Ok = true;
        }

        // ─── Les événements de pointeur (comme la souris du joueur) ─────────────────────────────

        /// <summary>
        /// Un événement de pointeur d'UI Toolkit à la position p (unités du panneau), envoyé au panneau de l'élément :
        /// le répartiteur du jeu trouve l'élément sous le pointeur (ou <paramref name="force"/> s'il est donné : l'élément
        /// visé est couvert), met à jour survol, entrée et sortie, et appelle les gestionnaires (boutons, glisser-déposer…).
        /// </summary>
        private static void Pointeur(VisualElement e, EventType type, Vector2 p, int bouton, int clics, VisualElement force)
        {
            var panneau = e.panel;
            if (panneau == null) throw new InvalidOperationException("élément hors de l'interface");
            var racine = panneau.visualTree;
            var pos = new Vector3(p.x, p.y, 0f);
            EventBase evt;
            switch (type)
            {
                case EventType.MouseDown:
                {
                    var x = PointerEventBase<PointerDownEvent>.GetPooled(type, pos, Vector2.zero, bouton, clics, EventModifiers.None, 0);
                    x.recomputeTopElementUnderPointer = true;
                    evt = x;
                    break;
                }
                case EventType.MouseUp:
                {
                    var x = PointerEventBase<PointerUpEvent>.GetPooled(type, pos, Vector2.zero, bouton, clics, EventModifiers.None, 0);
                    x.recomputeTopElementUnderPointer = true;
                    evt = x;
                    break;
                }
                default:
                {
                    var x = PointerEventBase<PointerMoveEvent>.GetPooled(type, pos, Vector2.zero, -1, 0, EventModifiers.None, 0);
                    x.recomputeTopElementUnderPointer = true;
                    evt = x;
                    break;
                }
            }
            if (force != null) evt.target = force.Cast<IEventHandler>();
            racine.SendEvent(evt);
        }

        /// <summary>
        /// Les événements « souris » qu'Unity envoie avec ceux du pointeur pour un vrai clic (MouseDown, MouseUp) : certains
        /// gestionnaires du jeu n'écoutent qu'eux (RightClickManipulator : menu du clic droit). Envoyés à l'élément sous le
        /// pointeur (ou à l'élément forcé).
        /// </summary>
        private static void Souris(VisualElement e, EventType type, Vector2 p, int bouton, int clics, VisualElement force)
        {
            var panneau = e.panel;
            var cible = force;
            if (cible == null) { try { cible = panneau.Pick(p); } catch { } }
            if (cible == null) cible = e;
            EventBase m = type == EventType.MouseDown
                ? MouseEventBase<MouseDownEvent>.GetPooled(p, bouton, clics, Vector2.zero, EventModifiers.None)
                : MouseEventBase<MouseUpEvent>.GetPooled(p, bouton, clics, Vector2.zero, EventModifiers.None);
            m.target = cible.Cast<IEventHandler>();
            panneau.visualTree.SendEvent(m);
        }

        private static void Touche(VisualElement e, char c, KeyCode code)
        {
            var bas = KeyboardEventBase<KeyDownEvent>.GetPooled(c, code, EventModifiers.None);
            bas.target = e.Cast<IEventHandler>();
            e.SendEvent(bas);
            var haut = KeyboardEventBase<KeyUpEvent>.GetPooled(c, code, EventModifiers.None);
            haut.target = e.Cast<IEventHandler>();
            e.SendEvent(haut);
        }

        /// <summary>L'élément visé est-il sous le pointeur ? Sinon (couvert) : le forcer, ou refuser (geste raté).</summary>
        private static VisualElement Couverture(VisualElement e, Vector2 p, Geste g, Resultat r, out bool refuse)
        {
            refuse = false; // étape D1a-85 : avant, « couvert=refuser » refusait aussi un élément NON couvert
            VisualElement sous = null;
            try { sous = e.panel.Pick(p); } catch { }
            r.Sous = sous == null ? "—" : Chemin(sous);
            // sous le pointeur : l'élément, un de ses enfants, ou un de ses parents (l'élément visé laisse passer le clic à
            // son cadre : c'est ce cadre qui reçoit un vrai clic du joueur)
            if (sous != null && (sous.Pointer == e.Pointer || EstDans(sous, e) || EstDans(e, sous))) return null;
            if (g.Couvert == "refuser") { r.Ok = false; refuse = true; r.Detail = "élément couvert par " + r.Sous; return null; }
            r.Detail = "couvert par " + r.Sous + " : événements envoyés à l'élément";
            return e;
        }

        private static string NomSous(VisualElement e, Vector2 p)
        {
            try { var s = e.panel.Pick(p); return s == null ? "—" : Chemin(s); } catch { return "?"; }
        }

        private static bool EstDans(VisualElement enfant, VisualElement parent)
        {
            for (var x = enfant; x != null; x = x.parent) if (x.Pointer == parent.Pointer) return true;
            return false;
        }

        /// <summary>Le clic « direct » (sans pointeur) : la méthode de clic du composant du jeu.</summary>
        private static string Direct(VisualElement e)
        {
            var custom = e.TryCast<Il2CppCore.UILogic.Components.Figma.DofusButtonCustom>();
            if (custom != null) { custom.InvokeSimulateSingleClick(new NavigationSubmitEvent()); return "clic direct (DofusButtonCustom)"; }
            var tab = e.TryCast<Il2CppCore.UILogic.Components.Figma.DofusTab>();
            if (tab != null) { tab.OnButtonClicked(); return "clic direct (DofusTab)"; }
            var bascule = e.TryCast<Il2CppCore.UILogic.Components.Figma.DofusToggleButtonCustom>();
            if (bascule != null) { bascule.Toggle(); return "clic direct (DofusToggleButtonCustom)"; }
            var coche = e.TryCast<Il2CppCore.UILogic.Components.Figma.CheckboxCustom>();
            if (coche != null) { coche.value = !coche.value; return "clic direct (CheckboxCustom)"; }
            var simple = e.TryCast<Il2CppCore.UILogic.Components.DofusButton>();
            if (simple != null && simple.clickable != null) { simple.clickable.Invoke(new NavigationSubmitEvent()); return "clic direct (DofusButton)"; }
            var bouton = e.TryCast<Button>();
            if (bouton != null && bouton.clickable != null) { bouton.clickable.Invoke(new NavigationSubmitEvent()); return "clic direct (Button)"; }
            var toggle = e.TryCast<Toggle>();
            if (toggle != null) { toggle.value = !toggle.value; return "clic direct (Toggle)"; }
            return null;
        }

        private static bool? EtatDe(VisualElement e)
        {
            try
            {
                var coche = e.TryCast<Il2CppCore.UILogic.Components.Figma.CheckboxCustom>();
                if (coche != null) return coche.value;
                var toggle = e.TryCast<Toggle>();
                if (toggle != null) return toggle.value;
                foreach (var cl in Classes(e))
                {
                    string c = cl.ToLowerInvariant();
                    if (c.EndsWith("--checked") || c.EndsWith("--selected") || c.EndsWith("--on") || c.EndsWith("isactive") || c == "active") return true;
                }
            }
            catch { }
            return null;
        }

        private static string Etat(bool? b) => b.HasValue ? (b.Value ? "oui" : "non") : "?";

        private static TextField ChampDe(VisualElement e)
        {
            if (e == null) return null;
            var t = e.TryCast<TextField>();
            if (t != null) return t;
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++)
            {
                var r = ChampDe(e.hierarchy[i]);
                if (r != null) return r;
            }
            return null;
        }

        // ─── Trouver un élément par son nom ──────────────────────────────────────────────────

        /// <summary>La fenêtre de ce nom, affichée de préférence (plusieurs fenêtres de message s'appellent « popup »).</summary>
        private static VisualElement RacineFenetre(string nom)
        {
            VisualElement cachee = null;
            foreach (var f in EtatFenetres.RacinesPourActions())
            {
                if (!string.Equals(f.name, nom, StringComparison.OrdinalIgnoreCase)) continue;
                if (EtatFenetres.FenetreAfficheePourActions(f)) return f;
                cachee ??= f;
            }
            return cachee;
        }

        private static bool FenetreAffichee(string nom)
        {
            var f = RacineFenetre(nom);
            return f != null && EtatFenetres.FenetreAfficheePourActions(f);
        }

        private static VisualElement Trouver(Cible c, out string pourquoi)
        {
            pourquoi = null;
            if (c == null || string.IsNullOrEmpty(c.Element)) { pourquoi = "élément non donné"; return null; }
            var trouves = new List<VisualElement>();
            bool fenetreVue = false;
            foreach (var f in EtatFenetres.RacinesPourActions())
            {
                if (c.Fenetre != "*" && !string.Equals(f.name, c.Fenetre, StringComparison.OrdinalIgnoreCase)) continue;
                if (!c.Cache && !EtatFenetres.FenetreAfficheePourActions(f)) continue;
                fenetreVue = true;
                Parcourir(f, c, trouves, "", true, 0);
            }
            if (!fenetreVue) { pourquoi = "fenêtre " + c.Fenetre + " pas ouverte"; return null; }
            if (c.Avec != null) trouves = AvecVoisin(trouves, c.Avec);
            if (c.Sans != null) trouves = trouves.FindAll(x => !ADescendantVisible(x, c.Sans, 0));
            if (trouves.Count == 0) { pourquoi = "élément " + c + " introuvable"; return null; }
            if (c.Index < 0 || c.Index >= trouves.Count) { pourquoi = $"élément {c} : {trouves.Count} trouvé(s), index {c.Index} absent"; return null; }
            return trouves[c.Index];
        }

        private static void Parcourir(VisualElement e, Cible c, List<VisualElement> trouves, string chemin, bool visible, int p)
        {
            if (e == null || p > 60) return;
            bool vu = visible && EtatFenetres.AfficheePourActions(e);
            if (!vu && !c.Cache) return;
            string nom = e.name ?? "";
            if (NomVa(c.Element, nom)
                && (c.Dans == null || Array.IndexOf(chemin.Split('/'), c.Dans) >= 0)
                && (c.Texte == null || string.Equals(Propre(TexteDe(e)), c.Texte.Trim(), StringComparison.Ordinal))
                && (c.Contient == null || Propre(TexteDe(e)).Contains(c.Contient)))
                trouves.Add(e);
            string sousChemin = string.IsNullOrEmpty(nom) ? chemin : chemin + "/" + nom;
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++) Parcourir(e.hierarchy[i], c, trouves, sousChemin, vu, p + 1);
        }

        /// <summary>Les éléments dont un parent proche contient un texte égal à « avec » (la tuile « Essai A »…), le plus proche d'abord.</summary>
        private static List<VisualElement> AvecVoisin(List<VisualElement> trouves, string avec)
        {
            var out_ = new List<(VisualElement e, int niveau, int rang)>();
            int max = Math.Max(1, _avecProfondeur?.Value ?? 6);
            for (int k = 0; k < trouves.Count; k++)
            {
                var x = trouves[k];
                int niveau = 0;
                for (var parent = x; parent != null && niveau <= max; parent = parent.parent, niveau++)
                {
                    if (ContientTexte(parent, avec.Trim(), 0)) { out_.Add((x, niveau, k)); break; }
                }
            }
            out_.Sort((a, b) => a.niveau != b.niveau ? a.niveau.CompareTo(b.niveau) : a.rang.CompareTo(b.rang));
            var r = new List<VisualElement>();
            int meilleur = out_.Count > 0 ? out_[0].niveau : 0;
            foreach (var o in out_) if (o.niveau == meilleur) r.Add(o.e);
            return r;
        }

        /// <summary>« sans » : l'élément n'a aucun descendant affiché de ce nom (la tuile sans « ÉQUIPÉ », la case sans coche).</summary>
        private static bool ADescendantVisible(VisualElement e, string nom, int p)
        {
            if (e == null || p > 30) return false;
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++)
            {
                var x = e.hierarchy[i];
                if (!EtatFenetres.AfficheePourActions(x)) continue;
                if (NomVa(nom, x.name ?? "") || ADescendantVisible(x, nom, p + 1)) return true;
            }
            return false;
        }

        private static bool ContientTexte(VisualElement e, string texte, int p)
        {
            if (e == null || p > 30) return false;
            if (string.Equals(Propre(TexteDe(e)), texte, StringComparison.Ordinal)) return true;
            int n = e.hierarchy.childCount;
            for (int i = 0; i < n; i++) if (ContientTexte(e.hierarchy[i], texte, p + 1)) return true;
            return false;
        }

        private static bool NomVa(string motif, string nom) =>
            motif.EndsWith("*", StringComparison.Ordinal) ? nom.StartsWith(motif.Substring(0, motif.Length - 1), StringComparison.Ordinal) : nom == motif;

        private static string Propre(string t) => t == null ? "" : Balises.Replace(t, "").Trim();

        private static string TexteDe(VisualElement e)
        {
            try
            {
                var champ = e.TryCast<TextField>();
                if (champ != null) return champ.value;
                var te = e.TryCast<TextElement>();
                if (te != null) return te.text;
            }
            catch { }
            return null;
        }

        private static Vector2 Centre(VisualElement e)
        {
            var r = e.worldBound;
            return new Vector2(r.x + r.width / 2f, r.y + r.height / 2f);
        }

        private static string Chemin(VisualElement e)
        {
            var noms = new List<string>();
            for (var x = e; x != null && noms.Count < 4; x = x.parent)
                if (!string.IsNullOrEmpty(x.name)) noms.Insert(0, x.name);
            var r = e.worldBound;
            return string.Join("/", noms) + string.Format(CultureInfo.InvariantCulture, " [{0:0},{1:0},{2:0},{3:0}]", r.x, r.y, r.width, r.height);
        }

        private static string GenreDe(VisualElement e)
        {
            try { return e.GetIl2CppType()?.Name ?? "VisualElement"; } catch { return "VisualElement"; }
        }

        private static List<string> Classes(VisualElement e)
        {
            var liste = new List<string>();
            try
            {
                var it = e.GetClasses();
                var en = it?.GetEnumerator();
                var suite = en?.TryCast<Il2CppSystem.Collections.IEnumerator>();
                if (suite == null) return liste;
                while (suite.MoveNext()) liste.Add(en.Current);
            }
            catch { }
            return liste;
        }
    }
}

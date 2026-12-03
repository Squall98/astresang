using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using ItemEffect = Astresang.Server.Managers.Equipment.ItemEffect;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// La forge lisible branchée sur le serveur (étape D1b-25) : traduit un objet du jeu (son modèle et
/// ses effets) pour le moteur de règles de D1b-24 (<see cref="MoteurForge"/>), et l'état de la forge
/// (ligne annoncée, chaleur, essais d'exo, bonus du stabilisant, jet d'origine) en lignes cachées de
/// l'objet, pour qu'il voyage avec lui : sac, coffre, banque, prochain propriétaire, redémarrage.
/// </summary>
/// <remarks>
/// Lignes cachées (numéro d'effet négatif : jamais envoyées au client, jamais comptées sur la fiche) :
/// <list type="bullet">
/// <item><see cref="Forgemagic.PoolEffect"/> (−1) : le reliquat, en centièmes de poids (déjà là avant).</item>
/// <item><see cref="EtatEffet"/> (−2) : le reste de l'état, en texte (<c>v=1;c=…;n=…;b=…;u=…;x=…;j=…</c>).</item>
/// </list>
/// </remarks>
public static class ForgeServeur
{
    /// <summary>La ligne cachée qui garde l'état de la forge (hors reliquat).</summary>
    public const int EtatEffet = -2;

    public const int Pa = 111, Pm = 128, Portee = 117;

    /// <summary>Les orbes régénératifs : objet → niveau d'objet le plus haut qu'il remet à zéro.</summary>
    public static readonly IReadOnlyDictionary<int, int> Orbes = new Dictionary<int, int>
    {
        [17272] = 60, [17273] = 120, [17274] = 180, [17275] = 200,
        [27496] = 60, [27495] = 120, [27494] = 180, [27493] = 200,
    };

    // ─── Le moteur et ses options ───────────────────────────────────────────────────────────

    /// <summary>Si la forge lisible est allumée (réglage <c>forge.lisible</c>).</summary>
    public static bool Active => ReglagesForge.EstLisible();

    /// <summary>
    /// Les cases de la fenêtre, par personnage : « Utiliser le reliquat », « S'arrêter si une ligne
    /// baisse » (« Fusionner tout », D1b-64) et « Poids » (mode avancé du mod : poids des runes et de l'objet).
    /// </summary>
    private static readonly ConcurrentDictionary<long, (bool Reliquat, bool Arret, bool Poids)> Cases = new();

    public static (bool Reliquat, bool Arret, bool Poids) CasesDe(long personnage)
        => Cases.TryGetValue(personnage, out var c) ? c : (true, true, false);

    public static void Cocher(long personnage, bool? reliquat = null, bool? arret = null, bool? poids = null)
    {
        var c = CasesDe(personnage);
        Cases[personnage] = (reliquat ?? c.Reliquat, arret ?? c.Arret, poids ?? c.Poids);
    }

    /// <summary>Les options du forgemage qui forge en ce moment : son niveau dans le métier de la table, ses cases.</summary>
    public static OptionsForge OptionsActuelles()
    {
        try
        {
            var state = SessionContext.State;
            int niveau = 200;
            if (state.Workshop is { } table && SkillManager.TryGet(table.SkillId, out var skill))
                niveau = state.JobLevel(skill.ParentJobId);
            var cases = CasesDe(state.CharacterId);
            return new OptionsForge { NiveauMetier = niveau, UtiliserReliquat = cases.Reliquat, ArretSiBaisse = cases.Arret };
        }
        catch { return new OptionsForge(); }
    }

    // ─── Les familles de runes : Fo +1, Pa Fo +3, Ra Fo +10 ─────────────────────────────────

    private static Dictionary<int, int[]>? _familles;
    private static readonly object VerrouFamilles = new();

    /// <summary>Les gains des runes d'une caractéristique, du plus petit au plus grand (normale, Pa, Ra).</summary>
    public static IReadOnlyList<int> GainsDe(int effet)
    {
        var familles = Familles();
        return familles.TryGetValue(effet, out var g) ? g : Array.Empty<int>();
    }

    /// <summary>Pour les tests : les familles déclarées à la main.</summary>
    internal static void DeclarerFamilles(Dictionary<int, int[]> familles)
    {
        lock (VerrouFamilles) _familles = familles;
    }

    private static Dictionary<int, int[]> Familles()
    {
        lock (VerrouFamilles)
        {
            if (_familles != null) return _familles;
            var trouve = new Dictionary<int, SortedSet<int>>();
            try
            {
                using var connection = new SqliteConnection(DatabaseManager.WorldConnectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Id FROM ItemTemplates WHERE Type = $type;";
                command.Parameters.AddWithValue("$type", Forgemagic.RuneType);
                var ids = new List<int>();
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) ids.Add(reader.GetInt32(0));
                foreach (int gid in ids)
                {
                    if (Forgemagic.RuneOf(gid) is not { } r) continue;
                    if (!trouve.TryGetValue(r.Effect, out var s)) trouve[r.Effect] = s = new SortedSet<int>();
                    s.Add(r.Points);
                }
                Console.WriteLine($"[Forge] {trouve.Count} familles de runes.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Forge] Familles de runes illisibles : {ex.Message}");
            }
            return _familles = trouve.ToDictionary(p => p.Key, p => p.Value.ToArray());
        }
    }

    // ─── L'objet vu par le moteur ───────────────────────────────────────────────────────────

    /// <summary>Une ligne que la forge touche : un bonus pesé, ni dégât d'arme ni malus.</summary>
    private static bool LigneForgeable(Forgemagic.TemplateLine l)
    {
        var info = Forgemagic.InfoOf(l.Effect);
        return l.Effect > 0 && info.Weight > 0 && !info.IsWeaponDamage && !info.IsMalus && l.Max > 0;
    }

    /// <summary>Une ligne de l'objet qui compte comme caractéristique (ni texte, ni dés, ni ligne cachée).</summary>
    private static bool LigneStat(ItemEffect e) => e.Effect > 0 && e.Text == null && e.DiceNum == 0 && e.DiceSide == 0;

    /// <summary>L'objet tel que le moteur le voit : les lignes forgeables du modèle, avec leurs runes.</summary>
    public static ObjetForge Objet(Forgemagic.Template t, IReadOnlyList<int>? gainsRune = null, int effetRune = 0)
    {
        var lignes = new List<LigneForge>();
        foreach (var groupe in t.Lines.Where(LigneForgeable).GroupBy(l => l.Effect))
        {
            int effet = groupe.Key;
            int min = groupe.Sum(l => l.Min), max = groupe.Sum(l => l.Max);
            IReadOnlyList<int> gains = GainsDe(effet);
            if (effet == effetRune && gainsRune != null && gains.Count == 0) gains = gainsRune;
            lignes.Add(new LigneForge(effet, NomDe(effet), Math.Max(0, min), max, Forgemagic.WeightOf(effet), gains));
        }
        return new ObjetForge(t.Gid, t.Gid.ToString(CultureInfo.InvariantCulture), t.Level, lignes);
    }

    /// <summary>L'exo que cette caractéristique serait sur cet objet, ou null.</summary>
    public static ExoForge? ExoDe(int effet) => ExosForge.Toutes.FirstOrDefault(x => x.Effet == effet);

    /// <summary>
    /// L'état de la forge d'un objet, lu sur ses lignes ; s'il n'en a pas encore, il naît ici : jet
    /// d'origine = valeurs du moment, reliquat d'avant gardé, ligne annoncée tirée.
    /// </summary>
    public static EtatForge Lire(ObjetForge o, IReadOnlyList<ItemEffect> effets, IHasard hasard, out bool nouveau)
    {
        var valeurs = new int[o.Lignes.Count];
        for (int i = 0; i < o.Lignes.Count; i++)
            valeurs[i] = (int)effets.Where(e => LigneStat(e) && e.Effect == o.Lignes[i].Effet).Sum(e => e.Value);

        var etat = new EtatForge { Valeurs = valeurs, Jet = (int[])valeurs.Clone(), Reliquat = Forgemagic.PoolOf(effets) };
        foreach (var exo in ExosForge.Toutes)
        {
            if (o.Lignes.Any(l => l.Effet == exo.Effet)) continue;
            if (effets.Any(e => LigneStat(e) && e.Effect == exo.Effet && e.Value > 0)) { etat.Exo = exo; break; }
        }

        string? texte = effets.Where(e => e.Effect == EtatEffet).Select(e => e.Text).FirstOrDefault();
        nouveau = texte == null;
        if (texte == null)
        {
            etat.U = hasard.Suivant();
            return etat;
        }
        foreach (var morceau in texte.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int egal = morceau.IndexOf('=');
            if (egal <= 0) continue;
            string cle = morceau[..egal], valeur = morceau[(egal + 1)..];
            switch (cle)
            {
                case "c": etat.Chaleur = Entier(valeur); break;
                case "n": etat.EssaisExo = Entier(valeur); break;
                case "b": etat.Bonus = Entier(valeur); break;
                case "u": etat.U = double.TryParse(valeur, NumberStyles.Float, CultureInfo.InvariantCulture, out double u) ? u : 0; break;
                case "x": etat.ExoVia = valeur; break;
                case "j":
                    foreach (var paire in valeur.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var p = paire.Split(':');
                        if (p.Length != 2 || !int.TryParse(p[0], out int effet)) continue;
                        int i = IndexDe(o, effet);
                        if (i >= 0) etat.Jet[i] = Entier(p[1]);
                    }
                    break;
            }
        }
        if (etat.Exo == null) etat.ExoVia = "";
        return etat;
    }

    private static int Entier(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

    public static int IndexDe(ObjetForge o, int effet)
    {
        for (int i = 0; i < o.Lignes.Count; i++) if (o.Lignes[i].Effet == effet) return i;
        return -1;
    }

    /// <summary>Le texte de la ligne cachée <see cref="EtatEffet"/>.</summary>
    public static string TexteEtat(ObjetForge o, EtatForge e)
    {
        var jet = string.Join(",", o.Lignes.Select((l, i) => $"{l.Effet}:{e.Jet[i]}"));
        return string.Create(CultureInfo.InvariantCulture,
            $"v=1;c={e.Chaleur};n={e.EssaisExo};b={e.Bonus};u={e.U:R};x={e.ExoVia};j={jet}");
    }

    /// <summary>
    /// Les effets de l'objet après la forge : les lignes du moteur à leur nouvelle valeur (à leur place,
    /// une ligne à 0 disparaît), l'exo posée ou retirée, le reste intact, puis le reliquat et l'état.
    /// </summary>
    public static List<ItemEffect> Ecrire(ObjetForge o, EtatForge e, IReadOnlyList<ItemEffect> effets)
    {
        var resultat = new List<ItemEffect>();
        var faites = new HashSet<int>();
        int? exoAvant = null;
        foreach (var x in ExosForge.Toutes)
            if (IndexDe(o, x.Effet) < 0 && effets.Any(f => LigneStat(f) && f.Effect == x.Effet && f.Value > 0)) { exoAvant = x.Effet; break; }

        foreach (var f in effets)
        {
            if (f.Effect == Forgemagic.PoolEffect || f.Effect == EtatEffet) continue;
            int i = LigneStat(f) ? IndexDe(o, f.Effect) : -1;
            if (i >= 0)
            {
                if (faites.Add(f.Effect) && e.Valeurs[i] != 0) resultat.Add(new ItemEffect(f.Effect, e.Valeurs[i], 0, 0));
                continue;
            }
            if (LigneStat(f) && exoAvant == f.Effect)
            {
                if (e.Exo?.Effet == f.Effect && faites.Add(f.Effect)) resultat.Add(f);
                continue;
            }
            resultat.Add(f);
        }
        for (int i = 0; i < o.Lignes.Count; i++)
            if (!faites.Contains(o.Lignes[i].Effet) && e.Valeurs[i] != 0)
                resultat.Add(new ItemEffect(o.Lignes[i].Effet, e.Valeurs[i], 0, 0));
        if (e.Exo != null && !faites.Contains(e.Exo.Effet))
            resultat.Add(new ItemEffect(e.Exo.Effet, 1, 0, 0));

        int centiemes = (int)Math.Round(e.Reliquat * 100);
        if (centiemes > 0) resultat.Add(new ItemEffect(Forgemagic.PoolEffect, centiemes, 0, 0));
        resultat.Add(new ItemEffect(EtatEffet, 0, 0, 0, TexteEtat(o, e)));
        return resultat;
    }

    /// <summary>
    /// Les effets d'un objet qui n'a pas encore d'état de forge, avec son état tout neuf (pour que la
    /// ligne annoncée ne change plus, même avant la première rune) ; null s'il en a déjà un.
    /// </summary>
    public static List<ItemEffect>? Preparer(Forgemagic.Template t, IReadOnlyList<ItemEffect> effets, IHasard hasard)
    {
        if (!Active || effets.Any(e => e.Effect == EtatEffet)) return null;
        var o = Objet(t);
        if (o.Lignes.Count == 0) return null;
        var etat = Lire(o, effets, hasard, out _);
        return Ecrire(o, etat, effets);
    }

    // ─── Fusionner ──────────────────────────────────────────────────────────────────────────

    /// <summary>Le type d'une rune d'après ses points : la place de ses points dans la famille de sa caractéristique.</summary>
    public static TypeRune? TypeDe(LigneForge ligne, int points)
    {
        for (int k = 0; k < ligne.Gains.Count && k < 3; k++)
            if (ligne.Gains[k] == points) return (TypeRune)k;
        return null;
    }

    /// <summary>Une rune sur un objet, avec les règles de la forge lisible. Les effets donnés ne sont pas touchés.</summary>
    public static Forgemagic.Result Fusionner(Forgemagic.Template t, IReadOnlyList<ItemEffect> effets, Forgemagic.Rune rune,
                                              IHasard hasard, OptionsForge options)
    {
        var regles = ReglagesForge.Regles();
        var moteur = new MoteurForge(regles, hasard);
        var famille = GainsDe(rune.Effect);
        var o = Objet(t, famille.Count == 0 ? new[] { rune.Points } : null, rune.Effect);
        var etat = Lire(o, effets, hasard, out _);
        double reliquatAvant = etat.Reliquat;
        var exoAvant = etat.Exo;

        ResultatFusion? r = null;
        string refus = "";
        int ligne = IndexDe(o, rune.Effect);
        if (ligne >= 0)
        {
            var type = TypeDe(o.Lignes[ligne], rune.Points);
            if (type == null) refus = "cette rune ne va pas sur cette ligne";
            else
            {
                var info = moteur.EtatRune(o, etat, ligne, type.Value, options);
                refus = info.Bloque;
                if (refus == "") r = moteur.FusionnerRune(o, etat, ligne, type.Value, options);
            }
        }
        else if (ExoDe(rune.Effect) is { } exo && rune.Points == 1)
        {
            var info = moteur.EtatExo(o, etat, exo, options);
            refus = info.Bloque;
            if (refus == "") r = moteur.FusionnerExo(o, etat, exo, options);
        }
        else refus = "cet objet n'a pas cette caractéristique (seules les exos PA, PM et Portée existent)";

        if (r == null)
            return Refus(effets, string.IsNullOrEmpty(refus) ? "rune refusée" : refus);

        var lost = new Dictionary<int, int>();
        if (r.Baisse is { } b)
        {
            if (!b.Exo) lost[o.Lignes[b.Ligne].Effet] = b.Points;
            else if (exoAvant != null) lost[exoAvant.Effet] = 1;
        }

        var nouveaux = Ecrire(o, etat, effets);
        double chance = r.Via is "puits" or "garantie" ? 1 : r.Chance / 100.0;
        var change = Math.Abs(etat.Reliquat - reliquatAvant) < 0.005 ? Forgemagic.PoolChange.Same
                   : etat.Reliquat > reliquatAvant ? Forgemagic.PoolChange.Up : Forgemagic.PoolChange.Down;
        return new Forgemagic.Result
        {
            Outcome = r.Reussi ? Forgemagic.Outcome.Clean : Forgemagic.Outcome.Failure,
            PoolChange = change,
            Pool = Math.Round(etat.Reliquat, 2),
            Effects = nouveaux,
            Odds = new Forgemagic.Odds(chance, 0, 1 - chance),
            Lost = lost,
            Notice = ReglagesForge.AvecMessages() ? Annonce(moteur, o, etat, ligne, rune, r, options) : null,
        };
    }

    /// <summary>Un refus : l'objet tel qu'il était, la rune gardée, et la raison.</summary>
    public static Forgemagic.Result Refus(IReadOnlyList<ItemEffect> effets, string raison) => new()
    {
        Outcome = Forgemagic.Outcome.Failure, PoolChange = Forgemagic.PoolChange.Same,
        Pool = Forgemagic.PoolOf(effets), Effects = effets.ToList(), Refusal = raison,
        Notice = "Forge : " + raison + ".",
    };

    // ─── Stabilisant et orbe ────────────────────────────────────────────────────────────────

    /// <summary>Si cet objet est un outil de la forge (stabilisant ou orbe), posé sur la table comme une rune.</summary>
    public static bool EstOutil(int gid) => Active && (gid == ReglagesForge.Stabilisant() || Orbes.ContainsKey(gid));

    /// <summary>Le stabilisant ou l'orbe sur un objet.</summary>
    public static Forgemagic.Result Outil(Forgemagic.Template t, IReadOnlyList<ItemEffect> effets, int gid, IHasard hasard, OptionsForge options)
    {
        var regles = ReglagesForge.Regles();
        var moteur = new MoteurForge(regles, hasard);
        var o = Objet(t);
        if (o.Lignes.Count == 0) return Refus(effets, "cet objet n'a rien à forger");
        var etat = Lire(o, effets, hasard, out _);
        double avant = etat.Reliquat;
        string texte;
        if (Orbes.TryGetValue(gid, out int niveauMax))
        {
            if (t.Level > niveauMax) return Refus(effets, $"cet orbe ne remet à zéro que les objets jusqu'au niveau {niveauMax}");
            moteur.Orbe(etat);
            texte = "Forge : orbe utilisé, l'objet retrouve ses jets d'origine (reliquat vidé, exo retirée, chaleur à 0).";
        }
        else
        {
            if (!moteur.Stabiliser(etat, options)) return Refus(effets, $"niveau {regles.NivExo} du métier requis pour le stabilisant");
            texte = $"Forge : stabilisant utilisé, chaleur à 0 et +{regles.StabBonus} points au prochain essai d'exo ou d'over.";
        }
        return new Forgemagic.Result
        {
            Outcome = Forgemagic.Outcome.Clean,
            PoolChange = etat.Reliquat < avant - 0.005 ? Forgemagic.PoolChange.Down : Forgemagic.PoolChange.Same,
            Pool = Math.Round(etat.Reliquat, 2), Effects = Ecrire(o, etat, effets), Odds = new Forgemagic.Odds(1, 0, 0),
            Notice = texte,
        };
    }

    // ─── Ce qu'on montre ────────────────────────────────────────────────────────────────────

    private static string Nombre(double x) => Math.Round(x, 2).ToString("0.##", CultureInfo.GetCultureInfo("fr-FR"));

    private static string Annonce(MoteurForge m, ObjetForge o, EtatForge e, int ligne, Forgemagic.Rune rune, ResultatFusion r, OptionsForge opt)
    {
        var s = new StringBuilder("Forge : ");
        string quoi = ligne >= 0 ? $"{o.Lignes[ligne].Nom} +{rune.Points}" : $"exo {ExoDe(rune.Effect)?.Nom}";
        string via = r.Via switch { "puits" => ", payée par le reliquat", "garantie" => ", garantie", _ => "" };
        s.Append(r.Reussi ? $"{quoi} réussie ({r.Chance} %{via})" : $"{quoi} ratée ({r.Chance} %)");
        if (r.Baisse is { } b)
            s.Append($" ; {b.Nom} −{b.Points}" + (r.EntreReliquat > 0 ? $" (+{Nombre(r.EntreReliquat)} au reliquat)" : " (reliquat plein)"));
        s.Append($". Reliquat {Nombre(e.Reliquat)}");
        if (e.Chaleur > 0 || r.ChaleurAvant > 0) s.Append($", chaleur {e.Chaleur}");
        s.Append('.');

        // La ligne annoncée pour la prochaine rune du même genre.
        double poids = ligne >= 0 && TypeDe(o.Lignes[ligne], rune.Points) is { } k ? m.PoidsRune(o, ligne, k)
                     : ExoDe(rune.Effect) is { } x ? Math.Round(x.Poids * m.Regles.PerteExo / 100, 2) : 0;
        if (m.Victime(o, e, ligne >= 0 ? ligne : -2, poids) is { } v)
            s.Append($" Si la suivante rate : {v.Nom} −{v.Points}.");
        var exos = m.ExosAssureesParLeReliquat(o, e, opt);
        if (exos.Count > 0) s.Append($" Ton reliquat suffit pour une exo {string.Join(" ou ", exos.Select(z => z.Nom))} : garde-le.");
        return s.ToString();
    }

    /// <summary>Le tableau de la forge pour un objet, en lignes de chat (commande <c>.forge</c>).</summary>
    public static IReadOnlyList<string> Tableau(Forgemagic.Template t, IReadOnlyList<ItemEffect> effets, IHasard hasard, OptionsForge opt)
    {
        var regles = ReglagesForge.Regles();
        var m = new MoteurForge(regles, hasard);
        var o = Objet(t);
        var lignes = new List<string>();
        if (o.Lignes.Count == 0) { lignes.Add("Forge : cet objet n'a rien à forger."); return lignes; }
        var e = Lire(o, effets, hasard, out _);
        string chaleur = m.SansChaleur(o) ? "pas de chaleur sur cet objet" : $"chaleur {e.Chaleur}";
        lignes.Add($"Forge, objet {t.Gid} niveau {t.Level} : reliquat {Nombre(e.Reliquat)}, {chaleur}" +
                   (e.Bonus > 0 ? $", stabilisé (+{e.Bonus})" : "") +
                   $", poids {Nombre(m.PoidsObjet(o, e))}, over {Nombre(m.TotalOver(o, e))}" +
                   (e.Exo != null ? $", exo {e.Exo.Nom}" : "") +
                   $". Utiliser le reliquat : {(opt.UtiliserReliquat ? "oui" : "non")}.");
        for (int i = 0; i < o.Lignes.Count; i++)
        {
            var l = o.Lignes[i];
            var chances = new List<string>();
            for (int k = 0; k < l.Gains.Count && k < 3; k++)
            {
                var info = m.EtatRune(o, e, i, (TypeRune)k, opt);
                string nom = k switch { 0 => "", 1 => "Pa ", _ => "Ra " };
                chances.Add(info.Bloque != "" ? $"{nom}+{l.Gains[k]} bloquée" : info.Garanti ? $"{nom}+{l.Gains[k]} sûre" : $"{nom}+{l.Gains[k]} {info.Chance} %");
            }
            var v = l.Gains.Count > 0 ? m.Victime(o, e, i, m.PoidsRune(o, i, TypeRune.Normale)) : null;
            lignes.Add($"{l.Nom} {e.Valeurs[i]} ({l.Min}-{l.Max}) : " + (chances.Count > 0 ? string.Join(", ", chances) : "pas de rune") +
                       (v != null ? $" ; si ça rate : {v.Nom} −{v.Points}" : ""));
        }
        if (e.Exo == null)
        {
            var exos = ExosForge.Toutes.Where(x => IndexDe(o, x.Effet) < 0)
                .Select(x => (x, info: m.EtatExo(o, e, x, opt)))
                .Select(p => p.info.Bloque != "" ? $"{p.x.Nom} bloquée ({p.info.Bloque})" : p.info.Garantie ? $"{p.x.Nom} garantie" : p.info.Garanti ? $"{p.x.Nom} sûre (reliquat)" : $"{p.x.Nom} {p.info.Chance} %");
            var essai = m.EtatExo(o, e, ExosForge.PA, opt).Essai;
            var vx = m.Victime(o, e, -2, Math.Round(ExosForge.PA.Poids * regles.PerteExo / 100, 2));
            lignes.Add($"Exos (essai {essai} sur {regles.Garantie}) : {string.Join(", ", exos)}" + (vx != null ? $" ; si une exo PA rate : {vx.Nom} −{vx.Points}" : "") + ".");
        }
        return lignes;
    }

    /// <summary>Le nom français d'une caractéristique.</summary>
    public static string NomDe(int effet) => effet switch
    {
        111 => "PA", 128 => "PM", 117 => "Portée",
        118 => "Force", 119 => "Agilité", 123 => "Chance", 124 => "Sagesse", 125 => "Vitalité", 126 => "Intelligence",
        112 => "Dommages", 115 => "Critique", 138 => "Puissance", 158 => "Pods", 160 => "Esquive PA", 161 => "Esquive PM",
        174 => "Initiative", 176 => "Prospection", 178 => "Soins", 182 => "Invocations",
        210 => "% Rés. Terre", 211 => "% Rés. Eau", 212 => "% Rés. Air", 213 => "% Rés. Feu", 214 => "% Rés. Neutre",
        220 => "Renvoi", 225 => "Dommages Pièges", 226 => "Puissance Pièges",
        240 => "Rés. Terre", 241 => "Rés. Eau", 242 => "Rés. Air", 243 => "Rés. Feu", 244 => "Rés. Neutre",
        410 => "Retrait PA", 412 => "Retrait PM", 414 => "Dommages Poussée", 416 => "Rés. Poussée",
        418 => "Dommages Critiques", 420 => "Rés. Critiques", 422 => "Dommages Terre", 424 => "Dommages Feu",
        426 => "Dommages Eau", 428 => "Dommages Air", 430 => "Dommages Neutre", 752 => "Fuite", 753 => "Tacle",
        2800 => "% Dommages mêlée", 2803 => "% Rés. mêlée", 2804 => "% Dommages distance", 2807 => "% Rés. distance",
        2808 => "% Dommages d'armes", 2812 => "% Dommages aux sorts",
        _ => $"effet {effet}",
    };
}

using Astresang.Server.Managers;
using ItemEffect = Astresang.Server.Managers.Equipment.ItemEffect;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>
/// Ce que la fenêtre de forgemagie du jeu affiche (étape D1b-26) : la même chose que le tableau de
/// <c>.forge</c> (<see cref="ForgeServeur.Tableau"/>), mais en données, pour le mod qui l'écrit dans
/// la vraie fenêtre : chance de chaque rune (normale, Pa, Ra) par ligne, la ligne qui baissera si elle
/// rate, reliquat, chaleur, exos et cases de la fenêtre. Lu par <see cref="ForgeMod"/>.
/// </summary>
public static class VueForge
{
    public sealed record Rune(int Gain, int Chance, bool Sure, string Bloquee, string? RateNom, int RatePoints, double Poids = 0);
    public sealed record Ligne(int Effet, string Nom, int Valeur, int Min, int Max, bool Over, IReadOnlyList<Rune> Runes,
                               double PoidsPoint = 0, double PoidsOver = 0);

    /// <summary>
    /// Un outil de la forge (D1b-64) : le stabilisant ou un orbe, ce que le sac en a et s'il peut servir
    /// sur cet objet (raison sinon). Il se pose comme une rune, dans la case de la rune.
    /// </summary>
    public sealed record Outil(string Quoi, int Objet, int DansLeSac, string Bloque, string Effet);
    public sealed record Exo(int Effet, string Nom, int Chance, bool Sure, bool Garantie, string Bloquee);

    public sealed record Vue(
        bool Ouverte, int Objet, int Niveau, double Reliquat, int ReliquatMax, int Chaleur, bool SansChaleur, int Bonus,
        double Poids, double Over, int Limite, string? ExoPosee, int EssaiExo, int Garantie,
        bool UtiliserReliquat, bool Arret, IReadOnlyList<Ligne> Lignes, IReadOnlyList<Exo> Exos,
        string? RateExoNom, int RateExoPoints, string Conseil)
    {
        /// <summary>Case « Poids » (mode avancé) : le mod montre le poids des runes et de l'objet.</summary>
        public bool Avance { get; init; }

        /// <summary>Le stabilisant et les orbes (D1b-64).</summary>
        public IReadOnlyList<Outil> Outils { get; init; } = [];

        /// <summary>Rien à montrer : pas de table de forgemagie, ou pas d'objet posé.</summary>
        public static readonly Vue Fermee = new(false, 0, 0, 0, 0, 0, false, 0, 0, 0, 0, null, 0, 0, true, true, [], [], null, 0, "");
    }

    /// <summary>La vue d'un objet posé sur la table, avec les cases du forgemage.</summary>
    /// <param name="dansLeSac">Combien le sac du forgemage a de cet objet (stabilisant, orbes) ; null : rien.</param>
    /// <param name="avance">La case « Poids » (mode avancé).</param>
    public static Vue De(Forgemagic.Template t, IReadOnlyList<ItemEffect> effets, IHasard hasard, OptionsForge opt,
                         Func<int, int>? dansLeSac = null, bool avance = false)
    {
        var regles = ReglagesForge.Regles();
        var m = new MoteurForge(regles, hasard);
        var o = ForgeServeur.Objet(t);
        var e = ForgeServeur.Lire(o, effets, hasard, out _);

        var lignes = new List<Ligne>();
        for (int i = 0; i < o.Lignes.Count; i++)
        {
            var l = o.Lignes[i];
            var runes = new List<Rune>();
            for (int k = 0; k < l.Gains.Count && k < 3; k++)
            {
                var info = m.EtatRune(o, e, i, (TypeRune)k, opt);
                var v = m.Victime(o, e, i, m.PoidsRune(o, i, (TypeRune)k));
                runes.Add(new Rune(l.Gains[k], info.Chance, info.Garanti, info.Bloque, v?.Nom, v?.Points ?? 0, info.Poids));
            }
            lignes.Add(new Ligne(l.Effet, l.Nom, e.Valeurs[i], l.Min, l.Max, e.Valeurs[i] > l.Max, runes,
                                 Math.Round(l.PoidsPoint, 2), m.PoidsOver(o, e, i)));
        }

        var exos = new List<Exo>();
        int essai = 0;
        LigneQuiBaisse? rateExo = null;
        if (e.Exo == null)
        {
            foreach (var x in ExosForge.Toutes.Where(x => ForgeServeur.IndexDe(o, x.Effet) < 0))
            {
                var info = m.EtatExo(o, e, x, opt);
                exos.Add(new Exo(x.Effet, x.Nom, info.Chance, info.Garanti, info.Garantie, info.Bloque));
            }
            essai = m.EtatExo(o, e, ExosForge.PA, opt).Essai;
            rateExo = m.Victime(o, e, -2, Math.Round(ExosForge.PA.Poids * regles.PerteExo / 100, 2));
        }

        var assurees = m.ExosAssureesParLeReliquat(o, e, opt);
        string conseil = assurees.Count > 0
            ? $"Ton reliquat suffit pour une exo {string.Join(" ou ", assurees.Select(z => z.Nom))} : garde-le."
            : e.Exo == null && exos.Count > 0 ? "Astuce : passe l'exo en dernier." : "";

        return new Vue(true, t.Gid, t.Level, Math.Round(e.Reliquat, 2), regles.ReliquatMax, e.Chaleur, m.SansChaleur(o), e.Bonus,
            Math.Round(m.PoidsObjet(o, e), 2), Math.Round(m.TotalOver(o, e), 2), regles.Limite, e.Exo?.Nom, essai, regles.Garantie,
            opt.UtiliserReliquat, opt.ArretSiBaisse, lignes, exos, rateExo?.Nom, rateExo?.Points ?? 0, conseil)
        {
            Avance = avance,
            Outils = dansLeSac == null ? [] : Outils(t, regles, opt, dansLeSac),
        };
    }

    /// <summary>Le stabilisant et les orbes que le sac contient, et s'ils servent sur cet objet.</summary>
    public static IReadOnlyList<Outil> Outils(Forgemagic.Template t, ReglesForge regles, OptionsForge opt, Func<int, int> dansLeSac)
    {
        var outils = new List<Outil>();
        int stab = ReglagesForge.Stabilisant();
        int n = dansLeSac(stab);
        if (n > 0)
            outils.Add(new Outil("stabilisant", stab, n,
                opt.NiveauMetier < regles.NivExo ? $"niveau {regles.NivExo} du métier requis" : "",
                $"chaleur à 0, +{regles.StabBonus} au prochain essai d'exo ou d'over"));
        // L'orbe le plus petit qui couvre l'objet, sinon le plus grand du sac (refusé : niveau trop haut).
        var orbes = ForgeServeur.Orbes.Select(p => (Objet: p.Key, Niveau: p.Value, N: dansLeSac(p.Key))).Where(x => x.N > 0)
            .OrderBy(x => x.Niveau).ToList();
        if (orbes.Count > 0)
        {
            var bon = orbes.FirstOrDefault(x => x.Niveau >= t.Level);
            var o = bon.N > 0 ? bon : orbes[^1];
            outils.Add(new Outil("orbe", o.Objet, orbes.Where(x => x.Niveau >= t.Level).Sum(x => x.N),
                bon.N > 0 ? "" : $"objets jusqu'au niveau {o.Niveau} seulement",
                "jets d'origine, reliquat vidé, exo retirée, chaleur à 0"));
        }
        return outils;
    }
}

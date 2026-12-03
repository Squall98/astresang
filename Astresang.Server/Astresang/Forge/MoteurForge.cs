using System.Globalization;

namespace Astresang.Server.Ajouts.Forge;

/// <summary>Port des règles de l'atelier ; les consultations ne consomment aucun tirage.</summary>
public sealed class MoteurForge
{
    private readonly IHasard hasard;
    public ReglesForge Regles { get; }

    public MoteurForge(ReglesForge regles, IHasard hasard)
    {
        Regles = regles.Corriger();
        this.hasard = hasard;
    }

    // Math.round du JS, sans arrondi au pair. L'ordre des opérations est conservé.
    private static int Arrondi(double x) => (int)Math.Floor(x + 0.5);
    private static double Arr(double x) => Math.Floor(x * 100 + 0.5) / 100;
    private static string Fmt(double x) => Arr(x).ToString(CultureInfo.InvariantCulture).Replace('.', ',');
    private static int Borne(int x, int min, int max) => Math.Max(min, Math.Min(max, x));
    private int Malus(TypeRune k) => k == TypeRune.Pa ? Regles.MalusPa : k == TypeRune.Ra ? Regles.MalusRa : 0;
    private bool Tirer(int chance) => hasard.Suivant() * 100 < chance;

    public EtatForge Nouveau(ObjetForge o, bool parfait = false)
    {
        var jet = o.Lignes.Select(l => parfait ? l.Max : l.Min + (int)Math.Floor(hasard.Suivant() * (l.Max - l.Min + 1))).ToArray();
        return new EtatForge { Jet = jet, Valeurs = (int[])jet.Clone(), U = hasard.Suivant() };
    }

    public bool SansChaleur(ObjetForge o) => o.SansChaleur || Regles.ObjetsSansChaleur.Contains(o.Id);
    public int MalusChaleur(EtatForge e) => Regles.Tranche > 0 ? (int)Math.Floor((double)e.Chaleur / Regles.Tranche) : 0;

    public int ChanceNormale(ObjetForge o, EtatForge e, int ligne, TypeRune k)
    {
        var l = o.Lignes[ligne];
        var v = e.Valeurs[ligne];
        var span = l.Max - 1 - l.Min;
        double t = span <= 0 ? (v >= l.Max - 1 ? 1 : 0) : Math.Max(0, Math.Min(1, (double)(v - l.Min) / span));
        return Borne(Arrondi(Regles.Cmax - (Regles.Cmax - Regles.Cmin) * t - Malus(k)), 1, 100);
    }

    private int ChanceRare(EtatForge e, double valeur) => Borne(Arrondi(valeur - MalusChaleur(e) + e.Bonus), Regles.Plancher, 100);
    public int ChanceOver(EtatForge e, TypeRune k) => ChanceRare(e, (double)(Regles.Cmin - Malus(k)) / Math.Max(1, Regles.OverDiv));
    public int ChanceExo(EtatForge e) => ChanceRare(e, Regles.ExoBase);
    public double PoidsRune(ObjetForge o, int ligne, TypeRune k) => Arr(o.Lignes[ligne].Gains[(int)k] * o.Lignes[ligne].PoidsPoint);
    public double PoidsOver(ObjetForge o, EtatForge e, int ligne) => Arr(Math.Max(0, e.Valeurs[ligne] - o.Lignes[ligne].Max) * o.Lignes[ligne].PoidsPoint);

    public double TotalOver(ObjetForge o, EtatForge e)
    {
        double somme = 0;
        for (int j = 0; j < o.Lignes.Count; j++) somme += PoidsOver(o, e, j);
        return Arr(somme);
    }

    public double PoidsObjet(ObjetForge o, EtatForge e)
    {
        double somme = 0;
        for (int j = 0; j < o.Lignes.Count; j++) somme += e.Valeurs[j] * o.Lignes[j].PoidsPoint;
        if (e.Exo is not null) somme += e.Exo.Poids;
        return Arr(somme);
    }

    public string Limite(ObjetForge o, EtatForge e, double ajout, int ligne, ExoForge? exo)
    {
        var total = TotalOver(o, e);
        var ex = e.Exo?.Poids ?? 0;
        if (ligne >= 0 && PoidsOver(o, e, ligne) + ajout > Regles.Limite + 1e-9)
            return $"Limite des {Regles.Limite} atteinte sur cette ligne : over {Fmt(PoidsOver(o, e, ligne))} + cette rune {Fmt(ajout)}";
        if (total + ex + ajout > Regles.Limite + 1e-9)
        {
            if (exo is not null) return $"Limite des {Regles.Limite} atteinte : over {Fmt(total)} + exo {exo.Nom} {Fmt(exo.Poids)}";
            return $"Limite des {Regles.Limite} atteinte : " + (e.Exo is not null ? $"exo {e.Exo.Nom} {Fmt(ex)} + " : "") + $"over {Fmt(total)} (cette rune : +{Fmt(ajout)})";
        }
        return "";
    }

    public InfoRune EtatRune(ObjetForge o, EtatForge e, int ligne, TypeRune k, OptionsForge opt)
    {
        var l = o.Lignes[ligne];
        var over = e.Valeurs[ligne] >= l.Max;
        var chance = over ? ChanceOver(e, k) : ChanceNormale(o, e, ligne, k);
        if ((int)k < 0 || (int)k >= l.Gains.Count)
            return new(ligne, k, 0, over, 0, "pas de rune de ce type", 0, chance, false);
        var poids = PoidsRune(o, ligne, k);
        var gain = over ? l.Gains[(int)k] : Math.Min(l.Gains[(int)k], l.Max - e.Valeurs[ligne]);
        var bloque = "";
        var requis = 0;
        if (k == TypeRune.Ra && opt.NiveauMetier < Regles.NivRa)
        { bloque = $"niveau {Regles.NivRa} requis pour les Ra"; requis = Regles.NivRa; }
        else if (over && !Regles.Overs) bloque = "ligne au maximum (overs coupés dans les réglages)";
        else if (over && opt.NiveauMetier < Regles.NivExo)
        { bloque = $"niveau {Regles.NivExo} requis pour un over"; requis = Regles.NivExo; }
        else if (over) bloque = Limite(o, e, poids, ligne, null);
        if (bloque == "" && opt.RuneDisponible?.Invoke(l.Effet, k) == false) bloque = "plus de rune";
        return new(ligne, k, poids, over, gain, bloque, requis, chance,
            bloque == "" && opt.UtiliserReliquat && e.Reliquat + 1e-9 >= poids);
    }

    public LigneQuiBaisse? Victime(ObjetForge o, EtatForge e, int ligne, double poids)
    {
        var candidats = new List<(int Ligne, double Poids)>();
        double total = 0;
        for (int j = 0; j < o.Lignes.Count; j++)
            if (j != ligne && e.Valeurs[j] > 0)
            {
                var p = e.Valeurs[j] * o.Lignes[j].PoidsPoint;
                candidats.Add((j, p)); total += p;
            }
        if (e.Exo is not null) { candidats.Add((-1, e.Exo.Poids)); total += e.Exo.Poids; }
        if (candidats.Count == 0 || total <= 0) return null;
        var x = e.U * total;
        var victime = candidats[^1].Ligne;
        foreach (var candidat in candidats)
        { x -= candidat.Poids; if (x < 0) { victime = candidat.Ligne; break; } }
        if (victime == -1) return new(true, -1, e.Exo!.Nom + " (l'exo saute)", 1, e.Exo.Poids);
        var l = o.Lignes[victime];
        var points = Math.Min(e.Valeurs[victime], Math.Max(1, Arrondi(poids / l.PoidsPoint)));
        return new(false, victime, l.Nom, points, Arr(points * l.PoidsPoint));
    }

    // Commun aux deux fusions : appliquer la baisse et borner le reliquat, sans hasard.
    private double Baisser(EtatForge e, LigneQuiBaisse v)
    {
        if (v.Exo) { e.Exo = null; e.ExoVia = ""; e.EssaisExo = 0; }
        else e.Valeurs[v.Ligne] -= v.Points;
        var gain = v.Exo ? Arr(v.Poids * Regles.ReliquatExo / 100) : v.Poids;
        var entree = Arr(Math.Min(gain, Math.Max(0, Regles.ReliquatMax - e.Reliquat)));
        e.Reliquat = Arr(e.Reliquat + entree);
        return entree;
    }

    public ResultatFusion? FusionnerRune(ObjetForge o, EtatForge e, int ligne, TypeRune k, OptionsForge opt)
    {
        var s = EtatRune(o, e, ligne, k, opt);
        if (s.Bloque != "") return null;
        var victime = Victime(o, e, ligne, s.Poids);
        var ok = s.Garanti || Tirer(s.Chance);
        if (s.Garanti) e.Reliquat = Arr(e.Reliquat - s.Poids);
        var avant = e.Chaleur;
        if (s.Over)
        { if (!SansChaleur(o)) e.Chaleur = Math.Min(100, e.Chaleur + Regles.Chauffe); e.Bonus = 0; }
        else e.Chaleur = Math.Max(0, e.Chaleur - Regles.Refroid);
        LigneQuiBaisse? baisse = null;
        double entree = 0;
        if (ok) e.Valeurs[ligne] += s.Gain;
        else if (victime is not null && Regles.Perte > 0 && Tirer(Regles.Perte))
        { baisse = victime; entree = Baisser(e, victime); }
        e.U = hasard.Suivant();
        return new(ok, ok ? (s.Garanti ? "puits" : "chance") : "", s.Chance, ok ? s.Gain : 0, baisse, entree, avant, e.Chaleur);
    }

    public InfoExo EtatExo(ObjetForge o, EtatForge e, ExoForge exo, OptionsForge opt)
    {
        var bloque = "";
        var requis = 0;
        if (e.Exo is not null) bloque = $"l'objet a déjà une exo ({e.Exo.Nom})";
        else if (o.Lignes.Any(l => l.Nom == exo.Nom)) bloque = $"l'objet a déjà une ligne {exo.Nom} : ce serait un over";
        else if (opt.NiveauMetier < Regles.NivExo)
        { bloque = $"niveau {Regles.NivExo} requis pour une exo"; requis = Regles.NivExo; }
        else bloque = Limite(o, e, exo.Poids, -1, exo);
        if (bloque == "" && opt.RuneDisponible?.Invoke(exo.Effet, TypeRune.Normale) == false) bloque = "plus de rune";
        var essai = e.EssaisExo + 1;
        var garantie = essai >= Regles.Garantie;
        return new(exo, exo.Poids, bloque, requis, ChanceExo(e), essai, garantie,
            bloque == "" && !garantie && opt.UtiliserReliquat && e.Reliquat + 1e-9 >= exo.Poids);
    }

    public ResultatFusion? FusionnerExo(ObjetForge o, EtatForge e, ExoForge exo, OptionsForge opt)
    {
        var s = EtatExo(o, e, exo, opt);
        if (s.Bloque != "") return null;
        e.EssaisExo++;
        var via = s.Garantie ? "garantie" : s.Garanti ? "puits" : Tirer(s.Chance) ? "chance" : "";
        if (via == "puits") e.Reliquat = Arr(e.Reliquat - exo.Poids);
        var avant = e.Chaleur;
        if (!SansChaleur(o)) e.Chaleur = Math.Min(100, e.Chaleur + Regles.Chauffe);
        e.Bonus = 0;
        LigneQuiBaisse? baisse = null;
        double entree = 0;
        if (via != "") { e.Exo = exo; e.ExoVia = via; }
        else
        {
            var perte = Arr(exo.Poids * Regles.PerteExo / 100);
            var victime = perte > 0 ? Victime(o, e, -2, perte) : null;
            if (victime is not null && Regles.Perte > 0 && Tirer(Regles.Perte))
            { baisse = victime; entree = Baisser(e, victime); }
        }
        e.U = hasard.Suivant();
        return new(via != "", via, s.Chance, via != "" ? 1 : 0, baisse, entree, avant, e.Chaleur);
    }

    public bool Stabiliser(EtatForge e, OptionsForge opt)
    {
        if (opt.NiveauMetier < Regles.NivExo) return false;
        e.Chaleur = 0; e.Bonus = Regles.StabBonus;
        return true;
    }

    public void Orbe(EtatForge e)
    {
        e.Valeurs = (int[])e.Jet.Clone(); e.Reliquat = 0; e.Exo = null; e.ExoVia = "";
        e.Chaleur = 0; e.EssaisExo = 0; e.Bonus = 0; e.U = hasard.Suivant();
    }

    public ResultatTout FusionnerTout(ObjetForge o, EtatForge e, int ligne, TypeRune k, OptionsForge opt)
    {
        var l = o.Lignes[ligne];
        var poses = 0;
        var fin = "";
        if (e.Valeurs[ligne] >= l.Max) return new(0, "max");
        for (int n = 0; n < 300; n++)
        {
            if (e.Valeurs[ligne] >= l.Max) { fin = "maximum atteint"; break; }
            var reste = l.Max - e.Valeurs[ligne];
            var type = TypeRune.Normale;
            for (int q = (int)k; q >= 0; q--)
                if (q < l.Gains.Count && l.Gains[q] <= reste) { type = (TypeRune)q; break; }
            var r = FusionnerRune(o, e, ligne, type, opt);
            if (r is null) { fin = "bloqué"; break; }
            poses++;
            if (r.Baisse is not null && opt.ArretSiBaisse) { fin = "arrêt : " + r.Baisse.Nom + " a baissé"; break; }
        }
        return new(poses, fin);
    }

    // Reproduit le message texteInfo : il n'applique ni niveau, ni stock, ni limite des overs.
    public IReadOnlyList<ExoForge> ExosAssureesParLeReliquat(ObjetForge o, EtatForge e, OptionsForge opt)
        => e.Exo is not null || !opt.UtiliserReliquat ? Array.Empty<ExoForge>()
            : ExosForge.Toutes.Where(x => e.Reliquat + 1e-9 >= x.Poids && !o.Lignes.Any(l => l.Nom == x.Nom)).ToArray();
}

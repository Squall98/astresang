using Astresang.Server.Ajouts.Forge;
using Xunit;

namespace Astresang.Tests.Economy.Forge;

public sealed class ReglesTests
{
    private static readonly OptionsForge Options = new();
    private static readonly ObjetForge Objet = new(1, "Objet témoin", 100,
        [new(118, "Force", 10, 20, 1, [1, 3, 10]), new(125, "Vitalité", 0, 100, 0.2, [5, 15, 50])]);
    private static EtatForge Etat(int force = 10, int vita = 100) => new() { Jet = [force, vita], Valeurs = [force, vita], U = 0 };
    private static MoteurForge Moteur(params double[] tirages) => new(new(), new HasardRejoue(tirages));

    [Theory]
    [InlineData(TypeRune.Normale, 90, 50, 25)]
    [InlineData(TypeRune.Pa, 80, 40, 20)]
    [InlineData(TypeRune.Ra, 70, 30, 15)]
    public void TableauDuCahier(TypeRune type, int loin, int dernier, int over)
    {
        var m = Moteur();
        Assert.Equal(loin, m.ChanceNormale(Objet, Etat(), 0, type));
        Assert.Equal(dernier, m.ChanceNormale(Objet, Etat(19), 0, type));
        Assert.Equal(over, m.ChanceOver(Etat(20), type));
    }

    [Fact]
    public void InterpolationEtArrondiJs()
    {
        var m = Moteur();
        Assert.Equal(new[] { 90, 86, 81, 77, 72, 68, 63, 59, 54, 50 },
            Enumerable.Range(10, 10).Select(v => m.ChanceNormale(Objet, Etat(v), 0, TypeRune.Normale)));
        var o = Objet with { Lignes = [new(118, "Force", 0, 17, 1, [1])] };
        Assert.Equal(88, m.ChanceNormale(o, new() { Valeurs = [1] }, 0, TypeRune.Normale)); // 87,5
        Assert.Equal(3, m.Victime(Objet, Etat(10), 1, 2.5)!.Points);
    }

    [Fact]
    public void NouveauRespecteLesTiragesEtLeJetParfait()
    {
        var h = new HasardRejoue([0, 0.999, 0.42, 0.7]);
        var m = new MoteurForge(new(), h);
        var e = m.Nouveau(Objet);
        Assert.Equal(new[] { 10, 100 }, e.Jet);
        Assert.Equal(0.42, e.U);
        Assert.NotSame(e.Jet, e.Valeurs);
        Assert.Equal(new[] { 20, 100 }, m.Nouveau(Objet, true).Valeurs);
        Assert.Equal(0, h.Restants);
        Assert.Throws<InvalidOperationException>(() => h.Suivant());
        Assert.Throws<InvalidOperationException>(() => new HasardRejoue([]).Suivant());
    }

    [Fact]
    public void RegleDes101EtTextes()
    {
        var m = Moteur();
        var e = Etat(20, 150); e.Exo = ExosForge.PM;
        Assert.Equal(10, m.TotalOver(Objet, e));
        Assert.Equal("", m.Limite(Objet, e, 1, 0, null));
        e.Valeurs[0]++;
        Assert.Equal("Limite des 101 atteinte : exo PM 90 + over 11 (cette rune : +1)", m.Limite(Objet, e, 1, 0, null));
        e = Etat(20); e.Exo = ExosForge.PA;
        Assert.Equal("", m.Limite(Objet, e, 1, 0, null));
        Assert.NotEmpty(m.Limite(Objet, e, 1.01, 0, null));
        e.Exo = null; e.Valeurs[0] = 121;
        Assert.StartsWith("Limite des 101 atteinte sur cette ligne", m.Limite(Objet, e, 1, 0, null));
        e.Valeurs[0] = 20; e.Valeurs[1] = 106;
        Assert.Equal("Limite des 101 atteinte : over 1,2 + exo PA 100", m.Limite(Objet, e, 100, -1, ExosForge.PA));
        Assert.Equal(41.2, m.PoidsObjet(Objet, e));
    }

    [Fact]
    public void ReliquatAssureSansTirageDeChanceEtPayeLePoidsEntier()
    {
        var h = new HasardRejoue([0.64]);
        var m = new MoteurForge(new(), h);
        var e = Etat(19); e.Reliquat = 10; e.Chaleur = 10; e.Bonus = 5;
        var r = m.FusionnerRune(Objet, e, 0, TypeRune.Ra, Options)!;
        Assert.Equal("puits", r.Via); Assert.Equal(1, r.Gain);
        Assert.Equal(0, e.Reliquat); Assert.Equal(5, e.Chaleur); Assert.Equal(5, e.Bonus);
        Assert.Equal(0.64, e.U); Assert.Equal(0, h.Restants);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(50, 50)]
    public void ExoQuiSauteRendSonPoidsEtReinitialise(int pourcent, double rendu)
    {
        var m = new MoteurForge(new() { ReliquatExo = pourcent }, new HasardRejoue([0.99, 0, 0.3]));
        var e = Etat(); e.Exo = ExosForge.PA; e.ExoVia = "chance"; e.EssaisExo = 8; e.U = 0.99;
        var r = m.FusionnerRune(Objet, e, 0, TypeRune.Normale, Options)!;
        Assert.True(r.Baisse!.Exo); Assert.Equal(-1, r.Baisse.Ligne);
        Assert.Equal("PA (l'exo saute)", r.Baisse.Nom);
        Assert.Equal(rendu, r.EntreReliquat); Assert.Equal(rendu, e.Reliquat);
        Assert.Null(e.Exo); Assert.Equal("", e.ExoVia); Assert.Equal(0, e.EssaisExo);
    }

    [Fact]
    public void ReliquatNeDepassePas101()
    {
        var e = Etat(); e.Reliquat = 100.5;
        var r = Moteur(0.99, 0, 0.7).FusionnerRune(Objet, e, 0, TypeRune.Ra, Options with { UtiliserReliquat = false })!;
        Assert.Equal(0.5, r.EntreReliquat); Assert.Equal(101, e.Reliquat);
    }

    [Fact]
    public void GarantieAuTrentiemePrioritaireSurLeReliquat()
    {
        var m = Moteur(0.99, 0.2, 0.4, 0.6);
        var e = Etat(); e.EssaisExo = 28; e.Reliquat = 100;
        Assert.False(m.FusionnerExo(Objet, e, ExosForge.PA, Options with { UtiliserReliquat = false })!.Reussi);
        var info = m.EtatExo(Objet, e, ExosForge.PA, Options);
        Assert.True(info.Garantie); Assert.False(info.Garanti); Assert.Equal(30, info.Essai);
        Assert.Equal("garantie", m.FusionnerExo(Objet, e, ExosForge.PA, Options)!.Via);
        Assert.Equal(101, e.Reliquat); Assert.Equal(30, e.EssaisExo);
    }

    [Fact]
    public void ExoParReliquatEtPerteDe30Pourcent()
    {
        var e = Etat();
        var r = Moteur(0.99, 0, 0.2).FusionnerExo(Objet, e, ExosForge.PA, Options)!;
        Assert.False(r.Reussi); Assert.Equal(10, r.Baisse!.Points); // Force disponible : seulement 10.
        Assert.Equal(10, r.EntreReliquat); Assert.Equal(10, e.Chaleur);
        e = Etat(100);
        var grand = Objet with { Lignes = [Objet.Lignes[0] with { Max = 200 }, Objet.Lignes[1]] };
        r = Moteur(0.99, 0, 0.2).FusionnerExo(grand, e, ExosForge.PA, Options)!;
        Assert.Equal(30, r.Baisse!.Points); Assert.Equal(30, e.Reliquat);
        e.Reliquat = 100;
        r = Moteur(0.8).FusionnerExo(grand, e, ExosForge.PA, Options)!;
        Assert.Equal("puits", r.Via); Assert.Equal(0, e.Reliquat); Assert.Equal(1, r.Gain);
    }

    [Fact]
    public void ChaleurStabilisantEtPlancher()
    {
        var m = new MoteurForge(new() { PerteExo = 0 }, new HasardRejoue(Enumerable.Repeat(0.99, 26)));
        var e = Etat();
        for (int i = 0; i < 5; i++) Assert.False(m.FusionnerExo(Objet, e, ExosForge.PA, Options)!.Reussi);
        Assert.Equal(50, e.Chaleur); Assert.Equal(5, m.ChanceExo(e));
        Assert.False(m.Stabiliser(e, Options with { NiveauMetier = 99 })); Assert.Equal(50, e.Chaleur);
        Assert.True(m.Stabiliser(e, Options)); Assert.Equal(15, m.ChanceExo(e));
        m.FusionnerExo(Objet, e, ExosForge.PA, Options); Assert.Equal(0, e.Bonus);
        e.Chaleur = 100; Assert.Equal(2, m.ChanceExo(e));
        m.FusionnerExo(Objet, e, ExosForge.PA, Options); Assert.Equal(100, e.Chaleur);
        e.Valeurs[0] = 20; e.Chaleur = 95;
        var r = m.FusionnerRune(Objet, e, 0, TypeRune.Normale, Options)!;
        Assert.Equal(95, r.ChaleurAvant); Assert.Equal(100, r.ChaleurApres);
        e.Valeurs[0] = 10; m.FusionnerRune(Objet, e, 0, TypeRune.Normale, Options);
        Assert.Equal(95, e.Chaleur);
    }

    [Theory]
    [InlineData(2469, false)]
    [InlineData(1, true)]
    public void ExceptionsSansChaleur(int id, bool sansChaleur)
    {
        var o = Objet with { Id = id, SansChaleur = sansChaleur };
        var m = Moteur(0, 0.2, 0, 0.3);
        var e = Etat(20);
        m.FusionnerRune(o, e, 0, TypeRune.Normale, Options);
        m.FusionnerExo(o, e, ExosForge.PA, Options);
        Assert.Equal(0, e.Chaleur);
        Assert.False(new MoteurForge(new() { ObjetsSansChaleur = new HashSet<int>() }, new HasardRejoue([])).SansChaleur(Objet with { Id = 2469 }));
    }

    [Fact]
    public void BlocagesSansTiragesNiMutations()
    {
        var m = Moteur(); var e = Etat();
        var bas = Options with { NiveauMetier = 40 };
        Assert.Equal("niveau 60 requis pour les Ra", m.EtatRune(Objet, e, 0, TypeRune.Ra, bas).Bloque);
        Assert.Null(m.FusionnerRune(Objet, e, 0, TypeRune.Ra, bas));
        Assert.Equal("niveau 100 requis pour une exo", m.EtatExo(Objet, e, ExosForge.PA, bas).Bloque);
        Assert.Null(m.FusionnerExo(Objet, e, ExosForge.PA, bas));
        var sansRune = Options with { RuneDisponible = (_, _) => false };
        Assert.Equal("plus de rune", m.EtatRune(Objet, e, 0, TypeRune.Pa, sansRune).Bloque);
        Assert.Null(m.FusionnerRune(Objet, e, 0, TypeRune.Pa, sansRune));
        Assert.Equal("plus de rune", m.EtatExo(Objet, e, ExosForge.PM, sansRune).Bloque);
        Assert.Null(m.FusionnerExo(Objet, e, ExosForge.PM, sansRune));
        var o = Objet with { Lignes = [Objet.Lignes[0] with { Gains = [1] }] };
        Assert.Equal("pas de rune de ce type", m.EtatRune(o, e, 0, TypeRune.Pa, Options).Bloque);
        Assert.Null(m.FusionnerRune(o, e, 0, TypeRune.Pa, Options));
        e.Valeurs[0] = 20;
        Assert.Equal("niveau 100 requis pour un over", m.EtatRune(Objet, e, 0, TypeRune.Normale, bas).Bloque);
        var coupe = new MoteurForge(new() { Overs = false }, new HasardRejoue([]));
        Assert.Equal("ligne au maximum (overs coupés dans les réglages)", coupe.EtatRune(Objet, e, 0, TypeRune.Normale, Options).Bloque);
        Assert.Equal(0, e.Chaleur); Assert.Equal(0, e.EssaisExo); Assert.Equal(0, e.U);
    }

    [Fact]
    public void ExoExistanteOuLigneNaturelle()
    {
        var m = Moteur(); var e = Etat(); e.Exo = ExosForge.PA;
        Assert.Equal("l'objet a déjà une exo (PA)", m.EtatExo(Objet, e, ExosForge.PM, Options).Bloque);
        e.Exo = null;
        var o = Objet with { Lignes = [new(111, "PA", 1, 1, 100, [1])] };
        Assert.Equal("l'objet a déjà une ligne PA : ce serait un over", m.EtatExo(o, e, ExosForge.PA, Options).Bloque);
    }

    [Fact]
    public void VictimeStableCopieIndependanteEtOrbe()
    {
        var e = Etat(); var m = Moteur(0.8);
        e.Exo = ExosForge.PA; e.Reliquat = 20; e.Chaleur = 70; e.Bonus = 5; e.EssaisExo = 12; e.ExoVia = "chance";
        var copie = e.Copier();
        Assert.Equal(m.Victime(Objet, e, 0, 1), m.Victime(Objet, copie, 0, 1));
        Assert.Equal(m.Victime(Objet, e, 0, 1), m.Victime(Objet, e, 0, 1));
        copie.Jet[0] = 5; copie.Valeurs[0] = 500;
        Assert.Equal(10, e.Jet[0]); Assert.Equal(10, e.Valeurs[0]);
        e.Valeurs[0] = 25; m.Orbe(e);
        Assert.Equal(e.Jet, e.Valeurs); Assert.NotSame(e.Jet, e.Valeurs);
        Assert.Null(e.Exo); Assert.Equal("", e.ExoVia); Assert.Equal(0, e.Reliquat);
        Assert.Equal(0, e.Chaleur); Assert.Equal(0, e.Bonus); Assert.Equal(0, e.EssaisExo); Assert.Equal(0.8, e.U);
    }

    [Fact]
    public void ToutChoisitSansGaspillageEtArreteSurBaisse()
    {
        var e = Etat(16); e.Reliquat = 4;
        var m = Moteur(0.2, 0.3);
        Assert.Equal(new ResultatTout(2, "maximum atteint"), m.FusionnerTout(Objet, e, 0, TypeRune.Ra, Options));
        Assert.Equal(0, e.Reliquat);
        Assert.Equal(new ResultatTout(0, "max"), m.FusionnerTout(Objet, e, 0, TypeRune.Ra, Options));
        e = Etat(); m = Moteur(0.99, 0, 0.4);
        Assert.Equal(new ResultatTout(1, "arrêt : Vitalité a baissé"), m.FusionnerTout(Objet, e, 0, TypeRune.Pa, Options));
        Assert.Equal(new ResultatTout(0, "bloqué"), Moteur().FusionnerTout(Objet, Etat(), 0, TypeRune.Ra, Options with { NiveauMetier = 40 }));
    }

    [Fact]
    public void MessageDuReliquatReproduitTexteInfo()
    {
        var m = Moteur(); var e = Etat(); e.Reliquat = 100;
        Assert.Equal(ExosForge.Toutes, m.ExosAssureesParLeReliquat(Objet, e, Options with { NiveauMetier = 1 }));
        Assert.Empty(m.ExosAssureesParLeReliquat(Objet, e, Options with { UtiliserReliquat = false }));
        e.Exo = ExosForge.PM; Assert.Empty(m.ExosAssureesParLeReliquat(Objet, e, Options));
    }

    [Fact]
    public void PlafondsEtCorrection()
    {
        Assert.Equal(12, PlafondsEquipement.Plafonner("PA", 13));
        Assert.Equal(6, PlafondsEquipement.Plafonner("PM", 8));
        Assert.Equal(6, PlafondsEquipement.Plafonner("Portée", 7));
        Assert.Equal(40, PlafondsEquipement.Plafonner("Force", 40));
        var compte = PlafondsEquipement.ExosQuiComptent(["PA", "PA", "PM", null, "Invocations"]);
        Assert.Equal(1, compte["PA"]); Assert.Equal(1, compte["PM"]); Assert.Equal(0, compte["Portée"]);
        Assert.Equal(40, (new ReglesForge { Cmax = 40, Cmin = 70 }).Corriger().Cmin);
    }

    [Fact]
    public void TrenteEssaisCompletsEtAucunTirageDePerteSansVictime()
    {
        var o = Objet with { Lignes = [] };
        var h = new HasardRejoue(Enumerable.Repeat(0.99, 59));
        var m = new MoteurForge(new(), h);
        var e = new EtatForge();
        for (int i = 1; i < 30; i++)
        {
            var r = m.FusionnerExo(o, e, ExosForge.PA, Options)!;
            Assert.False(r.Reussi); Assert.Null(r.Baisse); Assert.Equal(i, e.EssaisExo);
        }
        Assert.Equal("garantie", m.FusionnerExo(o, e, ExosForge.PA, Options)!.Via);
        Assert.Equal(0, h.Restants); Assert.Equal(100, e.Chaleur);
    }

    [Fact]
    public void RuneRateeSansVictimeEtSeuilDeChanceStrict()
    {
        var o = Objet with { Lignes = [Objet.Lignes[0]] };
        var h = new HasardRejoue([0.9, 0.7]);
        var e = new EtatForge { Valeurs = [10] };
        var r = new MoteurForge(new(), h).FusionnerRune(o, e, 0, TypeRune.Normale, Options)!;
        Assert.False(r.Reussi); Assert.Null(r.Baisse); Assert.Equal("", r.Via);
        Assert.Equal(0, h.Restants); Assert.Equal(0.7, e.U);
    }

    [Fact]
    public void GelanoLimiteEtToleranceDuReliquat()
    {
        var o = new ObjetForge(2469, "Gélano témoin", 60,
            [new(111, "PA", 1, 1, 100, [1]), new(125, "Vitalité", 0, 0, 0.2, [5, 15, 50])]);
        var e = new EtatForge { Valeurs = [1, 50], Exo = ExosForge.PM, Reliquat = 1 - 5e-10 };
        var m = Moteur(0.7);
        Assert.Equal(100, m.TotalOver(o, e) + e.Exo.Poids);
        Assert.Equal("", m.EtatRune(o, e, 1, TypeRune.Normale, Options).Bloque);
        var r = m.FusionnerRune(o, e, 1, TypeRune.Normale, Options)!;
        Assert.Equal("puits", r.Via); Assert.Equal(0, e.Reliquat);
        Assert.Equal(101, m.TotalOver(o, e) + e.Exo.Poids);
        Assert.StartsWith("Limite des 101", m.EtatRune(o, e, 1, TypeRune.Normale, Options).Bloque);
        Assert.Equal(0, e.Chaleur);
    }

    [Fact]
    public void ToutGardeLePlafondDe300EtLeTexteVideDuJs()
    {
        var m = Moteur(Enumerable.Repeat(0.99, 600).ToArray());
        var o = Objet with { Lignes = [Objet.Lignes[0]] };
        Assert.Equal(new ResultatTout(300, ""), m.FusionnerTout(o, new() { Valeurs = [10] }, 0, TypeRune.Normale, Options));
    }

    [Fact]
    public void DisponibiliteRecoitEffetEtTypeSansConsommerLeStock()
    {
        var demandes = new List<(int, TypeRune)>();
        var opt = Options with { RuneDisponible = (effet, type) => { demandes.Add((effet, type)); return false; } };
        var m = Moteur();
        m.EtatRune(Objet, Etat(), 0, TypeRune.Pa, opt);
        m.EtatExo(Objet, Etat(), ExosForge.Portee, opt);
        Assert.Equal(new[] { (118, TypeRune.Pa), (117, TypeRune.Normale) }, demandes);
    }
}

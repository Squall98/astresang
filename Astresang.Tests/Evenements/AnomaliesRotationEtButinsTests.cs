using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Evenements;

/// <summary>
/// Étape D1b-274 : la rotation des anomalies par calendrier, le message lzi et les butins d'anomalie
/// (conditions Az, HA, HS des tables du client 3.6.10.11).
/// </summary>
public sealed class AnomaliesRotationEtButinsTests
{
    private static readonly IReadOnlyList<Anomalies.Anomaly> Seize = Anomalies.All;
    private static readonly DateTimeOffset Midi = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private const string LigneFragment = "(HA=50|HS=3383)&Az=1&Pm!28049666";

    [Fact]
    public void La_liste_mesuree_a_seize_anomalies()
    {
        Assert.Equal(16, Seize.Count);
        Assert.Equal(120, Anomalies.Duration);
    }

    [Fact]
    public void Six_anomalies_differentes_sont_ouvertes_a_toute_heure_chacune_pour_120_minutes()
    {
        for (int m = 0; m < 24 * 60; m += 7)
        {
            var t = Midi.AddMinutes(m);
            var o = RotationAnomalies.Calculer(Seize, t, 120, 6);
            Assert.Equal(6, o.Count);
            Assert.Equal(6, o.Select(x => x.Anomalie.SubAreaId).Distinct().Count());
            Assert.All(o, x =>
            {
                Assert.Equal(TimeSpan.FromMinutes(120), x.Fin - x.Debut);
                Assert.True(t >= x.Debut && t < x.Fin);
            });
        }
    }

    [Fact]
    public void La_liste_change_a_chaque_tranche_de_vingt_minutes_une_part_une_arrive()
    {
        // Midi pile est un début de tranche (20 min = 1 200 s divise l'heure Unix ronde).
        var avant = RotationAnomalies.Calculer(Seize, Midi.AddSeconds(-1), 120, 6).Select(x => x.Anomalie.SubAreaId).ToHashSet();
        var apres = RotationAnomalies.Calculer(Seize, Midi, 120, 6).Select(x => x.Anomalie.SubAreaId).ToHashSet();
        Assert.Single(apres.Except(avant));
        Assert.Single(avant.Except(apres));
        // Dans la même tranche, rien ne bouge.
        var plusTard = RotationAnomalies.Calculer(Seize, Midi.AddMinutes(19), 120, 6).Select(x => x.Anomalie.SubAreaId).ToHashSet();
        Assert.True(apres.SetEquals(plusTard));
    }

    [Fact]
    public void En_seize_tranches_chaque_anomalie_s_ouvre_une_fois()
    {
        var vues = new HashSet<int>();
        for (int s = 0; s < 16; s++)
            vues.UnionWith(RotationAnomalies.Calculer(Seize, Midi.AddMinutes(20 * s), 120, 6).Select(x => x.Anomalie.SubAreaId));
        Assert.Equal(16, vues.Count);
    }

    [Fact]
    public void Le_residuel_suit_la_fermeture_et_ne_recoupe_pas_les_ouvertes()
    {
        var ouvertes = RotationAnomalies.Calculer(Seize, Midi.AddMinutes(5), 120, 6);
        var resid = RotationAnomalies.Calculer(Seize, Midi.AddMinutes(5), 120, 6, residuel: 60);
        Assert.Equal(3, resid.Count);   // 60 min de résiduel = trois tranches de 20 min
        Assert.Empty(resid.Select(r => r.Anomalie.SubAreaId).Intersect(ouvertes.Select(o => o.Anomalie.SubAreaId)));
        Assert.All(resid, r => Assert.True(Midi.AddMinutes(5) >= r.Fin && Midi.AddMinutes(5) < r.Fin.AddMinutes(60)));
    }

    [Fact]
    public void Le_message_lzi_porte_la_sous_zone_l_etat_et_la_fin()
    {
        var fin = Midi.AddMinutes(37);
        var octets = RotationAnomalies.Information(609, true, fin);
        var champs = Astresang.Server.Network.ProtoMessage.Parse(octets).Fields.ToDictionary(f => f.FieldNumber, f => (long)f.VarIntValue);
        Assert.Equal(609, champs[1]);
        Assert.Equal(1, champs[2]);
        Assert.Equal(fin.ToUnixTimeMilliseconds(), champs[3]);
        Assert.Equal("lzi", RotationAnomalies.OpInformation);
    }

    // ─── Les butins ─────────────────────────────────────────────────────────

    private sealed class Faits : IFaitsDuButin
    {
        public int Niveau => 150;
        public long Carte { get; init; } = 1000;
        public int SousZone { get; init; }
        public bool MonstreBoss => false;
        public bool ArmeDeChasse => false;
        public int Quantite(int objet) => 0;
        public bool QueteFinie(int quete) => false;
        public bool QueteEnCours(int quete) => false;
        public bool ObjectifFait(int objectif) => false;
        public bool ObjectifOuvert(int objectif) => false;
        public bool SuccesObtenu(int succes) => false;
        public int NiveauMetier(int metier) => 0;
    }

    private static bool Tombe(string critere, int sousZone, long perso, Func<int, bool> ouverte)
    {
        var f = new Faits { SousZone = sousZone };
        return Criterion.Met(critere, c =>
        {
            var a = ButinsAnomalies.Repondre(c, f, perso, ouverte);
            return a != Answer.Unknown ? a : ConditionsDuButin.Repondre(c, f);
        });
    }

    [Fact]
    public void Le_fragment_tombe_sous_anomalie_ouverte_avec_l_elixir_mineur_seulement()
    {
        const long perso = 9_000_274_001;
        try
        {
            ButinsAnomalies.DefinirElixir(perso, 0);
            Assert.False(Tombe(LigneFragment, 609, perso, s => s == 609));      // sans élixir

            ButinsAnomalies.DefinirElixir(perso, 1);
            Assert.True(Tombe(LigneFragment, 609, perso, s => s == 609));       // anomalie ouverte
            Assert.False(Tombe(LigneFragment, 609, perso, _ => false));         // fermée
            Assert.True(Tombe(LigneFragment, ButinsAnomalies.SousZoneDesLieux, perso, _ => false));   // dans un lieu d'anomalie
            Assert.False(Tombe(LigneFragment, 43, perso, s => s == 609));       // ailleurs
        }
        finally { ButinsAnomalies.DefinirElixir(perso, 0); }
    }

    [Theory]
    [InlineData(0, "HA!50&HS!3383&HA!51&HS!3384&HA!52&HS!3385", true)]
    [InlineData(0, "HA=50|HS=3383", false)]
    [InlineData(1, "HA=50|HS=3383", true)]
    [InlineData(1, "HA!50&HS!3383&HA!51&HS!3384&HA!52&HS!3385", false)]
    [InlineData(2, "HA=51|HS=3384|HA=52|HS=3385", true)]
    [InlineData(3, "HA=52|HS=3385", true)]
    [InlineData(2, "HA=52|HS=3385", false)]
    [InlineData(2, "HA!52&HS!3385", true)]
    public void Les_lignes_des_gardiens_suivent_le_palier_d_elixir(int palier, string critere, bool attendu)
    {
        const long perso = 9_000_274_002;
        try
        {
            ButinsAnomalies.DefinirElixir(perso, palier);
            Assert.Equal(attendu, Tombe(critere, ButinsAnomalies.SousZoneDesLieux, perso, _ => false));
        }
        finally { ButinsAnomalies.DefinirElixir(perso, 0); }
    }

    [Fact]
    public void Un_autre_code_HA_reste_inconnu()
    {
        var f = new Faits { SousZone = 10 };
        var c = new Condition("HA", '=', new[] { "885" });
        Assert.Equal(Answer.Unknown, ButinsAnomalies.Repondre(c, f, 1, _ => true));
    }

    [Fact]
    public void Le_bonus_ne_touche_ni_les_kamas_ni_une_carte_inconnue()
    {
        var c = new ContexteTaux { Niveau = 100, Carte = 0 };
        Assert.Equal(0m, ButinsAnomalies.Bonus(GainTaux.Xp, c));
        Assert.Equal(0m, ButinsAnomalies.Bonus(GainTaux.Kamas, c with { Carte = 54162249 }));
    }
}

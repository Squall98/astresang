using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Objets
{
    /// <summary>
    /// Étape D1b-304 : les effets codés pour les objets « non codés » de p/82 — packs de smileys (2797), monstre à
    /// combattre (621, 905), fée à archimonstres (4031). Objets lus dans world.db avec leur condition.
    /// </summary>
    [Collection("D1b-177 deblocages")]
    public sealed class EffetsNonCodesD304Tests : IDisposable
    {
        private readonly HashSet<(string, int)> _debloques = new();
        private readonly Func<string, int, bool> _avant = EffetsDeblocages.DejaDebloque;

        public EffetsNonCodesD304Tests()
        {
            EffetsDeblocages.DejaDebloque = (g, i) => _debloques.Contains((g, i));
            EffetCombatObjet.MonstreConnuPourTests = m => m is 2771 or 2787 or 2789 or 2940 or 2954 or 3360;
        }

        public void Dispose()
        {
            EffetsDeblocages.DejaDebloque = _avant;
            EffetCombatObjet.MonstreConnuPourTests = null;
            EffetCombatObjet.LancementPourTests = null;
            EffetFeeArchimonstre.PosesPourTests = null;
            EffetFeeArchimonstre.CartePourTests = null;
        }

        private static PlanUsage Plan(int modele) => ObjetsNonCodesMesureTests.Plan(modele)!;

        [Theory]
        [InlineData(17216, 1)] [InlineData(17217, 2)] [InlineData(17218, 3)] [InlineData(17219, 4)]
        [InlineData(17532, 5)] [InlineData(27502, 6)] [InlineData(27503, 7)]
        public void Un_parchemin_d_emoticones_ouvre_son_pack_et_part(int modele, int pack)
        {
            var p = Plan(modele);
            Assert.Null(p.Refus);
            Assert.True(p.Consomme);
            var a = Assert.Single(p.Actions);
            Assert.Equal(EffetPackSmileys.DebloquePack, a.Effet.Effect);
            Assert.Equal(pack, a.Montant);
            Assert.NotNull(a.Traitement.Ecrire);
        }

        [Fact]
        public void Un_pack_deja_ouvert_laisse_le_parchemin_au_sac()
        {
            _debloques.Add((EffetPackSmileys.Genre, 1));
            var p = Plan(17216);
            Assert.False(p.Consomme);
            Assert.Equal((MessageJeu?)MessageJeu.PasLesConditions, p.Refus);
            Assert.Equal(new Prevision(0, MessageJeu.PasLesConditions), EffetPackSmileys.Prevoir(9, (_, _) => false));
        }

        [Theory]
        [InlineData(10664, 621, 2771)] [InlineData(10832, 621, 2789)] [InlineData(11498, 621, 2940)]
        [InlineData(11790, 621, 2954)] [InlineData(10839, 905, 2787)] [InlineData(13617, 905, 3360)]
        public void Un_objet_a_monstre_prevoit_un_combat_et_part(int modele, int effet, int monstre)
        {
            var p = Plan(modele);
            Assert.Null(p.Refus);
            Assert.True(p.Consomme);
            var a = Assert.Single(p.Actions);
            Assert.Equal(effet, a.Effet.Effect);
            Assert.Equal(monstre, a.Effet.DiceSide);
            Assert.Equal(5, a.Effet.DiceNum);
        }

        [Fact]
        public void Un_monstre_inconnu_ne_consomme_pas_l_objet()
        {
            EffetCombatObjet.MonstreConnuPourTests = _ => false;
            var p = Plan(11498);
            Assert.False(p.Consomme);
            Assert.Equal((MessageJeu?)MessageJeu.PasLesConditions, p.Refus);
        }

        [Fact]
        public void La_zone_vient_des_criteres_PB()
        {
            Assert.Equal(new HashSet<int> { 4, 22, 33, 169, 170, 168 }, EffetCombatObjet.SousZones("PB=4|PB=22|PB=33|PB=169|PB=170|PB=168"));
            Assert.Equal(new HashSet<int> { 609, 610 }, EffetCombatObjet.SousZones("PL>99&(PB=609|PB=610)"));
            Assert.Empty(EffetCombatObjet.SousZones("Sc=8&Po=5&Pm!175374338"));
            Assert.Null(EffetCombatObjet.Refus("PB=604", 604, enCombat: false));
            Assert.Equal((MessageJeu?)MessageJeu.PasLesConditions, EffetCombatObjet.Refus("PB=604", 605, enCombat: false));
            Assert.Null(EffetCombatObjet.Refus("Po=42", 12, enCombat: false));
            Assert.Equal((MessageJeu?)MessageJeu.ImpossibleEnCombat, EffetCombatObjet.Refus("", 1, enCombat: true));
        }

        [Fact]
        public async System.Threading.Tasks.Task Le_combat_part_avec_le_monstre_et_son_grade()
        {
            (int, int, long)? lance = null;
            EffetCombatObjet.LancementPourTests = (m, g, c) => lance = (m, g, c);
            var e = ItemUseHandler.EffetsDuModele(11498)!.Single(x => x.Effect == EffetCombatObjet.Invoque);
            var s = GameSession.SinSocket();
            s.State.CharacterId = 3041;
            s.State.MapId = 1234;
            var c = new ContexteUsage(s, null, new Equipment.Item { Template = 11498, Uid = 1 });
            using (SessionContext.Push(s))
                await UsageObjets.Traitement(EffetCombatObjet.Invoque)!.Appliquer(c, e, 1);
            Assert.Equal((2940, 5, 1234L), lance);
        }

        [Fact]
        public void La_fee_vise_l_archimonstre_le_plus_proche_de_la_sous_zone()
        {
            var cartes = new Dictionary<long, MapInfo>
            {
                [1] = new() { MapId = 1, PosX = 0, PosY = 0, SubAreaId = 7 },
                [2] = new() { MapId = 2, PosX = 5, PosY = 5, SubAreaId = 7 },
                [3] = new() { MapId = 3, PosX = 1, PosY = 1, SubAreaId = 8 },   // plus près, autre sous-zone
                [4] = new() { MapId = 4, PosX = 2, PosY = -1, SubAreaId = 7 },
            };
            EffetFeeArchimonstre.CartePourTests = id => cartes.TryGetValue(id, out var m) ? m : null;
            EffetFeeArchimonstre.PosesPourTests = () => new[] { (100, 2L), (101, 3L), (102, 4L) };
            var t = EffetFeeArchimonstre.LePlusProche(1);
            Assert.NotNull(t);
            Assert.Equal(102, t!.Value.Rare);
            Assert.Equal(4, t.Value.Carte.MapId);

            EffetFeeArchimonstre.PosesPourTests = () => new[] { (101, 3L) };
            Assert.Null(EffetFeeArchimonstre.LePlusProche(1));
        }

        [Fact]
        public void La_fee_part_meme_sans_archimonstre()
        {
            var p = Plan(32183);
            Assert.Null(p.Refus);
            Assert.True(p.Consomme);
            Assert.Equal(EffetFeeArchimonstre.ChercheArchimonstre, Assert.Single(p.Actions).Effet.Effect);
        }
    }
}

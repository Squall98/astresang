using System;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;
using C = Astresang.Server.Ajouts.Compagnons.Compagnons;

namespace Astresang.Tests.Compagnons
{
    /// <summary>Étape D1b-289 : le compagnon équipé entre en combat, du côté de son maître, et son maître joue son tour.</summary>
    [Collection("Percepteurs")]   // EsPilotePar lit PiloteDeMonstre, partagé avec les tests du percepteur
    public sealed class CompagnonsTests
    {
        private const long Maitre = 77;
        private const int Arpagone = 1;   // compagnon 1 du client (objet 14961)

        private static FightInstance Combat(long id, int niveau = 200)
        {
            var f = new FightInstance(id, 1000);
            f.AddPlayer(new Fighter { Id = Maitre, Name = "Maitre", Level = niveau, Initiative = 500, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CellId = 100 });
            f.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = 31, Initiative = 10, MaxHP = 50, CurrentHP = 50, MaxAP = 6, MaxMP = 3, CellId = 300 });
            return f;
        }

        [Fact]
        public void Les_tables_du_client_donnent_52_compagnons_et_leurs_objets()
        {
            Assert.Equal(52, C.Nombre);
            Assert.Equal(1, C.DeLObjet(14961));
            Assert.Equal(2, C.DeLObjet(14962));
            Assert.Equal(94, C.DeLObjet(27605));
            Assert.Equal(0, C.DeLObjet(1));
        }

        [Theory]
        [InlineData(1, 1, 6)]     // PA
        [InlineData(1, 200, 12)]
        [InlineData(23, 1, 3)]    // PM
        [InlineData(23, 180, 6)]
        [InlineData(23, 200, 6)]  // plafond du palier au niveau 180
        [InlineData(0, 1, 55)]    // vie
        [InlineData(0, 200, 1050)]
        [InlineData(33, 200, 20)] // résistance terre
        [InlineData(48, 120, 100)] // prospection, fixe
        public void Les_caracteristiques_suivent_le_niveau(int carac, int niveau, int attendu)
            => Assert.Equal(attendu, C.Valeur(Arpagone, carac, niveau));

        [Theory]
        [InlineData(1, 1)]
        [InlineData(29, 1)]
        [InlineData(30, 1)]
        [InlineData(100, 2)]
        [InlineData(159, 2)]
        [InlineData(160, 3)]
        [InlineData(200, 3)]
        public void Le_grade_des_sorts_suit_le_niveau(int niveau, int grade)
            => Assert.Equal(grade, C.Grade("1,30;2,100;3,160", niveau));

        [Fact]
        public void L_echelle_de_l_aspect_est_lue()
        {
            Assert.Equal(110, C.Echelle("{7531|||110}"));
            Assert.Equal(0, C.Echelle("{7531}"));
        }

        [Fact]
        public void Le_compagnon_entre_du_cote_de_son_maitre_avec_l_id_libre_suivant()
        {
            var f = Combat(28901, niveau: 100);
            var entres = C.FaireEntrer(f, id => id == Maitre ? Arpagone : 0, c => f.AddPlayer(c));
            var c = Assert.Single(entres);
            Assert.Contains(c, f.Azul);
            Assert.Equal(0, c.TeamId);
            Assert.Equal(-2, c.Id);
            Assert.True(c.IsMonster);
            Assert.True(c.EsCompagnon);
            Assert.Equal(Maitre, c.MaitreCompagnon);
            Assert.Equal(100, c.Level);
            Assert.Equal(C.Valeur(Arpagone, 0, 100) + C.Valeur(Arpagone, 11, 100), c.MaxHP);
            Assert.Equal(c.MaxHP, c.CurrentHP);
            Assert.Equal(6, c.SpellIds.Count);
            Assert.All(c.HechizosDeInvocado, s => Assert.Equal(2, s.Grade));
            Assert.Equal(2, f.Azul.Count);
        }

        [Fact]
        public void Sans_compagnon_porte_personne_n_entre()
        {
            var f = Combat(28902);
            Assert.Empty(C.FaireEntrer(f, _ => 0, c => f.AddPlayer(c)));
            Assert.Single(f.Azul);
        }

        [Fact]
        public void Un_seul_compagnon_par_maitre()
        {
            var f = Combat(28903);
            C.FaireEntrer(f, _ => Arpagone, c => f.AddPlayer(c));
            Assert.Empty(C.FaireEntrer(f, _ => Arpagone, c => f.AddPlayer(c)));
            Assert.Equal(2, f.Azul.Count);
        }

        [Fact]
        public void Le_maitre_joue_le_tour_de_son_compagnon_et_personne_d_autre()
        {
            var f = Combat(28904);
            C.FaireEntrer(f, _ => Arpagone, c => f.AddPlayer(c));
            f.StartFight();
            var compagnon = f.Azul.Single(x => x.EsCompagnon);
            Assert.Contains(compagnon, f.TurnOrder);
            for (int i = 0; i < f.TurnOrder.Count * 2 && f.CurrentFighter != compagnon; i++) f.NextTurn();
            Assert.Same(compagnon, f.CurrentFighter);
            Assert.True(compagnon.ControlledBy(Maitre));
            Assert.True(FightHandler.JoueCeTour(f, Maitre));
            Assert.False(FightHandler.JoueCeTour(f, 999));
            Assert.True(FightHandler.EsPilotePar(f, compagnon, Maitre));
        }

        [Fact]
        public void Le_bloc_du_compagnon_porte_son_identite_en_f8()
        {
            var bloc = FightProtocol.FighterBlock(120, 1, -2, Array.Empty<(int, long, long)>(), new byte[] { 0x10, 0x03 },
                FightProtocol.CompanionIdentity(Maitre, "Maitre", Arpagone, 150), isMonster: true, camp: 0, companion: true).Build();
            var msg = ProtoMessage.Parse(bloc);
            var corps = ProtoMessage.Parse(msg.Fields.First(x => x.FieldNumber == 2).BytesValue);
            var combattant = ProtoMessage.Parse(corps.Fields.First(x => x.FieldNumber == 2).BytesValue);
            Assert.DoesNotContain(combattant.Fields, x => x.FieldNumber == 3 || x.FieldNumber == 6);
            Assert.Equal(-2L, (long)combattant.Fields.First(x => x.FieldNumber == 1).VarIntValue);
            var identite = ProtoMessage.Parse(combattant.Fields.First(x => x.FieldNumber == FightProtocol.CompanionIdentityField).BytesValue);
            Assert.Equal(Maitre, (long)identite.Fields.First(x => x.FieldNumber == 1).VarIntValue);
            Assert.Equal(Arpagone, (int)identite.Fields.First(x => x.FieldNumber == 3).VarIntValue);
            Assert.Equal(150, (int)identite.Fields.First(x => x.FieldNumber == 4).VarIntValue);
        }
    }
}

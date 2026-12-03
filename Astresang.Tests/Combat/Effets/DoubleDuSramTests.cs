using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Combat;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Combat.Effets
{
    /// <summary>
    /// Étape D1b-233 (lot D1b-233g, correction 5 du diagnostic Sadida/Sram/Roublard) : le 180 d'un JOUEUR
    /// (Double 12915 et Comploteur 12936 du Sram) pose son double au lieu de ne rien faire. Les sorts lus sont
    /// ceux de world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class DoubleDuSramTests
    {
        private const int Double = 12915, Comploteur = 12936;

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private static (FightInstance Fight, Fighter Sram, Fighter Monstre) Combat()
        {
            var fight = new FightInstance(1, 1);
            var sram = new Fighter
            {
                Id = 10, TeamId = 0, CellId = 300, Level = 200, MaxHP = 2000, CurrentHP = 1500,
                MaxAP = 11, CurrentAP = 11, MaxMP = 5, CurrentMP = 5, Agility = 400, Strength = 30,
                EarthResPct = 12, Initiative = 900,
            };
            var monstre = new Fighter
            {
                Id = -1, TeamId = 1, CellId = CaseA(300, 6), Level = 50, MaxHP = 500, CurrentHP = 500,
                MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, IsMonster = true, MonsterId = 31,
            };
            fight.AddPlayer(sram);
            fight.AddOpponent(monstre);
            return (fight, sram, monstre);
        }

        [Theory]
        [InlineData(Double, 1)]
        [InlineData(Double, 3)]
        [InlineData(Comploteur, 1)]
        [InlineData(Comploteur, 2)]
        public void Le_180_d_un_joueur_pose_son_double_sur_la_case_visee(int sort, int grade)
        {
            var (fight, sram, _) = Combat();
            int visee = CaseA(300, 1);

            var faits = EffectEngine.Resolver(fight, sram, sort, grade, null, EffectEngine.AlLanzar,
                                              fight.RoundNumber, celdaApuntada: visee);

            var doble = Assert.Single(faits, o => o.DobleDeJugador);
            Assert.Equal(visee, doble.CasillaDeLaInvocacion);
            Assert.Same(sram, doble.Caster);
            Assert.Equal(0, doble.Invoca);
        }

        [Fact]
        public void Sur_une_case_prise_le_180_d_un_joueur_ne_pose_rien()
        {
            var (fight, sram, monstre) = Combat();
            var faits = EffectEngine.Resolver(fight, sram, Double, 1, null, EffectEngine.AlLanzar,
                                              fight.RoundNumber, celdaApuntada: monstre.CellId);
            Assert.DoesNotContain(faits, o => o.DobleDeJugador);
        }

        [Fact]
        public void Le_180_d_un_monstre_reste_le_double_de_son_modele()
        {
            var (fight, _, monstre) = Combat();
            var ligne = new SpellEffect { EffectId = EffectSupport.CasterDoubleWithSlot, TargetMask = "a,A", Triggers = "I" };

            var faits = EffectEngine.Resolver(fight, monstre, Double, 1, null, EffectEngine.AlLanzar,
                                              fight.RoundNumber, celdaApuntada: CaseA(monstre.CellId, 1),
                                              efectosSorteados: new[] { ligne });

            Assert.Contains(faits, o => o.EsDoble && o.Invoca == 31);
            Assert.DoesNotContain(faits, o => o.DobleDeJugador);
        }

        [Fact]
        public void Le_double_porte_la_fiche_et_l_aspect_du_sram_et_il_le_joue()
        {
            var (fight, sram, _) = Combat();
            byte[] aspect = { 0x10, 0x01, 0x18, 0x02 };

            var doble = FightHandler.CrearElDobleDelJugador(fight, sram, CaseA(300, 1), aspect);
            fight.Invocar(doble, sram);

            Assert.True(doble.IsMonster);
            Assert.Equal(FightHandler.PlantillaDelDobleDelJugador, doble.MonsterId);
            Assert.Same(aspect, doble.AspectoPropio);
            Assert.Equal((2000, 1500, 11, 5), (doble.MaxHP, doble.CurrentHP, doble.MaxAP, doble.MaxMP));
            Assert.Equal((400, 30, 12, 900), (doble.Agility, doble.Strength, doble.EarthResPct, doble.Initiative));
            Assert.Equal(1, doble.SummonCost);
            Assert.Equal(sram.Id, doble.Invocador);
            Assert.Equal(sram.TeamId, doble.TeamId);
            Assert.True(doble.JuegaTurno);
            Assert.False(doble.PlaysOnItsOwn);
            Assert.True(doble.ControlledBy(sram.Id));
            Assert.True(FightHandler.EntraEnElCarrusel(doble));
        }

        [Fact]
        public void Sans_aspect_le_double_garde_l_os_de_son_modele()
        {
            var (fight, sram, _) = Combat();
            var doble = FightHandler.CrearElDobleDelJugador(fight, sram, CaseA(300, 1), System.Array.Empty<byte>());
            Assert.Null(doble.AspectoPropio);
            Assert.Equal(FightHandler.HuesoDelDobleDelJugador, doble.LookBoneId);
        }

        [Fact]
        public async Task Lancer_Double_pose_le_double_et_les_lignes_U_le_visent()
        {
            var (fight, sram, _) = Combat();
            int visee = CaseA(300, 1);

            await FightHandler.AplicarEfectosAsync(null, fight, sram, Double, 1, null, EffectEngine.AlLanzar, visee);

            var doble = Assert.Single(fight.Todos, f => f.EsInvocado && f.Invocador == sram.Id);
            Assert.Equal(visee, doble.CellId);
            Assert.Equal(FightHandler.PlantillaDelDobleDelJugador, doble.MonsterId);
            Assert.True(doble.IsAlive);
            // 950 1486 sur « U » : l'état du double est posé sur lui, pas sur une case vide.
            Assert.True(doble.Buffs.TieneEstado(1486));
            // L'échange de fin de tour (12966 grade 1, 792 12964 sous TE) est accroché au double seul : sur le
            // Sram, c'est lui qui lançait 12964 et son 141 le tuait (essai en jeu du 29/11).
            Assert.Contains(doble.Buffs.ActiveSpells, e => e.Hechizo == 12966);
            Assert.DoesNotContain(sram.Buffs.ActiveSpells, e => e.Hechizo == 12966 && e.Grado == 1);
        }

        [Fact]
        public async Task Comploteur_accroche_son_explosion_au_double_seul()
        {
            var (fight, sram, _) = Combat();
            await FightHandler.AplicarEfectosAsync(null, fight, sram, Comploteur, 1, null, EffectEngine.AlLanzar, CaseA(300, 1));

            var doble = Assert.Single(fight.Todos, f => f.EsInvocado && f.Invocador == sram.Id);
            Assert.Contains(doble.Buffs.ActiveSpells, e => e.Hechizo == 19724 && e.Grado == 1);
            Assert.DoesNotContain(sram.Buffs.ActiveSpells, e => e.Hechizo == 19724 && e.Grado == 1);
        }

        [Fact]
        public async Task Une_place_d_invocation_prise_refuse_Double_avant_les_PA()
        {
            var (fight, sram, _) = Combat();
            var deja = FightHandler.CrearElDobleDelJugador(fight, sram, CaseA(300, 2), null);
            fight.Invocar(deja, sram);

            var (paye, _) = await FightHandler.TryPayCastCostAsync(fight, sram,
                EffectEngine.EfectosDeLaTirada(Double, 1, false), 3, _ => Task.CompletedTask, CaseA(300, 1));

            Assert.False(paye);
            Assert.Equal(11, sram.CurrentAP);
        }

        [Fact]
        public async Task Une_place_libre_laisse_payer_Double()
        {
            var (fight, sram, _) = Combat();
            var (paye, _) = await FightHandler.TryPayCastCostAsync(fight, sram,
                EffectEngine.EfectosDeLaTirada(Double, 1, false), 3, _ => Task.CompletedTask, CaseA(300, 1));
            Assert.True(paye);
            Assert.Equal(8, sram.CurrentAP);
        }

        [Fact]
        public void L_invocation_porte_l_aspect_donne_a_la_place_de_l_os()
        {
            byte[] aspect = { 0x10, 0x01, 0x18, 0x7B };
            var avec = Astresang.Server.Network.FightProtocol.BuildSummon(10, -5, 301, 1, 2764, 3748, 1,
                System.Array.Empty<(int, long, long)>(), aspecto: aspect);
            var sans = Astresang.Server.Network.FightProtocol.BuildSummon(10, -5, 301, 1, 2764, 3748, 1,
                System.Array.Empty<(int, long, long)>());

            // f3 { f2: 1, f3: 123 } : 1a 04 10 01 18 7b.
            Assert.True(Contient(avec, new byte[] { 0x1A, 0x04, 0x10, 0x01, 0x18, 0x7B }));
            Assert.False(Contient(sans, new byte[] { 0x10, 0x01, 0x18, 0x7B }));
            Assert.True(Contient(sans, new byte[] { 0x1A, 0x05, 0x10, 0x03, 0x18, 0xCC, 0x15 }));
        }

        private static bool Contient(byte[] tout, byte[] morceau)
        {
            for (int i = 0; i + morceau.Length <= tout.Length; i++)
                if (tout.Skip(i).Take(morceau.Length).SequenceEqual(morceau)) return true;
            return false;
        }
    }
}

using System;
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
    /// Étape D1b-120 (lot J03, G004) : le 1406 et les effets envoyés au panneau sans rien faire, vus dans
    /// les campagnes de donjons du 22/11/2026 ou portés par des monstres. Les sorts lus sont ceux de world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class EffetsSansGestionnaireTests
    {
        private const int AttitudeAuTir = 32480, SortBonifie = 32454;
        private const int SortSuivi = 900001;
        private const int Puissance = 25;

        private static Fighter Combattant(long id, int team, int cell, int hp = 1000) => new()
        {
            Id = id, TeamId = team, CellId = cell, MaxHP = hp, CurrentHP = hp, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = team == 1,
        };

        private static int CaseA(int depuis, int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(depuis, c) == distance);

        private static (FightInstance Fight, Fighter Monstre, Fighter Joueur) Combat(int ecart = 1)
        {
            var fight = new FightInstance(1, 1);
            var monstre = Combattant(-1, 1, 300);
            var joueur = Combattant(10, 0, CaseA(300, ecart));
            fight.AddOpponent(monstre);
            fight.AddPlayer(joueur);
            return (fight, monstre, joueur);
        }

        private static SpellEffect Ligne(int effet, int de = 0, int cote = 0, int valeur = 0, int duree = 0,
                                         string masque = "a,A", string declencheurs = "I") => new()
        {
            EffectId = effet, EffectUid = 700000 + effet, DiceNum = de, DiceSide = cote, Value = valeur,
            Duration = duree, TargetMask = masque, Triggers = declencheurs, Dispellable = 1,
        };

        private static Task Poser(FightInstance fight, Fighter lanceur, Fighter cible, params SpellEffect[] lignes)
            => FightHandler.AplicarEfectosAsync(null, fight, lanceur, SortSuivi, 1, cible, EffectEngine.AlLanzar,
                                                cible.CellId, tirada: lignes);

        private static Task Coup(FightInstance fight, Fighter lanceur, Fighter cible, int degats, int effet = 100,
                                 int sort = SortSuivi)
            => FightHandler.UnGolpeAsync(null, fight, lanceur, sort, Ligne(effet, degats), 0, cible, degats, 0, false);

        // ─── 1406 ────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_rang_du_1406_est_le_cote_du_de_et_le_sort_sa_valeur()
        {
            var ligne = SpellEffects.De(AttitudeAuTir, 1).Single(e => e.EffectId == EffectSupport.RemoveRankEffects);
            Assert.Equal(2, ligne.DiceSide);
            Assert.Equal(AttitudeAuTir, ligne.Value);
            Assert.Contains(EffectEngine.AlAcabarElTurno, ligne.Disparadores());
            Assert.Contains(SpellEffects.De(AttitudeAuTir, 2), e => e.EffectId == 293 && e.DiceNum == SortBonifie);
        }

        [Fact]
        public async Task En_fin_de_tour_32480_retire_son_bonus_et_garde_l_attitude()
        {
            var (fight, _, joueur) = Combat();
            joueur.Buffs.PonerActitud(AttitudeAuTir);
            await FightHandler.AplicarEfectosAsync(null, fight, joueur, AttitudeAuTir, 2, joueur, EffectEngine.AlLanzar,
                                                   joueur.CellId);
            Assert.Equal(4, joueur.Buffs.DelHechizo(SortBonifie, SpellAspect.DanoBase, fight.RoundNumber));

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, AttitudeAuTir, 1, joueur,
                                                   EffectEngine.AlAcabarElTurno, joueur.CellId, armar: false);

            Assert.Equal(0, joueur.Buffs.DelHechizo(SortBonifie, SpellAspect.DanoBase, fight.RoundNumber));
            Assert.Contains(AttitudeAuTir, joueur.Buffs.Actitudes);   // c'est le rang 2 qui part, pas l'attitude
            Assert.DoesNotContain(joueur.Buffs.Puestos, b => b.EffectId == EffectSupport.RemoveRankEffects);
        }

        [Fact]
        public async Task Le_1406_ne_retire_que_le_rang_nomme_et_ses_crochets()
        {
            var (fight, monstre, _) = Combat();
            foreach (int rang in new[] { 1, 2 })
            {
                monstre.Buffs.Poner(new Buff { EffectId = 112, HechizoOrigen = 5000, NivelOrigen = rang, EffectUid = rang,
                                               CaducaEnRonda = -1, Quien = monstre.Id }, fight.SiguienteEmbrujo);
                monstre.Buffs.ArmarFilas(5000, rang, -1, monstre.Id, 1, new[] { 10 + rang });
            }
            Assert.Equal(2, monstre.Buffs.ActiveSpells.Count);        // un crochet par rang, plus fusionnés

            await Poser(fight, monstre, monstre, Ligne(EffectSupport.RemoveRankEffects, cote: 1, valeur: 5000, masque: "C"));

            Assert.Equal(2, Assert.Single(monstre.Buffs.Puestos).NivelOrigen);
            Assert.Equal(2, Assert.Single(monstre.Buffs.ActiveSpells).Grado);
        }

        [Fact]
        public async Task Le_1406_retire_l_attitude_quand_il_nomme_son_rang()
        {
            var (fight, _, joueur) = Combat();
            joueur.Buffs.PonerActitud(5000);
            await Poser(fight, joueur, joueur, Ligne(EffectSupport.RemoveRankEffects, cote: 1, valeur: 5000, masque: "C"));
            Assert.DoesNotContain(5000, joueur.Buffs.Actitudes);
        }

        [Fact]
        public async Task Un_1406_retarde_attend_sa_ronde()
        {
            var (fight, _, joueur) = Combat();
            // 17006 grade 1 : « retire le rang 2 de 17006 » dans 4 rondes.
            var ligne = SpellEffects.De(17006, 1).Single(e => e.EffectId == EffectSupport.RemoveRankEffects);
            Assert.Equal(4, ligne.Delay);
            joueur.Buffs.Poner(new Buff { EffectId = 112, HechizoOrigen = 17006, NivelOrigen = 2, CaducaEnRonda = -1 },
                               fight.SiguienteEmbrujo);

            await FightHandler.AplicarEfectosAsync(null, fight, joueur, 17006, 1, joueur, EffectEngine.AlLanzar,
                                                   joueur.CellId, tirada: new[] { ligne });
            Assert.Contains(joueur.Buffs.Puestos, b => b.EffectId == 112);

            var echues = EffectEngine.ActivateDuePending(fight, fight.RoundNumber + ligne.Delay);
            Assert.Equal(112, Assert.Single(Assert.Single(echues).Quitados).EffectId);
        }

        // ─── les coups qui partaient au panneau ──────────────────────────────────

        [Theory]
        [InlineData(1071)]
        [InlineData(1092)]
        [InlineData(1012)]
        [InlineData(EffectSupport.FixedNeutralDamage)]
        [InlineData(EffectSupport.FixedLifeSteal)]
        [InlineData(EffectSupport.BestElementSteal)]
        [InlineData(EffectSupport.WorstElementSteal)]
        [InlineData(EffectSupport.SplashRawBestElement)]
        [InlineData(EffectSupport.SplashFinalBestElement)]
        [InlineData(EffectSupport.CasterLifeNotReduced)]
        [InlineData(EffectSupport.CasterMidLife)]
        public async Task Un_coup_ne_laisse_plus_de_ligne_au_panneau(int effet)
        {
            var (fight, monstre, joueur) = Combat();
            Assert.True(EffectEngine.EsDeDano(effet));
            await Poser(fight, monstre, joueur, Ligne(effet, 10, duree: 1));
            Assert.Empty(joueur.Buffs.Puestos);
        }

        [Fact]
        public async Task Les_degats_fixes_ne_grandissent_pas_avec_les_caracteristiques()
        {
            var (fight, monstre, joueur) = Combat();
            monstre.Power = 500;
            await Coup(fight, monstre, joueur, 120, EffectSupport.FixedNeutralDamage);
            Assert.Equal(880, joueur.CurrentHP);
        }

        [Theory]
        [InlineData(1092, 0, 0, 100)]
        [InlineData(1118, 0, 0, 50)]
        [InlineData(1092, 50, 10, 40)]
        [InlineData(1118, 50, 10, 15)]
        public async Task Les_degats_sur_pv_erodes_ignorent_les_caracteristiques_du_lanceur(
            int effet, int resistance, int reduction, int degatsAttendus)
        {
            foreach (int force in new[] { 0, 2000 })
            {
                var (fight, lanceur, cible) = Combat();
                lanceur.Erosionar(100, 100);
                cible.Erosionar(200, 100);
                lanceur.Strength = force;
                lanceur.Power = force / 4;
                lanceur.FlatDamage = force / 10;
                lanceur.NeutralDamage = force / 20;
                cible.NeutralResPct = resistance;
                if (reduction > 0)
                {
                    cible.Buffs.Poner(new Buff
                    {
                        EffectId = 105, Cuanto = reduction, CaducaEnRonda = -1,
                    }, fight.SiguienteEmbrujo);
                }

                int vieAvant = cible.CurrentHP;
                await Coup(fight, lanceur, cible, 50, effet);
                Assert.Equal(degatsAttendus, vieAvant - cible.CurrentHP);
            }
        }

        [Fact]
        public async Task Le_vol_de_vie_fixe_rend_la_moitie()
        {
            var (fight, monstre, joueur) = Combat();
            monstre.CurrentHP = 500;
            await Coup(fight, monstre, joueur, 100, EffectSupport.FixedLifeSteal);
            Assert.Equal((900, 550), (joueur.CurrentHP, monstre.CurrentHP));
        }

        [Fact]
        public async Task Le_671_ignore_les_resistances()
        {
            var (fight, monstre, joueur) = Combat();
            joueur.NeutralResPct = 50;
            await Coup(fight, monstre, joueur, 5, EffectSupport.CasterLifeNotReduced);   // 5 % de 1 000
            Assert.Equal(950, joueur.CurrentHP);
        }

        [Theory]
        [InlineData(1000, 0)]
        [InlineData(750, 250)]
        [InlineData(500, 1000)]
        [InlineData(250, 250)]
        public void La_punition_suit_sa_courbe(int vie, int base_)
        {
            var lanceur = Combattant(-1, 1, 300);
            lanceur.CurrentHP = vie;
            Assert.Equal(base_, EffectEngine.VidaDeLaQueSale(EffectSupport.CasterMidLife, lanceur));
        }

        [Fact]
        public void Le_meilleur_element_se_resout_aussi_pour_un_coup_enchaine()
        {
            var (fight, monstre, joueur) = Combat();
            int meilleur = EffectEngine.MejorElementoDe(monstre, fight.RoundNumber);
            int pire = EffectEngine.PeorElementoDe(monstre, fight.RoundNumber);
            Assert.Equal(meilleur, EffectEngine.ElementoResuelto(EffectSupport.BestElementSteal, -1, monstre, 1));
            Assert.Equal(pire, EffectEngine.ElementoResuelto(EffectSupport.WorstElementSteal, -1, monstre, 1));
            Assert.Equal(3, EffectEngine.ElementoResuelto(98, 3, monstre, 1));
            Assert.True(joueur.IsAlive);
        }

        // ─── 9, 79, 1164 : le coup change avant de tomber ────────────────────────

        [Fact]
        public async Task Une_esquive_a_cent_pour_cent_annule_le_coup_et_recule()
        {
            var (fight, monstre, joueur) = Combat();
            await Poser(fight, monstre, monstre, Ligne(EffectSupport.DodgeHit, 100, 1, duree: 1, masque: "C", declencheurs: "D"));
            await Coup(fight, joueur, monstre, 100);
            Assert.Equal(1000, monstre.CurrentHP);
            Assert.Equal(2, MapGeometry.Distance(joueur.CellId, monstre.CellId));
        }

        [Fact]
        public async Task Une_esquive_ne_vaut_pas_a_distance()
        {
            var (fight, monstre, joueur) = Combat(ecart: 4);
            await Poser(fight, monstre, monstre, Ligne(EffectSupport.DodgeHit, 100, 1, duree: 1, masque: "C", declencheurs: "D"));
            await Coup(fight, joueur, monstre, 100);
            Assert.Equal(900, monstre.CurrentHP);
        }

        [Theory]
        [InlineData(100, 700)]   // toujours soigné x2
        [InlineData(0, 300)]     // toujours dégâts x2
        public async Task La_chance_soigne_ou_double(int chances, int reste)
        {
            var (fight, monstre, joueur) = Combat();
            monstre.CurrentHP = 500;
            await Poser(fight, monstre, monstre,
                        Ligne(EffectSupport.HealOrMultiply, 2, 2, chances, duree: 1, masque: "C", declencheurs: "D"));
            await Coup(fight, joueur, monstre, 100);
            Assert.Equal(reste, monstre.CurrentHP);
        }

        [Fact]
        public async Task La_conversion_remplace_la_perte_de_vie_par_un_soin()
        {
            var (fight, monstre, joueur) = Combat();
            monstre.CurrentHP = 100;   // un coup de 100 serait mortel
            await Poser(fight, monstre, monstre, Ligne(EffectSupport.DamageIntoHeal, valeur: 70, duree: 1, masque: "C"));
            await Coup(fight, joueur, monstre, 100);
            Assert.Equal(170, monstre.CurrentHP);
        }

        [Fact]
        public async Task Chance_tournante_soigne_ce_tour_et_double_le_suivant()
        {
            var (fight, monstre, joueur) = Combat();
            monstre.CurrentHP = 500;
            // 8177 : « convertit les dommages subis en soins » un tour, « dommages subis x200 % » au délai 1.
            await FightHandler.AplicarEfectosAsync(null, fight, monstre, 8177, 1, monstre, EffectEngine.AlLanzar,
                                                   monstre.CellId);
            await Coup(fight, joueur, monstre, 100);
            Assert.Equal(600, monstre.CurrentHP);

            var conversion = monstre.Buffs.Puestos.Single(b => b.EffectId == EffectSupport.DamageIntoHeal);
            typeof(FightInstance).GetProperty(nameof(FightInstance.RoundNumber))!.SetValue(fight, conversion.CaducaEnRonda);
            monstre.Buffs.Barrer(fight.RoundNumber);
            await Coup(fight, joueur, monstre, 100);
            Assert.Equal(400, monstre.CurrentHP);
        }

        // ─── soins, vie prêtée, châtiment ────────────────────────────────────────

        [Theory]
        [InlineData(EffectSupport.HealWithoutElement)]
        [InlineData(EffectSupport.HealWithoutBoost)]
        public void Les_soins_sans_element_soignent(int effet)
        {
            var (fight, monstre, _) = Combat();
            monstre.CurrentHP = 400;
            monstre.Power = 500;
            var fait = Assert.Single(EffectEngine.ResolveEffects(fight, monstre, SortSuivi, 1, monstre,
                EffectEngine.AlLanzar, fight.RoundNumber, new[] { Ligne(effet, 150, masque: "C") }, aimedCell: monstre.CellId));
            Assert.Equal((150, 550), (fait.Cura, monstre.CurrentHP));
        }

        [Fact]
        public void Le_2973_soigne_une_part_de_ce_que_le_lancer_a_pris()
        {
            var (fight, monstre, _) = Combat();
            monstre.CurrentHP = 400;
            fight.DanoDeLaTirada = (monstre.Id, SortSuivi, 300);
            var fait = Assert.Single(EffectEngine.ResolveEffects(fight, monstre, SortSuivi, 1, monstre,
                EffectEngine.AlLanzar, fight.RoundNumber,
                new[] { Ligne(EffectSupport.CasterSplashHeal, 50, masque: "C") }, aimedCell: monstre.CellId));
            Assert.Equal(150, fait.Cura);
        }

        [Theory]
        [InlineData(EffectSupport.LifeMalus, 200, 800)]
        [InlineData(1048, 50, 500)]
        public async Task La_vie_pretee_revient_au_desenvoutement(int effet, int de, int reste)
        {
            var (fight, monstre, joueur) = Combat();
            await Poser(fight, monstre, joueur, Ligne(effet, de, duree: 1));
            Assert.Equal(reste, joueur.CurrentHP);

            await Poser(fight, monstre, joueur, Ligne(132));

            Assert.Equal(1000, joueur.CurrentHP);
            Assert.Empty(joueur.Buffs.Puestos);
        }

        [Fact]
        public void Le_chatiment_convertit_les_degats_dans_la_limite_du_tour()
        {
            var (fight, monstre, _) = Combat();
            var ligne = Ligne(EffectSupport.Punishment, 118, 60, 5, duree: 5, masque: "C", declencheurs: "D");
            void Frappe(int degats)
            {
                fight.DanoDelDisparo = degats;
                EffectEngine.ResolveEffects(fight, monstre, SortSuivi, 1, monstre, "D", fight.RoundNumber,
                                            new[] { ligne }, aimedCell: monstre.CellId);
            }
            Frappe(50);
            Frappe(50);
            Assert.Equal(60, monstre.Buffs.De(10, fight.RoundNumber));   // 50, puis 10 : le plafond du tour
        }

        // ─── les modificateurs de sort, le temps du tour, les PA et PM perdus ────

        [Fact]
        public async Task Le_283_ajoute_des_degats_plats_au_seul_sort_nomme()
        {
            var (fight, monstre, joueur) = Combat();
            await Poser(fight, monstre, monstre, Ligne(EffectSupport.SpellDamage, SortSuivi, valeur: 40, duree: 2, masque: "C"));
            await Coup(fight, monstre, joueur, 100);
            Assert.Equal(860, joueur.CurrentHP);
            await Coup(fight, monstre, joueur, 100, sort: SortSuivi + 1);
            Assert.Equal(760, joueur.CurrentHP);
        }

        [Fact]
        public async Task Les_modificateurs_de_sort_se_lisent_au_lancer()
        {
            var (fight, _, joueur) = Combat();
            await Poser(fight, joueur, joueur,
                Ligne(EffectSupport.SpellApCostPlus, SortBonifie, valeur: 2, duree: 2, masque: "C"),
                Ligne(EffectSupport.SpellMaxRangeSet, SortBonifie, valeur: 0, duree: 2, masque: "C"),
                Ligne(EffectSupport.FreeCellOn, SortBonifie, valeur: 1, duree: 2, masque: "C"),
                Ligne(EffectSupport.OccupiedCellOff, SortBonifie, valeur: 1, duree: 2, masque: "C"));

            var lu = new FightHandler.ModificadoresDelHechizo(joueur, SortBonifie, fight.RoundNumber);
            Assert.Equal(5, lu.Coste(3));
            Assert.Equal(0, lu.Maximo(8));
            Assert.Equal(2, lu.Minimo(2));
            Assert.True(lu.CasillaLibre(false));
            Assert.False(lu.CasillaOcupada(true));
            Assert.Equal(3, new FightHandler.ModificadoresDelHechizo(joueur, SortSuivi, fight.RoundNumber).Coste(3));
        }

        [Fact]
        public async Task La_duree_du_tour_suit_2883_et_le_prochain_tour_3407_et_3408()
        {
            var (fight, monstre, _) = Combat();
            await Poser(fight, monstre, monstre, Ligne(EffectSupport.TurnTime, 30, duree: -1, masque: "C"));
            Assert.Equal(300, FightHandler.DuracionDelTurno(monstre, fight.RoundNumber, 150).Decimas);

            await Poser(fight, monstre, monstre,
                Ligne(EffectSupport.NextTurnTime, valeur: 60, duree: -1, masque: "C"),
                Ligne(EffectSupport.NextTurnTimePlus, valeur: 10, duree: -1, masque: "C"));
            var (dixiemes, usees) = FightHandler.DuracionDelTurno(monstre, fight.RoundNumber, 150);
            Assert.Equal((700, 2), (dixiemes, usees.Count));
            Assert.Equal(300, FightHandler.DuracionDelTurno(monstre, fight.RoundNumber, 150).Decimas);
        }

        [Theory]
        [InlineData(EffectSupport.MpLost, 23)]
        public async Task Le_127_retire_des_points(int effet, int caracteristique)
        {
            var (fight, monstre, joueur) = Combat();
            monstre.Level = 200;
            EffectEngine.DadoDeRetirada = () => 0;   // aucun point esquivé
            try { await Poser(fight, monstre, joueur, Ligne(effet, 2, duree: 1)); }
            finally { EffectEngine.DadoDeRetiradaPorDefecto(); }
            Assert.Equal(-2, joueur.Buffs.Puestos.Where(b => b.Caracteristica == caracteristique).Sum(b => b.Cuanto));
        }

        [Fact]
        public void Le_180_d_un_monstre_est_son_double()
        {
            var (fight, monstre, _) = Combat();
            monstre.MonsterId = 3748;
            var fait = EffectEngine.ResolveEffects(fight, monstre, 4777, 1, null, EffectEngine.AlLanzar, fight.RoundNumber,
                SpellEffects.De(4777, 1), aimedCell: CaseA(300, 2));
            var doublure = fait.Single(o => o.Invoca != 0);
            Assert.True(doublure.EsDoble);
            Assert.Equal(3748, doublure.Invoca);
        }

        [Fact]
        public void Le_2796_tue_et_remplace_comme_le_405()
        {
            var (fight, _, joueur) = Combat();
            var allie = Combattant(11, 0, CaseA(joueur.CellId, 2));
            fight.AddPlayer(allie);
            var fait = Assert.Single(EffectEngine.ResolveEffects(fight, joueur, SortSuivi, 1, allie, EffectEngine.AlLanzar,
                fight.RoundNumber, new[] { Ligne(EffectSupport.KillAndSummonSlave, 5901, 1) }, aimedCell: allie.CellId));
            Assert.True(fait.Fulmina);
            Assert.Equal(5901, fait.Invoca);
        }

        [Theory]
        [InlineData(EffectEngine.TurnoCancelado)]
        [InlineData(EffectSupport.ComboBonus)]
        [InlineData(EffectSupport.TurnTime)]
        public void Les_lignes_lues_ailleurs_ne_sont_plus_dites_muettes(int effet)
            => Assert.False(FightHandler.NoSabeAplicarse(effet));
    }
}

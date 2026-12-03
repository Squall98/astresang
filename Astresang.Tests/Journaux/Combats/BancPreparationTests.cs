using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    /// <summary>
    /// Étape D1b-233 : le banc des sorts prépare le terrain que le sort demande (la place d'une grosse créature, le
    /// mannequin dans la zone d'un sort lancé sur soi, des cibles blessées ou qui ont bougé, la créature que le sort
    /// vise). Il ne rend rien OK tout seul : il met en place ce qu'un vrai combat aurait. Lu dans la vraie world.db.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class BancPreparationTests
    {
        private static readonly List<int> Sol = Enumerable.Range(0, 560).ToList();

        [Theory]
        [InlineData(31126, 1, 2)]   // Ventritofu
        [InlineData(31149, 1, 3)]   // Craquolosse
        [InlineData(370, 1, 1)]     // Invocation de l'Arakne
        [InlineData(13868, 1, 0)]   // Surtension : n'invoque rien
        public void C1_le_banc_donne_la_place_que_coute_la_creature(int sort, int grade, int attendu)
            => Assert.Equal(attendu, BancRejeu.CapaciteVoulue(sort, grade));

        [Fact]
        public async Task C1_avec_la_place_que_donne_Cortege_le_Ventritofu_part_et_pas_sans()
        {
            var combat = new FightInstance(233001, 1);
            var osa = new Fighter { Id = 10, MaxAP = 12, CurrentAP = 12, CurrentHP = 100, MaxHP = 100 };
            combat.AddPlayer(osa);
            var effets = SpellEffects.De(31126, 1);
            Assert.False((await FightHandler.TryPayCastCostAsync(combat, osa, effets, 4, _ => Task.CompletedTask, 300)).Paid);
            osa.Otras[FightHandler.CaracteristicaDeInvocaciones] = BancRejeu.CapaciteVoulue(31126, 1) - FightHandler.BasePlayerSummonLimit;
            Assert.True((await FightHandler.TryPayCastCostAsync(combat, osa, effets, 4, _ => Task.CompletedTask, 300)).Paid);
        }

        [Theory]
        [InlineData(369, 1)]     // Foudroiement de Grunob, anneau sans centre
        [InlineData(24013, 1)]   // Dard Moklès, carré
        [InlineData(368, 1)]     // Libération, croix
        [InlineData(23743, 1)]   // Dégagement
        [InlineData(13676, 1)]   // Glacier
        public void C4_sur_soi_le_mannequin_est_dans_la_zone(int sort, int grade)
        {
            const int centre = 300;
            var effets = SpellEffects.De(sort, grade);
            int? c = BancRejeu.CaseAutourDuLanceur(effets, centre, Sol);
            Assert.NotNull(c);
            Assert.NotEqual(centre, c);
            Assert.Contains(effets, e => EffectEngine.CasillasDelEfecto(e, centre, centre).Contains(c!.Value));
        }

        [Theory]
        [InlineData(13836, 1, true)]   // Secourisme (3002, soin du meilleur élément)
        [InlineData(369, 1, false)]    // Foudroiement de Grunob : ne soigne pas
        public void C8_le_banc_sait_quand_un_grade_soigne(int sort, int grade, bool attendu)
            => Assert.Equal(attendu, BancRejeu.Soigne(sort, grade));

        [Fact]
        public void C8_le_mannequin_a_des_PM_a_retirer()
            => Assert.True(new ReglagesBalayage().PmMannequin > 0);

        [Theory]
        [InlineData(13243, 1, true)]   // Rembobinage (par 18944)
        [InlineData(13262, 1, true)]   // Raulebaque
        [InlineData(369, 1, false)]
        public void C7_le_banc_sait_quand_il_faut_avoir_bouge(int sort, int grade, bool attendu)
            => Assert.Equal(attendu, BancRejeu.RameneEnArriere(sort, grade));

        [Fact]
        public void C7_chacun_vient_d_une_case_libre_a_deux_pas()
        {
            var a = new Fighter { Id = 1, CellId = 300 };
            var b = new Fighter { Id = -1, CellId = 330 };
            BancRejeu.DonnerUnPasse(new[] { a, b }, Sol);
            foreach (var (f, ici) in new[] { (a, 300), (b, 330) })
            {
                Assert.Equal(ici, f.CellId);
                Assert.Equal(2, MapGeometry.Distance(f.CasillaAnterior, ici));
                Assert.Equal(f.CasillaAnterior, f.CasillaAlEmpezarTurno);
            }
            Assert.NotEqual(a.CasillaAnterior, b.CasillaAnterior);
        }

        [Fact]
        public void C7_Raulebaque_ramene_une_cible_qui_a_un_passe()
        {
            var fight = new FightInstance(233002, 1);
            var xelor = new Fighter { Id = 10, MaxHP = 100, CurrentHP = 100, Level = 200, CellId = 300 };
            var cible = new Fighter { Id = -1, IsMonster = true, MaxHP = 100, CurrentHP = 100, Level = 200, CellId = 330 };
            fight.AddPlayer(xelor);
            fight.AddOpponent(cible);
            BancRejeu.DonnerUnPasse(new[] { cible }, Sol);
            int avant = cible.CasillaAnterior;
            EffectEngine.Resolver(fight, xelor, 13262, 1, xelor, EffectEngine.AlLanzar, 1, celdaApuntada: 300);
            Assert.Equal(avant, cible.CellId);
        }

        private static readonly int[] Elementaires = { 290, 291, 292, 293 };

        [Theory]
        [InlineData(13696, 1)]   // Polarité
        [InlineData(13695, 1)]   // Propagation
        [InlineData(13672, 1)]   // Drain Élémentaire
        public void C4_un_sort_a_etat_elementaire_demande_un_etat_sur_la_cible(int sort, int grade)
            => Assert.InRange(BancRejeu.TerrainDuSort(sort, grade, Elementaires).EtatSurLaCible, 290, 293);

        [Fact]
        public void C4_runes_portails_envoutements_et_allie_d_abord_sont_vus()
        {
            Assert.True(BancRejeu.TerrainDuSort(13670, 1, Elementaires).Rune);          // Runification (2794 → 13691/2)
            Assert.True(BancRejeu.TerrainDuSort(14607, 1, Elementaires).Portail);       // Interruption
            Assert.True(BancRejeu.TerrainDuSort(14622, 1, Elementaires).Envoutement);   // Conjuration
            Assert.True(BancRejeu.TerrainDuSort(13682, 1, Elementaires).VersLAllie);    // Bouclier Élémentaire
            Assert.False(BancRejeu.TerrainDuSort(13696, 1, Elementaires).VersLAllie);   // Polarité vise l'ennemi
            Assert.Equal(new BancRejeu.Terrain(0, false, false, false, false), BancRejeu.TerrainDuSort(369, 1, Elementaires));
        }

        [Fact]
        public void C4_la_rune_du_banc_est_une_rune_du_lanceur_sous_la_case()
        {
            var combat = new FightInstance(233003, 1);
            var hupper = new Fighter { Id = 10, CellId = 300 };
            combat.AddPlayer(hupper);
            var rune = BancRejeu.PoserUneRune(combat, hupper, 330, new ReglagesBalayage().SortDeLaRune);
            Assert.NotNull(rune);
            Assert.Equal(2022, rune!.Tipo);
            Assert.Equal(hupper.Id, rune.Dueno);
            Assert.Equal(new[] { 330 }, rune.Casillas);
            Assert.Contains(rune, combat.Glifos);
        }

        [Fact]
        public void C5_l_eliotrope_du_banc_porte_le_sort_initial_de_sa_variante_de_portail()
        {
            var f = new Fighter { Id = 1, Level = 200 };
            BancRejeu.PorterLaClasse(f, new CasDeSort { Sort = 14609, Grade = 1, Niveau = 200 });   // Exil
            Assert.Contains(24955, f.Buffs.Actitudes);   // Portail dans sa paire : état 3737 à la cascade
        }

        private static bool Existe(int modele) => Summons.De(modele, 1) != null;

        [Theory]
        [InlineData(13868, 1, 5831, 5837)]   // Surtension : une Tourelle
        [InlineData(13872, 1, 5831, 5837)]   // Court-circuit : « A,F50000 » d'affichage d'abord, puis la Tourelle
        [InlineData(23750, 1, 7139, 7139)]   // Muspel : la Lance
        [InlineData(13564, 1, 5894, 5894)]   // La Folle : l'arbre du Sadida
        [InlineData(13432, 1, 3112, 3112)]   // Détonateur : la bombe du Roublard
        public void Seconde_passe_le_banc_trouve_la_creature_que_le_sort_vise(int sort, int grade, int min, int max)
        {
            var scene = BancRejeu.CreatureVoulue(sort, grade, Existe);
            Assert.NotNull(scene);
            Assert.InRange(scene!.Value.Modele, min, max);
        }

        [Fact]
        public void Seconde_passe_Paradoxe_veut_le_Cadran_ou_le_Complice()
            => Assert.Contains(BancRejeu.CreatureVoulue(13250, 1, Existe)!.Value.Modele, new[] { 3960, 5144 });

        [Fact]
        public void Seconde_passe_rien_de_nomme_rien_a_poser()
            => Assert.Null(BancRejeu.CreatureVoulue(369, 1, Existe));

        [Fact]
        public void Seconde_passe_les_etats_de_la_ligne_et_seulement_son_camp()
        {
            static bool Connu(int m) => m is 3112 or 5894;
            var bombe = new[]
            {
                new SpellEffect { EffectId = 1160, TargetMask = "g,P,F5894", Triggers = "MA" },   // pas immédiat : après
                new SpellEffect { EffectId = 792, TargetMask = "a,P,F3112,E2511,e256" },
            };
            var s = BancRejeu.MiseEnScene(bombe, Connu)!.Value;
            Assert.Equal(3112, s.Modele);
            Assert.Equal(new[] { 2511 }, s.Etats);
            Assert.Null(BancRejeu.MiseEnScene(new[] { new SpellEffect { EffectId = 97, TargetMask = "A,F50000" } }, Connu));
            Assert.Null(BancRejeu.MiseEnScene(new[] { new SpellEffect { EffectId = 98, TargetMask = "A,F3112" } }, Connu));
            Assert.Null(BancRejeu.MiseEnScene(new[] { new SpellEffect { EffectId = 98, TargetMask = "a,f3112" } }, Connu));
        }

        [Fact]
        public void Seconde_passe_le_mannequin_se_pose_colle_a_la_creature()
        {
            int? c = BancRejeu.Voisine(330, Sol, new[] { 300 });
            Assert.NotNull(c);
            Assert.Equal(1, MapGeometry.Distance(c!.Value, 330));
            Assert.NotEqual(300, c);
        }

        [Fact]
        public void Peur_le_mannequin_est_sur_la_ligne_entre_le_lanceur_et_la_case()
        {
            const int lanceur = 300;
            var (x, y) = MapGeometry.CellToPoint(lanceur);
            int visee = MapGeometry.PointToCell(x + 4, y);
            var peur = SpellEffects.De(12908, 1);   // 783 sur « a,A »
            Assert.Equal(MapGeometry.PointToCell(x + 1, y), BancRejeu.SurLaLigne(peur, lanceur, visee, Sol));
        }

        [Fact]
        public void Attirer_jusqu_a_la_case_le_mannequin_est_au_dela()
        {
            const int lanceur = 300;
            var (x, y) = MapGeometry.CellToPoint(lanceur);
            int visee = MapGeometry.PointToCell(x + 3, y);
            var tire = new[] { new SpellEffect { EffectId = 1043, TargetMask = "a,A" } };
            Assert.Equal(MapGeometry.PointToCell(x + 4, y), BancRejeu.SurLaLigne(tire, lanceur, visee, Sol));
            Assert.Null(BancRejeu.SurLaLigne(new[] { new SpellEffect { EffectId = 96 } }, lanceur, visee, Sol));
        }

        // ─── Lot D1b-233k : l'essai préparé, lu dans les lignes du grade et des sorts qu'il fait lancer ───

        private static readonly Dictionary<int, int> Creatures = new ReglagesBalayage().CreaturesParEtat;

        private static BancRejeu.Preparation Prepare(int sort, int grade, params int[] etats)
            => BancRejeu.Preparer(new CasDeSort { Sort = sort, Grade = grade, Etats = etats }, Creatures);

        [Theory]
        [InlineData(12997, 1, 5262)]   // Mise en Garde : « C,E5262 », une armure du Féca
        [InlineData(12853, 1, 5488)]   // Rekop : « a,A,*E5488 », une carte de l'Écaflip
        [InlineData(12845, 1, 5440)]   // Château de Cartes : « a,*E5440 », la ligne du grade avant les cartes tirées plus loin
        public void Essai_prepare_l_etat_que_le_lanceur_doit_porter(int sort, int grade, int etat)
            => Assert.Equal(etat, Prepare(sort, grade).EtatDuLanceur);

        [Fact]
        public void Essai_prepare_l_etat_que_la_cible_doit_porter()
        {
            Assert.Equal(516, Prepare(13749, 1, 515).EtatDuMannequin);   // Flair : sa proie (« A,E516 »)
            var mot = Prepare(13219, 1);                                  // Mot de Solidarité : « a,p,E4157 »
            Assert.Equal(4157, mot.EtatDeLAllie);
            Assert.True(mot.EtatAussiSurLeLanceur);
        }

        [Fact]
        public void Essai_prepare_jamais_un_etat_que_la_chaine_pose_elle_meme()
        {
            var perception = Prepare(12852, 1);   // pose 2415 sur sa cible ; 12899 soigne ceux qui l'ont
            Assert.NotEqual(2415, perception.EtatDeLAllie);
            Assert.NotEqual(2415, perception.EtatDuLanceur);
            Assert.NotEqual(496, Prepare(13749, 1, 515).EtatDuLanceur);   // Flair pose puis retire 496
        }

        [Fact]
        public void Essai_prepare_mi_vie_pour_un_soin_d_un_sort_lance()
            => Assert.True(Prepare(12852, 1).MiVie);   // Perception : le 1109 est dans 12899, lancé par 1160

        [Fact]
        public void Essai_prepare_la_condition_d_abord_le_Pandawa_sobre_porte()
        {
            var pandawa = new Fighter { Id = 1 };
            pandawa.Buffs.PonerEstado(3531);            // Sobre, par la cascade de sa classe
            Assert.True(SpellCriteria.Allows(pandawa, 12787, 1));   // « HS=3|(HS=3531&…) » tient sans l'état 3
        }

        [Fact]
        public void Essai_prepare_le_lanceur_porte_vraiment_pour_un_lancer()
            => Assert.True(Prepare(12811, 1, 3).Porte);   // Brancard : 51 sur une case vide, « HS=3 » seul

        [Fact]
        public void Essai_prepare_l_envoutement_a_raccourcir_sur_le_lanceur()
        {
            Assert.True(Prepare(24038, 1).EnvoutementSurLeLanceur);   // Lait de Bambou : 1075 sur « C »
            Assert.False(Prepare(14622, 1).EnvoutementSurLeLanceur);  // Conjuration raccourcit ceux d'en face
        }

        [Theory]
        [InlineData(13530, 1)]   // Puissance Sylvestre : « a,E256 » → 5901
        [InlineData(13566, 1)]   // Influence Végétale : « a,E256 » → 5900
        public void Essai_prepare_la_creature_visee_par_son_etat(int sort, int grade)
        {
            var scene = BancRejeu.CreatureParEtat(sort, grade, Creatures, Existe);
            Assert.NotNull(scene);
            Assert.Equal(5894, scene!.Value.Modele);
            Assert.Equal(new[] { 256 }, scene.Value.Etats);
            Assert.Null(BancRejeu.CreatureParEtat(369, 1, Creatures, Existe));
        }

        [Fact]
        public void Essai_prepare_une_visee_apres_l_autre()
        {
            var chateau = new CasDeSort { Sort = 12845, Grade = 1, PorteeMin = 0, PorteeMax = 4 };
            Assert.Equal("allie", BancRejeu.GenresPrepares(chateau, false, versLAllie: true).First());
            Assert.Contains("moi", BancRejeu.GenresPrepares(chateau, false));
            var brancard = new CasDeSort { Sort = 12811, Grade = 1, PorteeMin = 1, PorteeMax = 5, CaseLibre = true };
            Assert.Equal(new[] { "vide" }, BancRejeu.GenresPrepares(brancard, false));
            Assert.Equal("creature", BancRejeu.GenresPrepares(brancard, true).First());
        }

        [Fact]
        public void Essai_prepare_la_bombe_dans_la_zone_qui_la_nomme()
        {
            const int lanceur = 300, visee = 330;
            var croisement = SpellEffects.De(13480, 1);   // les lignes des bombes : croix X3/1, sans leur centre
            int? c = BancRejeu.DansLaZone(croisement, lanceur, visee, Sol, new[] { lanceur, visee }, t => t.Contains("F3112"));
            Assert.NotNull(c);
            Assert.NotEqual(visee, c);
            Assert.Contains(croisement, e => e.TargetMask.Contains("F3112") && EffectEngine.CasillasDelEfecto(e, lanceur, visee).Contains(c!.Value));
        }

        [Fact]
        public void Essai_prepare_un_retrait_qui_ne_s_esquive_pas_tout()
            => Assert.True(new ReglagesBalayage().RetraitDuLanceur > 0);

        [Fact]
        public void C4_une_zone_qui_ne_touche_que_le_lanceur_ne_place_personne()
        {
            Assert.Null(BancRejeu.CaseAutourDuLanceur(new[] { new SpellEffect { EffectId = 96 } }, 300, Sol));
        }
    }
}

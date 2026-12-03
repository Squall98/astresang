using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.IA
{
    /// <summary>
    /// Le choix de la cible, sur les exemples du cahier (6.2, décisions S10.13, S10.17, MA.18) :
    /// le plus proche d'abord, l'invocation avant le personnage à distance égale, la provocation
    /// respectée, le dresseur visé seulement par un boss dont l'interrupteur est allumé.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class ChoixDeCibleTests
    {
        private const int Centre = 300;

        private static int CaseA(int distance, int saut = 0)
        {
            foreach (int cell in Enumerable.Range(0, 560))
                if (MapGeometry.Distance(Centre, cell) == distance && saut-- <= 0) return cell;
            return -1;
        }

        private static Fighter Monstre(int pa = 6, int pm = 6, int id = 500)
            => new Fighter { Id = -1, MonsterId = id, TeamId = 1, CellId = Centre, MaxHP = 1000, CurrentHP = 1000, CurrentAP = pa, CurrentMP = pm, Level = 100, IsMonster = true };

        private static Fighter Dresseur(long id, int cell, int vie = 1000)
            => new Fighter { Id = id, TeamId = 0, CellId = cell, MaxHP = 1000, CurrentHP = vie, CurrentAP = 6, CurrentMP = 3, Level = 200 };

        private static Fighter Altere(long id, int cell, int vie = 1000)
            => new Fighter { Id = id, TeamId = 0, CellId = cell, MaxHP = 1000, CurrentHP = vie, CurrentAP = 6, CurrentMP = 3, Level = 200, Invocador = 1 };

        private static MonsterTactics.Board Plateau(params Fighter[] qui) => new MonsterTactics.Board { Fighters = qui };

        /// <summary>Un coup de contact : il faut marcher jusqu'à sa cible.</summary>
        private static MonsterTactics.Spell Coup(int max = 1, double degats = 100)
            => new MonsterTactics.Spell { Id = 1, Grade = 1, Cost = 3, MinRange = 1, MaxRange = max, Damage = degats };

        // ─── Ce qui finit le tour (Bunshin, D1a-25) ───────────

        private static MonsterTactics.Spell FinDeTour(int cout = 2)
            => new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = cout, MinRange = 0, MaxRange = 0, EndsTurn = true, Utility = 30 };

        [Fact]
        public void Ce_qui_finit_le_tour_attend_les_coups()
        {
            var monstre = Monstre(pa: 6);
            var dresseur = Dresseur(1, CaseA(1));
            var action = MonsterTactics.Next(Plateau(monstre, dresseur), monstre, new[] { FinDeTour(), Coup() });
            Assert.Equal(1, action!.Spell.Id);
        }

        [Fact]
        public void Les_coups_lui_laissent_ses_points()
        {
            var monstre = Monstre(pa: 4);
            var dresseur = Dresseur(1, CaseA(1));
            var action = MonsterTactics.Next(Plateau(monstre, dresseur), monstre, new[] { FinDeTour(), Coup() });
            Assert.Equal(2, action!.Spell.Id);
        }

        // ─── Les exemples du cahier ─────────────────────────────────────────────

        /// <summary>« L'Altéré à 3 cases et le dresseur à 3 cases : il frappe l'Altéré. »</summary>
        [Fact]
        public void A_distance_egale_il_frappe_l_altere()
        {
            var monstre = Monstre();
            var dresseur = Dresseur(1, CaseA(3));
            var altere = Altere(2, CaseA(3, saut: 2));

            Assert.Same(altere, MonsterTactics.Next(Plateau(monstre, dresseur, altere), monstre, new[] { Coup() })!.Target);
        }

        /// <summary>Même si le dresseur est blessé et meurt du coup : à distance égale, l'Altéré d'abord.</summary>
        [Fact]
        public void A_distance_egale_l_altere_passe_meme_devant_un_dresseur_mourant()
        {
            var monstre = Monstre();
            var dresseur = Dresseur(1, CaseA(3), vie: 50);
            var altere = Altere(2, CaseA(3, saut: 2));

            Assert.Same(altere, MonsterTactics.Next(Plateau(monstre, dresseur, altere), monstre, new[] { Coup() })!.Target);
        }

        /// <summary>« Le dresseur à 2 cases et l'Altéré à 4 : il frappe le dresseur. »</summary>
        [Fact]
        public void Le_dresseur_plus_proche_se_fait_taper()
        {
            var monstre = Monstre();
            var dresseur = Dresseur(1, CaseA(2));
            var altere = Altere(2, CaseA(4));

            Assert.Same(dresseur, MonsterTactics.Next(Plateau(monstre, dresseur, altere), monstre, new[] { Coup() })!.Target);
        }

        /// <summary>Le plus proche passe devant celui que le coup tuerait, plus loin.</summary>
        [Fact]
        public void Le_plus_proche_passe_devant_le_plus_faible()
        {
            var monstre = Monstre();
            var proche = Dresseur(1, CaseA(1));
            var faible = Dresseur(2, CaseA(3), vie: 10);

            Assert.Same(proche, MonsterTactics.Next(Plateau(monstre, proche, faible), monstre, new[] { Coup(max: 5) })!.Target);
        }

        /// <summary>Le plus proche hors d'atteinte ce tour-ci : il tape celui qu'il atteint.</summary>
        [Fact]
        public void Le_plus_proche_hors_d_atteinte_il_prend_le_suivant()
        {
            var monstre = Monstre(pm: 0);
            var proche = Dresseur(1, CaseA(2));
            var loin = Dresseur(2, CaseA(3));
            var sort = new MonsterTactics.Spell { Id = 1, Grade = 1, Cost = 3, MinRange = 3, MaxRange = 5, Damage = 100 };

            Assert.Same(loin, MonsterTactics.Next(Plateau(monstre, proche, loin), monstre, new[] { sort })!.Target);
        }

        /// <summary>Le plus proche invulnérable : le coup ne vaut rien, il prend le suivant.</summary>
        [Fact]
        public void Un_coup_sans_effet_ne_retient_pas_le_monstre()
        {
            var monstre = Monstre();
            var proche = Dresseur(1, CaseA(1));
            var loin = Dresseur(2, CaseA(3));
            var sort = Coup(max: 5);

            int invulnerable = SpellStates_Invulnerable();
            if (invulnerable != 0)
            {
                proche.Buffs.PonerEstado(invulnerable);
                Assert.Same(loin, MonsterTactics.Next(Plateau(monstre, proche, loin), monstre, new[] { sort })!.Target);
            }
        }

        /// <summary>L'état n° 56 est l'invulnérable des données (Kontatrás) ; 0 s'il manque.</summary>
        private static int SpellStates_Invulnerable()
        {
            var essai = new Fighter();
            essai.Buffs.PonerEstado(56);
            return SpellStates.ShieldsFromBlow(essai, 1) ? 56 : 0;
        }

        // ─── La provocation ─────────────────────────────────────────────────────

        /// <summary>Rogne : l'Altéré marqué attire les coups, même plus loin que le dresseur.</summary>
        [Fact]
        public void Rogne_attire_les_coups()
        {
            var monstre = Monstre();
            var dresseur = Dresseur(1, CaseA(1));
            var altere = Altere(2, CaseA(4));
            altere.Buffs.PonerEstado(MonsterTactics.RogneState);

            var action = MonsterTactics.Next(Plateau(monstre, dresseur, altere), monstre, new[] { Coup(max: 5) });

            Assert.Same(altere, action!.Target);
        }

        /// <summary>Sous Rogne mais trop loin : il marche vers lui en fin de tour, sans s'arrêter au dresseur.</summary>
        [Fact]
        public void Il_se_place_vers_celui_qui_provoque()
        {
            var monstre = Monstre(pm: 3);
            var dresseur = Dresseur(1, CaseA(2));
            var altere = Altere(2, CaseA(12));
            altere.Buffs.PonerEstado(MonsterTactics.RogneState);

            var chemin = MonsterTactics.Reposition(Plateau(monstre, dresseur, altere), monstre, new[] { Coup() });

            var plateau = Plateau(monstre, dresseur, altere);
            int auPlusPres = MonsterTactics.Reachable(plateau, monstre).Keys.Min(c => MapGeometry.Distance(c, altere.CellId));
            Assert.True(auPlusPres < 12);
            Assert.Equal(auPlusPres, MapGeometry.Distance(chemin[^1], altere.CellId));
        }

        // ─── L'interrupteur par boss ────────────────────────────────────────────

        /// <summary>Interrupteur allumé : ce boss-là va au dresseur ; les autres, non.</summary>
        [Fact]
        public void Un_boss_allume_vise_le_dresseur()
        {
            var plateau = (Fighter m, Fighter d, Fighter a) => new MonsterTactics.Board
            {
                Fighters = new[] { m, d, a },
                AimsAtCharacters = f => f.MonsterId == 500,
            };

            var boss = Monstre(id: 500);
            var dresseur = Dresseur(1, CaseA(4));
            var altere = Altere(2, CaseA(1));
            Assert.Same(dresseur, MonsterTactics.Next(plateau(boss, dresseur, altere), boss, new[] { Coup() })!.Target);

            var autre = Monstre(id: 501);
            Assert.Same(altere, MonsterTactics.Next(plateau(autre, dresseur, altere), autre, new[] { Coup() })!.Target);
        }

        /// <summary>Rogne passe devant l'interrupteur : la provocation doit être respectée.</summary>
        [Fact]
        public void La_provocation_passe_devant_l_interrupteur()
        {
            var boss = Monstre(id: 500);
            var dresseur = Dresseur(1, CaseA(1));
            var altere = Altere(2, CaseA(2));
            altere.Buffs.PonerEstado(MonsterTactics.RogneState);
            var plateau = new MonsterTactics.Board { Fighters = new[] { boss, dresseur, altere }, AimsAtCharacters = _ => true };

            Assert.Same(altere, MonsterTactics.Next(plateau, boss, new[] { Coup(max: 5) })!.Target);
        }

        /// <summary>Au départ, aucun boss ; le réglage accepte une liste propre et refuse le reste.</summary>
        [Fact]
        public void L_interrupteur_est_eteint_au_depart()
        {
            ReglagesServeur.Remplacer(null);
            Assert.False(ReglagesIaMonstres.ViseLeDresseur(4051));
            Assert.Contains(MonsterTactics.RogneState, ReglagesIaMonstres.EtatsQuiProvoquent());

            var service = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            var reglage = service.Catalogue.First(r => r.Cle == ReglagesIaMonstres.BossVisentLeDresseur);
            Assert.True(reglage.Normaliser(" 12, 7,7 ", out var propre, out _));
            Assert.Equal("7,12", propre);
            Assert.False(reglage.Normaliser("le boss", out _, out _));
        }

        // ─── Le tacle prévu ─────────────────────────────────────────────────────

        /// <summary>Au contact d'un ennemi qui garde la moitié de ses PM : il ne compte plus que sur eux.</summary>
        [Fact]
        public void Il_prevoit_ce_que_le_tacle_lui_coute()
        {
            var monstre = Monstre(pm: 4);
            var plateau = new MonsterTactics.Board
            {
                Fighters = new[] { monstre, Dresseur(1, CaseA(1)) },
                Tackle = (f, cell) => cell == Centre ? new Placaje.Perdida(0, 2) : default,
            };

            var cases = MonsterTactics.Reachable(plateau, monstre);

            Assert.All(cases.Values, chemin => Assert.True(chemin.Count - 1 <= 2));
        }

        /// <summary>Un chemin s'arrête à la première case qui le taclerait, comme le fait le combat.</summary>
        [Fact]
        public void Son_chemin_s_arrete_a_la_premiere_case_qui_tacle()
        {
            var monstre = Monstre(pm: 6);
            var piege = MapGeometry.GetNeighbors(Centre).First();
            var plateau = new MonsterTactics.Board
            {
                Fighters = new[] { monstre, Dresseur(1, CaseA(12)) },
                Tackle = (f, cell) => cell == piege ? new Placaje.Perdida(0, 1) : default,
            };

            var cases = MonsterTactics.Reachable(plateau, monstre);

            Assert.True(cases.ContainsKey(piege));
            Assert.All(cases.Values, chemin =>
            {
                int ou = chemin.IndexOf(piege);
                Assert.True(ou < 0 || ou == chemin.Count - 1);
            });
        }

        /// <summary>Sorti du contact, il n'aurait plus de quoi payer le sort : il ne l'y compte pas.</summary>
        [Fact]
        public void Il_ne_compte_pas_les_pa_que_le_tacle_lui_prendra()
        {
            var monstre = Monstre(pa: 3, pm: 4);
            var loin = Dresseur(1, CaseA(3));
            var plateau = new MonsterTactics.Board
            {
                Fighters = new[] { monstre, loin },
                Tackle = (f, cell) => cell == Centre ? new Placaje.Perdida(1, 1) : default,
            };

            Assert.Null(MonsterTactics.Next(plateau, monstre, new[] { Coup() }));
        }

        // ─── Les sorts qui ne font qu'armer ─────────────────────────────────────

        /// <summary>Un sort dont toutes les lignes attendent un déclencheur part avant les coups.</summary>
        [Fact]
        public void Un_sort_arme_part_avant_les_coups()
        {
            var monstre = Monstre();
            var joueur = Dresseur(1, CaseA(1));
            var arme = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 0, MaxRange = 0, Utility = 35, Armed = true };

            var action = MonsterTactics.Next(Plateau(monstre, joueur), monstre, new[] { Coup(degats: 900), arme });

            Assert.Equal(2, action!.Spell.Id);
            Assert.Same(monstre, action.Target);

            // Sa recharge passée : c'est au coup.
            monstre.Recarga[2] = 2;
            Assert.Equal(1, MonsterTactics.Next(Plateau(monstre, joueur), monstre, new[] { Coup(degats: 900), arme })!.Spell.Id);
        }

        /// <summary>Lancé à ses pieds pour des ennemis : seulement si l'un d'eux est dans la zone.</summary>
        [Fact]
        public void Un_sort_arme_a_ses_pieds_attend_un_ennemi_dans_la_zone()
        {
            var monstre = Monstre(pm: 0);
            var arme = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 0, MaxRange = 0, Utility = 35, Armed = true, UtilityOnEnemies = true, UtilityZone = 2 };

            Assert.Null(MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(5))), monstre, new[] { arme }));
            Assert.Equal(2, MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(2))), monstre, new[] { arme })!.Spell.Id);
        }

        /// <summary>
        /// « +1000 vitalité » : le maximum monte quand le bonus se pose, puisque sa chute le fait redescendre.
        /// Sans ça, chaque bonus tombé retirait 1000 PV pour de bon, jusqu'à 1 (monstres à 1 PV de D1a-35).
        /// Depuis D1a-59, comme l'officiel, la vie du moment monte aussi (et redescend à la chute).
        /// </summary>
        [Fact]
        public void Un_bonus_de_vie_fixe_monte_le_maximum_quand_il_se_pose()
        {
            var combat = new FightInstance(1, 1);
            var monstre = Monstre();
            var joueur = Dresseur(1, CaseA(1));
            combat.AddPlayer(joueur);
            combat.AddOpponent(monstre);

            var effets = EffectEngine.Resolver(combat, monstre, 542, 1, monstre, EffectEngine.AlLanzar, 1, celdaApuntada: monstre.CellId);

            Assert.Contains(effets, e => e.Efecto.EffectId == Astresang.World.Combat.EffectSupport.VitalityFlatBonus);
            Assert.Equal(2000, monstre.MaxHP);
            Assert.Equal(2000, monstre.CurrentHP);
        }

        // ─── Les monstres qui jouaient mal (D1a-29b) ────────────────────────────

        /// <summary>Un retrait à ses pieds vaut pour ceux que sa zone touche : il ne partait jamais.</summary>
        [Fact]
        public void Un_retrait_a_ses_pieds_part_si_un_ennemi_est_dans_la_zone()
        {
            var monstre = Monstre();
            var sort = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MaxRange = 0, Removal = 4, UtilityZone = 3 };

            var action = MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(2))), monstre, new[] { sort });
            Assert.NotNull(action);
            Assert.Same(monstre, action!.Target);

            // Loin de lui : à quoi bon. Il ne le lance pas à ses pieds d'où il est, et il ne peut pas aller assez près.
            monstre = Monstre(pm: 0);
            Assert.Null(MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(9))), monstre, new[] { sort }));
        }

        /// <summary>Un saut demande une case libre : il vise à côté de sa cible, jamais sur elle.</summary>
        [Fact]
        public void Un_saut_vise_a_cote_de_sa_cible()
        {
            var monstre = Monstre(pm: 0);
            var dresseur = Dresseur(1, CaseA(4));
            var saut = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 5, Utility = 30, UtilityOnEnemies = true, NeedsFreeCell = true };

            var action = MonsterTactics.Next(Plateau(monstre, dresseur), monstre, new[] { saut });

            Assert.NotNull(action);
            Assert.NotEqual(dresseur.CellId, action!.TargetCell);
            Assert.Equal(1, MapGeometry.Distance(action.TargetCell, dresseur.CellId));
        }

        /// <summary>Déjà au contact, le saut ne l'amène nulle part.</summary>
        [Fact]
        public void Pas_de_saut_vers_celui_qu_il_touche_deja()
        {
            var monstre = Monstre(pm: 0);
            var saut = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 5, Utility = 30, UtilityOnEnemies = true, NeedsFreeCell = true };

            Assert.Null(MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(1))), monstre, new[] { saut }));
        }

        /// <summary>Un coup qui donne aussi un bonus ne se lance pas sur un allié : le coup n'y ferait rien.</summary>
        [Fact]
        public void Un_coup_qui_donne_un_bonus_ne_vise_pas_un_allie()
        {
            var monstre = Monstre(pm: 0);
            var allie = new Fighter { Id = -2, TeamId = 1, CellId = CaseA(1), MaxHP = 100, CurrentHP = 100, IsMonster = true };
            var sort = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 1, Damage = 50, Buff = 50 };

            Assert.Null(MonsterTactics.Next(Plateau(monstre, allie, Dresseur(1, CaseA(6))), monstre, new[] { sort }));
        }

        /// <summary>Il se place selon un sort qu'il pourra lancer, pas selon celui qui attend.</summary>
        [Fact]
        public void Il_se_place_selon_les_sorts_disponibles()
        {
            var monstre = Monstre(pa: 0, pm: 3);
            var loin = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 20, Damage = 500 };
            var pres = new MonsterTactics.Spell { Id = 3, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 1, Damage = 50 };
            var dresseur = Dresseur(1, CaseA(6));

            // Le grand sort prêt : il reste à sa portée, il ne s'approche pas.
            monstre.MaxAP = 6;
            var reste = MonsterTactics.Reposition(Plateau(monstre, dresseur), monstre, new[] { loin, pres });
            Assert.True(MapGeometry.Distance(reste[reste.Count - 1], dresseur.CellId) >= 6);

            // Le grand sort en recharge pour longtemps : il va au contact pour l'autre.
            monstre.Recarga[loin.Id] = 5;
            var va = MonsterTactics.Reposition(Plateau(monstre, dresseur), monstre, new[] { loin, pres });
            Assert.Equal(3, MapGeometry.Distance(va[va.Count - 1], dresseur.CellId));
        }

        /// <summary>Sa mécanique passe avant les coups quand ses points couvrent les deux, sinon le coup d'abord.</summary>
        [Fact]
        public void La_mecanique_passe_avant_les_coups_si_les_points_suffisent()
        {
            var mecanique = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 5, Utility = 30, UtilityOnEnemies = true };
            var coup = new MonsterTactics.Spell { Id = 3, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 5, Damage = 500 };

            var monstre = Monstre(pa: 6);
            var action = MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(2))), monstre, new[] { coup, mecanique });
            Assert.Equal(mecanique.Id, action!.Spell.Id);

            monstre = Monstre(pa: 4);
            action = MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(2))), monstre, new[] { coup, mecanique });
            Assert.Equal(coup.Id, action!.Spell.Id);
        }

        /// <summary>Une invocation autour de ses pieds, portée zéro : elle part.</summary>
        [Fact]
        public void Une_invocation_a_ses_pieds_part()
        {
            var monstre = Monstre();
            var sort = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 2, MaxRange = 0, Summons = true };

            Assert.NotNull(MonsterTactics.Next(Plateau(monstre, Dresseur(1, CaseA(6))), monstre, new[] { sort }));
        }

        /// <summary>Attiré ou poussé, il prend quand même la suite du sort ; ce qui se pose reste sur la case visée.</summary>
        [Fact]
        public void La_suite_du_sort_suit_sa_cible_deplacee()
        {
            var cible = Dresseur(1, CaseA(3));
            var coup = new[] { new SpellEffect { EffectId = 100 } };
            var invocation = new[] { new SpellEffect { EffectId = 181 } };

            Assert.Equal(cible.CellId, Astresang.Server.Handlers.FightHandler.CasillaDeLaTanda(true, cible, CaseA(5), coup));
            Assert.Equal(CaseA(5), Astresang.Server.Handlers.FightHandler.CasillaDeLaTanda(true, cible, CaseA(5), invocation));
            Assert.Equal(CaseA(5), Astresang.Server.Handlers.FightHandler.CasillaDeLaTanda(false, cible, CaseA(5), coup));
        }

        /// <summary>Un sort qui frappe et invoque se lance sur l'ennemi, pas à côté de lui-même.</summary>
        [Fact]
        public void Un_sort_qui_frappe_et_invoque_vise_l_ennemi()
        {
            var monstre = Monstre(pm: 0);
            var dresseur = Dresseur(1, CaseA(5));
            var sort = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 4, MaxRange = 12, Damage = 30, Summons = true };

            var action = MonsterTactics.Next(Plateau(monstre, dresseur), monstre, new[] { sort });

            Assert.Same(dresseur, action!.Target);
            Assert.Equal(dresseur.CellId, action.TargetCell);
        }

        /// <summary>Un sort pour les siens, à portée d'au moins 1 : sur un allié, jamais à ses pieds.</summary>
        [Fact]
        public void Un_sort_pour_les_siens_va_sur_un_allie()
        {
            var monstre = Monstre();
            var allie = new Fighter { Id = -2, TeamId = 1, CellId = CaseA(2), MaxHP = 100, CurrentHP = 100, IsMonster = true };
            var sort = new MonsterTactics.Spell { Id = 2, Grade = 1, Cost = 3, MinRange = 1, MaxRange = 4, Utility = 35, Armed = true };

            var action = MonsterTactics.Next(Plateau(monstre, allie, Dresseur(1, CaseA(5))), monstre, new[] { sort });

            Assert.Same(allie, action!.Target);
        }
    }
}

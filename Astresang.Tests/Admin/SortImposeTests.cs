using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Staff;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Le sort imposé du staff (étape D1a-84, <c>.fairelancer</c>) : refusé réglage coupé, hors staff et pour un sort
    /// hors de la liste du monstre ; sinon le sort part au tour du monstre par le même lancer que l'IA, et son effet
    /// s'applique. Koulosse (670) a les sorts 604 à 607 ; son 607 (« mange » son invocation) porte, sur les ennemis
    /// (masques L,M), le sous-sort 25972 qui invalide le défi 1014 (effet 2877) : l'IA le lance sur son invocation,
    /// jamais sur un ennemi, d'où le défi jamais cassé au bot (D1a-82). Lancé sur le joueur, la mécanique part.
    /// Les données sont celles de la base du monde (sorts et grades du vrai monstre).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SortImposeTests : IDisposable
    {
        private const long CompteStaff = 601, CompteJoueur = 602;
        private const long PersoStaff = 9101, PersoJoueur = 9102;
        private const int Koulosse = 670, SortDuDefi = 607, SousSortDuDefi = 25972, DefiInvalide = 1014;

        private readonly ServiceReglages _reglages;

        public SortImposeTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            ModeEssai.Vider();
            SortImpose.Vider();
            ModeEssai.StaffEssai = c => c == CompteStaff;
        }

        public void Dispose()
        {
            SortImpose.Vider();
            ModeEssai.Vider();
            ModeEssai.StaffEssai = null;
            ReglagesServeur.Remplacer(null);
        }

        private void Ouvrir(bool oui = true)
            => Assert.True(_reglages.Changer(ReglagesModeEssai.Ouvert, oui ? "true" : "false", "test").Ok);

        private static Fighter Joueur(long id, int cell = 300) => new()
        {
            Id = id, Name = "P" + id, TeamId = 0, CellId = cell, MaxHP = 100000, CurrentHP = 100000, Level = 200,
            MaxAP = 6, CurrentAP = 6, MaxMP = 6, CurrentMP = 6, IsMonster = false,
        };

        /// <summary>Koulosse comme le combat le construit : ses sorts et leurs grades viennent de la base.</summary>
        private static Fighter LeKoulosse(long id = -1, int cell = 301)
        {
            var stats = DatabaseManager.GetMonsterGradeStats(Koulosse, 0);
            Assert.NotNull(stats);
            var f = new Fighter
            {
                Id = id, Name = "Koulosse", TeamId = 1, CellId = cell, IsMonster = true, MonsterId = Koulosse,
                Level = stats!.Level, MaxHP = stats.LifePoints, MaxAP = stats.ActionPoints, MaxMP = stats.MovementPoints,
                SpellIds = stats.SpellIds, SpellGrades = stats.SpellGrades,
            };
            f.CurrentHP = f.MaxHP;
            f.CurrentAP = f.MaxAP;
            f.CurrentMP = f.MaxMP;
            return f;
        }

        private static (FightInstance Combat, Fighter Boss, Fighter Moi) UnCombat()
        {
            var combat = new FightInstance(84, 1);
            var boss = LeKoulosse();
            var moi = Joueur(PersoStaff);
            combat.AddOpponent(boss);
            combat.AddPlayer(moi);
            return (combat, boss, moi);
        }

        private static (List<string> Dits, ContexteCommande C) Contexte(long compte, long perso, string args)
        {
            var dits = new List<string>();
            return (dits, new ContexteCommande(null!, ".fairelancer", args, compte, perso, "fr", t => { dits.Add(t); return Task.CompletedTask; }));
        }

        private static Task Commande(ContexteCommande c, FightInstance? combat) => ModuleSortImpose.LancerAsync(c, _ => combat);

        /// <summary>Le début du tour du monstre (MonsterTurnAsync) : le sort imposé part, s'il y en a un.</summary>
        private static Task<bool> SonTour(FightInstance combat, Fighter monstre)
            => FightHandler.SortImposeAsync(null!, combat, monstre, FightHandler.TacticsOf(monstre, combat.RoundNumber), null);

        // ─── Les garde-fous ─────────────────────────────────────────────────

        [Fact]
        public async Task Reglage_coupe_la_commande_est_refusee_meme_au_staff_et_rien_ne_part()
        {
            var (combat, boss, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, PersoStaff, $"{Koulosse} {SortDuDefi}");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.RefusCoupe), Assert.Single(dits));
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));
            Assert.True(await SonTour(combat, boss));
            Assert.Empty(combat.ChallengesInvalidated);
            Assert.Equal(boss.MaxAP, boss.CurrentAP);
        }

        [Fact]
        public async Task Hors_staff_la_commande_est_refusee()
        {
            Ouvrir();
            var (combat, boss, _) = UnCombat();
            var (dits, c) = Contexte(CompteJoueur, PersoJoueur, $"{Koulosse} {SortDuDefi}");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.RefusPasStaff), Assert.Single(dits));
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));
            Assert.Equal(SortImpose.Refus.PasStaff,
                SortImpose.Demander(0, PersoJoueur, combat, "-1", SortDuDefi, null, new[] { "moi" }).Refus);
        }

        [Fact]
        public async Task Un_sort_hors_de_la_liste_du_monstre_est_refuse()
        {
            Ouvrir();
            var (combat, boss, _) = UnCombat();
            Assert.DoesNotContain(4009, boss.SpellIds);   // le Mar Hino de Merkator, pas celui de Koulosse
            var (dits, c) = Contexte(CompteStaff, PersoStaff, $"{Koulosse} 4009");
            await Commande(c, combat);

            string dit = Assert.Single(dits);
            Assert.StartsWith("Le sort 4009 n'est pas dans la liste de sorts de Koulosse (-1)", dit);
            Assert.Contains("604, 605, 606, 607", dit);   // il dit ceux qu'il a
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));

            // Le sous-sort de son 607 n'est pas dans sa liste non plus : c'est le 607 qui le lance.
            Assert.Equal(SortImpose.Refus.SortHorsListe,
                SortImpose.Demander(CompteStaff, PersoStaff, combat, "-1", SousSortDuDefi, "moi", new[] { "moi" }).Refus);
        }

        [Fact]
        public async Task Hors_combat_monstre_ou_cible_inconnus_la_commande_est_refusee()
        {
            Ouvrir();
            var (combat, boss, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, PersoStaff, $"{Koulosse} {SortDuDefi}");
            await Commande(c, null);
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.LancerPasEnCombat), dits[^1]);

            await Commande(Contexte(CompteStaff, PersoStaff, $"999999 {SortDuDefi}").C, combat);
            await Commande(Contexte(CompteStaff, PersoStaff, $"{Koulosse} {SortDuDefi} -77").C, combat);
            await Commande(Contexte(CompteStaff, PersoStaff, "670").C, combat);
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));
            Assert.Equal(SortImpose.Refus.MonstreInconnu,
                SortImpose.Demander(CompteStaff, PersoStaff, combat, "999999", SortDuDefi, null, new[] { "moi" }).Refus);
            Assert.Equal(SortImpose.Refus.CibleInconnue,
                SortImpose.Demander(CompteStaff, PersoStaff, combat, "-1", SortDuDefi, "-77", new[] { "moi" }).Refus);
        }

        [Fact]
        public void La_commande_est_inscrite_avec_le_droit_du_staff()
        {
            var c = RegistreCommandesJeu.Trouver(".fairelancer");
            Assert.NotNull(c);
            Assert.Equal(ModuleModeEssai.Droit, c!.Droit);
            foreach (string alias in new[] { ".imposersort", ".hacerlanzar", ".forcecast" })
                Assert.Same(c, RegistreCommandesJeu.Trouver(alias));
        }

        // ─── Le sort part, et son effet s'applique ─────────────────────────

        [Fact]
        public async Task Le_sort_part_au_tour_du_monstre_et_son_effet_s_applique_comme_lance_par_l_ia()
        {
            Ouvrir();
            var (combat, boss, moi) = UnCombat();
            moi.CellId = 400;   // loin : le staff impose, la portée ne compte pas
            var (dits, c) = Contexte(CompteStaff, PersoStaff, $"{Koulosse} {SortDuDefi} moi");
            await Commande(c, combat);
            Assert.Contains("lancera le sort 607 (grade 1)", Assert.Single(dits));
            Assert.Contains($"({PersoStaff})", dits[0]);
            Assert.True(SortImpose.Attend(combat.FightId, boss.Id));

            // Rien ne part avant son tour.
            Assert.Empty(combat.ChallengesInvalidated);

            int avant = boss.CurrentAP;
            Assert.True(await SonTour(combat, boss));   // le tour continue (son IA joue ensuite)

            // La mécanique : 607 sur un ennemi lance 25972, dont l'effet 2877 invalide le défi 1014.
            Assert.Contains(DefiInvalide, combat.ChallengesInvalidated);
            // Le lancer est compté comme celui de l'IA : PA payés, sort compté pour le tour.
            var sort = FightHandler.TacticsOf(boss).First(s => s.Id == SortDuDefi);
            Assert.Equal(avant - sort.Cost, boss.CurrentAP);
            Assert.Equal(1, boss.LanzadosEsteTurno[SortDuDefi]);
            // Une seule fois : l'ordre est pris.
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));
        }

        [Fact]
        public async Task Sans_cible_dite_le_sort_vise_la_cible_normale_et_part_aussi()
        {
            Ouvrir();
            var (combat, boss, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, PersoStaff, $"-1 {SortDuDefi}");
            await Commande(c, combat);
            Assert.EndsWith(TextesModeEssai.GetEn("fr", TextesModeEssai.LancerCibleNormale) + ".", Assert.Single(dits));

            Assert.True(await SonTour(combat, boss));
            Assert.Contains(DefiInvalide, combat.ChallengesInvalidated);   // le seul ennemi : le joueur
        }

        [Fact]
        public async Task Reglage_recoupe_avant_le_tour_rien_ne_part()
        {
            Ouvrir();
            var (combat, boss, _) = UnCombat();
            await Commande(Contexte(CompteStaff, PersoStaff, $"{Koulosse} {SortDuDefi}").C, combat);
            Ouvrir(false);

            Assert.True(await SonTour(combat, boss));
            Assert.Empty(combat.ChallengesInvalidated);
            Assert.Equal(boss.MaxAP, boss.CurrentAP);
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));
        }

        [Fact]
        public async Task La_fin_du_combat_fait_tomber_ses_ordres()
        {
            Ouvrir();
            var (combat, boss, _) = UnCombat();
            await Commande(Contexte(CompteStaff, PersoStaff, $"{Koulosse} {SortDuDefi}").C, combat);
            SortImpose.OublierCombat(combat.FightId);
            Assert.False(SortImpose.Attend(combat.FightId, boss.Id));
        }

        [Fact]
        public void Sans_assez_de_PA_le_monstre_paie_ce_qui_lui_reste()
        {
            var sort = new MonsterTactics.Spell { Id = 1, Grade = 2, Cost = 5, MaxRange = 3, Armed = true, Lasts = 2 };
            Assert.Same(sort, SortImpose.Paye(sort, 8));
            var paye = SortImpose.Paye(sort, 3);
            Assert.Equal((1, 2, 3, 3, true, 2), (paye.Id, paye.Grade, paye.Cost, paye.MaxRange, paye.Armed, paye.Lasts));
            Assert.Equal(0, SortImpose.Paye(sort, -2).Cost);
        }

        [Fact]
        public void Sans_cible_dite_un_sort_a_portee_zero_vise_le_monstre_les_autres_l_ennemi_le_plus_proche()
        {
            var (combat, boss, moi) = UnCombat();
            var soi = new MonsterTactics.Spell { Id = 1, Cost = 1, MaxRange = 0 };
            var loin = new MonsterTactics.Spell { Id = 2, Cost = 1, MaxRange = 5 };
            Assert.Equal((boss, boss.CellId), SortImpose.Viser(combat, boss, soi, 0, null));
            Assert.Equal((moi, moi.CellId), SortImpose.Viser(combat, boss, loin, 0, null));
            Assert.Equal((moi, moi.CellId), SortImpose.Viser(combat, boss, soi, moi.Id, null));
        }
    }
}

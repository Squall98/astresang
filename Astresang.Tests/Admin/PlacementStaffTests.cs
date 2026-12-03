using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Staff;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Le placement du staff (étape D1a-86, <c>.placer</c>) : refusé réglage coupé, hors staff, hors de son tour, pour une
    /// case occupée, hors de la carte ou non marchable ; sinon le combattant change de case (par le vrai
    /// <c>FightHandler.PlacerParLeStaffAsync</c>), sans rien déclencher.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class PlacementStaffTests : IDisposable
    {
        private const long CompteStaff = 701, CompteJoueur = 702;
        private const long PersoStaff = 9201;
        private const int Corbac = 2477;
        private static readonly HashSet<int> Murs = new() { 150 };

        private readonly ServiceReglages _reglages;

        public PlacementStaffTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            ModeEssai.Vider();
            ModeEssai.StaffEssai = c => c == CompteStaff;
        }

        public void Dispose()
        {
            ModeEssai.Vider();
            ModeEssai.StaffEssai = null;
            ReglagesServeur.Remplacer(null);
        }

        private void Ouvrir(bool oui = true)
            => Assert.True(_reglages.Changer(ReglagesModeEssai.Ouvert, oui ? "true" : "false", "test").Ok);

        /// <summary>Un combat commencé : le personnage du staff (initiative haute, il joue d'abord) contre deux Corbacs.</summary>
        private static (FightInstance Combat, Fighter Moi, Fighter Corbac1, Fighter Corbac2) UnCombat()
        {
            var combat = new FightInstance(86, 1);
            var moi = new Fighter { Id = PersoStaff, Name = "Essai", TeamId = 0, CellId = 300, MaxHP = 1000, CurrentHP = 1000, Initiative = 5000 };
            var c1 = new Fighter { Id = -1, Name = "Corbac", TeamId = 1, CellId = 200, IsMonster = true, MonsterId = Corbac, MaxHP = 500, CurrentHP = 500, Initiative = 10 };
            var c2 = new Fighter { Id = -2, Name = "Corbac", TeamId = 1, CellId = 400, IsMonster = true, MonsterId = Corbac, MaxHP = 500, CurrentHP = 500, Initiative = 9 };
            combat.AddPlayer(moi);
            combat.AddOpponent(c1);
            combat.AddOpponent(c2);
            combat.StartFight();
            Assert.Equal(PersoStaff, combat.CurrentFighter!.Id);
            return (combat, moi, c1, c2);
        }

        private static (List<string> Dits, ContexteCommande C) Contexte(long compte, string args)
        {
            var dits = new List<string>();
            return (dits, new ContexteCommande(null!, ".placer", args, compte, PersoStaff, "fr", t => { dits.Add(t); return Task.CompletedTask; }));
        }

        /// <summary>La commande, sur ce combat ; la carte : tout se marche sauf <see cref="Murs"/>.</summary>
        private static Task Commande(ContexteCommande c, FightInstance? combat)
            => ModulePlacementStaff.PlacerAsync(c, _ => combat, (_, cell) => !Murs.Contains(cell), FightHandler.JoueCeTour,
                                                FightHandler.PlacerParLeStaffAsync);

        // ─── Les garde-fous ─────────────────────────────────────────────────

        [Fact]
        public async Task Reglage_coupe_la_commande_est_refusee_meme_au_staff_et_rien_ne_bouge()
        {
            var (combat, _, c1, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, "-1 201");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.RefusCoupe), Assert.Single(dits));
            Assert.Equal(200, c1.CellId);
        }

        [Fact]
        public async Task Hors_staff_la_commande_est_refusee()
        {
            Ouvrir();
            var (combat, _, c1, _) = UnCombat();
            var (dits, c) = Contexte(CompteJoueur, "-1 201");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.RefusPasStaff), Assert.Single(dits));
            Assert.Equal(200, c1.CellId);
            Assert.Equal(PlacementStaff.Refus.PasStaff,
                PlacementStaff.Verifier(0, PersoStaff, combat, "-1", "201", new[] { "moi" }, (_, _) => true, (_, _) => true).Refus);
        }

        [Fact]
        public async Task Une_case_occupee_est_refusee()
        {
            Ouvrir();
            var (combat, moi, c1, c2) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, $"-1 {c2.CellId}");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerOccupee, c2.CellId), Assert.Single(dits));
            Assert.Equal(200, c1.CellId);

            // Sa propre case aussi (rien à faire), et celle du personnage.
            Assert.Equal(PlacementStaff.Refus.Occupee, Verifier(combat, "-1", "200"));
            Assert.Equal(PlacementStaff.Refus.Occupee, Verifier(combat, "-1", moi.CellId.ToString()));
        }

        [Fact]
        public async Task Une_case_hors_de_la_carte_est_refusee()
        {
            Ouvrir();
            var (combat, _, c1, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, "-1 560");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerHorsCarte, "560"), Assert.Single(dits));
            Assert.Equal(200, c1.CellId);
            Assert.Equal(PlacementStaff.Refus.HorsCarte, Verifier(combat, "-1", "-5"));
            Assert.Equal(PlacementStaff.Refus.CaseIllisible, Verifier(combat, "-1", "abc"));
        }

        [Fact]
        public async Task Une_case_non_marchable_est_refusee()
        {
            Ouvrir();
            var (combat, _, c1, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, "-1 150");
            await Commande(c, combat);

            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerNonMarchable, 150), Assert.Single(dits));
            Assert.Equal(200, c1.CellId);
        }

        [Fact]
        public async Task Hors_de_son_tour_ou_hors_combat_la_commande_est_refusee()
        {
            Ouvrir();
            var (combat, _, c1, _) = UnCombat();
            combat.NextTurn();   // le tour d'un Corbac
            Assert.NotEqual(PersoStaff, combat.CurrentFighter!.Id);
            var (dits, c) = Contexte(CompteStaff, "-1 201");
            await Commande(c, combat);
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerPasTonTour), Assert.Single(dits));
            Assert.Equal(200, c1.CellId);

            var (dits2, c2) = Contexte(CompteStaff, "-1 201");
            await Commande(c2, null);
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.LancerPasEnCombat), Assert.Single(dits2));
        }

        [Fact]
        public async Task Un_combattant_inconnu_ou_une_syntaxe_fausse_est_refuse()
        {
            Ouvrir();
            var (combat, _, _, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, "-9 201");
            await Commande(c, combat);
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.LancerCibleInconnue, "-9"), Assert.Single(dits));

            var (dits2, c2) = Contexte(CompteStaff, "-1");
            await Commande(c2, combat);
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerMauvais), Assert.Single(dits2));
        }

        [Fact]
        public void Un_combattant_porte_est_refuse()
        {
            Ouvrir();
            var (combat, moi, c1, _) = UnCombat();
            moi.Carrying = c1.Id;
            c1.CarriedBy = moi.Id;
            Assert.Equal(PlacementStaff.Refus.Porte, Verifier(combat, "-1", "201"));
            Assert.Equal(PlacementStaff.Refus.Porte, Verifier(combat, "moi", "201"));
        }

        [Fact]
        public void La_commande_est_inscrite_avec_le_droit_du_staff()
        {
            var c = RegistreCommandesJeu.Trouver(".placer");
            Assert.NotNull(c);
            Assert.Equal(ModuleModeEssai.Droit, c!.Droit);
            foreach (string alias in new[] { ".placercombattant", ".colocar", ".putfighter" })
                Assert.Same(c, RegistreCommandesJeu.Trouver(alias));
        }

        // ─── Le placement ───────────────────────────────────────────────────

        [Fact]
        public async Task Deux_corbacs_colles_par_numero_de_combattant_puis_par_numero_de_monstre()
        {
            Ouvrir();
            var (combat, _, c1, c2) = UnCombat();

            // Coller le 2e Corbac au 1er (case voisine de la sienne).
            var (dits, c) = Contexte(CompteStaff, "-2 201");
            await Commande(c, combat);
            Assert.Equal(201, c2.CellId);
            Assert.Equal(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerFait, "Corbac", -2, 400, 201), Assert.Single(dits));

            // Par numéro de monstre : le premier Corbac vivant (le -1).
            var (dits2, cc) = Contexte(CompteStaff, $"{Corbac} 250");
            await Commande(cc, combat);
            Assert.Equal(250, c1.CellId);
            Assert.Single(dits2);

            // Le tour n'a pas changé, ni la vie, ni les points.
            Assert.Equal(PersoStaff, combat.CurrentFighter!.Id);
            Assert.Equal(500, c1.CurrentHP);
        }

        [Fact]
        public async Task Moi_place_son_propre_personnage()
        {
            Ouvrir();
            var (combat, moi, _, _) = UnCombat();
            var (dits, c) = Contexte(CompteStaff, "moi 333");
            await Commande(c, combat);
            Assert.Equal(333, moi.CellId);
            Assert.Contains("333", Assert.Single(dits));
        }

        [Fact]
        public void Les_phrases_existent_en_trois_langues()
        {
            foreach (string l in new[] { "fr", "es", "en" })
            {
                foreach (string cle in new[] { TextesModeEssai.PlacerFait, TextesModeEssai.PlacerOccupee, TextesModeEssai.PlacerHorsCarte,
                                               TextesModeEssai.PlacerNonMarchable, TextesModeEssai.PlacerPasTonTour })
                    Assert.NotEqual(cle, TextesModeEssai.GetEn(l, cle, 1, 2, 3, 4));
            }
            Assert.NotEqual(TextesModeEssai.GetEn("fr", TextesModeEssai.PlacerFait, "a", 1, 2, 3),
                            TextesModeEssai.GetEn("en", TextesModeEssai.PlacerFait, "a", 1, 2, 3));
        }

        private static PlacementStaff.Refus Verifier(FightInstance combat, string vise, string cellule)
            => PlacementStaff.Verifier(CompteStaff, PersoStaff, combat, vise, cellule, new[] { "moi" },
                                       (_, cell) => !Murs.Contains(cell), FightHandler.JoueCeTour).Refus;
    }
}

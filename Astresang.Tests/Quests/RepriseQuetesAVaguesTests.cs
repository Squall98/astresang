using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-77 : reprise des quêtes à vagues (D1a-35, D1a-35b, D1b-43). Le calendrier des
    /// vagues suit la fiche ronde par ronde, même quand les derniers de l'ordre de jeu sont morts
    /// (le retard vu en jeu par D1a-35) ; la réponse qui donne une quête est celle que le guide cite.
    /// </summary>
    public class RepriseQuetesAVaguesTests
    {
        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static string Dossier => Path.Combine(Depot(), "datos", "meca-donjon", "quetes");

        private static readonly Lazy<List<Vagues.CombatDeQuete>> Combats = new(() => Vagues.ChargerQuetes(Dossier));
        private static readonly Lazy<Dictionary<int, Vagues.PriseDeQuete>> Prises =
            new(() => Vagues.ChargerPrises(Path.Combine(Dossier, "prise.json")));

        private static Vagues.CombatDeQuete Combat(int quete, string id) => Combats.Value.Single(c => c.Quete == quete && c.Id == id);

        /// <summary>Les rondes où arrive chaque vague, le camp rouge jamais vidé, de la ronde 1 à <paramref name="jusqua"/>.</summary>
        private static List<int> Calendrier(Vagues.Donjon donjon, long id, int jusqua)
        {
            var e = Vagues.Commencer(id, donjon, 1);
            var arrivees = new List<int> { 1 };
            try
            {
                for (int ronde = 2; ronde <= jusqua; ronde++)
                {
                    int n = Vagues.QuiArrive(e, ronde, videe: false);
                    if (n > 0) { arrivees.Add(ronde); e.Prochaine = n + 1; }
                }
            }
            finally { Vagues.Oublier(id); }
            return arrivees;
        }

        private static Fighter Combattant(long id, int equipe, int casilla) => new()
        {
            Id = id, TeamId = equipe, CellId = casilla, MaxHP = 1000, CurrentHP = 1000, Level = 100,
            MaxAP = 10, CurrentAP = 10, MaxMP = 6, CurrentMP = 6, IsMonster = equipe == 1,
        };

        [Fact]
        public void Quarante_rugissants_ses_cinq_vagues_aux_rondes_1_5_9_13_17()
        {
            var qru = Combat(2534, "QRU-C1");
            Assert.Equal(new[] { 1, 5, 9, 13, 17 }, Calendrier(qru.LesVagues, 990771, 30));
        }

        [Fact]
        public void Chaque_combat_de_quete_suit_les_tours_de_sa_fiche()
        {
            foreach (var c in Combats.Value)
            {
                var attendu = c.LesVagues.Liste.Select(v => Math.Max(1, v.Ronde)).ToList();
                attendu[0] = 1;
                Assert.Equal(attendu, Calendrier(c.LesVagues, 990772, 80));
            }
        }

        /// <summary>
        /// Le retard de D1a-35 : les derniers de l'ordre morts, la ronde passe quand même. Avec un
        /// combat dont les vagues sont celles de Quarante rugissants, la ronde où l'on arrive après
        /// des tours sautés est bien celle où la vague est due.
        /// </summary>
        [Fact]
        public void Les_derniers_de_l_ordre_morts_la_ronde_et_la_vague_ne_prennent_pas_de_retard()
        {
            var fight = new FightInstance(1, 1);
            var joueur = Combattant(10, 0, 301);
            var m1 = Combattant(-1, 1, 300);
            var m2 = Combattant(-2, 1, 330);
            fight.AddPlayer(joueur); fight.AddOpponent(m1); fight.AddOpponent(m2);
            fight.UpdateTurnOrder();
            Assert.NotEqual(joueur, fight.TurnOrder[^1]);
            fight.TurnOrder[^1].CurrentHP = 0;

            var e = Vagues.Commencer(990773, Combat(2534, "QRU-C1").LesVagues, 1);
            var arrivees = new List<int>();
            try
            {
                int ronde = fight.RoundNumber;
                for (int i = 0; i < 200 && fight.RoundNumber < 18; i++)
                {
                    fight.NextTurn();
                    if (fight.RoundNumber == ronde) continue;
                    ronde = fight.RoundNumber;
                    int n = Vagues.QuiArrive(e, ronde, videe: false);
                    if (n > 0) { arrivees.Add(ronde); e.Prochaine = n + 1; }
                }
            }
            finally { Vagues.Oublier(990773); }
            Assert.Equal(new[] { 5, 9, 13, 17 }, arrivees);
        }

        [Fact]
        public void Une_petite_demangeaison_se_prend_par_la_reponse_que_cite_le_guide()
        {
            var blair = Prises.Value[2529].Donneurs.Single(d => d.Pnj == 7640);
            Assert.Equal(80534, blair.Reponse);   // « Proposer votre aide pour améliorer la situation. »
            Assert.NotEqual(80584, blair.Reponse); // la réplique de fin de quête
            // Le même capitaine donne Quarante rugissants, par une autre réponse.
            Assert.NotEqual(blair.Reponse, Prises.Value[2534].Donneurs.Single(d => d.Pnj == 7640).Reponse);
        }

        [Fact]
        public void Le_moine_pelerin_se_prend_en_remerciant_la_pretresse()
        {
            Assert.Equal(56921, Prises.Value[2158].Donneurs.Single(d => d.Pnj == 5954).Reponse);
        }

        [Fact]
        public void Deux_quetes_d_un_meme_donneur_n_ont_la_meme_reponse_que_si_elles_se_suivent()
        {
            var parReponse = Prises.Value.Values
                .SelectMany(p => p.Donneurs.Select(d => (d.Pnj, d.Reponse, p.Quete)))
                .GroupBy(x => (x.Pnj, x.Reponse))
                .Where(g => g.Select(x => x.Quete).Distinct().Count() > 1)
                .Select(g => g.Select(x => x.Quete).Distinct().OrderBy(q => q).ToArray())
                .ToList();
            // Seul cas : Secret de fabrication puis S'emparer des commandes, chez le même PNJ ;
            // la réponse donne la première qui peut se prendre.
            Assert.Single(parReponse);
            Assert.Equal(new[] { 1610, 1611 }, parReponse[0]);
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Le moteur de vagues des donjons (étape D1a-31) : les fiches de <c>datos/meca-donjon</c>,
    /// le calendrier, le tirage des monstres et l'arrivée des vagues.
    /// </summary>
    public class VaguesTests
    {
        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static readonly Lazy<System.Collections.Generic.Dictionary<long, Vagues.Donjon>> Lus =
            new(() => Vagues.Charger(Path.Combine(Depot(), "datos", "meca-donjon")));

        private static Vagues.Donjon Donjon(int id) => Lus.Value.Values.First(d => d.Id == id);

        private const long CarteDuBreuil = 236454912;

        // ─── Les fiches ─────────────────────────────────────────────────────

        [Fact]
        public void Les_dix_sept_donjons_et_l_expedition_sont_lus()
        {
            var donjons = Lus.Value.Values.Distinct().ToList();
            Assert.Equal(18, donjons.Count);
            foreach (var d in donjons)
            {
                Assert.True(d.Liste.Count >= 2, d.Nom);
                Assert.NotEmpty(d.Cartes);
                Assert.Equal(1, d.Liste[0].Ronde);
                for (int i = 1; i < d.Liste.Count; i++)
                    Assert.True(d.Liste[i].Ronde > d.Liste[i - 1].Ronde, $"{d.Nom} : vague {i + 1}");
            }
        }

        [Fact]
        public void Le_Breuil_suit_sa_fiche()
        {
            var breuil = Lus.Value[CarteDuBreuil];
            Assert.Equal(164, breuil.Id);
            Assert.Equal(new[] { 1, 6, 11, 16, 21 }, breuil.Liste.Select(w => w.Ronde));
            Assert.Equal(new[] { 100, 75, 75, 75, 75 }, breuil.Liste.Select(w => w.PvPourcent));
            Assert.True(breuil.Liste[0].AvecBoss);
            Assert.False(breuil.Liste[1].AvecBoss);
            Assert.True(breuil.InvulnerableALArrivee);
            Assert.True(breuil.AvanceSiVidee);
            Assert.Equal("saisies.json", breuil.SourceCalendrier);
            Assert.Contains(8047, breuil.Boss);
        }

        [Fact]
        public void Un_calendrier_absent_vient_de_la_saisie()
        {
            var ush = Donjon(94);
            Assert.Equal("saisies.json", ush.SourceCalendrier);
            Assert.Equal(new[] { 1, 5, 9, 13, 17 }, ush.Liste.Select(w => w.Ronde));
            Assert.Equal(new[] { 1, 5, 10 }, Donjon(133).Liste.Select(w => w.Ronde));
            Assert.Equal(new[] { 1, 7, 12, 17, 22 }, Donjon(87).Liste.Select(w => w.Ronde));
        }

        [Fact]
        public void Sans_rien_une_vague_tous_les_cinq_tours()
        {
            var fiche = JsonNode.Parse("""
                { "donjon": { "id_world_db": 9, "nom": "Essai", "boss": [1],
                              "salles_world_db": [ { "position": 0, "map": 11 }, { "position": 1, "map": 22 } ] },
                  "vagues": { "nombre": 3, "tours": [], "liste": [ { "numero": 1, "avec_boss": true, "pool": [2] } ] } }
                """)!;
            var d = Vagues.LireFiche(fiche)!;
            Assert.Equal(new[] { 1, 6, 11 }, d.Liste.Select(w => w.Ronde));
            Assert.Equal("défaut", d.SourceCalendrier);
            Assert.Equal(new long[] { 22 }, d.Cartes);
        }

        [Fact]
        public void Une_fiche_sans_vagues_n_est_pas_un_donjon_a_vagues()
        {
            var fiche = JsonNode.Parse("""{ "donjon": { "id_world_db": 9, "salles_world_db": [ { "map": 11 } ] }, "vagues": { "nombre": 1 } }""")!;
            Assert.Null(Vagues.LireFiche(fiche));
        }

        // ─── Le tirage ──────────────────────────────────────────────────────

        [Fact]
        public void La_premiere_vague_a_son_boss_une_fois_et_quatre_monstres_seul()
        {
            var breuil = Lus.Value[CarteDuBreuil];
            var v1 = Vagues.Tirer(breuil, 1, joueurs: 1, new Random(3));
            Assert.Equal(4, v1.Count);
            Assert.Equal(8047, v1[0].Monstruo);
            Assert.Single(v1, m => m.Monstruo == 8047);
            Assert.All(v1.Skip(1), m => Assert.Contains(m.Monstruo, breuil.Liste[0].Pool));
            Assert.All(v1, m => Assert.InRange(m.Grado, 0, 4));
        }

        [Fact]
        public void Une_vague_suit_le_nombre_de_joueurs_entre_quatre_et_huit()
        {
            var breuil = Lus.Value[CarteDuBreuil];
            Assert.Equal(6, Vagues.Tirer(breuil, 2, 6, new Random(1)).Count);
            Assert.Equal(8, Vagues.Tirer(breuil, 2, 12, new Random(1)).Count);
            Assert.DoesNotContain(Vagues.Tirer(breuil, 2, 6, new Random(1)), m => m.Monstruo == 8047);
            Assert.Empty(Vagues.Tirer(breuil, 9, 4, new Random(1)));
        }

        [Fact]
        public void La_saisie_donne_les_monstres_exacts_selon_le_nombre_de_joueurs()
        {
            var breuil = Lus.Value[CarteDuBreuil];
            // Vague 1 : Vénérable, Brutapir, Gyrafor, Lapilope ; le 5e et le 6e joueur ajoutent un Brutapir chacun.
            Assert.Equal(new[] { 8047, 8044, 8042, 8043 }, Vagues.Tirer(breuil, 1, 1, new Random(1)).Select(m => m.Monstruo));
            Assert.Equal(new[] { 8047, 8044, 8042, 8043, 8044, 8044 }, Vagues.Tirer(breuil, 1, 6, new Random(1)).Select(m => m.Monstruo));
            // Ush : les deux Ush Galesh en vague 1.
            Assert.Equal(new[] { 4264, 4265 }, Vagues.Tirer(Donjon(94), 1, 4, new Random(1)).Take(2).Select(m => m.Monstruo));
            // Dragon Cochon : trois Gorgouilles, quel que soit le nombre de joueurs ; vague 2 inconnue = tirage.
            Assert.Equal(new[] { 7860, 7861, 7862 }, Vagues.Tirer(Donjon(162), 1, 6, new Random(1)).Select(m => m.Monstruo));
            Assert.Empty(Donjon(162).Liste[1].Base);
        }

        [Fact]
        public void La_saisie_regle_les_pv_et_l_invulnerabilite()
        {
            Assert.Equal(new[] { 100, 100, 100 }, Donjon(133).Liste.Select(w => w.PvPourcent));   // Orukam : « Non »
            Assert.True(Donjon(133).InvulnerableALArrivee);
            Assert.Equal(new[] { 100, 75 }, Donjon(162).Liste.Select(w => w.PvPourcent));
        }

        // ─── Le combat ──────────────────────────────────────────────────────

        [Fact]
        public void Chaque_vague_arrive_a_sa_ronde_ou_quand_tout_est_mort()
        {
            var e = Vagues.Commencer(990311, Lus.Value[CarteDuBreuil], 1);
            try
            {
                Assert.Equal(0, Vagues.QuiArrive(e, 5, videe: false));
                Assert.Equal(2, Vagues.QuiArrive(e, 6, videe: false));
                e.Prochaine = 3;
                Assert.Equal(3, Vagues.QuiArrive(e, 7, videe: true));   // en avance, boss compris
                e.Prochaine = 4;
                Assert.Equal(0, Vagues.QuiArrive(e, 12, videe: false)); // la 4 garde sa ronde, 16
                Assert.Equal(4, Vagues.QuiArrive(e, 16, videe: false));
                e.Prochaine = 6;
                Assert.True(e.Finie);
                Assert.Equal(0, Vagues.QuiArrive(e, 40, videe: true));  // plus rien : le combat finit
                Assert.Same(e, Vagues.De(990311));
            }
            finally { Vagues.Oublier(990311); }
            Assert.Null(Vagues.De(990311));
        }

        [Fact]
        public void L_invulnerabilite_tombe_apres_le_premier_tour()
        {
            var e = new Vagues.EnCours { Donjon = Lus.Value[CarteDuBreuil], Joueurs = 1 };
            e.Proteges[-30] = 6;
            e.Proteges[-31] = 7;
            Assert.Empty(Vagues.FinDeProtection(e, 6));
            Assert.Equal(new long[] { -30 }, Vagues.FinDeProtection(e, 7));
            Assert.Equal(new long[] { -31 }, Vagues.FinDeProtection(e, 8));
            Assert.Empty(e.Proteges);
        }

        [Fact]
        public void Un_tour_qui_retombe_sur_la_meme_ronde_et_la_meme_place_est_quand_meme_confirme()
        {
            // Une invocation refait l'ordre : celui qui joue recule d'une place, et le tour suivant
            // retombe sur une ronde et une place déjà confirmées. Sans ça, le combat restait figé.
            var fight = new FightInstance(990312, 1);
            fight.AddPlayer(new Fighter { Id = 10, TeamId = 0, CellId = 300, MaxHP = 1000, CurrentHP = 1000, Level = 100 });
            fight.AddOpponent(new Fighter { Id = -1, TeamId = 1, CellId = 301, MaxHP = 1000, CurrentHP = 1000, Level = 100 });
            fight.StartFight();
            int ronde = fight.RoundNumber, place = fight.CurrentTurnIndex;

            Assert.True(fight.AtenderElTurnoUnaVez(ronde, place));
            Assert.False(fight.AtenderElTurnoUnaVez(ronde, place));     // la seconde réponse d'un même tour
            Assert.False(fight.TurnAwaitingConfirmation);

            fight.NextTurn();
            Assert.True(fight.TurnAwaitingConfirmation);
            Assert.True(fight.AtenderElTurnoUnaVez(ronde, place));
            Assert.False(fight.AtenderElTurnoUnaVez(ronde, place));
        }
    }
}

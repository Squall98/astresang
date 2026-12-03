using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.World.Songes
{
    /// <summary>
    /// Étape D1b-283 : les bribes de rêve d'un songe accompli (objet 32080, InfiniteDreamIntensities), le
    /// message 1709, les compteurs ET/EY/EW/EZ/EJ, les drapeaux sable et achat du rêve enregistré, les tables
    /// infinitedream* du client et les épreuves.
    /// </summary>
    [Collection("MapManager")]
    public class BribesEtEpreuvesTests
    {
        /// <summary>Aucun personnage n'a cet id.</summary>
        private const long Dreamer = 900_000_000_283;

        // ─── Les tables du client ─────────────────────────────────────────

        [Fact]
        public void Les_intensites_du_client_donnent_les_bribes_et_les_bonus_mesures()
        {
            Assert.True(DreamTables.Chargees);
            Assert.Equal(new[] { 25, 50, 75, 75, 100, 150, 200, 300, 500, 1000 },
                         Enumerable.Range(1, 10).Select(DreamTables.FragmentsOf));
            // Les mêmes chiffres que ceux mesurés dans les captures (f22, f11, f17).
            Assert.Equal(new[] { 50, 75, 100, 120, 140, 160, 190, 220, 250, 300 },
                         Enumerable.Range(1, 10).Select(Dreams.BonusOf));
            Assert.Equal(new[] { 10, 10, 10, 5, 5, 5, 5, 0, 0, 0 },
                         Enumerable.Range(1, 10).Select(Dreams.StartingDreamPoints));
            Assert.Equal(new[] { 1, 1, 1, 0, 0, 0, 0, 0, 0, 0 },
                         Enumerable.Range(1, 10).Select(Dreams.StartingArenas));
            Assert.Equal(0, DreamTables.FragmentsOf(11));
        }

        [Fact]
        public void Les_recompenses_viennent_de_la_table_du_client()
        {
            var storm = Dreams.RoomRewards.Single(r => r.Tag == 118);   // « Tempête Astrale » : 38 + 5 fois 14
            Assert.Equal(Dreams.RewardKindPoints, storm.Kind);
            Assert.Equal(5, storm.Points);
            Assert.Equal(1, storm.Storms);

            var vitality = Dreams.RoomRewards.Single(r => r.Tag == 119);
            var bonus = Assert.Single(vitality.Bonuses);
            Assert.Equal((2844, 20), (bonus.Efecto, bonus.Valor));

            var endurance = Dreams.ShopOffers.Single(r => r.Tag == 65);
            Assert.Equal(40, endurance.Bonuses.Single(b => b.Efecto == 2844).Valor);
            Assert.Equal(20, endurance.Bonuses.Single(b => b.Efecto == 2971).Valor);
            Assert.All(Dreams.ShopOffers, o => Assert.Equal(15, o.Price));

            Assert.Equal("Sable de Draconiros", DreamTables.Reward(13)!.Name);
            Assert.Equal(1, DreamTables.Reward(13)!.Sands);
            Assert.Equal(30, DreamTables.Reward(76)!.Points);   // « Bourse de points de rêve »
        }

        [Fact]
        public void Entrer_dans_une_salle_tempete_donne_une_tempete()
        {
            Dreams.OlvidarTodo();
            var dream = new Dreams.Sueno { CharacterId = Dreamer, Dificultad = 1 };
            dream.Salas.Add(new Dreams.Sala { Id = 0 });
            dream.Salas.Add(new Dreams.Sala { Id = 1, Fila = 1, Reward = Dreams.RoomRewards.Single(r => r.Tag == 118) });
            int storms = dream.Tormentas;

            Dreams.Enter(dream, 1, out _);

            Assert.Equal(storms + 1, dream.Tormentas);
            Assert.Equal(5, dream.DreamPoints);
        }

        [Fact]
        public void Les_epreuves_du_client_se_trouvent_par_leur_graine()
        {
            Assert.Equal(5, DreamTables.Trials.Count);
            var t = DreamTables.TrialBySeed(" fonsocac ");
            Assert.NotNull(t);
            Assert.Equal((8, 9016, 6), (t!.Id, t.Achievement, t.Intensity));
            Assert.Equal(9021, DreamTables.TrialBySeed("DOFOUSSE")!.Achievement);
            Assert.Null(DreamTables.TrialBySeed("PASUNEGRAINE"));
            Assert.Null(DreamTables.TrialBySeed(null));
        }

        // ─── Les compteurs ────────────────────────────────────────────────

        [Fact]
        public void Un_songe_parfait_compte_sous_les_quatre_compteurs()
        {
            var dream = new Dreams.Sueno { CharacterId = Dreamer, Dificultad = 4 };
            var c = DreamHandler.FragmentCounters(dream, 75);
            Assert.Equal(75, c[("ET", 4)]);
            Assert.Equal(75, c[("EY", 4)]);
            Assert.Equal(75, c[("EW", 4)]);
            Assert.Equal(75, c[("EZ", 4)]);
            Assert.Equal(4, c.Count);
        }

        [Fact]
        public void Le_sable_et_l_achat_retirent_leurs_compteurs()
        {
            var sable = new Dreams.Sueno { Dificultad = 1, SandUsed = true };
            Assert.Equal(new[] { "ET", "EW" }, DreamHandler.FragmentCounters(sable, 25).Keys.Select(k => k.Genre).OrderBy(g => g));

            var achat = new Dreams.Sueno { Dificultad = 1, Bought = true };
            Assert.Equal(new[] { "ET", "EY" }, DreamHandler.FragmentCounters(achat, 25).Keys.Select(k => k.Genre).OrderBy(g => g));

            var les2 = new Dreams.Sueno { Dificultad = 1, SandUsed = true, Bought = true };
            Assert.Equal(new[] { "ET" }, DreamHandler.FragmentCounters(les2, 25).Keys.Select(k => k.Genre));
        }

        [Fact]
        public void Une_epreuve_gagnee_a_son_intensite_compte_sous_EJ()
        {
            var assez = new Dreams.Sueno { Dificultad = 6, Trial = 8 };
            Assert.Equal(1, DreamHandler.FragmentCounters(assez, 150)[("EJ", 9016)]);

            var tropBas = new Dreams.Sueno { Dificultad = 5, Trial = 8 };
            Assert.DoesNotContain(DreamHandler.FragmentCounters(tropBas, 100).Keys, k => k.Genre == "EJ");
        }

        // ─── Les drapeaux du rêve enregistré ──────────────────────────────

        [Fact]
        public void Acheter_a_la_fontaine_leve_le_drapeau_achat()
        {
            var dream = new Dreams.Sueno { CharacterId = Dreamer, Dificultad = 1, DreamPoints = 100 };
            dream.Salas.Add(new Dreams.Sala { Id = 0, EsFuente = true, Offers = new List<Dreams.Reward>(Dreams.ShopOffers) });
            Assert.False(dream.Bought);

            Assert.NotNull(Dreams.Buy(dream, 124, out _));

            Assert.True(dream.Bought);
        }

        [Fact]
        public void Les_drapeaux_et_l_epreuve_survivent_a_l_enregistrement()
        {
            var dream = new Dreams.Sueno { CharacterId = Dreamer, Dificultad = 6, SandUsed = true, Bought = true, Trial = 8 };
            var back = Dreams.Deserialize(Dreams.Serialize(dream))!;
            Assert.True(back.SandUsed);
            Assert.True(back.Bought);
            Assert.Equal(8, back.Trial);

            var old = Dreams.Deserialize("{\"CharacterId\":1,\"Dificultad\":2}")!;   // un rêve d'avant D1b-283
            Assert.False(old.SandUsed);
            Assert.False(old.Bought);
            Assert.Equal(0, old.Trial);
        }

        // ─── La fin d'un songe ────────────────────────────────────────────

        [Fact]
        public void Un_songe_accompli_verse_ses_bribes_et_previent_le_jeu() => Rigged((given, noted) =>
        {
            var dream = Whole(difficulty: 2);
            dream.Arena = 0;
            var fight = EndFight(dream, 7_283_001);
            DreamHandler.OnFightCreated(fight);

            var (_, _, _, ended) = DreamHandler.AfterTheFight(fight, won: true);

            Assert.True(ended);
            Assert.Equal((Dreamer, 50), Assert.Single(given));
            var counters = Assert.Single(noted);
            Assert.Equal(50, counters[("ET", 2)]);
            Assert.Equal(50, counters[("EZ", 2)]);
            // La ligne du sac et le message 1709, envoyés à la carte suivante.
            Assert.Equal(2, DreamHandler.PendingFor(Dreamer));
        });

        [Fact]
        public void Un_songe_perdu_ne_verse_rien() => Rigged((given, noted) =>
        {
            var dream = Whole(difficulty: 5);
            dream.Arena = 0;
            var fight = EndFight(dream, 7_283_002);
            DreamHandler.OnFightCreated(fight);

            var (_, _, _, ended) = DreamHandler.AfterTheFight(fight, won: false);

            Assert.True(ended);
            Assert.Empty(given);
            Assert.Empty(noted);
            Assert.Equal(0, DreamHandler.PendingFor(Dreamer));
        });

        [Fact]
        public void Le_sable_depense_compte_dans_la_fin_du_songe() => Rigged((given, noted) =>
        {
            var dream = Whole(difficulty: 1);
            var room = dream.Salas.First(r => r.Fila == 1);
            dream.Actual = room.Id;
            DreamHandler.AfterTheFight(new FightInstance(7_283_003, room.MapaDeLaSala), won: false);
            Assert.True(dream.SandUsed);

            var fight = EndFight(dream, 7_283_004);
            DreamHandler.OnFightCreated(fight);
            DreamHandler.AfterTheFight(fight, won: true);

            var counters = Assert.Single(noted);
            Assert.Equal(25, counters[("ET", 1)]);
            Assert.False(counters.ContainsKey(("EY", 1)));
            Assert.False(counters.ContainsKey(("EZ", 1)));
            Assert.Equal(25, counters[("EW", 1)]);
        });

        [Fact]
        public void Sans_personnage_en_base_aucune_ligne_de_sac()
        {
            var session = GameSession.SinSocket();
            session.State.CharacterId = Dreamer;
            using (SessionContext.Push(session))
            {
                var dream = new Dreams.Sueno { CharacterId = Dreamer, Dificultad = 3 };
                Assert.Equal(0, DreamHandler.PayFragments(dream));
                Assert.Equal(0, DreamHandler.PendingFor(Dreamer));
            }
        }

        // ─── Outils ───────────────────────────────────────────────────────

        private static Dreams.Sueno Whole(int difficulty)
        {
            Interactives.Initialize();
            Dreams.OlvidarTodo();
            var dream = Dreams.Crear(Dreamer, "Prueba", 200, difficulty, 100, 200);
            for (int band = 2; band <= Dreams.Bands; band++) Dreams.AnadirFranja(dream);
            return dream;
        }

        private static FightInstance EndFight(Dreams.Sueno dream, long fightId)
        {
            var end = dream.Salas.Single(r => r.EsFinal);
            dream.Actual = end.Id;
            var fight = new FightInstance(fightId, end.MapaDeLaSala);
            fight.AddMonster(new Fighter { Id = -1, Level = 200, MaxHP = 1000, CurrentHP = 1000, IsMonster = true });
            return fight;
        }

        /// <summary>Le rêveur en session, le sac et les succès remplacés par des relevés.</summary>
        private static void Rigged(System.Action<List<(long, int)>, List<IReadOnlyDictionary<(string, int), long>>> body)
        {
            var given = new List<(long, int)>();
            var noted = new List<IReadOnlyDictionary<(string, int), long>>();
            var put = DreamHandler.PutFragments;
            var note = DreamHandler.NoteCounters;
            DreamHandler.PutFragments = (c, n) => { given.Add((c, n)); return new[] { new byte[] { 1 } }; };
            DreamHandler.NoteCounters = c => { noted.Add(c); return true; };

            var session = GameSession.SinSocket();
            session.State.CharacterId = Dreamer;
            try
            {
                using (SessionContext.Push(session)) body(given, noted);
            }
            finally
            {
                DreamHandler.PutFragments = put;
                DreamHandler.NoteCounters = note;
                DreamHandler.ForgetPending(Dreamer);
                DatabaseManager.DeleteDream(Dreamer);
            }
        }
    }
}

using System.Collections.Generic;
using System.IO;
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
    /// Étape D1b-284 : les Reflets oniriques (32079) des salles de combat gagnées, l'érosion de la Fin du rêve au
    /// journal, et Gobribe, marchand du Marché onirique, qui vend en Bribes de rêve (32080).
    /// </summary>
    [Collection("MapManager")]
    public class RefletsEtMarcheTests
    {
        /// <summary>Aucun personnage n'a cet id.</summary>
        private const long Dreamer = 900_000_000_284;

        // ─── Reflets ──────────────────────────────────────────────────────

        [Fact]
        public void Le_fichier_des_reflets_donne_le_nombre_par_intensite()
        {
            string f = Path.Combine(Path.GetTempPath(), "reflets-d1b284.json");
            File.WriteAllText(f, "{ \"par_intensite\": { \"1\": 5, \"7\": 0 } }");
            var d = DreamHandler.LoadReflections(f);
            Assert.Equal(5, d[1]);
            Assert.Equal(0, d[7]);
            Assert.Empty(DreamHandler.LoadReflections(f + ".absent"));
            File.Delete(f);
        }

        [Fact]
        public void Le_fichier_du_depot_donne_des_reflets_a_toutes_les_intensites()
        {
            DreamHandler.ForgetReflections();
            var n = Enumerable.Range(1, 10).Select(DreamHandler.ReflectionsOf).ToArray();
            Assert.All(n, x => Assert.True(x > 0));
            Assert.True(n.SequenceEqual(n.OrderBy(x => x)), "les reflets croissent avec l'intensité");
            Assert.Equal(0, DreamHandler.ReflectionsOf(11));
        }

        [Fact]
        public void Une_salle_de_combat_gagnee_verse_ses_reflets() => Rigged(given =>
        {
            var dream = Whole(difficulty: 2);
            var room = dream.Salas.First(r => r.Fila == 1 && r.Miembros.Count > 0);
            dream.Actual = room.Id;

            var (map, _, notice, ended) = DreamHandler.AfterTheFight(new FightInstance(7_284_001, room.MapaDeLaSala), won: true);

            Assert.Equal((0L, (string?)null, false), (map, notice, ended));
            var (who, n) = Assert.Single(given);
            Assert.Equal(Dreamer, who);
            Assert.Equal(DreamHandler.ReflectionsOf(2), n);
            Assert.Equal(n, dream.Reflections);
            Assert.True(DreamHandler.PendingFor(Dreamer) > 0);
        });

        [Fact]
        public void Une_salle_perdue_ou_sans_groupe_ne_verse_rien() => Rigged(given =>
        {
            var dream = Whole(difficulty: 1);
            var room = dream.Salas.First(r => r.Fila == 1 && r.Miembros.Count > 0);
            dream.Actual = room.Id;
            DreamHandler.AfterTheFight(new FightInstance(7_284_002, room.MapaDeLaSala), won: false);   // le sable
            Assert.Empty(given);

            var entree = dream.Salas.First(r => r.Miembros.Count == 0 && !r.EsFinal);
            Assert.Equal(0, DreamHandler.PayReflections(dream, entree));
            Assert.Empty(given);
        });

        [Fact]
        public void La_fin_du_reve_verse_ses_bribes_mais_pas_de_reflets() => Rigged(given =>
        {
            var dream = Whole(difficulty: 1);
            var end = dream.Salas.Single(r => r.EsFinal);
            Assert.Equal(0, DreamHandler.PayReflections(dream, end));
            Assert.Empty(given);
        });

        // ─── Érosion ──────────────────────────────────────────────────────

        [Fact]
        public void L_erosion_des_joueurs_se_lit_au_journal()
        {
            var fight = new FightInstance(7_284_003, 1);
            fight.AddPlayer(new Fighter { Id = 1, Name = "Reveur", Level = 200, MaxHP = 1000, CurrentHP = 1000 });
            fight.AddMonster(new Fighter { Id = -1, Level = 200, MaxHP = 1000, CurrentHP = 1000, IsMonster = true });

            var output = new StringWriter();
            var before = System.Console.Out;
            System.Console.SetOut(output);
            int lines;
            try { lines = DreamHandler.LogErosion(fight, "vague 1 vaincue"); }
            finally { System.Console.SetOut(before); }

            Assert.Equal(1, lines);
            Assert.Contains("[Songes] Érosion de Reveur (vague 1 vaincue) : 0 PV max perdus, 1000/1000 PV", output.ToString());
        }

        // ─── Marché onirique ──────────────────────────────────────────────

        [Fact]
        public void Gobribe_vend_reflets_et_fragments_en_bribes()
        {
            TokenShops.Initialize();
            var shop = TokenShops.Of(8000);
            Assert.NotNull(shop);
            Assert.Equal(DreamHandler.DreamFragment, shop!.TokenGid);
            Assert.Equal(1, TokenShops.PriceOf(shop, DreamHandler.DreamReflection));
            Assert.Equal(50, TokenShops.PriceOf(shop, 32078));
            // Les boutiques de datos sont toujours là.
            Assert.NotNull(TokenShops.Of(7562));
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

        /// <summary>Le rêveur en session, le sac remplacé par un relevé.</summary>
        private static void Rigged(System.Action<List<(long, int)>> body)
        {
            var given = new List<(long, int)>();
            var put = DreamHandler.PutReflections;
            DreamHandler.PutReflections = (c, n) => { given.Add((c, n)); return new[] { new byte[] { 1 } }; };
            var session = GameSession.SinSocket();
            session.State.CharacterId = Dreamer;
            try
            {
                using (SessionContext.Push(session)) body(given);
            }
            finally
            {
                DreamHandler.PutReflections = put;
                DreamHandler.ForgetPending(Dreamer);
                DatabaseManager.DeleteDream(Dreamer);
            }
        }
    }
}

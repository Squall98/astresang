using System;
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
    /// Étape D1b-285 : les Songes infinis à plusieurs (invitation iyd, réponse ixk, rêveurs au f5 de l'izg,
    /// bribes à chacun) et le classement (iql/iqk/iqq → iqj/iqm/iqr, ligne iqn).
    /// </summary>
    [Collection("MapManager")]
    public class RevesAPlusieursTests
    {
        /// <summary>Aucun personnage n'a ces ids.</summary>
        private const long Owner = 900_000_000_285;
        private const long Guest = 900_000_000_286;
        private const long Third = 900_000_000_287;
        private const long Fourth = 900_000_000_288;
        private const long Fifth = 900_000_000_289;

        // ─── Invitation ───────────────────────────────────────────────────

        [Fact]
        public void Un_invite_qui_accepte_vit_dans_le_reve_du_proprietaire() => Clean(() =>
        {
            var dream = Whole(1);
            Assert.Equal(Dreams.RefusInvitation.Aucun, Dreams.Invitar(Owner, Guest));
            Assert.Equal(Owner, Dreams.InvitacionDe(Guest));
            Assert.Null(Dreams.De(Guest));                    // pas encore dedans

            Assert.Equal(Owner, Dreams.Responder(Guest, acepta: true));
            Assert.Same(dream, Dreams.De(Guest));               // points, salles et bonus partagés
            Assert.Null(Dreams.Propio(Guest));
            Assert.True(Dreams.EsHuesped(Guest));
            Assert.Equal(new[] { Owner, Guest }, Dreams.SonadoresDe(Owner));
            Assert.Equal(0, Dreams.InvitacionDe(Guest));
        });

        [Fact]
        public void Refuser_ou_laisser_expirer_ne_fait_entrer_personne() => Clean(() =>
        {
            Whole(1);
            var t0 = DateTime.UtcNow;
            Dreams.Invitar(Owner, Guest, t0);
            Assert.Equal(0, Dreams.Responder(Guest, acepta: false));
            Assert.False(Dreams.EsHuesped(Guest));

            Dreams.Invitar(Owner, Third, t0);
            Assert.Equal(0, Dreams.InvitacionDe(Third, t0 + Dreams.DureeInvitation + TimeSpan.FromSeconds(1)));
            Assert.Equal(0, Dreams.Responder(Third, acepta: true));
            Assert.False(Dreams.EsHuesped(Third));
        });

        [Fact]
        public void Quatre_reveurs_au_plus_et_une_invitation_a_la_fois() => Clean(() =>
        {
            Whole(1);
            Assert.Equal(Dreams.RefusInvitation.SoiMeme, Dreams.Invitar(Owner, Owner));
            Assert.Equal(Dreams.RefusInvitation.SansReve, Dreams.Invitar(Guest, Third));
            Assert.Equal(Dreams.RefusInvitation.Aucun, Dreams.Invitar(Owner, Guest));
            Assert.Equal(Dreams.RefusInvitation.DejaInvite, Dreams.Invitar(Owner, Guest));
            Assert.Equal(Dreams.RefusInvitation.Aucun, Dreams.Invitar(Owner, Third));
            Assert.Equal(Dreams.RefusInvitation.Aucun, Dreams.Invitar(Owner, Fourth));
            Assert.Equal(Dreams.RefusInvitation.Complet, Dreams.Invitar(Owner, Fifth));   // 1 + 3 en attente
            Dreams.Responder(Guest, true);
            Dreams.Responder(Third, true);
            Dreams.Responder(Fourth, true);
            Assert.Equal(Dreams.MaxReveurs, Dreams.SonadoresDe(Owner).Count);
            Assert.Equal(Dreams.RefusInvitation.DejaDansUnReve, Dreams.Invitar(Owner, Guest));
        });

        [Fact]
        public void Sortir_ou_finir_le_reve_rend_chacun_a_lui_meme() => Clean(() =>
        {
            Whole(1);
            Dreams.Invitar(Owner, Guest); Dreams.Responder(Guest, true);
            Dreams.Invitar(Owner, Third); Dreams.Responder(Third, true);
            Assert.True(Dreams.Despedir(Guest));
            Assert.Null(Dreams.De(Guest));
            Assert.Equal(new List<long> { Third }, Dreams.DespedirATodos(Owner));
            Assert.Null(Dreams.De(Third));
            Assert.Equal(new[] { Owner }, Dreams.SonadoresDe(Owner));
        });

        // ─── Ce que voit le jeu ───────────────────────────────────────────

        [Fact]
        public void L_invitation_iyd_porte_le_nom_et_le_delai()
        {
            var f = ProtoMessage.Parse(DreamProtocol.BuildInvitation("Reveur", 60)).Fields;
            Assert.Equal("Reveur", System.Text.Encoding.UTF8.GetString(f.Single(x => x.FieldNumber == 1).BytesValue!));
            Assert.Equal(60, (int)f.Single(x => x.FieldNumber == 2).VarIntValue);
        }

        [Fact]
        public void La_reponse_ixk_vrai_accepte_et_vide_refuse()
        {
            Assert.True(DreamProtocol.ReadInvitationAnswer(new byte[] { 0x08, 0x01 }));
            Assert.False(DreamProtocol.ReadInvitationAnswer(Array.Empty<byte>()));
        }

        [Fact]
        public void L_etat_izg_liste_les_reveurs_au_f5_seulement_a_plusieurs() => Clean(() =>
        {
            var dream = Whole(1);
            Assert.DoesNotContain(ProtoMessage.Parse(DreamProtocol.BuildDreamState(dream)).Fields, f => f.FieldNumber == 5);

            var dreamers = new[] { new DreamProtocol.Dreamer(Owner, "Prueba", 8), new DreamProtocol.Dreamer(Guest, "Invite", 11) };
            var izg = ProtoMessage.Parse(DreamProtocol.BuildDreamState(dream, null, dreamers)).Fields;
            var five = izg.Where(f => f.FieldNumber == 5).ToList();
            Assert.Equal(2, five.Count);
            var second = ProtoMessage.Parse(five[1].BytesValue!).Fields;
            Assert.Equal("Invite", System.Text.Encoding.UTF8.GetString(second.Single(x => x.FieldNumber == 1).BytesValue!));
            Assert.Equal(Guest, (long)second.Single(x => x.FieldNumber == 3).VarIntValue);
            Assert.Equal(11, (int)second.Single(x => x.FieldNumber == 4).VarIntValue);

            // Seul, le f5 ne vient pas même si on le donne : c'est l'izg des captures.
            Assert.DoesNotContain(ProtoMessage.Parse(DreamProtocol.BuildDreamState(dream, null, dreamers.Take(1).ToList())).Fields,
                                  f => f.FieldNumber == 5);
        });

        // ─── Les bribes à chacun ──────────────────────────────────────────

        [Fact]
        public void La_fin_du_reve_verse_les_bribes_a_chaque_reveur() => Rigged((given, noted) =>
        {
            var dream = Whole(2);
            dream.Arena = 0;
            Dreams.Invitar(Owner, Guest); Dreams.Responder(Guest, true);
            var end = dream.Salas.Single(r => r.EsFinal);
            dream.Actual = end.Id;
            var fight = new FightInstance(7_285_001, end.MapaDeLaSala);
            fight.AddMonster(new Fighter { Id = -1, Level = 200, MaxHP = 1000, CurrentHP = 1000, IsMonster = true });
            DreamHandler.OnFightCreated(fight);

            var (_, _, _, ended) = DreamHandler.AfterTheFight(fight, won: true);

            Assert.True(ended);
            Assert.Contains((Owner, 50), given);
            Assert.Contains((Guest, 50), given);
            Assert.Equal(2, given.Count);
            Assert.False(Dreams.EsHuesped(Guest));              // le rêve fini, plus d'invité
            Assert.Null(Dreams.Propio(Owner));
            Assert.True(DreamHandler.PendingFor(Guest) > 0);     // sa ligne de sac et le message 1709
            DreamHandler.ForgetPending(Guest);
        });

        [Fact]
        public void Le_second_joueur_du_combat_reprend_la_decision_du_premier() => Rigged((given, noted) =>
        {
            var dream = Whole(1);
            Dreams.Invitar(Owner, Guest); Dreams.Responder(Guest, true);
            var room = dream.Salas.First(r => r.Fila == 1 && r.Miembros.Count > 0);
            dream.Actual = room.Id;
            var fight = new FightInstance(7_285_002, room.MapaDeLaSala);
            var put = DreamHandler.PutReflections;
            var reflets = new List<(long, int)>();
            DreamHandler.PutReflections = (c, n) => { reflets.Add((c, n)); return Array.Empty<byte[]>(); };
            try
            {
                DreamHandler.AfterTheFight(fight, won: true);                       // le propriétaire
                var guestSession = GameSession.SinSocket();
                guestSession.State.CharacterId = Guest;
                using (SessionContext.Push(guestSession))
                {
                    var (map, _, _, ended) = DreamHandler.AfterTheFight(fight, won: true);   // l'invité
                    Assert.False(ended);
                    Assert.Equal(0, map);
                }
            }
            finally { DreamHandler.PutReflections = put; }
            Assert.Equal(new[] { Owner, Guest }, reflets.Select(r => r.Item1).ToArray());   // les reflets à chacun
        });

        // ─── Le classement ────────────────────────────────────────────────

        [Fact]
        public void Le_classement_range_par_intensite_vague_puis_tour()
        {
            var t = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            var lines = DreamLadder.Rank(new[]
            {
                new DreamLadder.Entry(1, "A", 1, 0, 200, 3, 5, 20, t),
                new DreamLadder.Entry(2, "B", 1, 0, 200, 8, 1, 30, t),
                new DreamLadder.Entry(3, "C", 1, 0, 200, 3, 5, 12, t),
                new DreamLadder.Entry(4, "D", 1, 0, 200, 3, 6, 40, t),
            });
            Assert.Equal(new[] { "B", "D", "C", "A" }, lines.Select(l => l.Name).ToArray());
            Assert.Equal(new[] { 1, 2, 3, 4 }, lines.Select(l => l.Rank).ToArray());
        }

        [Fact]
        public void La_ligne_iqn_suit_les_numeros_lus_dans_le_client()
        {
            var date = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            var f = ProtoMessage.Parse(DreamProtocol.BuildLadderLine(
                new DreamProtocol.LadderLine(3, Owner, "Prueba", 8, 1, 201, 9, 12, 7, date))).Fields;
            Assert.Equal(9, (int)f.Single(x => x.FieldNumber == 2).VarIntValue);     // intensité
            Assert.Equal(3, (int)f.Single(x => x.FieldNumber == 3).VarIntValue);     // rang
            Assert.Equal(7, (int)f.Single(x => x.FieldNumber == 5).VarIntValue);     // tour
            Assert.Equal(12, (int)f.Single(x => x.FieldNumber == 7).VarIntValue);    // vague
            Assert.Equal(date, DateTimeOffset.Parse(System.Text.Encoding.UTF8.GetString(
                f.Single(x => x.FieldNumber == 6).BytesValue!)).UtcDateTime);
            var who = ProtoMessage.Parse(f.Single(x => x.FieldNumber == 4).BytesValue!).Fields;
            Assert.Equal(8, (int)who.Single(x => x.FieldNumber == 3).VarIntValue);   // classe
            Assert.Equal("Prueba", System.Text.Encoding.UTF8.GetString(who.Single(x => x.FieldNumber == 4).BytesValue!));
            Assert.Equal(201, (int)who.Single(x => x.FieldNumber == 6).VarIntValue); // niveau
            Assert.Equal(Owner, (long)who.Single(x => x.FieldNumber == 7).VarIntValue);

            // La ligne du joueur : dans le f2 de l'iqr ; sans ligne, l'iqr est vide.
            Assert.Contains(ProtoMessage.Parse(DreamProtocol.BuildLadderPlayer(
                new DreamProtocol.LadderLine(1, Owner, "P", 1, 0, 1, 1, 1, 1, date))).Fields, x => x.FieldNumber == 2);
            Assert.Empty(DreamProtocol.BuildLadderPlayer(null));
        }

        [Fact]
        public void La_base_du_classement_ne_garde_que_mieux()
        {
            string f = Path.Combine(Path.GetTempPath(), $"ladder-d1b285-{Guid.NewGuid():N}.db");
            var before = DreamLadder.ConnectionString;
            DreamLadder.ConnectionString = $"Data Source={f};Pooling=False";
            try
            {
                var t = DateTime.UtcNow;
                Assert.True(DreamLadder.Record(new DreamLadder.Entry(Owner, "Prueba", 8, 0, 200, 2, 1, 9, t)));
                Assert.False(DreamLadder.Record(new DreamLadder.Entry(Owner, "Prueba", 8, 0, 200, 1, 5, 3, t)));   // moins bien
                Assert.True(DreamLadder.Record(new DreamLadder.Entry(Owner, "Prueba", 8, 0, 200, 2, 1, 6, t)));    // même vague, moins de tours
                Assert.True(DreamLadder.Record(new DreamLadder.Entry(Guest, "Invite", 11, 1, 180, 2, 3, 20, t)));
                var mine = DreamLadder.Of(Owner)!;
                Assert.Equal((2, 2, 1, 6), (mine.Rank, mine.Intensity, mine.Wave, mine.Turn));
                Assert.Equal(new[] { Guest, Owner }, DreamLadder.Top().Select(l => l.CharacterId).ToArray());
                Assert.Single(DreamLadder.Search("inv"));
                Assert.Null(DreamLadder.Of(Third));
            }
            finally
            {
                DreamLadder.ConnectionString = before;
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { File.Delete(f); } catch { }
            }
        }

        // ─── Outils ───────────────────────────────────────────────────────

        private static Dreams.Sueno Whole(int difficulty)
        {
            Interactives.Initialize();
            Dreams.OlvidarTodo();
            var dream = Dreams.Crear(Owner, "Prueba", 200, difficulty, 100, 200);
            for (int band = 2; band <= Dreams.Bands; band++) Dreams.AnadirFranja(dream);
            return dream;
        }

        private static void Clean(Action body)
        {
            try { body(); }
            finally { Dreams.OlvidarTodo(); DatabaseManager.DeleteDream(Owner); }
        }

        /// <summary>Le propriétaire en session, le sac et les succès remplacés par des relevés.</summary>
        private static void Rigged(Action<List<(long, int)>, List<IReadOnlyDictionary<(string, int), long>>> body)
        {
            var given = new List<(long, int)>();
            var noted = new List<IReadOnlyDictionary<(string, int), long>>();
            var put = DreamHandler.PutFragments;
            var note = DreamHandler.NoteCounters;
            DreamHandler.PutFragments = (c, n) => { given.Add((c, n)); return new[] { new byte[] { 1 } }; };
            DreamHandler.NoteCounters = c => { noted.Add(c); return true; };
            var session = GameSession.SinSocket();
            session.State.CharacterId = Owner;
            try
            {
                using (SessionContext.Push(session)) body(given, noted);
            }
            finally
            {
                DreamHandler.PutFragments = put;
                DreamHandler.NoteCounters = note;
                DreamHandler.ForgetPending(Owner);
                DreamHandler.ForgetPending(Guest);
                Dreams.OlvidarTodo();
                DatabaseManager.DeleteDream(Owner);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Google.Protobuf;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Network;
using Astresang.Protocol;
using Astresang.World.Fights;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Étape D1b-141b, failles 22, 23 et 27 de <c>FAILLES.md</c> : un client modifié forge un ordre de
    /// combat pendant SON tour (sort trop loin, sans assez de PA, plus souvent que permis, faux accusé
    /// de séquence, faux « tour vu », deux sorts collés dans le même paquet TCP). Chaque ordre passe par
    /// le vrai aiguillage du combat (<see cref="FightHandler.HandleFightMessageAsync"/>), comme s'il
    /// arrivait du socket ; un témoin montre d'abord qu'un ordre honnête, lui, passe.
    /// </summary>
    /// <remarks>
    /// Le sort d'essai est lu dans la base (<c>SpellLevels</c>) : le premier grade d'un sort de dégâts à 3 PA,
    /// portée 1 à 8, 2 lancers par tour, sans « en ligne », intervalle ni condition de case (6016 au 23/11/2026). Le
    /// combat est monté hors carte réelle (carte 1000) : aucun obstacle, donc la ligne de vue n'entre pas
    /// en jeu ici (elle a ses tests : <c>TrichesRefuseesTests</c>).
    /// </remarks>
    [Collection("Percepteurs")]   // le combat de rejeu est partagé : pas en parallèle avec les tests du percepteur
    public sealed class AttaquesD1b141bCombatTests
    {
        private const long Moi = 10;
        private const int Sort = 6016;
        private const int CaseMoi = 300;

        /// <summary>Les limites du sort d'essai, lues dans la base : (PA, portée min, portée max, par tour).</summary>
        private static (int Pa, int Min, int Max, int ParTour) LimitesDuSort()
        {
            using var c = new Microsoft.Data.Sqlite.SqliteConnection(Astresang.Launcher.Paths.WorldConnectionString);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT APCost, MinRange, MaxRange, MaxCastPerTurn FROM SpellLevels WHERE SpellId = $s AND Grade = 1;";
            q.Parameters.AddWithValue("$s", Sort);
            using var r = q.ExecuteReader();
            Assert.True(r.Read(), $"le sort d'essai {Sort} n'est plus dans la base");
            return (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3));
        }

        /// <summary>Une case à exactement <paramref name="distance"/> de <paramref name="depuis"/>, ou -1.</summary>
        private static int CaseA(int depuis, int distance)
        {
            for (int c = 0; c < 560; c++)
                if (c != depuis && MapGeometry.Distance(depuis, c) == distance) return c;
            return -1;
        }

        /// <summary>Moi (bleu) contre un monstre (rouge) placé à <paramref name="distance"/> cases, et c'est mon tour, confirmé.</summary>
        private static (FightInstance F, Fighter Moi, Fighter Monstre) MonTour(long id, int distance, int pa = 6)
        {
            var f = new FightInstance(id, 1000);
            var moi = new Fighter
            {
                Id = Moi, Level = 10, MaxHP = 500, CurrentHP = 500, MaxAP = pa, CurrentAP = pa, MaxMP = 3, CurrentMP = 3,
                CellId = CaseMoi, SpellIds = new List<int> { Sort },
            };
            f.AddPlayer(moi);
            int caseMonstre = CaseA(CaseMoi, distance);
            Assert.True(caseMonstre >= 0);
            var monstre = new Fighter
            {
                Id = -1, IsMonster = true, MonsterId = 31, Level = 1, MaxHP = 5000, CurrentHP = 5000,
                MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3, CellId = caseMonstre,
            };
            f.AddMonster(monstre);
            f.StartFight();
            for (int i = 0; i < f.TurnOrder.Count * 2 && f.CurrentFighter.Id != Moi; i++) f.NextTurn();
            Assert.Equal(Moi, f.CurrentFighter.Id);
            f.AtenderElTurnoUnaVez(f.RoundNumber, f.CurrentTurnIndex);   // le « tour vu » (jwz) déjà reçu
            moi.CurrentAP = pa;
            return (f, moi, monstre);
        }

        /// <summary>Joue une trame comme si elle arrivait du client du personnage <see cref="Moi"/>.</summary>
        private static async Task RecevoirAsync(FightInstance f, byte[] trame)
        {
            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.CharacterId = Moi;
                session.State.CharacterLevel = 10;
                session.State.IsInFight = true;
                FightHandler.RejeuInstaller(f);
                try
                {
                    await FightHandler.HandleFightMessageAsync(null!, trame, Encoding.UTF8.GetString(trame));
                }
                finally { FightHandler.RejeuRetirer(f); }
            }
        }

        private static (long Qui, int Index, int Ronde, FightState Etat) Tour(FightInstance f)
            => (f.CurrentFighter.Id, f.CurrentTurnIndex, f.RoundNumber, f.State);

        // ─── Faille 22 : sort hors portée, sans PA, trop souvent ───────────────────────────────

        [Fact]
        public async Task Temoin_un_sort_a_portee_avec_ses_PA_passe_et_coute_ses_PA()
        {
            var (pa, _, max, _) = LimitesDuSort();
            var (f, moi, monstre) = MonTour(141201, Math.Min(2, max));

            await RecevoirAsync(f, BancRejeu.TrameDeSort(monstre.CellId, Sort));

            Assert.Equal(6 - pa, moi.CurrentAP);
            Assert.Equal(1, moi.LanzadosEsteTurno.GetValueOrDefault(Sort));
        }

        [Fact]
        public async Task Sort_hors_portee_refuse_sans_couter_ni_toucher()
        {
            var (_, _, max, _) = LimitesDuSort();
            var (f, moi, monstre) = MonTour(141202, max + 3);
            int vie = monstre.CurrentHP;

            await RecevoirAsync(f, BancRejeu.TrameDeSort(monstre.CellId, Sort));

            Assert.Equal(6, moi.CurrentAP);
            Assert.Equal(vie, monstre.CurrentHP);
            Assert.False(moi.LanzadosEsteTurno.ContainsKey(Sort));
        }

        [Fact]
        public async Task Sort_sous_la_portee_minimale_ou_sur_une_case_hors_plateau_refuse()
        {
            var (_, min, _, _) = LimitesDuSort();
            var (f, moi, monstre) = MonTour(141203, 2);

            // Sur sa propre case quand la portée minimale est d'au moins 1, puis une case qui n'existe pas.
            if (min >= 1) await RecevoirAsync(f, BancRejeu.TrameDeSort(moi.CellId, Sort));
            await RecevoirAsync(f, BancRejeu.TrameDeSort(5000, Sort));
            await RecevoirAsync(f, BancRejeu.TrameDeSort(-7, Sort));

            Assert.Equal(6, moi.CurrentAP);
            Assert.False(moi.LanzadosEsteTurno.ContainsKey(Sort));
        }

        [Fact]
        public async Task Sort_sans_assez_de_PA_refuse_et_les_PA_ne_deviennent_jamais_negatifs()
        {
            var (pa, _, _, _) = LimitesDuSort();
            var (f, moi, monstre) = MonTour(141204, 2, pa: pa - 1);
            int vie = monstre.CurrentHP;

            await RecevoirAsync(f, BancRejeu.TrameDeSort(monstre.CellId, Sort));

            Assert.Equal(pa - 1, moi.CurrentAP);
            Assert.Equal(vie, monstre.CurrentHP);
            Assert.False(moi.LanzadosEsteTurno.ContainsKey(Sort));
        }

        [Fact]
        public async Task Sort_d_une_autre_classe_refuse_meme_a_portee()
        {
            var (f, moi, monstre) = MonTour(141205, 2);

            // 161 n'est pas dans la barre du combattant (SpellIds = { 6016 }).
            await RecevoirAsync(f, BancRejeu.TrameDeSort(monstre.CellId, 161));

            Assert.Equal(6, moi.CurrentAP);
            Assert.Empty(moi.LanzadosEsteTurno);
        }

        [Fact]
        public async Task Plus_de_lancers_par_tour_que_permis_refuse_meme_avec_des_PA()
        {
            var (pa, _, _, parTour) = LimitesDuSort();
            Assert.True(parTour > 0);
            int beaucoup = pa * (parTour + 2);
            var (f, moi, monstre) = MonTour(141206, 2, pa: beaucoup);

            for (int i = 0; i < parTour + 2; i++)
                await RecevoirAsync(f, BancRejeu.TrameDeSort(monstre.CellId, Sort));

            Assert.Equal(parTour, moi.LanzadosEsteTurno[Sort]);
            Assert.Equal(beaucoup - pa * parTour, moi.CurrentAP);
        }

        // ─── Faille 27 : plusieurs ordres collés dans un même paquet TCP ──────────────────────

        [Fact]
        public async Task Deux_trames_collees_dans_un_meme_segment_sont_lues_une_par_une_et_intactes()
        {
            byte[] a = BancRejeu.TrameDeSort(301, Sort), b = BancRejeu.TrameDeSort(302, 0);
            using var segment = new MemoryStream();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(segment, a);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(segment, b);
            segment.Position = 0;   // les deux trames arrivent d'un bloc, comme un seul segment TCP

            byte[] lue1 = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(segment);
            byte[] lue2 = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(segment);
            byte[] fin = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(segment);

            Assert.Equal(a, lue1);
            Assert.Equal(b, lue2);
            Assert.Null(fin);
        }

        [Fact]
        public async Task Deux_sorts_envoyes_d_un_coup_sans_PA_pour_deux_un_seul_passe()
        {
            var (pa, _, _, _) = LimitesDuSort();
            var (f, moi, monstre) = MonTour(141207, 2, pa: pa + 1);

            // Les deux ordres arrivent dans le même segment TCP, et on les lance EN MÊME TEMPS sur la
            // même session (pire que la boucle de lecture, qui attend la fin du premier avant de lire le
            // second) : l'aiguillage du combat prend le verrou de la session (UnoCadaVez), le second
            // attend et voit les PA déjà payés par le premier.
            var trame = BancRejeu.TrameDeSort(monstre.CellId, Sort);
            using var segment = new MemoryStream();
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(segment, trame);
            await Astresang.Protocol.NetworkMessage.WriteFrameAsync(segment, trame);
            segment.Position = 0;
            byte[] un = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(segment);
            byte[] deux = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(segment);

            var session = GameSession.SinSocket();
            session.State.CharacterId = Moi;
            session.State.CharacterLevel = 10;
            session.State.IsInFight = true;
            Task Traiter(byte[] t) => Task.Run(async () =>
            {
                using (SessionContext.Push(session))
                    await FightHandler.HandleFightMessageAsync(null!, t, Encoding.UTF8.GetString(t));
            });
            FightHandler.RejeuInstaller(f);
            try { await Task.WhenAll(Traiter(un), Traiter(deux)); }
            finally { FightHandler.RejeuRetirer(f); }

            Assert.Equal(1, moi.LanzadosEsteTurno.GetValueOrDefault(Sort));
            Assert.Equal(1, moi.CurrentAP);
        }

        // ─── Faille 23 : faux identifiants de confirmation ────────────────────────────────────

        /// <summary>Un jti (accusé de séquence) portant l'identifiant choisi par l'attaquant.</summary>
        private static byte[] TrameAccuse(int id)
        {
            using var corps = new MemoryStream();
            using (var o = new CodedOutputStream(corps, leaveOpen: true))
            {
                o.WriteTag(2, WireFormat.WireType.Varint);
                o.WriteInt32(id);
            }
            return NetworkEnvelope.BuildGameNodePacket(Op.Uri(Op.Jti), corps.ToArray());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(int.MaxValue)]
        [InlineData(-1)]
        public async Task Un_faux_accuse_de_sequence_en_plein_combat_ne_change_rien(int id)
        {
            var (f, moi, monstre) = MonTour(141208 + (id & 0xF), 2);
            var avant = Tour(f);
            int pa = moi.CurrentAP, vie = monstre.CurrentHP;

            await RecevoirAsync(f, TrameAccuse(id));

            Assert.Equal(avant, Tour(f));
            Assert.Equal(FightState.Ongoing, f.State);
            Assert.Equal(pa, moi.CurrentAP);
            Assert.Equal(vie, monstre.CurrentHP);
        }

        [Fact]
        public async Task Un_tour_vu_rejoue_ne_rouvre_pas_le_tour_ni_ne_rend_les_PA()
        {
            var (pa, _, _, _) = LimitesDuSort();
            var (f, moi, monstre) = MonTour(141230, 2);
            await RecevoirAsync(f, BancRejeu.TrameDeSort(monstre.CellId, Sort));
            Assert.Equal(6 - pa, moi.CurrentAP);
            var avant = Tour(f);

            // Le jwz (« le tour est affiché ») renvoyé à volonté : le tour est déjà ouvert, rien ne bouge.
            for (int i = 0; i < 3; i++)
                await RecevoirAsync(f, Encoding.UTF8.GetBytes("type.ankama.com/jwz"));

            Assert.Equal(avant, Tour(f));
            Assert.Equal(6 - pa, moi.CurrentAP);
            Assert.False(f.TurnAwaitingConfirmation);
        }
    }
}

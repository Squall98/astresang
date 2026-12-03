using System.Net;
using System.Net.Sockets;
using System.Text;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    // Les cartes, les interactifs et les donjons ont des caches partagés que plusieurs collections initialisent.
    // Le guet change aussi son horloge pendant le test réseau.
    [CollectionDefinition(Nom, DisableParallelization = true)]
    public sealed class CombatsReseauCollection
    {
        public const string Nom = "Combats réseau";
    }

    [Collection(CombatsReseauCollection.Nom)]
    public sealed class ArriveeDesVaguesTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Les_renforts_arrivent_dans_une_sequence_avant_la_frise(bool areneVidee)
        {
            long joueur = areneVidee ? 99014701 : 99014702;
            var fight = new FightInstance(joueur, 153879300);
            fight.SetPlacementCells(new[] { 286, 298 }, new[] { 411, 424, 439 });
            fight.AddPlayer(new Fighter { Id = joueur, MaxHP = 100, CurrentHP = 100 });
            var premier = new Fighter { Id = -1, IsMonster = true, MaxHP = 100, CurrentHP = 100 };
            fight.AddMonster(premier);
            fight.StartFight();
            if (areneVidee) premier.CurrentHP = 0;

            var plan = new Vagues.Donjon
            {
                AvanceSiVidee = areneVidee,
                InvulnerableALArrivee = true,
                Liste = new()
                {
                    new Vagues.Vague { Numero = 1, Ronde = 1 },
                    new Vagues.Vague { Numero = 2, Ronde = 2, Base = new() { 971, 972 } },
                },
                Allies = new() { new Vagues.Allie(971, 1, 2) },
            };

            MobSpawnManager.EnsureMonsterData();
            var trames = await CapturerAsync(fight, joueur, async session =>
            {
                Vagues.Commencer(fight.FightId, plan, 1);
                try
                {
                    await FightHandler.PassTurnAsync(session.Stream!);
                    if (!areneVidee) await FightHandler.PassTurnAsync(session.Stream!);
                }
                finally { Vagues.Oublier(fight.FightId); }
            });

            var renforts = fight.Rojo.Skip(1).Append(Assert.Single(fight.Azul, f => f.IsMonster)).ToArray();
            Assert.Equal(3, renforts.Length);
            VerifierLesRenforts(trames, renforts, premier.Id, joueur);
        }

        [Fact]
        public async Task La_Fin_du_reve_annonce_chaque_renfort_avant_la_frise()
        {
            const long joueur = 99015401;
            Interactives.Initialize();
            MobSpawnManager.EnsureMonsterData();
            var reve = Dreams.Crear(joueur, "Essai", 200, 2, 100, 200);
            try { await VerifierLaFinDuReveAsync(reve); }
            finally { Dreams.Olvidar(joueur); }
        }

        private static async Task VerifierLaFinDuReveAsync(Dreams.Sueno reve)
        {
            long joueur = reve.CharacterId;
            for (int bande = 2; bande <= Dreams.Bands; bande++) Dreams.AnadirFranja(reve);
            var finale = Assert.Single(reve.Salas, r => r.EsFinal);
            reve.Actual = finale.Id;

            var fight = new FightInstance(joueur, finale.MapaDeLaSala);
            fight.SetPlacementCells(new[] { 286 }, new[] { 411, 424, 439, 447, 450 });
            fight.AddPlayer(new Fighter { Id = joueur, Initiative = 1000, MaxHP = 100, CurrentHP = 100 });
            var premier = new Fighter { Id = -1, IsMonster = true, Level = 200, MaxHP = 100, CurrentHP = 100 };
            fight.AddMonster(premier);
            fight.StartFight();

            var trames = await CapturerAsync(fight, joueur, async session =>
            {
                try
                {
                    DreamHandler.OnFightCreated(fight);
                    Assert.Equal(250, premier.Level);
                    premier.CurrentHP = 0;
                    await FightHandler.PassTurnAsync(session.Stream!);
                }
                finally { DreamHandler.AfterTheFight(fight, won: true); }
            });
            var renforts = fight.Rojo.Skip(1).Where(f => !f.EsInvocado).ToArray();
            Assert.Equal(4, renforts.Length);
            const int niveauVague = 255;
            var annonce = ConnectionProtocol.BuildNotice(CommandTexts.Get("dream.wave", 2, niveauVague));
            Assert.Single(trames, t => t.Code == Op.Lqn && t.Corps.SequenceEqual(annonce));
            Assert.All(renforts, f =>
            {
                // La vague ne réduit jamais le niveau de base d'un monstre tiré au sort.
                var modele = MobSpawnManager.Monstres.Single(m => m.Id == f.MonsterId);
                int niveauGrade = DatabaseManager.GetMonsterGradeStats(f.MonsterId, f.GradeIndex)?.Level
                    ?? modele.Grades[f.GradeIndex].Level;
                Assert.Equal(Math.Max(niveauVague, niveauGrade), f.Level);
            });
            VerifierLesRenforts(trames, renforts, premier.Id, joueur);
        }

        [Fact]
        public async Task L_invocation_du_glyphe_de_debut_de_tour_est_dans_la_sequence_du_glyphe()
        {
            const long joueur = 99015402;
            var fight = new FightInstance(joueur, 153879300);
            fight.SetPlacementCells(new[] { 286 }, new[] { 411 });
            var victime = new Fighter { Id = joueur, Initiative = 1000, MaxHP = 100, CurrentHP = 100 };
            var auteur = new Fighter { Id = -1, IsMonster = true, MaxHP = 100, CurrentHP = 100 };
            fight.AddPlayer(victime);
            fight.AddMonster(auteur);
            fight.StartFight();
            // Le glyphe posé par 5776 appelle le grade 4 de 5704 : invocation 181 du modèle 4043.
            fight.Poner(new Glifo(auteur.Id, new[] { victime.CellId }, 5704, 4,
                color: 0, caducaEnRonda: 0, mascara: "g,G", cuando: Disparo.AlEmpezarElTurno));

            var trames = await CapturerAsync(fight, joueur, session => FightHandler.ConfirmAsync(session.Stream!));
            var invocation = Assert.Single(trames, t => EstAction(t, FightProtocol.Invoca));
            var glyphe = Assert.Single(trames, t => EstAction(t, FightProtocol.StartedTurnOnGlyph));
            var debut = Assert.Single(trames, t => t.Code == Op.Jto && Nombre(t.Corps, 2) == FightProtocol.GlyphSequence);
            var fin = Assert.Single(trames, t => t.Code == Op.Jwi && Nombre(t.Corps, 3) == FightProtocol.GlyphSequence);
            Assert.Equal(joueur, Nombre(debut.Corps, 1));
            Assert.Equal(joueur, Nombre(fin.Corps, 2));
            Assert.Equal(auteur.Id, Nombre(invocation.Corps, 3));
            Assert.True(trames.IndexOf(debut) < trames.IndexOf(glyphe));
            Assert.True(trames.IndexOf(glyphe) < trames.IndexOf(invocation));
            Assert.True(trames.IndexOf(invocation) < trames.IndexOf(fin), "La séquence doit encore être ouverte à l'arrivée du jwe 181.");
            var renfort = Assert.Single(fight.Rojo, f => f.EsInvocado);
            Assert.True(renfort.IsAlive);
            Assert.Equal(4043, renfort.MonsterId);
        }

        [Theory]
        [InlineData(false, true, 95, 0, 0)]
        [InlineData(false, false, 445, 1, -4)]
        [InlineData(true, true, 95, 0, 0)]
        [InlineData(true, false, 445, 1, -4)]
        public async Task Le_bandeau_du_combat_recoit_la_sous_zone_et_les_coordonnees(
            bool reprise, bool areneConnue, int sousZone, int x, int y)
        {
            const long joueur = 99015403, carte = 99015404, arene = 99015405;
            var cartes = MapManager.Maps;
            MapManager.Maps = new() { [carte] = new() { MapId = carte, SubAreaId = 445, PosX = 1, PosY = -4 } };
            if (areneConnue) MapManager.Maps[arene] = new() { MapId = arene, SubAreaId = 95 };
            try
            {
                var fight = new FightInstance(joueur, carte, arene);
                var trames = await CapturerAsync(fight, joueur, session => reprise
                    ? FightHandler.ResumeForOneAsync(session.Stream!, fight)
                    : FightHandler.SendPreparationAsync(session.Stream!, fight));
                var jrk = Assert.Single(trames, t => t.Code == Op.Jrk).Corps;
                Assert.Equal(arene, Nombre(jrk, 4));
                Assert.Equal(sousZone, Nombre(jrk, 2));
                Assert.Equal(x, NombreOuZero(Bloc(jrk, 3), 1));
                Assert.Equal(y, NombreOuZero(Bloc(jrk, 3), 2));
            }
            finally { MapManager.Maps = cartes; }
        }

        private static async Task<List<(string Code, byte[] Corps)>> CapturerAsync(
            FightInstance fight, long joueur, Func<GameSession, Task> jouer)
        {
            using var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
            using var serveur = await ecoute.AcceptTcpClientAsync();
            var session = new GameSession(serveur.GetStream());
            session.State.CharacterId = joueur;
            session.State.IsInFight = true;
            session.State.FightId = fight.FightId;

            Assert.True(SessionRegistry.Register(session));
            FightHandler.RejeuInstaller(fight);
            var trames = new List<(string Code, byte[] Corps)>();
            try
            {
                using (SessionContext.Push(session)) await jouer(session);
                serveur.Client.Shutdown(SocketShutdown.Send);
                var flux = client.GetStream();
                while (await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux).WaitAsync(TimeSpan.FromSeconds(5)) is { } trame)
                {
                    var message = ProtoMessage.Parse(Bloc(Bloc(trame, 1), 1));
                    string type = Encoding.UTF8.GetString(message.Fields.Single(f => f.FieldNumber == 1).BytesValue);
                    trames.Add((type[(type.LastIndexOf('/') + 1)..],
                        message.Fields.SingleOrDefault(f => f.FieldNumber == 2)?.BytesValue ?? Array.Empty<byte>()));
                }
            }
            finally
            {
                fight.CancelTurnTimer();
                SessionRegistry.Unregister(session);
                FightHandler.RejeuRetirer(fight);
            }

            return trames;
        }

        private static void VerifierLesRenforts(List<(string Code, byte[] Corps)> trames,
            Fighter[] renforts, long premier, long joueur)
        {
            Assert.All(renforts, f => Assert.False(f.EsInvocado));

            var idsRenforts = renforts.Select(f => f.Id).ToHashSet();
            int[] apparitions = Enumerable.Range(0, trames.Count)
                .Where(i => EstAction(trames[i], FightProtocol.Invoca) && idsRenforts.Contains(IdInvoque(trames[i].Corps)))
                .ToArray();
            Assert.Equal(renforts.Length, apparitions.Length);

            for (int i = 0; i < renforts.Length; i++)
            {
                var renfort = renforts[i];
                int index = apparitions[i];
                byte[] annonce = trames[index].Corps;
                Assert.Equal(renfort.Id, IdInvoque(annonce));

                long source = renfort.TeamId == FightInstance.Rojos ? premier : joueur;
                Assert.Equal(source, Nombre(annonce, 3));
                var debut = trames[index - 1];
                Assert.Equal(Op.Jto, debut.Code);
                Assert.Equal(source, Nombre(debut.Corps, 1));
                Assert.Equal(FightProtocol.ActionSequence, Nombre(debut.Corps, 2));

                var frise = trames[index + 1];
                Assert.Equal(Op.Jzu, frise.Code);
                var idsFrise = ProtoMessage.Parse(frise.Corps).Fields
                    .Select(f => Nombre(Bloc(f.BytesValue, 3), 2)).ToArray();
                Assert.Contains(joueur, idsFrise);
                Assert.All(renforts.Take(i + 1), f => Assert.Contains(f.Id, idsFrise));

                var fin = trames[index + 2];
                Assert.Equal(Op.Jwi, fin.Code);
                Assert.Equal(source, Nombre(fin.Corps, 2));
                Assert.Equal(FightProtocol.ActionSequence, Nombre(fin.Corps, 3));
                Assert.True(Nombre(fin.Corps, 1) > 0);
            }
        }

        private static bool EstAction((string Code, byte[] Corps) trame, int action)
            => trame.Code == Op.Jwe && Nombre(trame.Corps, 14) == action;

        private static long IdInvoque(byte[] corps)
            => Nombre(Bloc(Bloc(Bloc(Bloc(Bloc(corps, 1), 1), 1), 1), 4), 3);

        private static byte[] Bloc(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.Single(f => f.FieldNumber == champ).BytesValue;

        private static long Nombre(byte[] corps, int champ)
            => (long)ProtoMessage.Parse(corps).Fields.Single(f => f.FieldNumber == champ).VarIntValue;

        private static long NombreOuZero(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.SingleOrDefault(f => f.FieldNumber == champ)?.VarIntValue ?? 0;
    }
}

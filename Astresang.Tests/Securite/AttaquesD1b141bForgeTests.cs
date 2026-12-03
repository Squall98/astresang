using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Forge;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;
using Effect = Astresang.Server.Managers.Equipment.ItemEffect;

namespace Astresang.Tests.Securite
{
    /// <summary>
    /// Étape D1b-141b, faille 10 de <c>FAILLES.md</c> (forgemagie / brisage, coupure de connexion en plein
    /// geste) : le jeu se coupe après 0, 1, 2… messages reçus du serveur, au milieu d'un brisage ou d'une
    /// rune. Le serveur doit finir le geste ou ne rien faire : jamais l'objet gardé ET les runes données
    /// (duplication), jamais l'objet perdu SANS les runes, jamais la rune gardée ET l'objet forgé.
    /// </summary>
    /// <remarks>
    /// La coupure est un vrai socket dont l'écriture casse après N trames (<see cref="CoupeApres"/>) ;
    /// <c>NetworkMessage</c> jette alors en silence ce qui suit, et le geste se termine en base. Même banc que
    /// <c>ForgePileTests</c> (base de l'atelier, personnage d'essai vidé avant et après).
    /// </remarks>
    [Collection("forgemagic")]
    public sealed class AttaquesD1b141bForgeTests : IDisposable
    {
        private const int Force = 118;
        private const int Ceinture = 990_141_001, RuneFo = 990_141_002;
        private const long Perso = 9_141_000_001;
        private readonly List<IDisposable> _a_fermer = new();

        /// <summary>Un socket réel dont la (N+1)-ième écriture casse, comme un jeu fermé en plein geste.</summary>
        private sealed class CoupeApres : NetworkStream
        {
            private int _reste;
            public int Ecrites { get; private set; }
            public CoupeApres(Socket s, int n) : base(s, ownsSocket: false) => _reste = n;

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
            {
                if (Interlocked.Decrement(ref _reste) < 0) throw new IOException("jeu coupé (essai D1b-141b)");
                Ecrites++;
                return base.WriteAsync(buffer, offset, count, token);
            }
        }

        private static void Modeles()
        {
            Forgemagic.Declare(Force, 1);
            ForgeServeur.DeclarerFamilles(new Dictionary<int, int[]> { [Force] = new[] { 1, 3, 10 } });
            Forgemagic.Declare(new Forgemagic.Template
            {
                Gid = Ceinture, Level = 100, Type = 10,
                Lines = new List<Forgemagic.TemplateLine> { new(Force, 10, 40, 0) },
            });
            Forgemagic.Declare(new Forgemagic.Template
            {
                Gid = RuneFo, Level = 1, Type = Forgemagic.RuneType,
                Lines = new List<Forgemagic.TemplateLine> { new(Force, 1, 1, 0) },
            });
            // Les runes de base des BreakingTests (même collection), plus celle de la force de l'essai.
            Breaking.Declare(
                new Forgemagic.Rune(7448, 174, 10), new Forgemagic.Rune(1525, 123, 1),
                new Forgemagic.Rune(11637, 752, 1), new Forgemagic.Rune(11661, 424, 1),
                new Forgemagic.Rune(1524, 119, 1), new Forgemagic.Rune(1521, 124, 1),
                new Forgemagic.Rune(1522, 126, 1), new Forgemagic.Rune(RuneFo, Force, 1));
        }

        private static void Vider()
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "DELETE FROM CharacterItems WHERE CharacterId = $p";
            t.Parameters.AddWithValue("$p", Perso);
            t.ExecuteNonQuery();
        }

        public AttaquesD1b141bForgeTests() => Vider();

        public void Dispose()
        {
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            Vider();
        }

        /// <summary>Une session de jeu sur un vrai socket qui casse après <paramref name="n"/> trames.</summary>
        private (GameSession Session, CoupeApres Flux) Session(int n)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            // Le jeu lit tout ce qui arrive, pour que les écritures permises ne bloquent jamais.
            _ = Task.Run(async () => { try { var b = new byte[65536]; while (await client.GetStream().ReadAsync(b) > 0) { } } catch { } });
            var flux = new CoupeApres(serveur.Client, n);
            var s = new GameSession(flux);
            s.BindAccount(Perso, 1);
            s.State.CharacterId = Perso;
            s.State.ForgeGod = true;   // chaque rune entre : le test regarde la base, pas le hasard
            return (s, flux);
        }

        private static long Objet(int gid, int quantite, string effets)
        {
            long uid = DatabaseManager.NextItemUid();
            Assert.True(DatabaseManager.InsertCharacterItem(uid, Perso, gid, quantite, Equipment.Bag, effets));
            Equipment.Add(uid, gid, quantite, Equipment.Bag, effets);
            return uid;
        }

        private static int EnBase(int gid)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT COALESCE(SUM(Quantity), 0) FROM CharacterItems WHERE CharacterId = $p AND Gid = $g";
            t.Parameters.AddWithValue("$p", Perso);
            t.Parameters.AddWithValue("$g", gid);
            return Convert.ToInt32(t.ExecuteScalar());
        }

        private static string EffetsEnBase(long uid)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Effects FROM CharacterItems WHERE CharacterId = $p AND Uid = $u";
            t.Parameters.AddWithValue("$p", Perso);
            t.Parameters.AddWithValue("$u", uid);
            return t.ExecuteScalar() as string ?? "";
        }

        private static string Effets(int force) => Forgemagic.Serialize(new List<Effect> { new(Force, force, 0, 0) });

        public static IEnumerable<object[]> Coupures()
            => new[] { 0, 1, 2, 3, 4, 5, 6, 8, 12, int.MaxValue }.Select(n => new object[] { n });

        [Theory]
        [MemberData(nameof(Coupures))]
        public async Task Brisage_coupe_en_plein_geste_ni_duplication_ni_perte(int coupure)
        {
            Modeles();
            var (s, flux) = Session(coupure);
            using (SessionContext.Push(s))
            {
                long pile = Objet(Ceinture, 2, Effets(40));
                s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 181, Breaker = true };
                s.State.Workshop.Slots.Add((pile, 2));

                await WorkshopHandler.BreakAsync(flux, ConnectionProtocol.Push(Op.Kbj, Pb.New().Var(2, 1).Build()));

                // Le geste est allé au bout, quel que soit le moment de la coupure : les 2 ceintures
                // brisées ET des runes reçues. Jamais l'un sans l'autre.
                int ceintures = EnBase(Ceinture), runes = EnBase(RuneFo);
                Assert.Equal(0, ceintures);
                Assert.True(runes > 0, $"coupure après {coupure} trame(s) : ceintures brisées mais aucune rune");
                Assert.Null(Equipment.ByUid(pile));
            }
        }

        [Theory]
        [MemberData(nameof(Coupures))]
        public async Task Rune_coupee_en_plein_geste_payee_si_et_seulement_si_l_objet_est_forge(int coupure)
        {
            Modeles();
            var (s, flux) = Session(coupure);
            using (SessionContext.Push(s))
            {
                string avant = Effets(15);
                long objet = Objet(Ceinture, 1, avant);
                long runes = Objet(RuneFo, 3, "[]");
                s.State.Workshop = new WorkshopHandler.Bench
                {
                    ElementId = 1, SkillId = 164, Magus = true, Item = objet, RuneSlot = (runes, false),
                };

                await WorkshopHandler.CraftAsync(flux, ConnectionProtocol.Push(Op.Kep, Pb.New().Var(1, 1).Var(2, 1).Build()));

                bool forge = EffetsEnBase(objet) != avant;
                int restantes = EnBase(RuneFo);
                Assert.True(forge, $"coupure après {coupure} trame(s) : l'objet n'a pas été forgé");
                Assert.Equal(2, restantes);               // une rune payée, pas zéro, pas deux
                Assert.Equal(1, EnBase(Ceinture));        // l'objet ni perdu ni doublé
            }
        }
    }
}

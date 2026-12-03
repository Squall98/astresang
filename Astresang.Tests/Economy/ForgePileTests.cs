using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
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

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-101 (défaut vu au rejeu final D1a-78) : poser 1 objet d'une pile sur la table de forgemagie
    /// (<c>kcr { f1: 1, f2: uid }</c>) mettait la ligne entière sur la table ; chaque rune réécrivait toute la pile
    /// (« Fusionner tout » : 3 ceintures forgées pour le prix d'une). Maintenant la première rune sépare l'objet
    /// forgé (la ligne garde 1) et le reste repart au sac avec ses effets d'avant la pose (<see cref="PileSurLaTable"/>).
    /// </summary>
    [Collection("forgemagic")]
    public sealed class ForgePileTests : IDisposable
    {
        private const int Force = 118;
        private const int Ceinture = 990_101_001, RuneFo = 990_101_002;
        private const long Perso = 9_101_000_001;
        private const string Origine = "[[118,10,0,0]]";
        private readonly List<IDisposable> _a_fermer = new();

        // ─── 1. La séparation en base (base à part) ─────────────────────────────────────────

        private sealed class Base : IDisposable
        {
            private readonly string _dossier = Path.Combine(Path.GetTempPath(), "d1b101-" + Guid.NewGuid().ToString("N"));
            public string Connexion { get; }

            public Base(string lignes)
            {
                Directory.CreateDirectory(_dossier);
                Connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
                Sql(@"CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                          Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                      INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES " + lignes + ";");
            }

            public void Sql(string sql)
            {
                using var c = new SqliteConnection(Connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = sql;
                t.ExecuteNonQuery();
            }

            public List<(long Uid, int Quantite, string Effets)> Lignes(int gid)
            {
                using var c = new SqliteConnection(Connexion);
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = $"SELECT Uid, Quantity, Effects FROM CharacterItems WHERE Gid = {gid} ORDER BY Uid";
                using var r = t.ExecuteReader();
                var l = new List<(long, int, string)>();
                while (r.Read()) l.Add((r.GetInt64(0), r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)));
                return l;
            }

            public void Dispose()
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void Une_pile_de_3_garde_1_objet_et_le_reste_repart_sur_une_ligne_neuve_avec_ses_effets_d_origine()
        {
            using var b = new Base($"(1, 5, {Ceinture}, 3, 63, '[[118,10,0,0],[-2,0,0,0,\"v=1;c=0\"]]')");
            var s = PileSurLaTable.Separer(b.Connexion, 1, 5, Ceinture, 3, Origine, regrouper: true, uidNeuf: 99);

            Assert.NotNull(s);
            Assert.False(s!.Reste.Regroupe);
            Assert.Equal(99, s.Reste.Uid);
            var lignes = b.Lignes(Ceinture);
            Assert.Equal(2, lignes.Count);
            Assert.Equal((5L, 1), (lignes[0].Uid, lignes[0].Quantite));          // l'objet posé : seul
            Assert.Equal((99L, 2, Origine), lignes[1]);                          // le reste : intact
            Assert.Equal(3, lignes.Sum(l => l.Quantite));
        }

        [Fact]
        public void Le_reste_rejoint_la_pile_identique_du_sac_mais_jamais_la_ligne_posee()
        {
            using var b = new Base($"(1, 5, {Ceinture}, 3, 63, '{Origine}'), (1, 7, {Ceinture}, 6, 63, '{Origine}'), (2, 8, {Ceinture}, 4, 63, '{Origine}')");
            var s = PileSurLaTable.Separer(b.Connexion, 1, 5, Ceinture, 3, Origine, regrouper: true, uidNeuf: 99);

            Assert.True(s!.Reste.Regroupe);
            Assert.Equal((7L, 8), (s.Reste.Uid, s.Reste.Total));
            var lignes = b.Lignes(Ceinture);
            Assert.Equal(new[] { (5L, 1), (7L, 8), (8L, 4) }, lignes.Select(l => (l.Uid, l.Quantite)));   // l'autre perso n'est pas touché

            // Regroupement coupé : une ligne neuve.
            using var b2 = new Base($"(1, 5, {Ceinture}, 3, 63, '{Origine}'), (1, 7, {Ceinture}, 6, 63, '{Origine}')");
            var s2 = PileSurLaTable.Separer(b2.Connexion, 1, 5, Ceinture, 3, Origine, regrouper: false, uidNeuf: 99);
            Assert.False(s2!.Reste.Regroupe);
            Assert.Equal(new[] { (5L, 1), (7L, 6), (99L, 2) }, b2.Lignes(Ceinture).Select(l => (l.Uid, l.Quantite)));
        }

        [Fact]
        public void Rien_n_est_ecrit_pour_un_objet_seul_ou_une_ligne_qui_a_change()
        {
            using var b = new Base($"(1, 5, {Ceinture}, 3, 63, '{Origine}'), (1, 6, {Ceinture}, 1, 63, '{Origine}'), (1, 9, {Ceinture}, 3, 2, '{Origine}')");
            Assert.Null(PileSurLaTable.Separer(b.Connexion, 1, 6, Ceinture, 1, Origine, true, 99));   // un seul : rien à séparer
            Assert.Null(PileSurLaTable.Separer(b.Connexion, 1, 5, Ceinture, 4, Origine, true, 99));   // la quantité a changé
            Assert.Null(PileSurLaTable.Separer(b.Connexion, 1, 9, Ceinture, 3, Origine, true, 99));   // porté, pas dans le sac
            Assert.Equal(new[] { (5L, 3), (6L, 1), (9L, 3) }, b.Lignes(Ceinture).Select(l => (l.Uid, l.Quantite)));
        }

        [Fact]
        public void Le_reste_prend_les_effets_d_avant_la_pose_seulement_pour_la_meme_ligne()
        {
            var actuels = new List<Effect> { new(Force, 10, 0, 0), new(ForgeServeur.EtatEffet, 0, 0, 0, "v=1;c=0") };
            Assert.Equal(Origine, PileSurLaTable.EffetsDuReste(5, (5, Origine), actuels));
            Assert.Equal(Forgemagic.Serialize(actuels), PileSurLaTable.EffetsDuReste(5, (6, Origine), actuels));
            Assert.Equal(Forgemagic.Serialize(actuels), PileSurLaTable.EffetsDuReste(5, null, actuels));
        }

        // ─── 2. La table de forgemagie, de bout en bout (base de l'atelier, personnage d'essai) ──────

        private static void Modeles()
        {
            Forgemagic.Declare(Force, 1);
            ForgeServeur.DeclarerFamilles(new Dictionary<int, int[]> { [Force] = new[] { 1, 3, 10 } });
            Forgemagic.Declare(new Forgemagic.Template
            {
                Gid = Ceinture, Level = 100, Type = 10,
                Lines = new List<Forgemagic.TemplateLine> { new(Force, 10, 20, 0) },
            });
            Forgemagic.Declare(new Forgemagic.Template
            {
                Gid = RuneFo, Level = 1, Type = Forgemagic.RuneType,
                Lines = new List<Forgemagic.TemplateLine> { new(Force, 1, 1, 0) },
            });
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

        public ForgePileTests() => Vider();

        public void Dispose()
        {
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            Vider();
        }

        private (NetworkStream Serveur, NetworkStream Client) Tuyau()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            return (serveur.GetStream(), client.GetStream());
        }

        /// <summary>Un objet dans le sac du personnage d'essai, en base et en mémoire.</summary>
        private static long Objet(int gid, int quantite, string effets)
        {
            long uid = DatabaseManager.NextItemUid();
            Assert.True(DatabaseManager.InsertCharacterItem(uid, Perso, gid, quantite, Equipment.Bag, effets));
            Equipment.Add(uid, gid, quantite, Equipment.Bag, effets);
            return uid;
        }

        private static List<(long Uid, int Quantite, string Effets)> EnBase(int gid)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT Uid, Quantity, Effects FROM CharacterItems WHERE CharacterId = $p AND Gid = $g ORDER BY Uid";
            t.Parameters.AddWithValue("$p", Perso);
            t.Parameters.AddWithValue("$g", gid);
            using var r = t.ExecuteReader();
            var l = new List<(long, int, string)>();
            while (r.Read()) l.Add((r.GetInt64(0), r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2)));
            return l;
        }

        /// <summary>Les opcodes des trames reçues par le jeu, jusqu'à un silence.</summary>
        private static async Task<List<(string Op, byte[] Trame)>> Recu(NetworkStream client)
        {
            var l = new List<(string, byte[])>();
            while (true)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(client);
                if (await Task.WhenAny(lecture, Task.Delay(700)) != lecture) return l;
                byte[] trame = await lecture;
                string texte = Encoding.ASCII.GetString(trame);
                int i = texte.IndexOf(ConnectionProtocol.UriPrefix, StringComparison.Ordinal);
                string op = i < 0 ? "?" : new string(texte.Skip(i + ConnectionProtocol.UriPrefix.Length).TakeWhile(char.IsLetter).ToArray());
                l.Add((op, trame));
            }
        }

        /// <summary>uid et quantité d'un ivj : { f3 { f2 uid, f3 quantité } }.</summary>
        private static (long Uid, int Quantite) Ivj(byte[] trame)
        {
            byte[]? ivj = ConnectionProtocol.ReadPayload(trame, Op.Ivj);
            if (ivj == null) return (0, 0);
            var f3 = ProtoMessage.Parse(ProtoMessage.Parse(ivj).Fields.Single(f => f.FieldNumber == 3).BytesValue).Fields;
            return ((long)f3.Single(f => f.FieldNumber == 2).VarIntValue, (int)f3.Single(f => f.FieldNumber == 3).VarIntValue);
        }

        private (GameSession Session, NetworkStream Client) Forgemage()
        {
            var (serveur, client) = Tuyau();
            var s = new GameSession(serveur);
            s.BindAccount(Perso, 1);
            s.State.CharacterId = Perso;
            s.State.ForgeGod = true;          // chaque rune entre : le test regarde la pile, pas le hasard
            return (s, client);
        }

        private static string Prepare => Forgemagic.Serialize(new List<Effect> { new(Force, 10, 0, 0), new(ForgeServeur.EtatEffet, 0, 0, 0, "v=1;c=0;n=0;b=0;u=0.5;x=;j=118:10") });

        [Fact]
        public async Task Fusionner_tout_sur_1_objet_d_une_pile_de_3_ne_forge_que_lui()
        {
            Modeles();
            var (s, client) = Forgemage();
            using (SessionContext.Push(s))
            {
                long pile = Objet(Ceinture, 3, Prepare);            // la pile, déjà préparée à la pose
                long runes = Objet(RuneFo, 5, "[]");
                s.State.Workshop = new WorkshopHandler.Bench
                {
                    ElementId = 1, SkillId = 164, Magus = true, Item = pile,
                    PileAvantLaPose = (pile, Origine), RuneSlot = (runes, false),
                };

                await WorkshopHandler.CountAsync(s.Stream!, ConnectionProtocol.Push(Op.Kdx, Pb.New().Var(1, 3).Build()));
                await WorkshopHandler.CraftAsync(s.Stream!, ConnectionProtocol.Push(Op.Kep, Pb.New().Var(1, 1).Var(2, 1).Build()));

                var ceintures = EnBase(Ceinture);
                Assert.Equal(3, ceintures.Sum(c => c.Quantite));                          // aucune perdue, aucune en plus
                var forgee = ceintures.Single(c => c.Uid == pile);
                Assert.Equal(1, forgee.Quantite);                                         // 1 forgée, toujours sur la table
                Assert.Equal(13, Equipment.ParseEffects(forgee.Effets).Where(e => e.Effect == Force && e.Text == null).Sum(e => e.Value));
                var reste = ceintures.Single(c => c.Uid != pile);
                Assert.Equal((2, Origine), (reste.Quantite, reste.Effets));               // 2 intactes au sac
                Assert.Equal(2, EnBase(RuneFo).Single().Quantite);                        // 3 runes payées, pas 9

                Assert.Equal(1, Equipment.ByUid(pile)!.Quantity);
                Assert.Equal(2, Equipment.ByUid(reste.Uid)!.Quantity);
                Assert.Equal(pile, s.State.Workshop!.Item);
                Assert.Null(s.State.Workshop.PileAvantLaPose);

                // Le jeu : la ligne posée passe à 1 (ivj), le reste arrive en ligne neuve (iua), une seule fois.
                var recu = await Recu(client);
                int ivj = recu.FindIndex(r => r.Op == Op.Ivj && Ivj(r.Trame) == (pile, 1));
                Assert.True(ivj >= 0, "ivj de la ligne posée");
                Assert.Single(recu, r => r.Op == Op.Iua);
                Assert.True(recu.FindIndex(r => r.Op == Op.Iua) > ivj);
                Assert.True(recu.FindIndex(r => r.Op == Op.Kdr) > ivj);                     // séparée avant le premier résultat
            }
        }

        [Fact]
        public async Task Une_rune_sur_un_objet_seul_ne_cree_aucune_ligne()
        {
            Modeles();
            var (s, client) = Forgemage();
            using (SessionContext.Push(s))
            {
                long seul = Objet(Ceinture, 1, Prepare);
                long runes = Objet(RuneFo, 2, "[]");
                s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 164, Magus = true, Item = seul, RuneSlot = (runes, false) };

                await WorkshopHandler.CraftAsync(s.Stream!, ConnectionProtocol.Push(Op.Kep, Pb.New().Var(1, 1).Var(2, 1).Build()));

                Assert.Equal((seul, 1), EnBase(Ceinture).Select(c => (c.Uid, c.Quantite)).Single());
                Assert.Equal(1, EnBase(RuneFo).Single().Quantite);
                Assert.DoesNotContain(await Recu(client), r => r.Op == Op.Iua);
            }
        }

        [Fact]
        public async Task Retirer_de_la_table_une_pile_posee_sans_rune_ne_la_coupe_pas()
        {
            Modeles();
            var (s, client) = Forgemage();
            using (SessionContext.Push(s))
            {
                long pile = Objet(Ceinture, 3, Prepare);
                s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 164, Magus = true, Item = pile, PileAvantLaPose = (pile, Origine) };

                await WorkshopHandler.MoveAsync(s.Stream!, ConnectionProtocol.Push(Op.Kcr, Pb.New().Var(1, -1).Var(2, pile).Build()));

                Assert.Equal(0, s.State.Workshop!.Item);
                Assert.Null(s.State.Workshop.PileAvantLaPose);
                Assert.Equal((pile, 3), EnBase(Ceinture).Select(c => (c.Uid, c.Quantite)).Single());
                var recu = await Recu(client);
                Assert.Contains(recu, r => r.Op == Op.Kfs);
                Assert.DoesNotContain(recu, r => r.Op == Op.Iua || r.Op == Op.Ivj);
            }
        }

        [Fact]
        public async Task L_etabli_prend_une_ou_plusieurs_unites_d_une_pile_et_les_rend()
        {
            var (s, client) = Forgemage();
            using (SessionContext.Push(s))
            {
                Equipment.Add(424242, 289, 3, Equipment.Bag, "[]");
                s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 27 };
                async Task Kcr(long n) => await WorkshopHandler.MoveAsync(s.Stream!, ConnectionProtocol.Push(Op.Kcr, Pb.New().Var(1, n).Var(2, 424242).Build()));

                await Kcr(1);
                Assert.Equal((424242L, 1), s.State.Workshop!.Slots.Single());           // une
                await Kcr(5);
                Assert.Equal((424242L, 3), s.State.Workshop.Slots.Single());            // plusieurs : pas plus que la pile
                await Kcr(-1);
                Assert.Equal((424242L, 2), s.State.Workshop.Slots.Single());
                await Kcr(-5);
                Assert.Empty(s.State.Workshop.Slots);                                    // retirée
                Assert.Equal(3, Equipment.ByUid(424242)!.Quantity);                      // le sac n'a pas bougé

                var ops = (await Recu(client)).Select(r => r.Op).ToList();
                Assert.Equal(new[] { Op.Kfb, Op.Kex, Op.Kex, Op.Kfs }, ops);
            }
        }
    }
}

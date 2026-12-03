using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>
    /// Étape D1b-134 (lot J15, audit des montures) : la case 8 (familier, montilier, monture) et, avec
    /// elle, tous les emplacements : un uid inconnu ne retire rien, l'objet évincé part au sac dans les
    /// deux inventaires, une pile ne donne qu'une unité, le compagnon porté se voit chez soi et chez les autres.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class EquipementCompagnonTests : IDisposable
    {
        private const long Perso = 9_134_000_001, Voisin = 9_134_000_002;
        private const long Compte = 9_134_011, CompteVoisin = 9_134_012;
        private const long Carte = 154010883;
        private const long A = 8_134_000_001, B = 8_134_000_002, C = 8_134_000_003;
        private const long UidInconnu = 8_134_999_999;

        /// <summary>Familier de niveau 1, sans progression : il s'empile.</summary>
        private const int FamilierSimple = 1711;
        /// <summary>Familier évolutif, os 195 à l'échelle 110 (equipment_skins.json, mesuré).</summary>
        private const int Chacha = 1728;
        private const int OsChacha = 195, EchelleChacha = 110;
        /// <summary>Montilier, os 1990 (mascoturas.json, mesuré).</summary>
        private const int Montilier = 13465;
        private const int OsMontilier = 1990;
        /// <summary>Dragodinde, os 639.</summary>
        private const int Dragodinde = 7808;
        private const int OsDragodinde = 639;
        private const string EffetsForges = "[[125,40,0,0]]";

        private readonly List<IDisposable> _aFermer = new();
        private readonly List<GameSession> _sessions = new();

        public EquipementCompagnonTests()
        {
            Nettoyer();
            Mounts.Initialize();
            Executer($"INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Level, Look) VALUES ({Perso}, {Compte}, 'Essai-compagnon', 8, 0, 200, '');");
        }

        public void Dispose()
        {
            foreach (var s in _sessions) SessionRegistry.Unregister(s);
            foreach (var d in _aFermer) { try { d.Dispose(); } catch { } }
            Nettoyer();
        }

        private static void Nettoyer()
        {
            Executer($"DELETE FROM CharacterItems WHERE CharacterId IN ({Perso}, {Voisin});");
            Executer($"DELETE FROM Characters WHERE Id = {Perso};");
        }

        private static void Executer(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static List<(long Uid, int Gid, int Quantite, int Place, string Effets)> Base(long perso = Perso)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT Uid, Gid, Quantity, Position, COALESCE(Effects, '') FROM CharacterItems WHERE CharacterId = {perso};";
            using var r = cmd.ExecuteReader();
            var lignes = new List<(long, int, int, int, string)>();
            while (r.Read()) lignes.Add((r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4)));
            return lignes;
        }

        private static void EnBase(long uid, int gid, int quantite, int place, string effets = "[]", long perso = Perso)
            => Executer("INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) " +
                        $"VALUES ({perso}, {uid}, {gid}, {quantite}, {place}, '{effets}');");

        private (GameSession Session, NetworkStream Client) Connecter(long compte, long perso)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _aFermer.Add(client);
            _aFermer.Add(serveur);

            var s = new GameSession(serveur.GetStream());
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterLevel = 200;
            s.State.MapId = Carte;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _sessions.Add(s);
            return (s, client.GetStream());
        }

        /// <summary>Comme à la connexion : le cache, le sac de session et ce qui est porté, lus de la base.</summary>
        private static void Charger()
        {
            Equipment.LoadFrom(Perso);
            GameState.SetInventory(DatabaseManager.LoadInventory(Perso));
            foreach (var objet in Equipment.All) Equipment.RememberWorn(objet.Uid, objet.Position, objet.Effects);
        }

        private static Task<bool> Poser(GameSession s, long uid, int place)
            => EquipmentHandler.MoveItemAsync(s.Stream, uid, place, Compte);

        private static async Task<bool> Recoit(NetworkStream flux, string op)
        {
            for (int i = 0; i < 40; i++)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux);
                if (await Task.WhenAny(lecture, Task.Delay(2000)) != lecture) return false;
                if (Encoding.ASCII.GetString(await lecture).Contains(ConnectionProtocol.UriPrefix + op + "\u0012")) return true;
            }
            return false;
        }

        private static long Champ(byte[] corps, int numero)
            => ProtoMessage.Parse(corps).Fields.FirstOrDefault(f => f.FieldNumber == numero && f.WireType == 0)?.VarIntValue ?? 0;

        private static byte[] Aspect() => BreedLookTable.BuildLook(8, 0, 0, null, Perso);

        /// <summary>Les sous-entités de l'aspect : (os, point d'attache).</summary>
        private static List<(long Os, long Attache, long Echelle)> Attaches(byte[] aspect)
        {
            var liste = new List<(long, long, long)>();
            foreach (var f in ProtoMessage.Parse(aspect).Fields.Where(f => f.FieldNumber == 7 && f.WireType == 2))
            {
                var corps = ProtoMessage.Parse(f.BytesValue).Fields.First(x => x.FieldNumber == 1).BytesValue;
                var echelle = ProtoMessage.Parse(corps).Fields.FirstOrDefault(x => x.FieldNumber == 5 && x.WireType == 2)?.BytesValue;
                liste.Add((Champ(corps, 3), Champ(f.BytesValue, 4), echelle is { Length: > 0 } ? echelle[0] : 0));
            }
            return liste;
        }

        // ─── Audit Codex, cassé n° 1 : l'uid inconnu ────────────────────────────────────────────

        [Fact]
        public async Task Un_uid_inconnu_ne_retire_pas_le_compagnon_porte()
        {
            EnBase(A, FamilierSimple, 1, Mounts.Slot, EffetsForges);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.False(await Poser(s, UidInconnu, Mounts.Slot));
                Assert.Equal(Mounts.Slot, Equipment.ByUid(A)!.Position);
                Assert.True(s.State.GetEquippedItemsCopy().ContainsKey(A));
            }
            Assert.Equal(Mounts.Slot, Assert.Single(Base()).Place);
        }

        [Fact]
        public async Task L_objet_d_un_autre_personnage_ne_se_pose_pas_et_ne_retire_rien()
        {
            EnBase(A, FamilierSimple, 1, Mounts.Slot);
            EnBase(B, FamilierSimple, 1, Equipment.Bag, perso: Voisin);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.False(await Poser(s, B, Mounts.Slot));
                Assert.Null(Equipment.ByUid(B));
            }
            Assert.Equal(Mounts.Slot, Assert.Single(Base()).Place);
            Assert.Equal(Equipment.Bag, Assert.Single(Base(Voisin)).Place);
        }

        [Fact]
        public async Task Un_objet_du_cache_qui_n_est_plus_en_base_ne_retire_rien()
        {
            EnBase(A, FamilierSimple, 1, Mounts.Slot);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Equipment.Add(B, Chacha, 1, Equipment.Bag, "[]");
                Assert.False(await Poser(s, B, Mounts.Slot));
                Assert.Equal(Mounts.Slot, Equipment.ByUid(A)!.Position);
            }
            Assert.Equal(Mounts.Slot, Assert.Single(Base()).Place);
        }

        [Fact]
        public async Task Un_objet_a_soi_absent_du_cache_passe_les_controles_puis_se_pose()
        {
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                EnBase(A, FamilierSimple, 1, Equipment.Bag);   // écrit en base sans passer par le cache
                Assert.False(await Poser(s, A, 6));            // un familier n'est pas un chapeau
                Assert.True(await Poser(s, A, Mounts.Slot));
                Assert.Equal(Mounts.Slot, Equipment.ByUid(A)!.Position);
            }
        }

        [Fact]
        public void Le_controle_seul_refuse_un_objet_qui_n_est_pas_au_joueur()
        {
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.False(Astresang.Server.Securite.Controles.ControleEquipement.Accepte(UidInconnu, Mounts.Slot));
            }
        }

        // ─── Audit Codex, cassé n° 2 : l'éviction ───────────────────────────────────────────────

        [Fact]
        public async Task L_objet_evince_part_au_sac_dans_la_base_le_cache_et_le_sac_de_session()
        {
            EnBase(A, FamilierSimple, 1, Mounts.Slot, EffetsForges);
            EnBase(B, Chacha, 1, Equipment.Bag);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, B, Mounts.Slot));
                Assert.Equal(Equipment.Bag, Equipment.ByUid(A)!.Position);
                Assert.Equal(Equipment.Bag, GameState.GetInventoryItem(A)!.Position);
                Assert.Equal(Mounts.Slot, GameState.GetInventoryItem(B)!.Position);
                Assert.False(s.State.GetEquippedItemsCopy().ContainsKey(A));
            }
            Assert.Equal(Equipment.Bag, Base().Single(l => l.Uid == A).Place);
        }

        // ─── Audit Codex, cassé n° 3 : la pile ──────────────────────────────────────────────────

        [Theory]
        [InlineData(FamilierSimple, 8, 3)]
        [InlineData(Chacha, 8, 2)]   // pile de familiers d'avant D1b-75
        public async Task Equiper_depuis_une_pile_ne_porte_qu_une_unite(int gid, int place, int quantite)
        {
            EnBase(A, gid, quantite, Equipment.Bag, EffetsForges);
            var (s, client) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, A, place));
                Assert.Equal(1, Equipment.ByUid(A)!.Quantity);
                Assert.Equal(1, GameState.GetInventoryItem(A)!.Quantity);
                var reste = Assert.Single(Equipment.All, o => o.Uid != A);
                Assert.Equal((quantite - 1, Equipment.Bag), (reste.Quantity, reste.Position));
                Assert.Equal(quantite - 1, GameState.GetInventoryItem(reste.Uid)!.Quantity);
            }
            var lignes = Base();
            Assert.Equal(quantite, lignes.Sum(l => l.Quantite));
            Assert.Equal((1, place), lignes.Where(l => l.Uid == A).Select(l => (l.Quantite, l.Place)).Single());
            Assert.Equal((quantite - 1, Equipment.Bag, EffetsForges),
                         lignes.Where(l => l.Uid != A).Select(l => (l.Quantite, l.Place, l.Effets)).Single());
            Assert.True(await Recoit(client, Op.Iua), "le reste de la pile n'est pas annoncé au jeu");
        }

        [Fact]
        public async Task L_unite_retiree_rejoint_sa_pile()
        {
            EnBase(A, FamilierSimple, 3, Equipment.Bag, EffetsForges);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                for (int tour = 0; tour < 5; tour++)
                {
                    long pile = Equipment.All.Single().Uid;
                    Assert.True(await Poser(s, pile, Mounts.Slot));
                    Assert.True(await Poser(s, pile, Equipment.Bag));
                    var ligne = Assert.Single(Equipment.All);
                    Assert.Equal((3, Equipment.Bag), (ligne.Quantity, ligne.Position));
                    Assert.Equal(3, Assert.Single(GameState.GetInventoryCopy()).Quantity);
                    Assert.Empty(s.State.GetEquippedItemsCopy());
                }
            }
            Assert.Equal(3, Assert.Single(Base()).Quantite);
        }

        [Fact]
        public async Task Le_compagnon_remplace_rejoint_sa_pile()
        {
            EnBase(A, FamilierSimple, 1, Mounts.Slot, EffetsForges);
            EnBase(B, FamilierSimple, 2, Equipment.Bag, EffetsForges);
            EnBase(C, Chacha, 1, Equipment.Bag);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, C, Mounts.Slot));
                Assert.Null(Equipment.ByUid(A));
                Assert.Equal(3, Equipment.ByUid(B)!.Quantity);
            }
            var lignes = Base();
            Assert.Equal(4, lignes.Sum(l => l.Quantite));
            Assert.Equal(3, lignes.Single(l => l.Uid == B).Quantite);
        }

        [Fact]
        public async Task Deux_familiers_evolutifs_identiques_restent_separes_au_retrait()
        {
            EnBase(A, Chacha, 1, Mounts.Slot, EffetsForges);
            EnBase(B, Chacha, 1, Equipment.Bag, EffetsForges);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, A, Equipment.Bag));
            }
            Assert.Equal(2, Base().Count);
        }

        // ─── L'ancienne demande de déplacement ──────────────────────────────────────────────────

        [Fact]
        public async Task L_ancienne_demande_isi_passe_par_les_memes_controles()
        {
            EnBase(A, FamilierSimple, 1, Equipment.Bag);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                // Telle que le jeu envoie ses demandes : f1 { f2 { f1 type, f2 corps } }.
                byte[] demande = Pb.New().Msg(1, Pb.New().Msg(2, Pb.New()
                    .Str(1, Op.Uri(Op.Isi))
                    .Bytes(2, Pb.New().Var(1, A).Var(2, 1).Var(3, 6).Build()))).Build();   // un familier en chapeau
                await InventoryHandler.HandleItemMovementRequest(s.Stream, demande);
                Assert.Equal(Equipment.Bag, GameState.GetInventoryItem(A)!.Position);
            }
            Assert.Equal(Equipment.Bag, Assert.Single(Base()).Place);
        }

        // ─── Vus : chez soi, en base (carte, reconnexion, combat), chez les autres ──────────────

        [Fact]
        public async Task Le_familier_porte_est_dessine_et_part_quand_on_le_retire()
        {
            EnBase(A, Chacha, 1, Equipment.Bag);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.Empty(Attaches(Aspect()));
                Assert.True(await Poser(s, A, Mounts.Slot));
                Assert.Equal((OsChacha, 1L, EchelleChacha), Assert.Single(Attaches(Aspect())));
            }

            // Sans la session du personnage (choix du personnage, autre joueur, adversaire) : lu de la base.
            var (autre, _) = Connecter(CompteVoisin, Voisin);
            using (SessionContext.Push(autre))
                Assert.Equal((OsChacha, 1L, EchelleChacha), Assert.Single(Attaches(Aspect())));

            using (SessionContext.Push(s))
            {
                Assert.True(await Poser(s, A, Equipment.Bag));
                Assert.Empty(Attaches(Aspect()));
            }
        }

        [Theory]
        [InlineData(Montilier, OsMontilier)]
        [InlineData(Dragodinde, OsDragodinde)]
        public async Task Monture_et_montilier_portent_le_joueur_puis_le_reposent(int gid, int os)
        {
            EnBase(A, gid, 1, Equipment.Bag);
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, A, Mounts.Slot));
                Assert.Equal(os, Champ(Aspect(), 3));
                Assert.Equal(Mounts.RiderBindingPoint, Assert.Single(Attaches(Aspect())).Attache);
                Assert.True(await Poser(s, A, Equipment.Bag));
                Assert.NotEqual(os, Champ(Aspect(), 3));
            }
        }

        /// <summary>
        /// Montures (trou trouvé par un ami, étape D1b-134) : le montilier porté prend l'XP et la potion
        /// d'expérience ; la monture classique (dragodinde) n'en prend pas, rien n'est pris au joueur, la potion
        /// reste au sac (QUESTIONS 2 : pas d'élevage ni d'XP de monture classique en V1).
        /// </summary>
        [Theory]
        [InlineData(Montilier, true)]
        [InlineData(Dragodinde, false)]
        public async Task Seul_le_montilier_porte_prend_l_xp(int gid, bool prend)
        {
            // Le montilier au niveau 10 (16 XP) : sans niveau écrit, un ancien montilier est complet.
            EnBase(A, gid, 1, Equipment.Bag, prend ? "[[2821,10,0,0],[2819,16,0,0]]" : "[]");
            var (s, _) = Connecter(Compte, Perso);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, A, Mounts.Slot));
                var porte = Astresang.Server.Ajouts.Familiers.ServiceFamiliers.FamilierPorte();
                Assert.Equal(prend, porte != null);
                if (porte != null) Assert.Equal(A, porte.Uid);

                var potion = Astresang.Server.Ajouts.Objets.UsageObjets.Traitement(
                    Astresang.Server.Ajouts.Familiers.ReglesFamiliers.EffetNourriture)!;
                var p = potion.Prevoir(new Equipment.ItemEffect(2820, 4000, 0, 0), null!, (a, b) => a);
                Assert.Equal(prend, p.Montant > 0);
            }
        }

        [Fact]
        public async Task Les_autres_joueurs_de_la_carte_voient_le_changement()
        {
            EnBase(A, Dragodinde, 1, Equipment.Bag);
            var (s, _) = Connecter(Compte, Perso);
            var (_, vu) = Connecter(CompteVoisin, Voisin);
            using (SessionContext.Push(s))
            {
                Charger();
                Assert.True(await Poser(s, A, Mounts.Slot));
            }
            Assert.True(await Recoit(vu, Op.Jsn), "l'autre joueur ne reçoit pas le nouvel aspect");
        }
    }
}

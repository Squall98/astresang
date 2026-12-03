using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Prereglages;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    [CollectionDefinition("Prereglages", DisableParallelization = true)]
    public sealed class CollectionPrereglages { }

    /// <summary>
    /// Étape D1b-62 : la fenêtre « Ensembles » branchée sur ce que le client 3.6.10.11 envoie et attend
    /// (lu dans le client : ls.Update, CharacterPresetUi, services eql / eqq).
    /// </summary>
    [Collection("Prereglages")]
    public sealed class PrereglagesFenetreTests : IDisposable
    {
        private const long Perso = 990_062_001;

        private readonly Func<string> _chaineAvant = MagasinPrereglages.Chaine;
        private readonly SqliteConnection _baseEssai;

        public PrereglagesFenetreTests()
        {
            string chaine = new SqliteConnectionStringBuilder
            {
                DataSource = $"prereglages-{Guid.NewGuid():N}",
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            }.ToString();
            _baseEssai = new SqliteConnection(chaine);
            _baseEssai.Open();
            MagasinPrereglages.Chaine = () => chaine;
        }

        public void Dispose()
        {
            MagasinPrereglages.Chaine = _chaineAvant;
            _baseEssai.Dispose();
        }

        private static System.Collections.Generic.List<ProtoField> Champs(byte[] corps)
            => ProtoMessage.Parse(corps).Fields.ToList();

        [Fact]
        public void L_identifiant_de_l_ensemble_part_en_champ_10_et_le_favori_en_champ_8()
        {
            var p = new Prereglage("uuid-f", Perso, "Air", 3, Array.Empty<ObjetPrereglage>(), DateTime.UtcNow, 0, Favori: true);
            var champs = Champs(ServicePrereglages.Corps(p, null));
            Assert.Equal("uuid-f", Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 10).BytesValue));
            Assert.Equal(1UL, (ulong)champs.Single(f => f.FieldNumber == 8).VarIntValue);
            Assert.DoesNotContain(champs, f => f.FieldNumber == 9);

            var sansEtoile = Champs(ServicePrereglages.Corps(p with { Favori = false }, null));
            Assert.DoesNotContain(sansEtoile, f => f.FieldNumber == 8);
        }

        [Fact]
        public void Les_boutons_de_la_fenetre_ont_leur_message_et_ify_n_equipe_plus()
        {
            Assert.Equal("iio", ServicePrereglages.Appliquer);
            Assert.Equal("iiy", ServicePrereglages.Supprimer);
            Assert.Equal("ihw", ServicePrereglages.Favori);
            Assert.Equal("iid", ServicePrereglages.Icone);
            var ops = ServicePrereglages.Routes.Select(r => r.Op).ToList();
            foreach (var op in new[] { "iio", "iiy", "ihw", "iid", "ihf", "igp" }) Assert.Contains(op, ops);
            Assert.Equal(ops.Count, ops.Distinct().Count());               // une seule route par message
            // D1b-133 : ify, iha, igy et ihg sont traités ; ify reste « poser », jamais « équiper ».
            foreach (var op in new[] { "ify", "iha", "igy", "ihg", "ifg" }) Assert.Contains(op, ops);
            Assert.DoesNotContain(ServicePrereglages.Routes, r => r.Quoi.Contains("écoutée", StringComparison.Ordinal));
            Assert.NotEqual("ify", ServicePrereglages.Appliquer);
        }

        [Fact]
        public void Equiper_repond_ihq_reussi_ou_code_d_erreur()
        {
            var ok = Champs(ServicePrereglages.ReponseEquipement(true));
            Assert.Single(ok);
            Assert.Equal(1, ok[0].FieldNumber);                // oneof f1 = iho : réussi
            Assert.Empty(ok[0].BytesValue);

            var non = Champs(ServicePrereglages.ReponseEquipement(false));
            Assert.Equal(2, non.Single().FieldNumber);         // oneof f2 = code d'erreur (non nul)
            Assert.NotEqual(0UL, (ulong)non.Single().VarIntValue);
        }

        [Fact]
        public void Renommer_repond_igc_zero_si_fait()
        {
            Assert.Empty(ServicePrereglages.ReponseRenommage(true));          // igc { f1 = 0 } : réussi
            var non = Champs(ServicePrereglages.ReponseRenommage(false));
            Assert.Equal(1, non.Single().FieldNumber);
            Assert.NotEqual(0UL, (ulong)non.Single().VarIntValue);
        }

        [Fact]
        public void La_creation_pousse_igk_avec_l_ensemble_et_son_identifiant()
        {
            var p = new Prereglage("uuid-c", Perso, "Neuf", 0, Array.Empty<ObjetPrereglage>(), DateTime.UtcNow, 0);
            var igi = Champs(ServicePrereglages.Creation(p, null)).Single(f => f.FieldNumber == 1);
            var ihr = Champs(igi.BytesValue).Single(f => f.FieldNumber == 1);
            var id = Champs(ihr.BytesValue).Single(f => f.FieldNumber == 10);
            Assert.Equal("uuid-c", Encoding.UTF8.GetString(id.BytesValue));
        }

        [Fact]
        public void Les_demandes_se_lisent_comme_le_jeu_les_construit()
        {
            // iiy { f1 uuid, f2 } / iio { f1 uuid, f2 } ; ihw { f1 favori, f2 uuid } ; iid { f2 uuid, f4 icône }
            var iiy = Pb.New().Str(1, "uuid-s").Var(2, 0).Build();
            var ihw = Pb.New().Var(1, 1).Str(2, "uuid-s").Build();
            var iid = Pb.New().Str(2, "uuid-s").Var(4, 42).Build();
            Assert.Equal("uuid-s", ServicePrereglages.LireTexte(iiy, 1));
            Assert.Equal("uuid-s", ServicePrereglages.LireTexte(ihw, 2));
            Assert.Equal(1, ServicePrereglages.LireNombre(ihw, 1));
            Assert.Equal(42, ServicePrereglages.LireNombre(iid, 4));
            Assert.Equal("", ServicePrereglages.LireTexte(null, 1));
            Assert.Equal(0, ServicePrereglages.LireNombre(Array.Empty<byte>(), 4));
        }

        [Fact]
        public void Favori_et_icone_se_gardent_et_seulement_pour_ses_propres_ensembles()
        {
            MagasinPrereglages.Creer(Perso, "uuid-g", "Terre", 1, Array.Empty<ObjetPrereglage>());
            Assert.False(MagasinPrereglages.Un(Perso, "uuid-g")!.Favori);
            Assert.True(MagasinPrereglages.ChangerFavori(Perso, "uuid-g", true));
            Assert.True(MagasinPrereglages.ChangerIcone(Perso, "uuid-g", 9));
            Assert.False(MagasinPrereglages.ChangerFavori(Perso + 1, "uuid-g", false));   // pas le sien
            var p = MagasinPrereglages.Un(Perso, "uuid-g")!;
            Assert.True(p.Favori);
            Assert.Equal(9, p.Icone);
            Assert.True(MagasinPrereglages.Supprimer(Perso, "uuid-g"));
            Assert.False(MagasinPrereglages.Supprimer(Perso, "uuid-g"));                  // déjà supprimé
        }

        [Theory]
        [InlineData(false, false, 42, true)]
        [InlineData(true, false, 42, true)]
        [InlineData(false, true, 42, true)]
        [InlineData(false, false, 1, true)]
        [InlineData(false, false, 42, false)]
        public async Task Icone_et_sauvegarde_rafraichissent_la_barre_une_fois_si_necessaire(
            bool annuler, bool reconnexion, int icone, bool proprietaire)
        {
            const string uuid = "uuid-inv-349";
            const string autre = "uuid-inv-349-autre";
            MagasinPrereglages.Creer(Perso, uuid, "Air", 1, Array.Empty<ObjetPrereglage>());
            MagasinPrereglages.Creer(Perso, autre, "Terre", 2, Array.Empty<ObjetPrereglage>());

            using var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
            using var serveur = await ecoute.AcceptTcpClientAsync();
            var session = new GameSession(serveur.GetStream());
            var perso = new DatabaseManager.DbCharacter { Id = proprietaire ? Perso : Perso + 1, Breed = 1, Level = 1 };

            Task Envoyer(string op, Pb corps) => ServicePrereglages.TraiterAsync(
                new ContexteMessage(session, null, ConnectionProtocol.Push(op, corps.Build()), "", op), op, perso);
            async Task<byte[]> Lire(string op)
            {
                var trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(client.GetStream()).WaitAsync(TimeSpan.FromSeconds(3));
                return Assert.IsType<byte[]>(ConnectionProtocol.ReadPayload(trame, op));
            }

            await Envoyer("iid", Pb.New().Str(2, uuid).Var(4, icone));
            Assert.Equal(proprietaire ? 1 : 0, Champs(await Lire("iir")).Single(f => f.FieldNumber == 3).VarIntValue);
            Assert.Equal(proprietaire ? icone : 1, MagasinPrereglages.Un(Perso, uuid)!.Icone);

            if (annuler)
            {
                await Envoyer("igo", Pb.New().Str(1, uuid));
                var ihr = Champs(await Lire("iie")).Single(f => f.FieldNumber == 1).BytesValue;
                Assert.Equal(icone, Champs(ihr).Single(f => f.FieldNumber == 2).VarIntValue);
            }
            if (reconnexion) session = new GameSession(serveur.GetStream());

            if (proprietaire)
            {
                await Envoyer("ihs", Pb.New().Str(2, autre));
                Assert.Equal(ServicePrereglages.ReponseSauvegarde(true), await Lire("iim"));
            }
            await Envoyer("ihs", Pb.New().Str(2, uuid));
            Assert.Equal(ServicePrereglages.ReponseSauvegarde(proprietaire), await Lire("iim"));

            if (proprietaire && icone != 1 && !annuler && !reconnexion)
            {
                var ligne = Champs(await Lire("ihb")).Single(f => f.FieldNumber == 1).BytesValue;
                Assert.Equal(autre, Encoding.UTF8.GetString(Champs(ligne).Single(f => f.FieldNumber == 1).BytesValue));

                var igi = Champs(await Lire("igk")).Single(f => f.FieldNumber == 1).BytesValue;
                var ihr = Champs(igi).Single(f => f.FieldNumber == 1).BytesValue;
                Assert.Equal(uuid, Encoding.UTF8.GetString(Champs(ihr).Single(f => f.FieldNumber == 10).BytesValue));
                Assert.Equal(icone, Champs(ihr).Single(f => f.FieldNumber == 2).VarIntValue);
            }

            await Envoyer("ihs", Pb.New().Str(2, uuid));
            Assert.Equal(ServicePrereglages.ReponseSauvegarde(proprietaire), await Lire("iim"));
        }

        [Fact]
        public async Task Un_ensemble_ne_peut_pas_retirer_la_force_requise_par_une_arme_deja_portee()
        {
            const string uuid = "arme-force";
            const int modele = 8941; // CS>140 dans les données du jeu.
            const long uid = 990_062_002;
            MagasinPrereglages.Creer(Perso, uuid, "Terre", 1,
                new[] { new ObjetPrereglage(1, uid, modele) },
                new System.Collections.Generic.Dictionary<int, int> { [ConnectionProtocol.Stat.Strength] = 1 });

            using var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
            using var serveur = await ecoute.AcceptTcpClientAsync();
            var flux = serveur.GetStream();
            var session = new GameSession(flux);
            using var contexte = SessionContext.Push(session);
            session.State.CharacterId = Perso;
            session.State.CharacterLevel = 200;
            session.State.StatStrength = 150;
            Equipment.Add(uid, modele, 1, 1, "");

            const string op = ServicePrereglages.Appliquer;
            await ServicePrereglages.TraiterAsync(new ContexteMessage(session, flux,
                ConnectionProtocol.Push(op, Pb.New().Str(1, uuid).Build()), "", op), op,
                new DatabaseManager.DbCharacter { Id = Perso });

            Assert.Equal(150, session.State.StatStrength);
            Assert.Equal(1, Equipment.ByUid(uid)!.Position);
            var trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(client.GetStream()).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(ServicePrereglages.ReponseEquipement(false),
                ConnectionProtocol.ReadPayload(trame, ServicePrereglages.ReponseAppliquer));
        }

        [Fact]
        public async Task Un_ensemble_trop_cher_signale_le_refus()
        {
            const string uuid = "remise-payante";
            MagasinPrereglages.Creer(Perso, uuid, "Terre", 1, Array.Empty<ObjetPrereglage>(),
                new System.Collections.Generic.Dictionary<int, int> { [ConnectionProtocol.Stat.Strength] = 1 });
            var reglages = ReglagesServeur.Actuel;
            ReglagesServeur.Remplacer(new ServiceReglages(reglages.Catalogue, null, Profil.Developpement));
            try
            {
                Assert.True(ReglagesServeur.Actuel.Changer("caracteristiques.remise_prix", "10", "test").Ok);
                using var ecoute = new TcpListener(IPAddress.Loopback, 0);
                ecoute.Start();
                using var client = new TcpClient();
                await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
                using var serveur = await ecoute.AcceptTcpClientAsync();
                var flux = serveur.GetStream();
                var session = new GameSession(flux);
                using var contexte = SessionContext.Push(session);
                session.State.CharacterId = Perso;
                session.State.CharacterLevel = 100;
                session.State.StatStrength = 2;
                session.State.Kamas = 9;

                const string op = ServicePrereglages.Appliquer;
                await ServicePrereglages.TraiterAsync(new ContexteMessage(session, flux,
                    ConnectionProtocol.Push(op, Pb.New().Str(1, uuid).Build()), "", op), op,
                    new DatabaseManager.DbCharacter { Id = Perso });

                Assert.Equal(2, session.State.StatStrength);
                Assert.Equal(9, session.State.Kamas);
                await Astresang.Protocol.NetworkMessage.ReadFrameAsync(client.GetStream()).WaitAsync(TimeSpan.FromSeconds(3));
                var reponse = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(client.GetStream()).WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Equal(ServicePrereglages.ReponseEquipement(false),
                    ConnectionProtocol.ReadPayload(reponse, ServicePrereglages.ReponseAppliquer));
            }
            finally { ReglagesServeur.Remplacer(reglages); }
        }

        [Theory]
        [InlineData(120, false, false, false, 20)]
        [InlineData(160, false, false, true, 10)]
        [InlineData(160, true, false, false, 20)]
        [InlineData(160, false, true, false, 20)]
        public async Task Points_objet_et_kamas_sont_valides_avant_les_notifications(int forceAvant, bool refusSql, bool pieceAbsente,
            bool deconnecte, long kamasAttendus)
        {
            const string uuid = "ensemble-transaction";
            const long uid = 990_062_002;
            const int arme = 8941;
            using var sql = _baseEssai.CreateCommand();
            sql.CommandText = $@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Strength INTEGER, Vitality INTEGER,
                Wisdom INTEGER, Chance INTEGER, Agility INTEGER, Intelligence INTEGER, RemainingPoints INTEGER, Kamas INTEGER);
                CREATE TABLE CharacterItems (Uid INTEGER PRIMARY KEY, CharacterId INTEGER, Position INTEGER);
                INSERT INTO Characters VALUES ({Perso}, {forceAvant}, 0, 0, 0, 0, 0, 0, 20);
                INSERT INTO CharacterItems VALUES ({uid}, {Perso}, {Equipment.Bag});";
            sql.ExecuteNonQuery();
            if (refusSql)
            {
                sql.CommandText = @"CREATE TRIGGER refus_points BEFORE UPDATE ON Characters
                    BEGIN SELECT RAISE(ABORT, 'répartition refusée'); END;";
                sql.ExecuteNonQuery();
            }
            var pieces = new List<ObjetPrereglage> { new(1, uid, arme) };
            if (pieceAbsente) pieces.Add(new ObjetPrereglage(Mounts.Slot, uid + 1, FamilierSimple));
            MagasinPrereglages.Creer(Perso, uuid, "Terre", 1, pieces,
                new System.Collections.Generic.Dictionary<int, int> { [ConnectionProtocol.Stat.Strength] = 150 });

            var reglages = ReglagesServeur.Actuel;
            ReglagesServeur.Remplacer(new ServiceReglages(reglages.Catalogue, null, Profil.Developpement));
            try
            {
                Assert.True(ReglagesServeur.Actuel.Changer("caracteristiques.remise_prix", "10", "test").Ok);
                using var ecoute = new TcpListener(IPAddress.Loopback, 0);
                ecoute.Start();
                using var client = new TcpClient();
                await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
                using var serveur = await ecoute.AcceptTcpClientAsync();
                var flux = serveur.GetStream();
                var session = new GameSession(flux);
                using var contexte = SessionContext.Push(session);
                session.State.CharacterId = Perso;
                session.State.CharacterLevel = 200;
                session.State.StatStrength = forceAvant;
                session.State.Kamas = 20;
                Equipment.Add(uid, arme, 1, Equipment.Bag, "");
                if (deconnecte) flux.Dispose();

                const string op = ServicePrereglages.Appliquer;
                await ServicePrereglages.AppliquerAsync(new ContexteMessage(session, flux, Array.Empty<byte>(), "", op),
                    new DatabaseManager.DbCharacter { Id = Perso }, Pb.New().Str(1, uuid).Build(), 1, MagasinPrereglages.Chaine());

                bool refuse = refusSql || pieceAbsente;
                if (refuse)
                {
                    var (ops, reponse) = await JusquALaReponse(client.GetStream());
                    Assert.Empty(ops);
                    Assert.Equal(ServicePrereglages.ReponseEquipement(false), reponse);
                }
                int forceAttendue = refuse ? forceAvant : 150;
                int placeAttendue = refuse ? Equipment.Bag : 1;
                Assert.Equal(forceAttendue, session.State.StatStrength);
                Assert.Equal(kamasAttendus, session.State.Kamas);
                Assert.Equal(placeAttendue, Equipment.ByUid(uid)!.Position);
                sql.CommandText = "SELECT Strength, Kamas, Position FROM Characters JOIN CharacterItems ON CharacterId = Id;";
                using var ligne = sql.ExecuteReader();
                Assert.True(ligne.Read());
                Assert.Equal(forceAttendue, ligne.GetInt32(0));
                Assert.Equal(kamasAttendus, ligne.GetInt64(1));
                Assert.Equal(placeAttendue, ligne.GetInt32(2));
            }
            finally { ReglagesServeur.Remplacer(reglages); }
        }

        // ─── Étape D1b-155 : l'ensemble passe par le partage de pile de D1b-134 ─────────────────

        private const long PersoPile = 9_155_000_001;
        private const long PileA = 8_155_000_001, PileB = 8_155_000_002;
        /// <summary>Familier de niveau 1, sans progression : il s'empile (même modèle que EquipementCompagnonTests).</summary>
        private const int FamilierSimple = 1711;
        private const string EffetsForges = "[[125,40,0,0]]";

        private static void Monde(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static System.Collections.Generic.List<(long Uid, int Quantite, int Place, string Effets)> LignesPile()
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT Uid, Quantity, Position, COALESCE(Effects, '') FROM CharacterItems WHERE CharacterId = {PersoPile};";
            using var r = cmd.ExecuteReader();
            var lignes = new System.Collections.Generic.List<(long, int, int, string)>();
            while (r.Read()) lignes.Add((r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3)));
            return lignes;
        }

        private static async Task AppliquerPile(GameSession session, NetworkStream flux, string uuid)
        {
            const string op = ServicePrereglages.Appliquer;
            await ServicePrereglages.AppliquerAsync(new ContexteMessage(session, flux, Array.Empty<byte>(), "", op),
                new DatabaseManager.DbCharacter { Id = PersoPile }, Pb.New().Str(1, uuid).Build(), 1,
                DatabaseManager.WorldConnectionString);
        }

        /// <summary>Lit les trames jusqu'à la réponse ihq ; rend les ops vues avant elle.</summary>
        private static async Task<(System.Collections.Generic.List<string> Ops, byte[] Reponse)> JusquALaReponse(NetworkStream flux)
        {
            var ops = new System.Collections.Generic.List<string>();
            for (int i = 0; i < 60; i++)
            {
                var trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(flux).WaitAsync(TimeSpan.FromSeconds(3));
                if (ConnectionProtocol.ReadPayload(trame, ServicePrereglages.ReponseAppliquer) is { } r) return (ops, r);
                string texte = Encoding.ASCII.GetString(trame);
                foreach (var o in new[] { "iua", "ivj", "ivq", "ium" })
                    if (texte.Contains(ConnectionProtocol.UriPrefix + o + "\u0012")) ops.Add(o);
            }
            throw new Xunit.Sdk.XunitException("pas de réponse ihq");
        }

        [Fact]
        public async Task Un_ensemble_ne_porte_qu_une_unite_d_une_pile_et_le_reste_reste_au_sac()
        {
            Monde($"DELETE FROM CharacterItems WHERE CharacterId = {PersoPile};");
            Monde("INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) " +
                  $"VALUES ({PersoPile}, {PileA}, {FamilierSimple}, 3, {Equipment.Bag}, '{EffetsForges}');");
            Mounts.Initialize();
            MagasinPrereglages.Creer(PersoPile, "pile-familier", "Familier", 1,
                new[] { new ObjetPrereglage(Mounts.Slot, PileA, FamilierSimple) });
            MagasinPrereglages.Creer(PersoPile, "pile-vide", "Rien", 2, Array.Empty<ObjetPrereglage>());
            try
            {
                using var ecoute = new TcpListener(IPAddress.Loopback, 0);
                ecoute.Start();
                using var client = new TcpClient();
                await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
                using var serveur = await ecoute.AcceptTcpClientAsync();
                var flux = serveur.GetStream();
                var session = new GameSession(flux);
                using var contexte = SessionContext.Push(session);
                session.State.CharacterId = PersoPile;
                session.State.CharacterLevel = 200;
                Equipment.LoadFrom(PersoPile);
                GameState.SetInventory(DatabaseManager.LoadInventory(PersoPile));

                await AppliquerPile(session, flux, "pile-familier");
                var (ops, reponse) = await JusquALaReponse(client.GetStream());
                Assert.Equal(ServicePrereglages.ReponseEquipement(true), reponse);
                Assert.Contains("iua", ops);                                   // le reste de la pile annoncé au jeu

                // Une seule unité portée, en base, dans le cache et dans le sac de session.
                Assert.Equal((1, Mounts.Slot), (Equipment.ByUid(PileA)!.Quantity, Equipment.ByUid(PileA)!.Position));
                Assert.Equal(1, GameState.GetInventoryItem(PileA)!.Quantity);
                var reste = Assert.Single(Equipment.All, o => o.Uid != PileA);
                Assert.Equal((2, Equipment.Bag), (reste.Quantity, reste.Position));
                var lignes = LignesPile();
                Assert.Equal(3, lignes.Sum(l => l.Quantite));
                Assert.Equal((1, Mounts.Slot), lignes.Where(l => l.Uid == PileA).Select(l => (l.Quantite, l.Place)).Single());
                Assert.Equal((2, Equipment.Bag, EffetsForges),
                             lignes.Where(l => l.Uid != PileA).Select(l => (l.Quantite, l.Place, l.Effets)).Single());

                // Retiré par un autre ensemble puis reposé : rien ne se crée ni ne se perd.
                await AppliquerPile(session, flux, "pile-vide");
                Assert.Equal(ServicePrereglages.ReponseEquipement(true), (await JusquALaReponse(client.GetStream())).Reponse);
                await AppliquerPile(session, flux, "pile-familier");
                Assert.Equal(ServicePrereglages.ReponseEquipement(true), (await JusquALaReponse(client.GetStream())).Reponse);
                lignes = LignesPile();
                Assert.Equal(3, lignes.Sum(l => l.Quantite));
                Assert.Equal((1, Mounts.Slot), lignes.Where(l => l.Uid == PileA).Select(l => (l.Quantite, l.Place)).Single());
                Assert.Equal(3, Equipment.All.Sum(o => o.Quantity));
            }
            finally { Monde($"DELETE FROM CharacterItems WHERE CharacterId = {PersoPile};"); }
        }

        [Fact]
        public async Task Une_piece_retiree_par_un_ensemble_rejoint_sa_pile()
        {
            Monde($"DELETE FROM CharacterItems WHERE CharacterId = {PersoPile};");
            Monde("INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES " +
                  $"({PersoPile}, {PileA}, {FamilierSimple}, 1, {Mounts.Slot}, '{EffetsForges}'), " +
                  $"({PersoPile}, {PileB}, {FamilierSimple}, 2, {Equipment.Bag}, '{EffetsForges}');");
            Mounts.Initialize();
            MagasinPrereglages.Creer(PersoPile, "pile-vide", "Rien", 2, Array.Empty<ObjetPrereglage>());
            try
            {
                using var ecoute = new TcpListener(IPAddress.Loopback, 0);
                ecoute.Start();
                using var client = new TcpClient();
                await client.ConnectAsync((IPEndPoint)ecoute.LocalEndpoint);
                using var serveur = await ecoute.AcceptTcpClientAsync();
                var flux = serveur.GetStream();
                var session = new GameSession(flux);
                using var contexte = SessionContext.Push(session);
                session.State.CharacterId = PersoPile;
                session.State.CharacterLevel = 200;
                Equipment.LoadFrom(PersoPile);
                GameState.SetInventory(DatabaseManager.LoadInventory(PersoPile));
                foreach (var objet in Equipment.All) Equipment.RememberWorn(objet.Uid, objet.Position, objet.Effects);

                await AppliquerPile(session, flux, "pile-vide");
                var (ops, reponse) = await JusquALaReponse(client.GetStream());
                Assert.Equal(ServicePrereglages.ReponseEquipement(true), reponse);
                Assert.Contains("ium", ops);                                   // la ligne retirée part de la fenêtre
                Assert.Null(Equipment.ByUid(PileA));
                Assert.Equal((3, Equipment.Bag), (Equipment.ByUid(PileB)!.Quantity, Equipment.ByUid(PileB)!.Position));
                Assert.Equal((PileB, 3, Equipment.Bag), LignesPile().Select(l => (l.Uid, l.Quantite, l.Place)).Single());
            }
            finally { Monde($"DELETE FROM CharacterItems WHERE CharacterId = {PersoPile};"); }
        }

        [Fact]
        public void Une_table_d_avant_le_favori_recoit_la_colonne_sans_perdre_ses_lignes()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"prereglages-d1b62-{Guid.NewGuid():N}.db");
            string chaine = $"Data Source={fichier};Pooling=False";
            var avant = MagasinPrereglages.Chaine;
            try
            {
                using (var c = new SqliteConnection(chaine))
                {
                    c.Open();
                    using var cmd = c.CreateCommand();
                    // La table telle que D1b-16 l'a créée (V111), avec une ligne.
                    cmd.CommandText = @"CREATE TABLE prereglages (Uuid TEXT PRIMARY KEY, Personnage INTEGER NOT NULL,
                        Nom TEXT NOT NULL, Icone INTEGER NOT NULL DEFAULT 0, Objets TEXT NOT NULL DEFAULT '',
                        ModifieLe TEXT NOT NULL, Rang INTEGER NOT NULL DEFAULT 0);
                        INSERT INTO prereglages VALUES ('uuid-v', 7, 'Vieux', 0, '', '2026-11-08T07:00:00.0000000Z', 0);";
                    cmd.ExecuteNonQuery();
                }
                MagasinPrereglages.Chaine = () => chaine;
                var vieux = MagasinPrereglages.Un(7, "uuid-v");
                Assert.NotNull(vieux);
                Assert.False(vieux!.Favori);
                Assert.True(MagasinPrereglages.ChangerFavori(7, "uuid-v", true));
                Assert.True(MagasinPrereglages.Un(7, "uuid-v")!.Favori);
            }
            finally
            {
                MagasinPrereglages.Chaine = avant;
                SqliteConnection.ClearAllPools();
                try { File.Delete(fichier); } catch { }
            }
        }
    }
}

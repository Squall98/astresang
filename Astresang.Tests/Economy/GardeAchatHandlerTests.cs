using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Economy
{
    /// <summary>
    /// Étape D1b-129b : les protections qui n'étaient que dans l'aiguillage, vérifiées dans le handler. Chaque cas
    /// part d'une trame dont le premier code n'est pas celui du handler : l'aiguillage ne la prend pas.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class GardeAchatHandlerTests : IDisposable
    {
        private const long Compte = 9_129_200, Perso = 9_129_200_001, Carte = 990_129_200;
        private const int Vendeur = 990_129_201, Objet = 990_129_202, Jeton = 990_129_203, AutreVendeur = 990_129_204;
        private const long AutreCarte = 990_129_205;

        private readonly string _dossier = Directory.CreateTempSubdirectory("d1b129b-").FullName;
        private readonly TcpListener _ecoute = new(IPAddress.Loopback, 0);
        private readonly TcpClient _client = new();
        private readonly TcpClient _serveur;
        private readonly NetworkStream _flux;
        private readonly GameSession _session;
        private readonly ServiceReglages _reglages;

        public GardeAchatHandlerTests()
        {
            _ecoute.Start();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _flux = _serveur.GetStream();
            _ = _client.GetStream().CopyToAsync(Stream.Null);

            Fonctions.CatalogueEssai = new[]
            {
                new FonctionCoupable("essai_achat", "Achat", "Essai.", new[] { "achat PNJ :" }, "Fermé."),
                new FonctionCoupable("essai_atelier", "Atelier", "Essai.", new[] { "atelier :" }, "Fermé."),
                new FonctionCoupable("essai_reste", "Le reste", "Essai.",
                    new[] { "kolizéum :", "défi :", "zaap :", "songes :", "havre-sac :", "boutique de guilde :" }, "Fermé."),
            };
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly),
                new MagasinReglages(Path.Combine(_dossier, "reglages.db")), Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);

            _session = new GameSession(_flux);
            _session.BindAccount(Compte, 1);
            _session.State.CharacterId = Perso;
            _session.EnterWorld();
            _session.State.MapId = Carte;

            Npcs.PonerDelSueno(Carte, Vendeur, 300, 1);
            NpcShops.SetCatalogueForTests(Vendeur, Objet);
            _session.State.OpenNpcShopId = Npcs.OnMap(Carte).Single().ContextualId;
            _session.State.OpenNpcShopNpcId = Vendeur;
        }

        public void Dispose()
        {
            Sql($"DELETE FROM CharacterItems WHERE CharacterId = {Perso};");
            NpcShops.SetCatalogueForTests(Vendeur);
            NpcShops.SetForTests(Objet, null, null);
            Boutiques().Remove(Vendeur);
            ((Dictionary<long, List<Npcs.Spawn>>)Champ(typeof(Npcs), "_byMap")).Remove(Carte);
            ((Dictionary<long, List<Npcs.Spawn>>)Champ(typeof(Npcs), "_byMap")).Remove(AutreCarte);
            NpcShops.SetCatalogueForTests(AutreVendeur);
            Fonctions.CatalogueEssai = null;
            ReglagesServeur.Remplacer(null);
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        private static object Champ(Type type, string nom)
            => type.GetField(nom, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        private static Dictionary<int, TokenShops.Shop> Boutiques()
            => (Dictionary<int, TokenShops.Shop>)Champ(typeof(TokenShops), "_byNpc");

        private static long Sql(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return Convert.ToInt64(t.ExecuteScalar() ?? 0L);
        }

        private static long Possede(int gid)
            => Sql($"SELECT IFNULL(SUM(Quantity),0) FROM CharacterItems WHERE CharacterId = {Perso} AND Gid = {gid};");

        /// <summary>Un autre code d'abord, puis le message.</summary>
        private static byte[] AutreCodeDAbord(string code, byte[] contenu)
        {
            byte[] autre = Pb.New().Str(1, Op.Uri("zzz")).Build();
            byte[] message = Pb.New().Str(1, Op.Uri(code)).Bytes(2, contenu).Build();
            return Pb.New().Bytes(5, autre).Bytes(2, message).Build();
        }

        private async Task HorsAiguillage(string code, byte[] contenu, Func<byte[], Task> handler)
        {
            byte[] trame = AutreCodeDAbord(code, contenu);
            string texte = System.Text.Encoding.UTF8.GetString(trame);
            Assert.Contains(Op.Uri(code), texte);
            Assert.Equal(contenu, ConnectionProtocol.ReadPayload(trame, code));
            using (SessionContext.Push(_session))
            {
                Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(_session, _flux, trame, texte));
                await handler(trame);
            }
        }

        private Task Acheter(long quantite)
            => HorsAiguillage(Op.Kea, Pb.New().Var(1, Objet).Var(2, quantite).Build(), t => NpcHandler.BuyAsync(_flux, t));

        private void Prix(long prix) => NpcShops.SetForTests(Objet, prix, prix > 0 ? prix : null);

        private void Poser(int gid, int quantite, string effets)
        {
            using (SessionContext.Push(_session))
            {
                long uid = DatabaseManager.NextItemUid();
                Assert.True(DatabaseManager.InsertCharacterItem(uid, Perso, gid, quantite, Equipment.Bag, effets));
                Equipment.Add(uid, gid, quantite, Equipment.Bag, effets);
                GameState.SetInventory(DatabaseManager.LoadInventory(Perso));
            }
        }

        private void EnJetons(long prix, int possedes)
        {
            var boutique = new TokenShops.Shop { TokenGid = Jeton };
            boutique.Prices[Objet] = prix;
            Boutiques()[Vendeur] = boutique;
            Poser(Jeton, possedes, "[]");
        }

        private static bool Refuse(string mot)
            => Astresang.Server.Securite.Controles.Triches.Dernieres.Any(l => l.Contains($"({Perso})") && l.Contains(mot));

        [Theory]
        [InlineData(18446744073709552L, 500L)]      // le message rejoué le 22/11
        [InlineData(100000L, 100000000000000L)]     // sous la borne, mais le total déborde
        [InlineData(1000001L, 0L)]                  // au-dessus de la borne, même gratuit
        public async Task Un_achat_qui_deborde_est_refuse_dans_le_handler(long quantite, long prix)
        {
            Prix(prix);
            _session.State.Kamas = 1000;

            await Acheter(quantite);

            Assert.Equal(0, Possede(Objet));
            Assert.Equal(1000, _session.State.Kamas);
            Assert.True(Refuse("Achat chez un PNJ"));
        }

        [Fact]
        public async Task Un_achat_en_jetons_qui_deborde_est_refuse_dans_le_handler()
        {
            EnJetons(prix: 500, possedes: 20);

            await Acheter(18446744073709552L);

            Assert.Equal(0, Possede(Objet));
            Assert.Equal(20, Possede(Jeton));
        }

        [Theory]
        [InlineData(1L, 500L, 1000L)]
        [InlineData(100L, 12L, 1200L)]          // une pile normale
        [InlineData(1000000L, 1L, 1000000L)]    // la borne elle-même
        [InlineData(5L, 0L, 0L)]                // gratuit
        public async Task Un_achat_normal_passe_toujours(long quantite, long prix, long kamas)
        {
            Prix(prix);
            _session.State.Kamas = kamas;

            await Acheter(quantite);

            Assert.Equal(quantite, Possede(Objet));
            Assert.Equal(kamas - quantite * prix, _session.State.Kamas);
        }

        [Fact]
        public async Task Une_boutique_a_jetons_vend_toujours()
        {
            EnJetons(prix: 4, possedes: 20);

            await Acheter(3);

            Assert.Equal(3, Possede(Objet));
            Assert.Equal(8, Possede(Jeton));
        }

        [Fact]
        public async Task Un_achat_sur_une_pile_presque_au_maximum_ne_donne_que_ce_qui_est_paye()
        {
            Prix(1);
            _session.State.Kamas = 1000;
            Poser(Objet, int.MaxValue - 5, NpcShops.EffectsOf(Objet));

            await Acheter(100);

            Assert.Equal((long)int.MaxValue - 5 + 100, Possede(Objet));
            Assert.Equal(900, _session.State.Kamas);
            Assert.True(Sql($"SELECT MAX(Quantity) FROM CharacterItems WHERE CharacterId = {Perso};") <= int.MaxValue);
        }

        [Fact]
        public void Une_pile_se_remplit_jusqu_au_maximum_exact()
        {
            Poser(Objet, int.MaxValue - 5, "[]");
            long uid = Sql($"SELECT Uid FROM CharacterItems WHERE CharacterId = {Perso} AND Gid = {Objet};");

            Assert.Equal(int.MaxValue, RegroupementPiles.Ajouter(DatabaseManager.WorldConnectionString, Perso, uid, 5));
        }

        [Fact]
        public async Task La_coupure_des_achats_tient_dans_le_handler()
        {
            Prix(10);
            _session.State.Kamas = 1000;
            Assert.True(_reglages.Changer("fonction.essai_achat.active", "false", "test").Ok);

            await Acheter(2);

            Assert.Equal(0, Possede(Objet));
            Assert.Equal(1000, _session.State.Kamas);
        }

        [Fact]
        public async Task La_coupure_des_ateliers_tient_pour_proposer_une_commande()
        {
            Assert.True(_reglages.Changer("fonction.essai_atelier.active", "false", "test").Ok);

            await HorsAiguillage(Op.Kbl, Pb.New().Var(1, Perso + 1).Var(3, WorkshopProtocol.CrafterRole).Build(),
                t => CommissionHandler.InviteAsync(_flux, t));

            Assert.True(Refuse("atelier : proposer une commande"));
        }

        [Fact]
        public async Task La_coupure_des_ateliers_tient_pour_accepter_une_commande()
        {
            Assert.True(_reglages.Changer("fonction.essai_atelier.active", "false", "test").Ok);

            await HorsAiguillage(Op.Kgi, Array.Empty<byte>(), _ => CommissionHandler.AcceptAsync(_flux));

            Assert.True(Refuse("atelier : accepter une commande"));
        }

        [Fact]
        public async Task La_coupure_des_ateliers_tient_pour_valider_une_commande_ou_fabriquer()
        {
            var commande = new Commission { CrafterId = Perso + 1, CustomerId = Perso, Accepted = true };
            _session.State.Commission = commande;
            Assert.True(_reglages.Changer("fonction.essai_atelier.active", "false", "test").Ok);

            bool pris = false;
            await HorsAiguillage(Op.Kep, Pb.New().Var(1, 1).Build(),
                async t => pris = await CommissionHandler.ReadyAsync(_flux, t));

            Assert.True(pris);      // l'ancienne chaîne ne passe alors pas la main à la fabrication
            Assert.False(commande.CustomerReady);
        }

        [Fact]
        public async Task Sans_commande_et_sans_coupure_la_fabrication_garde_la_main()
        {
            bool pris = true;
            await HorsAiguillage(Op.Kep, Pb.New().Var(1, 1).Build(),
                async t => pris = await CommissionHandler.ReadyAsync(_flux, t));

            Assert.False(pris);
        }

        // ---- Étape D1b-129b, reprise du 23/11 : le reste de la famille et l'achat lui-même ----

        /// <summary>Les 16 handlers de l'ancienne chaîne qui n'avaient pas encore leur coupure à eux.</summary>
        public static IEnumerable<object[]> Reste() => new[]
        {
            new object[] { Op.Kew, "atelier : choisir une recette" },
            new object[] { Op.Kdx, "atelier : combien en faire" },
            new object[] { Op.Kcj, "atelier : poser une rune" },
            new object[] { Op.Kbj, "atelier : briser" },
            new object[] { Op.Jkw, "boutique de guilde : acheter un oracle" },
            new object[] { Op.Jky, "boutique de guilde : activer un oracle" },
            new object[] { Op.Jlb, "boutique de guilde : contribuer" },
            new object[] { Op.Hjc, "zaap : voyager" },
            new object[] { Op.Lsm, "kolizéum : s'inscrire en groupe" },
            new object[] { Op.Luy, "kolizéum : répondre à un combat trouvé" },
            new object[] { Op.Lte, "kolizéum : revenir" },
            new object[] { Op.Hph, "défi : défier un joueur" },
            new object[] { Op.Hpu, "défi : répondre à un défi" },
            new object[] { Op.Iyc, "songes : aller au Plan astral" },
            new object[] { Op.Ixf, "songes : commencer un songe" },
            new object[] { Op.Jbn, "havre-sac : entrer" },
        };

        private static Task Appeler(string code, NetworkStream f, byte[] t) => code switch
        {
            Op.Kew => WorkshopHandler.SelectRecipeAsync(f, t),
            Op.Kdx => WorkshopHandler.CountAsync(f, t),
            Op.Kcj => WorkshopHandler.RuneAsync(f, t),
            Op.Kbj => WorkshopHandler.BreakAsync(f, t),
            Op.Jkw => GuildHandler.BuyOracleAsync(f, t),
            Op.Jky => GuildHandler.ActivateOracleAsync(f, t),
            Op.Jlb => GuildHandler.ContributeAsync(f, t),
            Op.Hjc => ZaapTravelHandler.TravelAsync(f, t),
            Op.Lsm => KoliseoHandler.EnrolPartyAsync(f, t),
            Op.Luy => KoliseoHandler.AnswerOfferAsync(f, t),
            Op.Lte => KoliseoHandler.ReturnAsync(f),
            Op.Hph => ChallengeDuelHandler.OfferAsync(f, t),
            Op.Hpu => ChallengeDuelHandler.AnswerAsync(f, t),
            Op.Iyc => DreamHandler.ToAstralPlaneAsync(f),
            Op.Ixf => DreamHandler.StartOrDiscardAsync(f, t),
            Op.Jbn => MerkasakoHandler.EnterFromOutsideAsync(f, t),
            _ => throw new ArgumentException(code),
        };

        [Theory]
        [MemberData(nameof(Reste))]
        public async Task La_coupure_tient_dans_chaque_handler_du_reste_de_la_famille(string code, string role)
        {
            Assert.True(_reglages.Changer("fonction.essai_reste.active", "false", "test").Ok);
            Assert.True(_reglages.Changer("fonction.essai_atelier.active", "false", "test").Ok);

            await HorsAiguillage(code, Pb.New().Var(1, 1).Build(), t => Appeler(code, _flux, t));

            Assert.True(Refuse(role));
        }

        [Fact]
        public void Sans_coupure_aucun_code_de_l_ancienne_chaine_n_est_refuse()
        {
            foreach (var route in new RoutesAncienneChaine().Messages())
                Assert.False(RoutesAncienneChaine.RefuserSiCoupee(route.Type), route.Type);
        }

        [Fact]
        public void Les_codes_du_reste_sont_tous_dans_l_ancienne_chaine_avec_leur_role()
        {
            var roles = new RoutesAncienneChaine().Messages().ToDictionary(r => r.Type, r => r.Role);
            foreach (var cas in Reste()) Assert.Equal((string)cas[1], roles[(string)cas[0]]);
        }

        [Fact]
        public async Task Acheter_au_marchand_d_une_autre_carte_est_refuse()
        {
            // Même numéro d'acteur que le vendeur d'ici, sur une autre carte, avec son propre catalogue.
            Npcs.PonerDelSueno(AutreCarte, AutreVendeur, 300, 1);
            NpcShops.SetCatalogueForTests(AutreVendeur, Objet);
            long acteur = Npcs.OnMap(AutreCarte).Single().ContextualId;
            Assert.Equal(_session.State.OpenNpcShopId, acteur);
            _session.State.OpenNpcShopNpcId = AutreVendeur;
            Prix(1);
            _session.State.Kamas = 1000;

            await Acheter(5);

            Assert.Equal(0, Possede(Objet));
            Assert.Equal(1000, _session.State.Kamas);
        }

        [Fact]
        public async Task Des_jetons_plus_nombreux_en_memoire_qu_en_base_ne_paient_pas()
        {
            EnJetons(prix: 4, possedes: 20);
            Sql($"UPDATE CharacterItems SET Quantity = 2 WHERE CharacterId = {Perso} AND Gid = {Jeton};");

            await Acheter(3);   // 12 jetons ; la base n'en a que 2

            Assert.Equal(0, Possede(Objet));
            Assert.Equal(2, Possede(Jeton));
        }

        [Fact]
        public async Task La_derniere_pile_de_jetons_paie_juste_et_part()
        {
            EnJetons(prix: 4, possedes: 12);

            await Acheter(3);

            Assert.Equal(3, Possede(Objet));
            Assert.Equal(0, Possede(Jeton));
        }

        [Fact]
        public void Des_jetons_retires_se_rendent_meme_si_la_pile_est_partie()
        {
            Poser(Jeton, 12, "[]");
            long uid = Sql($"SELECT Uid FROM CharacterItems WHERE CharacterId = {Perso} AND Gid = {Jeton};");
            string connexion = DatabaseManager.WorldConnectionString;

            var retrait = Astresang.Server.Ajouts.VentePnj.PaiementJetons.Retirer(connexion, Perso, uid, 12);
            Assert.True(retrait.Ok);
            Assert.Equal(0, Possede(Jeton));
            Assert.False(Astresang.Server.Ajouts.VentePnj.PaiementJetons.Retirer(connexion, Perso, uid, 1).Ok);

            Assert.True(Astresang.Server.Ajouts.VentePnj.PaiementJetons.Rendre(connexion, Perso, uid, 12, retrait));
            Assert.Equal(12, Possede(Jeton));
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-67 (reprise de D1b-14) : changer de carte pendant un échange ou avec la banque
    /// ouverte, et les boutons « Transférer » (tout, existants, liste). Deux joueurs sans client, une
    /// base d'essai : on vérifie qu'aucun objet ni kama ne se perd ni ne se double.
    /// Même collection que la garde des transactions (états statiques partagés : stocks, drapeaux).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class BanqueEchangeRepriseTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "banque67-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 7_000_000;
        private readonly Func<int, int?>? _drapeauxAvant;

        private const long CompteA = 31, CompteB = 32, Alice = 301, Bob = 302;
        private const long Carte = 154010883, AutreCarte = 154010371;
        private const int Epee = 44, Pain = 289, Lie = 999, Bois = 303;
        private const string Effets = "[[118,25,0,0],[-1,1234,0,0]]";

        private readonly GameSession _a, _b;

        public BanqueEchangeRepriseTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            Executer(@"
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                    Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                INSERT INTO Characters VALUES (301, 31, 1000), (302, 32, 500);");
            // Alice : une épée à ligne cachée, 10 pains, un objet lié, une épée portée. Bob : 5 bois.
            _a = Joueur(CompteA, Alice, 1000,
                (1, Epee, 1, Equipment.Bag, Effets), (2, Pain, 10, Equipment.Bag, "[]"), (3, Lie, 1, Equipment.Bag, "[[981,0,0,0]]"), (4, Epee, 1, 1, "[]"));
            _b = Joueur(CompteB, Bob, 500, (5, Bois, 5, Equipment.Bag, "[[125,3,0,0]]"));

            _drapeauxAvant = ObjetsLies.LireDrapeaux;
            ObjetsLies.LireDrapeaux = _ => 1092;   // l'objet 3 est lié au personnage par son effet 981
            StockEchange.Actuel = new StockEchange(_connexion) { UidNeuf = () => ++_uid };
            var banque = StockBanque.Creer(_connexion);
            banque.UidNeuf = () => ++_uid;
            StockBanque.Actuel = banque;
        }

        public void Dispose()
        {
            EtatModules.Oublier(_a);
            EtatModules.Oublier(_b);
            ObjetsLies.LireDrapeaux = _drapeauxAvant;
            StockEchange.Actuel = null!;
            StockBanque.Actuel = null!;
            GardeTransactions.Vider();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────────

        private void Executer(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            t.ExecuteNonQuery();
        }

        private object? Valeur(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return t.ExecuteScalar();
        }

        private GameSession Joueur(long compte, long perso, long kamas, params (long Uid, int Gid, int N, int Pos, string Effets)[] objets)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.MapId = Carte;
            s.State.Kamas = kamas;
            s.EnterWorld();
            using (SessionContext.Push(s))
                foreach (var o in objets)
                {
                    Equipment.Add(o.Uid, o.Gid, o.N, o.Pos, o.Effets);
                    Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({perso}, {o.Uid}, {o.Gid}, {o.N}, {o.Pos}, '{o.Effets}');");
                }
            return s;
        }

        /// <summary>Un échange accepté entre Alice et Bob (comme après kbl puis kgi).</summary>
        private EchangeJoueurs Ouvrir(bool accepte = true)
        {
            var e = new EchangeJoueurs(_a, _b) { Ouvert = accepte };
            EtatModules.De<EtatEchange>(_a).Courant = e;
            EtatModules.De<EtatEchange>(_b).Courant = e;
            return e;
        }

        private static byte[] Trame(string op, Pb corps) => ConnectionProtocol.Push(op, corps.Build());

        private static async Task Poser(GameSession s, long uid, long n)
        {
            using (SessionContext.Push(s)) await Echanges.ObjetAsync(s, Trame("kcr", Pb.New().Var(1, n).Var(2, uid)));
        }

        private static async Task Kamas(GameSession s, long n)
        {
            using (SessionContext.Push(s)) await Echanges.KamasAsync(s, Trame("kee", Pb.New().Var(1, n)));
        }

        private static async Task Pret(GameSession s)
        {
            using (SessionContext.Push(s)) await Echanges.PretAsync(s, Trame("kep", Pb.New().Var(1, 1).Var(2, 1)));
        }

        /// <summary>Tout ce qui existe, base et mémoire : (perso, gid) → quantité, et les kamas.</summary>
        private (Dictionary<(long, long), long> Objets, long KamasTotal) Inventaire()
        {
            var objets = new Dictionary<(long, long), long>();
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = "SELECT CharacterId, Gid, SUM(Quantity) FROM CharacterItems GROUP BY CharacterId, Gid;";
            using (var r = t.ExecuteReader())
                while (r.Read()) objets[(r.GetInt64(0), r.GetInt64(1))] = r.GetInt64(2);
            long kamas = (long)Valeur("SELECT SUM(Kamas) FROM Characters")!;
            return (objets, kamas);
        }

        private static long EnMemoire(GameSession s, int gid)
        {
            using (SessionContext.Push(s)) return Equipment.All.Where(i => i.Template == gid).Sum(i => (long)i.Quantity);
        }

        // ─── Changement de carte pendant un échange ─────────────────────────────────────────────

        [Theory]
        [InlineData(false, 2L, 2)]
        [InlineData(true, 21L, 5)]
        public async Task Le_sac_en_session_suit_l_uid_effectivement_credite(bool secondePile, long uid, int total)
        {
            using (SessionContext.Push(_a)) Equipment.Remove(2, 8);
            Executer("UPDATE CharacterItems SET Quantity = 2 WHERE Uid = 2;");
            void DonnerUnePileABob(long pile, int quantite)
            {
                using (SessionContext.Push(_b)) Equipment.Add(pile, Pain, quantite, Equipment.Bag, "[]");
                Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES ({Bob}, {pile}, {Pain}, {quantite}, '[]');");
            }
            DonnerUnePileABob(20, int.MaxValue - 1);
            if (secondePile) DonnerUnePileABob(21, 3);

            var echange = Ouvrir();
            await Poser(_a, 2, 2);
            await Pret(_a);
            await Pret(_b);

            Assert.True(echange.Fini);
            Assert.Equal(0, EnMemoire(_a, Pain));
            using (SessionContext.Push(_b))
            {
                Assert.Equal(int.MaxValue - 1, Assert.Single(Equipment.All, i => i.Uid == 20).Quantity);
                Assert.Equal(total, Assert.Single(Equipment.All, i => i.Uid == uid).Quantity);
                Assert.DoesNotContain(Equipment.All, i => i.Uid == 0);
            }
            Assert.Equal((long)total, Valeur($"SELECT Quantity FROM CharacterItems WHERE CharacterId = {Bob} AND Uid = {uid}"));
        }

        [Fact]
        public async Task Le_code_PIN_demande_au_Valider_laisse_l_echange_ouvert_et_le_second_Valider_conclut()
        {
            // D1b-235 : Bob ne pose que des kamas ; son compte a un code PIN pas encore tapé. Avant, le PIN n'était
            // jugé qu'à la conclusion et annulait tout l'échange ; maintenant son « Valider » est refusé seul.
            string? pinDe = "Code PIN demandé.";
            var pinAvant = GardeTransactions.DemandePin;
            GardeTransactions.DemandePin = t => t.De.Compte == CompteB ? pinDe : null;
            try
            {
                var e = Ouvrir();
                await Poser(_a, 2, 4);
                await Kamas(_b, 300);
                await Pret(_a);
                await Pret(_b);
                Assert.False(e.Fini);
                Assert.DoesNotContain(Bob, e.Prets);
                Assert.Equal(10, EnMemoire(_a, Pain));

                pinDe = null;   // Bob tape son code, puis valide de nouveau
                await Pret(_b);
                Assert.True(e.Fini);
                Assert.Equal(1300L, Valeur("SELECT Kamas FROM Characters WHERE Id = 301"));
                Assert.Equal(6, EnMemoire(_a, Pain));
                Assert.Equal(4, EnMemoire(_b, Pain));
            }
            finally { GardeTransactions.DemandePin = pinAvant; }
        }

        [Fact]
        public async Task Changer_de_carte_pendant_un_echange_l_annule_sans_rien_perdre_ni_doubler()
        {
            var e = Ouvrir();
            var avant = Inventaire();
            await Poser(_a, 1, 1);
            await Poser(_a, 2, 4);
            await Kamas(_b, 300);
            await Poser(_b, 5, 5);
            await Pret(_a);
            Assert.Equal(2, e.OffreDe(Alice).Count);

            // Alice part (téléportation, potion de rappel…) : l'accroche CarteAffichee arrive.
            _a.State.MapId = AutreCarte;
            await RoutesBanqueEchange.CarteAfficheeAsync(_a, AutreCarte);

            Assert.True(e.Fini);
            Assert.Null(Echanges.De(_a));
            Assert.Null(Echanges.De(_b));
            // Bob valide quand même : il n'y a plus d'échange, rien ne s'écrit.
            await Pret(_b);
            var apres = Inventaire();
            Assert.Equal(avant.Objets, apres.Objets);
            Assert.Equal(avant.KamasTotal, apres.KamasTotal);
            Assert.Equal(1000L, Valeur("SELECT Kamas FROM Characters WHERE Id = 301"));
            Assert.Equal(Effets, Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(1000, _a.State.Kamas);
            Assert.Equal(500, _b.State.Kamas);
            Assert.Equal(10, EnMemoire(_a, Pain));
            Assert.Equal(5, EnMemoire(_b, Bois));
            Assert.Equal(0, EnMemoire(_b, Pain));
        }

        [Fact]
        public async Task Changer_de_carte_avant_d_accepter_annule_la_demande()
        {
            var e = Ouvrir(accepte: false);
            Assert.True(Echanges.AttendSaReponse(_b));
            _b.State.MapId = AutreCarte;
            await RoutesBanqueEchange.CarteAfficheeAsync(_b, AutreCarte);
            Assert.True(e.Fini);
            Assert.False(Echanges.AttendSaReponse(_b));
            Assert.False(Echanges.EnCours(_a));
        }

        [Fact]
        public async Task Revenir_sur_la_meme_carte_ne_ferme_rien()
        {
            var e = Ouvrir();
            await RoutesBanqueEchange.CarteAfficheeAsync(_a, Carte);   // fin d'un combat, carte renvoyée
            Assert.False(e.Fini);
            Assert.True(Echanges.EstOuvert(_b));
        }

        [Fact]
        public async Task Sans_l_accroche_la_fin_refuse_un_echange_entre_deux_cartes()
        {
            // Filet : la carte a changé sans que l'accroche passe (ou en même temps que « Valider »).
            var e = Ouvrir();
            var avant = Inventaire();
            await Poser(_a, 1, 1);
            await Kamas(_b, 300);
            _b.State.MapId = AutreCarte;
            await Pret(_a);
            await Pret(_b);
            Assert.True(e.Fini);
            Assert.Equal(avant.Objets, Inventaire().Objets);
            Assert.Equal(Alice, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(500L, Valeur("SELECT Kamas FROM Characters WHERE Id = 302"));
        }

        [Fact]
        public async Task Sur_la_meme_carte_l_echange_se_fait_une_seule_fois()
        {
            var e = Ouvrir();
            var avant = Inventaire();
            await Poser(_a, 1, 1);
            await Poser(_a, 2, 4);
            await Kamas(_b, 300);
            await Pret(_a);
            await Pret(_b);
            await Pret(_b);   // un second « Valider » ne refait rien
            Assert.True(e.Fini);

            var apres = Inventaire();
            Assert.Equal(avant.KamasTotal, apres.KamasTotal);
            Assert.Equal(avant.Objets.Values.Sum(), apres.Objets.Values.Sum());
            Assert.Equal(Bob, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(Effets, Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(6L, apres.Objets[(Alice, Pain)]);
            Assert.Equal(4L, apres.Objets[(Bob, Pain)]);
            Assert.Equal(1300, _a.State.Kamas);
            Assert.Equal(200, _b.State.Kamas);
            Assert.Equal(4, EnMemoire(_b, Pain));
            Assert.Equal(6, EnMemoire(_a, Pain));
        }

        // ─── Tout transférer dans l'échange ─────────────────────────────────────────────────────

        [Fact]
        public async Task Tout_transferer_met_le_sac_dans_l_offre_sauf_le_lie_et_le_porte()
        {
            var e = Ouvrir();
            await Pret(_b);
            int n;
            using (SessionContext.Push(_a)) n = await Echanges.TransfererAsync(_a, Transfert.ToutDuSac);
            Assert.Equal(2, n);
            Assert.Equal(new Dictionary<long, int> { [1] = 1, [2] = 10 }, e.OffreDe(Alice));
            Assert.Empty(e.Prets);   // l'offre a bougé : plus personne n'est prêt

            using (SessionContext.Push(_a)) n = await Echanges.TransfererAsync(_a, Transfert.ToutVersSac);
            Assert.Equal(2, n);
            Assert.Empty(e.OffreDe(Alice));
        }

        [Fact]
        public async Task Transferer_les_existants_et_une_liste_dans_l_echange()
        {
            var e = Ouvrir();
            await Poser(_a, 2, 1);   // un pain dans l'offre
            int n;
            using (SessionContext.Push(_a)) n = await Echanges.TransfererAsync(_a, Transfert.ExistantsDuSac);
            Assert.Equal(1, n);
            Assert.Equal(10, e.OffreDe(Alice)[2]);   // la pile entière
            Assert.False(e.OffreDe(Alice).ContainsKey(1));

            using (SessionContext.Push(_a)) n = await Echanges.TransfererAsync(_a, Transfert.ListeDuSac, new long[] { 1, 3, 4, 999 });
            Assert.Equal(1, n);   // 3 lié, 4 porté, 999 absent
            Assert.Equal(1, e.OffreDe(Alice)[1]);
        }

        // ─── Tout transférer à la banque ────────────────────────────────────────────────────────

        private void OuvrirBanque(GameSession s)
        {
            var etat = EtatModules.De<EtatBanque>(s);
            etat.Ouverte = true;
            etat.Carte = s.MapId;
        }

        [Fact]
        public async Task Tout_deposer_puis_tout_retirer_rend_le_sac_identique()
        {
            OuvrirBanque(_a);
            var avant = Inventaire();
            int n;
            using (SessionContext.Push(_a)) n = await Banque.TransfererAsync(_a, Transfert.ToutDuSac);
            Assert.Equal(2, n);   // l'épée et les pains ; le lié reste, la portée aussi
            Assert.Equal(2, StockBanque.Actuel.Contenu(CompteA).Count);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE CharacterId = 301 AND Position = 63"));
            Assert.Equal(0, EnMemoire(_a, Pain));

            using (SessionContext.Push(_a)) n = await Banque.TransfererAsync(_a, Transfert.ToutVersSac);
            Assert.Equal(2, n);
            Assert.Empty(StockBanque.Actuel.Contenu(CompteA));
            Assert.Equal(avant.Objets, Inventaire().Objets);
            Assert.Equal(Effets, Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(10, EnMemoire(_a, Pain));
        }

        [Fact]
        public async Task Transferer_les_existants_et_une_liste_a_la_banque()
        {
            OuvrirBanque(_a);
            int n;
            using (SessionContext.Push(_a))
            {
                await Banque.DeplacerAsync(_a, Trame("kcr", Pb.New().Var(1, 3).Var(2, 2)));   // 3 pains à la banque
                n = await Banque.TransfererAsync(_a, Transfert.ExistantsDuSac);
            }
            Assert.Equal(1, n);   // les 7 autres pains, pas l'épée
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Gid = 289"));
            Assert.Equal(Alice, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));

            var pains = StockBanque.Actuel.Contenu(CompteA).Where(o => o.Gid == Pain).ToList();
            Assert.Equal(10, pains.Sum(o => o.Quantite));
            using (SessionContext.Push(_a))
                n = await Banque.TransfererAsync(_a, Transfert.ListeVersSac, new[] { (pains[0].Uid, 2), (424242L, 0) });
            Assert.Equal(1, n);
            Assert.Equal(8, StockBanque.Actuel.Contenu(CompteA).Where(o => o.Gid == Pain).Sum(o => o.Quantite));
            Assert.Equal(2, EnMemoire(_a, Pain));
        }

        [Fact]
        public async Task Une_liste_vers_la_banque_ne_retire_rien_de_la_banque()
        {
            OuvrirBanque(_a);
            using (SessionContext.Push(_a))
            {
                await Banque.TransfererAsync(_a, Transfert.ToutDuSac);
                // L'épée est à la banque : la demander « du sac » ne doit pas la faire revenir.
                Assert.Equal(0, await Banque.TransfererAsync(_a, Transfert.ListeDuSac, new[] { (1L, 0) }));
            }
            Assert.NotNull(StockBanque.Actuel.Objet(CompteA, 1));
        }

        [Fact]
        public async Task Changer_de_carte_ferme_la_banque()
        {
            OuvrirBanque(_a);
            await RoutesBanqueEchange.CarteAfficheeAsync(_a, Carte);
            Assert.True(Banque.EstOuverte(_a));
            await RoutesBanqueEchange.CarteAfficheeAsync(_a, AutreCarte);
            Assert.False(Banque.EstOuverte(_a));
            using (SessionContext.Push(_a))
                Assert.Equal(0, await Banque.TransfererAsync(_a, Transfert.ToutDuSac));
        }
    }

    /// <summary>Étape D1b-67 : les messages des boutons « Transférer », tels que le client les écrit.</summary>
    public sealed class ProtocoleTransfertTests
    {
        [Fact]
        public void Les_listes_se_lisent_rangees_ou_une_par_une()
        {
            // kdd { f1 : [7, 300] } rangé (proto3), kcz { f2 : [9] } un par un.
            var kdd = ConnectionProtocol.Push("kdd", Pb.New().Packed(1, new long[] { 7, 300 }).Build());
            Assert.Equal(new[] { (7L, 0), (300L, 0) }, ProtocoleTransfert.ListeBanque("kdd", kdd)!);
            var kcz = ConnectionProtocol.Push("kcz", Pb.New().Var(2, 9).Build());
            Assert.Equal(new[] { (9L, 0) }, ProtocoleTransfert.ListeBanque("kcz", kcz)!);
            var kfv = ConnectionProtocol.Push("kfv", Pb.New().Msg(1, Pb.New().Var(2, 11).Var(3, 4)).Msg(1, Pb.New().Var(2, 12)).Build());
            Assert.Equal(new[] { (11L, 4) }, ProtocoleTransfert.ListeBanque("kfv", kfv)!);
            Assert.Null(ProtocoleTransfert.ListeBanque("kez", ConnectionProtocol.Push("kez", Array.Empty<byte>())));
        }

        [Fact]
        public void Les_sept_boutons_sont_declares_pour_la_banque_et_quatre_pour_l_echange()
        {
            // Les routes de la classe elle-même (Aiguillage.Toutes() peut, pendant que d'autres tests
            // font la découverte en parallèle, rendre une liste incomplète).
            var routes = new RoutesBanqueEchange().Messages().ToList();
            foreach (var (code, quoi, _) in ProtocoleTransfert.Codes)
            {
                Assert.Contains(routes, r => r.Type == code && r.Role.StartsWith("banque : transférer", StringComparison.Ordinal));
                Assert.Equal(ProtocoleTransfert.ServentALEchange(quoi),
                    routes.Any(r => r.Type == code && r.Role.StartsWith("échange : transférer", StringComparison.Ordinal)));
            }
            Assert.Equal(7, ProtocoleTransfert.Codes.Count);
            Assert.Equal(4, ProtocoleTransfert.Codes.Count(c => ProtocoleTransfert.ServentALEchange(c.Quoi)));
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.CoffreGuilde;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.CoffreGuilde
{
    /// <summary>
    /// Étape D1b-73 (reprise de D1b-17, D1b-48 et D1b-33) : déplacer un objet d'un onglet à l'autre
    /// (kgy), modifier un onglet (jlp), onglets ouverts par le niveau de guilde, types acceptés,
    /// ouverture chez le banquier, reste de pile de la banque (ivj), bonus de pods, textes en fichier.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class CoffreGuildeRepriseTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "coffre73-" + Guid.NewGuid().ToString("N"));
        private readonly Func<long, long, DroitsCoffre.Acces> _accesAvant = Server.Ajouts.CoffreGuilde.CoffreGuilde.AccesDe;
        private readonly Func<long, long> _guildeAvant = Server.Ajouts.CoffreGuilde.CoffreGuilde.GuildeDe;
        private readonly Func<IEnumerable<GameSession>> _sessionsAvant = Server.Ajouts.CoffreGuilde.CoffreGuilde.SessionsEnJeu;
        private readonly Func<long, int> _niveauAvant = NiveauxCoffre.NiveauDe;
        private readonly Func<IReadOnlyList<int>> _tousAvant = TypesObjets.Tous;
        private readonly Func<int, int> _typeAvant = TypesObjets.TypeDe;
        private readonly Func<int, int?>? _drapeauxAvant = ObjetsLies.LireDrapeaux;
        private readonly StockCoffreGuilde _stock;
        private readonly Dictionary<long, DroitsCoffre.Acces> _acces = new();
        private readonly List<GameSession> _enJeu = new();
        private int _niveau = 20;
        private long _uid = 9500;

        private const long Alice = StockCoffreGuildeTests.Alice, Bob = StockCoffreGuildeTests.Bob, Guilde = StockCoffreGuildeTests.Guilde;
        private const int Chapeau = 2411, Ble = 287;
        private const int TypeChapeau = 16, TypeBle = 41;

        public CoffreGuildeRepriseTests()
        {
            Directory.CreateDirectory(_dossier);
            string monde = StockCoffreGuildeTests.Preparer(_dossier);
            _stock = StockCoffreGuilde.Creer(monde);
            _stock.UidNeuf = () => ++_uid;
            StockCoffreGuilde.Actuel = _stock;
            string auth = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(auth))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');";
                t.ExecuteNonQuery();
            }
            Restrictions.Actuel = new Restrictions(auth, () => DateTime.UtcNow);
            ObjetsLies.LireDrapeaux = _ => null;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.AccesDe = (g, p) => g == Guilde && _acces.TryGetValue(p, out var a) ? a : DroitsCoffre.Acces.Rien;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.GuildeDe = p => _acces.ContainsKey(p) ? Guilde : 0;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.SessionsEnJeu = () => _enJeu;
            NiveauxCoffre.NiveauDe = g => g == Guilde ? _niveau : 0;
            TypesObjets.Tous = () => new[] { TypeChapeau, TypeBle, 99 };
            TypesObjets.TypeDe = gid => gid == Chapeau ? TypeChapeau : gid == Ble ? TypeBle : 0;
        }

        public void Dispose()
        {
            foreach (var s in _enJeu) EtatModules.Oublier(s);
            StockCoffreGuilde.Actuel = null!;
            Restrictions.Actuel = null;
            ObjetsLies.LireDrapeaux = _drapeauxAvant;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.AccesDe = _accesAvant;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.GuildeDe = _guildeAvant;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.SessionsEnJeu = _sessionsAvant;
            NiveauxCoffre.NiveauDe = _niveauAvant;
            TypesObjets.Tous = _tousAvant;
            TypesObjets.TypeDe = _typeAvant;
            GardeTransactions.Vider();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private GameSession Joueur(long compte, long perso, string nom, int onglet = 1)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.EnterWorld();
            var e = EtatModules.De<EtatCoffre>(s);
            e.Guilde = Guilde;
            e.Onglet = onglet;
            _enJeu.Add(s);
            return s;
        }

        private static async Task<string> Deposer(GameSession s, long uid, int quantite = 0)
        {
            using (SessionContext.Push(s))
                return await Server.Ajouts.CoffreGuilde.CoffreGuilde.DeplacerAsync(s, EtatModules.SiPresent<EtatCoffre>(s)!, uid, quantite);
        }

        private static byte[] Trame(string op, Pb corps) => ConnectionProtocol.Push(op, corps.Build());

        private static List<long> Types(byte[] ito)
            => Server.Ajouts.Banque.Champs.Liste(ito, 1);

        private static List<byte[]> Itos(byte[] ivl)
            => ProtoMessage.Parse(ivl).Fields.Where(f => f.FieldNumber == 1).Select(f => f.BytesValue).ToList();

        // ─── Déplacer entre onglets (kgy) ──────────────────────────────────────────────────────

        [Fact]
        public async Task Kgy_deplace_un_objet_vers_un_autre_onglet_avec_les_deux_droits()
        {
            _acces[Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            var alice = Joueur(11, Alice, "Alice");
            Assert.Equal("", await Deposer(alice, 1));                 // le chapeau dans l'onglet 1

            using (SessionContext.Push(alice))
                await Server.Ajouts.CoffreGuilde.CoffreGuilde.DeplacerEntreOngletsAsync(alice,
                    Trame(ProtocoleCoffreGuilde.DeplacerEntreOnglets, Pb.New().Var(1, 1).Var(2, 3).Var(3, 1)));
            var o = _stock.Objet(Guilde, 1);
            Assert.NotNull(o);
            Assert.Equal(3, o!.Onglet);                                  // même uid, onglet 3
            Assert.Equal(StockCoffreGuildeTests.Effets, o.Effets);

            // Bras droit (onglet 1 seulement) : il ne peut pas déposer dans l'onglet 2.
            var rangs = GuildStore.DefaultRanks(Guilde);
            _acces[Bob] = new DroitsCoffre.Acces(false, DroitsCoffre.Lire(rangs.Single(r => r.Id == 2).Rights));
            var bob = Joueur(22, Bob, "Bob");
            Assert.Equal("", await Deposer(bob, 9));                     // 3 bois de Bob dans l'onglet 1
            string refus;
            using (SessionContext.Push(bob))
                refus = await Server.Ajouts.CoffreGuilde.CoffreGuilde.TransfererAsync(bob, 9, 0, 2);
            Assert.Contains("déposer", refus);
            Assert.Equal(1, _stock.Objet(Guilde, 9)!.Onglet);
        }

        [Fact]
        public async Task Kgy_une_part_de_pile_rejoint_la_pile_identique_de_l_autre_onglet()
        {
            _acces[Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            var alice = Joueur(11, Alice, "Alice");
            Assert.Equal("", await Deposer(alice, 2));                   // 10 blés, onglet 1
            EtatModules.De<EtatCoffre>(alice).Onglet = 2;
            Assert.Equal("", await Deposer(alice, 3, 2));                // 2 blés, onglet 2
            long pile2 = _stock.Contenu(Guilde, 2).Single().Uid;

            using (SessionContext.Push(alice))
                Assert.Equal("", await Server.Ajouts.CoffreGuilde.CoffreGuilde.TransfererAsync(alice, 2, 4, 2));
            Assert.Equal(6, _stock.Objet(Guilde, 2)!.Quantite);
            Assert.Equal(6, _stock.Objet(Guilde, pile2)!.Quantite);
            Assert.Equal(12, _stock.Contenu(Guilde, 1).Concat(_stock.Contenu(Guilde, 2)).Sum(o => o.Quantite));
        }

        // ─── Le menu « déplacer vers » n'est plus grisé : les types acceptés ───────────────────

        [Fact]
        public void Un_onglet_sans_limite_envoie_tous_les_types_et_un_onglet_limite_les_siens()
        {
            var ivl = ProtocoleCoffreGuilde.ListeOnglets(new[]
            {
                new ProtocoleCoffreGuilde.InfoOnglet(1, "Tout", 76),
                new ProtocoleCoffreGuilde.InfoOnglet(2, "Chapeaux", 76, new[] { TypeChapeau }),
            });
            var itos = Itos(ivl);
            Assert.Equal(new long[] { TypeChapeau, TypeBle, 99 }, Types(itos[0]));   // liste vide = menu grisé dans le client
            Assert.Equal(new long[] { TypeChapeau }, Types(itos[1]));
        }

        [Fact]
        public async Task Un_onglet_limite_refuse_un_autre_type_d_objet()
        {
            _acces[Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            _stock.NommerOnglet(Guilde, 1, "Chapeaux", 76, new[] { TypeChapeau });
            var alice = Joueur(11, Alice, "Alice");
            Assert.Contains("type", await Deposer(alice, 2));            // du blé : refusé
            Assert.Equal("", await Deposer(alice, 1));                    // le chapeau : accepté
            Assert.Equal(1, _stock.Cases(Guilde, 1));
        }

        // ─── Onglets ouverts par le niveau de la guilde ────────────────────────────────────────

        [Fact]
        public async Task Le_niveau_de_guilde_ouvre_les_onglets_3_7_11_et_un_onglet_ferme_garde_ses_objets()
        {
            Assert.Equal(new[] { 1, 3, 7, 11 }, NiveauxCoffre.Lire(NiveauxCoffre.Officiel));
            Assert.Equal(new[] { 1, 1, 7, 11 }, NiveauxCoffre.Lire("1,1"));
            Assert.Equal(new[] { 1, 3, 7, 11 }, NiveauxCoffre.Lire("abc"));

            _acces[Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            var alice = Joueur(11, Alice, "Alice", onglet: 2);
            _niveau = 2;
            Assert.Contains("niveau 3", await Deposer(alice, 1));         // onglet 2 : niveau 3
            Assert.Equal(0, _stock.Cases(Guilde, 2));
            Assert.Equal(new[] { 1 }, Server.Ajouts.CoffreGuilde.CoffreGuilde.OngletsDe(Guilde, 4).Select(o => o.Numero));

            _niveau = 3;
            Assert.Equal("", await Deposer(alice, 1));
            Assert.Equal(new[] { 1, 2 }, Server.Ajouts.CoffreGuilde.CoffreGuilde.OngletsDe(Guilde, 4).Select(o => o.Numero));

            // Le niveau redescend (réglage changé) : l'onglet 2 reste visible, on peut en retirer, rien n'y entre.
            _niveau = 1;
            var onglets = Server.Ajouts.CoffreGuilde.CoffreGuilde.OngletsDe(Guilde, 4);
            Assert.Equal(new[] { 1, 2 }, onglets.Select(o => o.Numero));
            Assert.Equal(new[] { Server.Ajouts.CoffreGuilde.CoffreGuilde.TypeAucun }, onglets[1].Types);
            Assert.Equal("", await Deposer(alice, 1));                    // retrait : permis
            Assert.NotNull(_stock.DansLeSac(Alice, 1));
            Assert.Contains("niveau 3", await Deposer(alice, 1));         // le redéposer : refusé
        }

        // ─── Modifier un onglet (jlp) ──────────────────────────────────────────────────────────

        [Fact]
        public void Jlp_se_lit_nom_onglet_types_icone_avec_repli()
        {
            var m = ProtocoleCoffreGuilde.LireModification(Pb.New().Str(1, "Ressources").Var(2, 3).Packed(3, new long[] { 41, 16 }).Var(4, 120).Build());
            Assert.NotNull(m);
            Assert.Equal((3, "Ressources", 120), (m!.Onglet, m.Nom, m.Picto));
            Assert.Equal(new[] { 16, 41 }, m.Types);
            // Si f2 n'est pas un numéro d'onglet, c'est f4 qui l'est.
            var r = ProtocoleCoffreGuilde.LireModification(Pb.New().Str(1, "X").Var(2, 76).Var(4, 2).Build());
            Assert.Equal((2, 76), (r!.Onglet, r.Picto));
            Assert.Null(ProtocoleCoffreGuilde.LireModification(Pb.New().Str(1, "X").Var(2, 76).Var(4, 90).Build()));
        }

        [Fact]
        public async Task Jlp_renomme_un_onglet_avec_le_droit_de_gerer_seulement()
        {
            _acces[Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            var rangs = GuildStore.DefaultRanks(Guilde);
            _acces[Bob] = new DroitsCoffre.Acces(false, DroitsCoffre.Lire(rangs.Single(r => r.Id == GuildStore.RankNewcomer).Rights));
            var alice = Joueur(11, Alice, "Alice");
            var bob = Joueur(22, Bob, "Bob");

            Assert.Contains("modifier", await Server.Ajouts.CoffreGuilde.CoffreGuilde.ModifierOngletAsync(bob,
                new ProtocoleCoffreGuilde.Modification(1, "Pirate", 80, new List<int>())));
            Assert.Empty(_stock.Onglets(Guilde));

            Assert.Contains("pas accepté", await Server.Ajouts.CoffreGuilde.CoffreGuilde.ModifierOngletAsync(alice,
                new ProtocoleCoffreGuilde.Modification(1, new string('a', 31), 80, new List<int>())));

            Assert.Equal("", await Server.Ajouts.CoffreGuilde.CoffreGuilde.ModifierOngletAsync(alice,
                new ProtocoleCoffreGuilde.Modification(1, "  Ressources  ", 80, new List<int> { TypeBle })));
            var o = _stock.Onglets(Guilde)[1];
            Assert.Equal(("Ressources", 80), (o.Nom, o.Picto));
            Assert.Equal(new[] { TypeBle }, o.Types);

            // Tous les types cochés = aucune limite.
            Assert.Equal("", await Server.Ajouts.CoffreGuilde.CoffreGuilde.ModifierOngletAsync(alice,
                new ProtocoleCoffreGuilde.Modification(1, "Tout", 80, new List<int> { 99, TypeBle, TypeChapeau })));
            Assert.Empty(_stock.Onglets(Guilde)[1].Types);
            var info = Server.Ajouts.CoffreGuilde.CoffreGuilde.OngletsDe(Guilde, 4)[0];
            Assert.Equal("Tout", info.Nom);
        }

        [Fact]
        public void Une_base_d_avant_l_etape_recoit_la_colonne_des_types()
        {
            string connexion = $"Data Source={Path.Combine(_dossier, "ancienne.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(connexion))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE CoffreGuildeOnglets (Guilde INTEGER NOT NULL, Onglet INTEGER NOT NULL, Nom TEXT NOT NULL DEFAULT '',
                                  Picto INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (Guilde, Onglet));
                                  INSERT INTO CoffreGuildeOnglets VALUES (7, 2, 'Vieux', 76);";
                t.ExecuteNonQuery();
            }
            var stock = StockCoffreGuilde.Creer(connexion);
            var o = stock.Onglets(7)[2];
            Assert.Equal("Vieux", o.Nom);
            Assert.Empty(o.Types);
        }

        // ─── Ouvrir chez le banquier ───────────────────────────────────────────────────────────

        [Fact]
        public void Le_passage_chez_le_banquier_vaut_sur_sa_carte_seulement()
        {
            var s = GameSession.SinSocket();
            s.BindAccount(11, 1);
            s.State.CharacterId = Alice;
            s.State.MapId = 154010883;
            s.EnterWorld();
            _enJeu.Add(s);
            Assert.False(Banque.VientDeLaBanque(s));
            EtatModules.De<PassageBanque>(s).Carte = 154010883;
            Assert.True(Banque.VientDeLaBanque(s));
            s.State.MapId = 154010371;
            Assert.False(Banque.VientDeLaBanque(s));
        }

        // ─── Banque : le reste d'une pile (D1b-17 → D1b-48) ────────────────────────────────────

        [Fact]
        public void Le_reste_d_une_pile_deposee_a_la_banque_part_en_ivj_avec_la_quantite_totale()
        {
            byte[] trame = Banque.ResteDuSac(2, new StockBanque.ObjetBanque(2, Ble, 27, "[]"));
            byte[]? ivj = ConnectionProtocol.ReadPayload(trame, Op.Ivj);
            Assert.NotNull(ivj);                                           // et non iua, qui additionne
            Assert.Null(ConnectionProtocol.ReadPayload(trame, Op.Iua));
            var corps = ProtoMessage.Parse(ivj!).Fields.Single(f => f.FieldNumber == 3).BytesValue;
            Assert.Equal(2, Server.Ajouts.Banque.Champs.Var(corps, 2));
            Assert.Equal(27, Server.Ajouts.Banque.Champs.Var(corps, 3));
            Assert.NotNull(ConnectionProtocol.ReadPayload(Banque.ResteDuSac(2, null), Op.Ium));
        }

        // ─── XP de guilde : ce que le niveau donne ─────────────────────────────────────────────

        [Fact]
        public void Le_bonus_de_pods_est_celui_du_plus_haut_palier_atteint()
        {
            Assert.Equal(0, EffetsNiveauGuilde.BonusPods(4, EffetsNiveauGuilde.PodsOfficiels));
            Assert.Equal(1000, EffetsNiveauGuilde.BonusPods(5, EffetsNiveauGuilde.PodsOfficiels));
            Assert.Equal(2000, EffetsNiveauGuilde.BonusPods(18, EffetsNiveauGuilde.PodsOfficiels));
            Assert.Equal(3000, EffetsNiveauGuilde.BonusPods(20, EffetsNiveauGuilde.PodsOfficiels));
            Assert.Equal(0, EffetsNiveauGuilde.BonusPods(20, ""));
            Assert.Equal(500, EffetsNiveauGuilde.BonusPods(3, "x, 2:500, 9:-1"));
        }

        // ─── Textes sortis du code ─────────────────────────────────────────────────────────────

        public static IEnumerable<object[]> FichiersDeTextes()
        {
            yield return new object[] { TextesCoffreGuilde.Fichier, TextesCoffreGuilde.Cles.ToArray() };
            yield return new object[] { TextesXpGuilde.Fichier, TextesXpGuilde.Cles.ToArray() };
        }

        [Theory]
        [MemberData(nameof(FichiersDeTextes))]
        public void Chaque_phrase_du_code_est_dans_son_fichier_en_trois_langues(string fichier, string[] cles)
        {
            string chemin = Path.Combine(Racine(), "datos", fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (var langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (var cle in cles)
                    Assert.False(string.IsNullOrWhiteSpace(phrases.GetProperty(cle).GetString()), $"{fichier} {langue} {cle}");
            }
        }

        [Fact]
        public void Les_phrases_du_coffre_se_lisent_dans_la_langue_avec_leurs_valeurs()
        {
            Assert.Contains("niveau 7", TextesCoffreGuilde.Get("fr", "onglet_verrouille", 7));
            Assert.Contains("level 7", TextesCoffreGuilde.Get("en", "onglet_verrouille", 7));
            Assert.Equal("Coffre 2", ProtocoleCoffreGuilde.NomParDefaut(2, "fr"));
            Assert.Equal("Cofre 2", ProtocoleCoffreGuilde.NomParDefaut(2, "es"));
            Assert.Contains("EssaisXP", TextesXpGuilde.Get("fr", "niveau_gagne", "EssaisXP", 2));
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "datos"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("datos");
        }
    }
}

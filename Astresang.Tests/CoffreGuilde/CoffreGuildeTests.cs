using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.CoffreGuilde;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.CoffreGuilde
{
    /// <summary>Étape D1b-17 : les droits du coffre, lus comme le client les range.</summary>
    public sealed class DroitsCoffreTests
    {
        [Fact]
        public void Les_droits_packes_se_lisent_et_les_rangs_de_depart_donnent_le_bon_acces()
        {
            Assert.Equal(new HashSet<int> { 1, 8, 24, 300 }, DroitsCoffre.Lire(new byte[] { 0x01, 0x08, 0x18, 0xAC, 0x02 }));
            Assert.Empty(DroitsCoffre.Lire(null));

            var rangs = GuildStore.DefaultRanks(7);
            DroitsCoffre.Acces De(int id) => new(id == GuildStore.RankLeader, DroitsCoffre.Lire(rangs.Single(r => r.Id == id).Rights));

            // Le meneur : tout, partout.
            var meneur = De(1);
            for (int o = 1; o <= 4; o++) Assert.True(meneur.Consulter(o) && meneur.Deposer(o) && meneur.Retirer(o));
            Assert.True(meneur.Gerer);
            // Le bras droit (rang 2 du jeu) : le premier onglet, en entier ; pas les autres.
            var bras = De(2);
            Assert.True(bras.Consulter(1) && bras.Deposer(1) && bras.Retirer(1));
            Assert.False(bras.Consulter(2) || bras.Deposer(2) || bras.Retirer(2));
            Assert.Equal(1, bras.PremierVisible(4));
            // Le nouveau venu (rang 4) : rien.
            var nouveau = De(GuildStore.RankNewcomer);
            Assert.False(nouveau.Consulter(1) || nouveau.Deposer(1) || nouveau.Retirer(1));
            Assert.Equal(0, nouveau.PremierVisible(4));
        }

        [Fact]
        public void Deposer_ou_retirer_demande_aussi_de_voir_l_onglet()
        {
            // Déposer et retirer l'onglet 2 sans le droit de le consulter : refusé.
            var a = new DroitsCoffre.Acces(false, new[] { 30, 29 });
            Assert.False(a.Deposer(2));
            Assert.False(a.Retirer(2));
            var b = new DroitsCoffre.Acces(false, new[] { 31, 30 });
            Assert.True(b.Deposer(2));
            Assert.False(b.Retirer(2));
            Assert.Throws<ArgumentOutOfRangeException>(() => DroitsCoffre.De(5));
        }
    }

    /// <summary>Étape D1b-17 : les messages du coffre.</summary>
    public sealed class ProtocoleCoffreGuildeTests
    {
        private static Dictionary<int, long> Entiers(byte[] corps)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.WireType == 0).ToDictionary(f => f.FieldNumber, f => (long)f.VarIntValue);

        [Fact]
        public void L_ouverture_et_les_onglets_portent_les_champs_lus_dans_le_client()
        {
            var kbk = Entiers(ProtocoleCoffreGuilde.Ouverture(2, 100));
            Assert.Equal(22, kbk[1]);
            Assert.Equal(2, kbk[2]);
            Assert.Equal(100, kbk[3]);

            var ivl = ProtocoleCoffreGuilde.ListeOnglets(new[]
            {
                new ProtocoleCoffreGuilde.InfoOnglet(1, "", 0),
                new ProtocoleCoffreGuilde.InfoOnglet(3, "Ressources", 12),
            });
            var itos = ProtoMessage.Parse(ivl).Fields.Where(f => f.FieldNumber == 1).Select(f => f.BytesValue).ToList();
            Assert.Equal(2, itos.Count);
            var un = Entiers(itos[0]);
            Assert.Equal(new long[] { 1, 23, 24, 76, 8 }, new[] { un[2], un[3], un[4], un[5], un[6] });
            Assert.DoesNotContain(ProtoMessage.Parse(itos[0]).Fields, f => f.FieldNumber == 7);
            var trois = Entiers(itos[1]);
            Assert.Equal(new long[] { 3, 34, 33, 12, 32 }, new[] { trois[2], trois[3], trois[4], trois[5], trois[6] });
            Assert.Equal("Ressources", System.Text.Encoding.UTF8.GetString(ProtoMessage.Parse(itos[1]).Fields.Single(f => f.FieldNumber == 7).BytesValue));
        }
    }

    /// <summary>Étape D1b-17 : le stock du coffre et la table des ressources de guilde.</summary>
    public sealed class StockCoffreGuildeTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "coffre-guilde-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private long _uid = 5000;
        internal const long Alice = 101, Bob = 202;
        internal const long Guilde = 7, Autre = 8;
        internal const string Effets = "[[125,30,0,0],[-1,0,0,0]]";

        public StockCoffreGuildeTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = Preparer(_dossier);
        }

        internal static string Preparer(string dossier)
        {
            string connexion = $"Data Source={Path.Combine(dossier, "world.db").Replace('\\', '/')};Pooling=False";
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = $@"
                CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                    Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                    ({Alice}, 1, 2411, 1, 63, '{Effets}'),
                    ({Alice}, 2, 287, 10, 63, '[]'),
                    ({Alice}, 3, 287, 5, 63, '[]'),
                    ({Alice}, 4, 8, 1, 1, '[]'),
                    ({Bob}, 9, 421, 3, 63, '[]');";
            t.ExecuteNonQuery();
            return connexion;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private StockCoffreGuilde Stock() { var s = StockCoffreGuilde.Creer(_connexion); s.UidNeuf = () => ++_uid; return s; }

        private object? Valeur(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return t.ExecuteScalar();
        }

        [Fact]
        public void Une_pile_entiere_deposee_puis_retiree_garde_son_uid_et_ses_lignes_cachees()
        {
            var s = Stock();
            var (m, refus) = s.Deposer(Guilde, 1, Alice, "Alice", 1, -1, 100);
            Assert.Equal(StockCoffreGuilde.Refus.Aucun, refus);
            Assert.Equal(1L, m.Arrive);
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(Effets, s.Objet(Guilde, 1)!.Effets);

            // Bob, de la même guilde, le retire : il arrive chez lui, même uid, mêmes effets.
            var (r, _) = s.Retirer(Guilde, 1, Bob, "Bob", 1, -1);
            Assert.Equal(1L, r.Arrive);
            Assert.Equal(Bob, Valeur("SELECT CharacterId FROM CharacterItems WHERE Uid = 1"));
            Assert.Equal(Effets, Valeur("SELECT Effects FROM CharacterItems WHERE Uid = 1"));
            Assert.Null(s.Objet(Guilde, 1));
            Assert.Equal(new[] { false, true }, s.Journal(Guilde).Select(l => l.Depot).ToArray());
            Assert.Equal(new[] { "Bob", "Alice" }, s.Journal(Guilde).Select(l => l.Nom).ToArray());
        }

        [Fact]
        public void Un_objet_identique_rejoint_sa_pile_et_une_part_prend_un_uid_neuf()
        {
            var s = Stock();
            long part = s.Deposer(Guilde, 1, Alice, "Alice", 2, 4, 100).Mouvement.Arrive;
            Assert.Equal(part, s.Contenu(Guilde, 1).Single().Uid);
            Assert.NotEqual(2L, part);                      // une part : uid neuf
            Assert.Equal(6L, Valeur("SELECT Quantity FROM CharacterItems WHERE Uid = 2"));
            var (m, _) = s.Deposer(Guilde, 1, Alice, "Alice", 3, -1, 100);   // même modèle, mêmes effets
            Assert.True(m.Fusionne);
            Assert.Equal(part, m.Arrive);
            Assert.Equal(9, s.Objet(Guilde, part)!.Quantite);
            Assert.Equal(1, s.Cases(Guilde, 1));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 3"));
        }

        [Fact]
        public void Un_onglet_plein_refuse_un_objet_nouveau_mais_pas_une_pile_deja_la()
        {
            var s = Stock();
            s.Deposer(Guilde, 1, Alice, "Alice", 2, 1, 1);
            Assert.Equal(StockCoffreGuilde.Refus.Plein, s.Deposer(Guilde, 1, Alice, "Alice", 1, -1, 1).Refus);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Uid = 1"));   // resté dans le sac
            Assert.True(s.Deposer(Guilde, 1, Alice, "Alice", 3, -1, 1).Mouvement.Fusionne);
            // Un autre onglet a ses propres cases.
            Assert.Equal(StockCoffreGuilde.Refus.Aucun, s.Deposer(Guilde, 2, Alice, "Alice", 1, -1, 1).Refus);
        }

        [Fact]
        public void Les_objets_portes_et_ceux_des_autres_ne_partent_pas_et_chaque_guilde_a_son_coffre()
        {
            var s = Stock();
            Assert.Equal(StockCoffreGuilde.Refus.Absent, s.Deposer(Guilde, 1, Alice, "Alice", 4, -1, 100).Refus);   // porté
            Assert.Equal(StockCoffreGuilde.Refus.Absent, s.Deposer(Guilde, 1, Alice, "Alice", 9, -1, 100).Refus);   // à Bob
            s.Deposer(Guilde, 1, Alice, "Alice", 1, -1, 100);
            Assert.Empty(s.Contenu(Autre, 1));
            Assert.Equal(StockCoffreGuilde.Refus.Absent, s.Retirer(Autre, 1, Bob, "Bob", 1, -1).Refus);              // autre guilde
            Assert.Equal(StockCoffreGuilde.Refus.Absent, s.Retirer(Guilde, 2, Bob, "Bob", 1, -1).Refus);             // autre onglet
            Assert.NotNull(s.Objet(Guilde, 1));
        }

        [Fact]
        public void Deux_membres_qui_prennent_le_meme_objet_un_seul_l_a()
        {
            var s = Stock();
            s.Deposer(Guilde, 1, Alice, "Alice", 2, -1, 100);
            var p1 = Task.Run(() => s.Retirer(Guilde, 1, Alice, "Alice", 2, -1));
            var p2 = Task.Run(() => s.Retirer(Guilde, 1, Bob, "Bob", 2, -1));
            int faits = new[] { p1.Result, p2.Result }.Count(x => x.Mouvement.Fait);
            Assert.Equal(1, faits);
            Assert.Equal(1L, Valeur("SELECT COUNT(*) FROM CharacterItems WHERE Gid = 287 AND Quantity = 10"));
            Assert.Equal(0L, Valeur("SELECT COUNT(*) FROM CoffreGuildeObjets"));
        }

        [Fact]
        public void Un_objet_change_d_onglet_entier_ou_en_partie()
        {
            var s = Stock();
            s.Deposer(Guilde, 1, Alice, "Alice", 2, -1, 100);
            var (m, _) = s.Transferer(Guilde, 1, 2, 2, -1, 100);
            Assert.Equal(2L, m.Arrive);
            Assert.Equal(2, s.Objet(Guilde, 2)!.Onglet);
            var (p, _) = s.Transferer(Guilde, 2, 3, 2, 4, 100);
            Assert.NotEqual(2L, p.Arrive);
            Assert.Equal(6, s.Objet(Guilde, 2)!.Quantite);
            Assert.Equal(4, s.Objet(Guilde, p.Arrive)!.Quantite);
            Assert.Equal(3, s.Objet(Guilde, p.Arrive)!.Onglet);
        }

        [Fact]
        public void Les_ressources_de_guilde_acceptent_plusieurs_ressources_sans_passer_sous_zero()
        {
            var r = RessourcesGuilde.Creer(_connexion);
            Assert.Equal(1000L, r.Bouger(Guilde, RessourcesGuilde.Kamas, 1000, Alice, "essai"));
            Assert.Equal(5L, r.Bouger(Guilde, RessourcesGuilde.Osatons, 5, Alice, "essai"));
            Assert.Equal(3L, r.Bouger(Guilde, "plume-de-tofu", 3, Bob, "essai"));
            Assert.Null(r.Bouger(Guilde, RessourcesGuilde.Kamas, -1001, Bob, "trop"));
            Assert.Equal(400L, r.Bouger(Guilde, RessourcesGuilde.Kamas, -600, Bob, "retrait"));
            Assert.Null(r.Bouger(Guilde, "Kamas; DROP", 1, Bob, "nom refusé"));
            Assert.Null(r.Bouger(Guilde, RessourcesGuilde.Ogrines, 0, Bob, "rien"));
            Assert.Null(r.Bouger(Guilde, RessourcesGuilde.Kamas, long.MaxValue, Bob, "débordement"));
            Assert.Equal(400L, r.Solde(Guilde, RessourcesGuilde.Kamas));
            Assert.Equal(0L, r.Solde(Autre, RessourcesGuilde.Kamas));
            Assert.Equal(new Dictionary<string, long> { ["kamas"] = 400, ["osatons"] = 5, ["plume-de-tofu"] = 3 }, r.Soldes(Guilde));
            var j = r.Journal(Guilde);
            Assert.Equal(4, j.Count);
            Assert.Equal((-600L, 400L, Bob), (j[0].Variation, j[0].Solde, j[0].Qui));
        }
    }

    /// <summary>Étape D1b-17 : les gestes du coffre, avec les droits du rang et la mise à jour en direct.</summary>
    [Collection("Réglages du serveur")]
    public sealed class CoffreGuildeGestesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "coffre-gestes-" + Guid.NewGuid().ToString("N"));
        private readonly Func<long, long, DroitsCoffre.Acces> _accesAvant = Server.Ajouts.CoffreGuilde.CoffreGuilde.AccesDe;
        private readonly Func<long, long> _guildeAvant = Server.Ajouts.CoffreGuilde.CoffreGuilde.GuildeDe;
        private readonly Func<IEnumerable<GameSession>> _sessionsAvant = Server.Ajouts.CoffreGuilde.CoffreGuilde.SessionsEnJeu;
        private readonly Func<int, int?>? _drapeauxAvant = ObjetsLies.LireDrapeaux;
        private readonly StockCoffreGuilde _stock;
        private readonly Dictionary<long, DroitsCoffre.Acces> _acces = new();
        private readonly List<GameSession> _enJeu = new();
        private long _uid = 9000;

        public CoffreGuildeGestesTests()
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
            Server.Ajouts.CoffreGuilde.CoffreGuilde.AccesDe = (g, p) => g == StockCoffreGuildeTests.Guilde && _acces.TryGetValue(p, out var a) ? a : DroitsCoffre.Acces.Rien;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.GuildeDe = p => _acces.ContainsKey(p) ? StockCoffreGuildeTests.Guilde : 0;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.SessionsEnJeu = () => _enJeu;
        }

        public void Dispose()
        {
            StockCoffreGuilde.Actuel = null!;
            Restrictions.Actuel = null;
            ObjetsLies.LireDrapeaux = _drapeauxAvant;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.AccesDe = _accesAvant;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.GuildeDe = _guildeAvant;
            Server.Ajouts.CoffreGuilde.CoffreGuilde.SessionsEnJeu = _sessionsAvant;
            GardeTransactions.Vider();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private GameSession Joueur(long compte, long perso, string nom)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.EnterWorld();
            var e = EtatModules.De<EtatCoffre>(s);
            e.Guilde = StockCoffreGuildeTests.Guilde;
            e.Onglet = 1;
            _enJeu.Add(s);
            return s;
        }

        private static async Task<string> Geste(GameSession s, long uid, int quantite = 0)
        {
            using (SessionContext.Push(s))
                return await Server.Ajouts.CoffreGuilde.CoffreGuilde.DeplacerAsync(s, EtatModules.SiPresent<EtatCoffre>(s)!, uid, quantite);
        }

        [Fact]
        public async Task Depot_et_retrait_a_deux_comptes_et_un_rang_sans_droit_est_refuse()
        {
            var rangs = GuildStore.DefaultRanks(StockCoffreGuildeTests.Guilde);
            _acces[StockCoffreGuildeTests.Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());                                 // meneur
            _acces[StockCoffreGuildeTests.Bob] = new DroitsCoffre.Acces(false, DroitsCoffre.Lire(rangs.Single(r => r.Id == GuildStore.RankNewcomer).Rights));
            var alice = Joueur(11, StockCoffreGuildeTests.Alice, "Alice");
            var bob = Joueur(22, StockCoffreGuildeTests.Bob, "Bob");

            Assert.Equal("", await Geste(alice, 1));                                             // Alice dépose
            Assert.NotNull(_stock.Objet(StockCoffreGuildeTests.Guilde, 1));

            // Bob, nouveau venu : ni retirer, ni déposer.
            Assert.Contains("ne vous permet pas de retirer", await Geste(bob, 1));
            Assert.Contains("ne vous permet pas de déposer", await Geste(bob, 9));
            Assert.NotNull(_stock.Objet(StockCoffreGuildeTests.Guilde, 1));
            Assert.Null(_stock.Objet(StockCoffreGuildeTests.Guilde, 9));

            // Le meneur le passe bras droit : il retire.
            _acces[StockCoffreGuildeTests.Bob] = new DroitsCoffre.Acces(false, DroitsCoffre.Lire(rangs.Single(r => r.Id == 2).Rights));
            Assert.Equal("", await Geste(bob, 1));
            Assert.Null(_stock.Objet(StockCoffreGuildeTests.Guilde, 1));
            Assert.NotNull(_stock.DansLeSac(StockCoffreGuildeTests.Bob, 1));
        }

        [Fact]
        public async Task Un_objet_lie_ne_va_pas_au_coffre_et_un_ancien_membre_est_refuse()
        {
            ObjetsLies.LireDrapeaux = gid => gid == 287 ? 1088 : null;   // modèle lié au compte
            _acces[StockCoffreGuildeTests.Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            var alice = Joueur(11, StockCoffreGuildeTests.Alice, "Alice");
            Assert.NotEqual("", await Geste(alice, 2));
            Assert.Equal(0, _stock.Cases(StockCoffreGuildeTests.Guilde, 1));

            _acces.Remove(StockCoffreGuildeTests.Alice);                   // partie de la guilde
            Assert.Contains("pas de guilde", await Geste(alice, 1));
            Assert.Null(EtatModules.SiPresent<EtatCoffre>(alice));        // la fenêtre est fermée
        }

        [Fact]
        public void La_mise_a_jour_en_direct_vise_les_autres_membres_sur_le_meme_onglet()
        {
            _acces[StockCoffreGuildeTests.Alice] = new DroitsCoffre.Acces(true, Array.Empty<int>());
            var alice = Joueur(11, StockCoffreGuildeTests.Alice, "Alice");
            var bob = Joueur(22, StockCoffreGuildeTests.Bob, "Bob");
            var carl = Joueur(33, 303, "Carl");
            EtatModules.De<EtatCoffre>(carl).Onglet = 2;
            var dan = Joueur(44, 404, "Dan");
            EtatModules.De<EtatCoffre>(dan).Guilde = StockCoffreGuildeTests.Autre;

            Assert.Equal(new[] { bob }, Server.Ajouts.CoffreGuilde.CoffreGuilde.Regardent(StockCoffreGuildeTests.Guilde, 1, alice));
            Assert.Equal(new[] { carl }, Server.Ajouts.CoffreGuilde.CoffreGuilde.Regardent(StockCoffreGuildeTests.Guilde, 2, alice));
        }
    }
}

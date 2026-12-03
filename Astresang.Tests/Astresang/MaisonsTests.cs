using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// The house tests put doors in the shared Houses tables; Houses.Initialize (PassagesCaseElementTests, another
    /// collection) empties them. Run alone, not beside the other collections (D1b-169: seen failing in the suite).
    /// </summary>
    [CollectionDefinition("Maisons", DisableParallelization = true)]
    public sealed class CollectionMaisons { }

    /// <summary>Étape D1b-37 : les maisons (achat, vente, code, coffre, guilde) sur une base d'essai.</summary>
    [Collection("Maisons")]
    public sealed class MaisonsTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "maisons-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;
        private readonly StockMaisons _stock;
        private readonly byte[] _cleCode = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        private long _uid = 9_000_000;

        private const long CompteA = 11, PersoA = 101, CompteB = 22, PersoB = 201;
        private const string Effets = "[[118,25,0,0],[-1,1234,0,0]]";
        private const long Carte = 990001, Interieur = 990002;
        private const int Porte = 4242;

        public MaisonsTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(_connexion))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"
                    CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Kamas INTEGER DEFAULT 0);
                    CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL,
                        Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);
                    INSERT INTO Characters VALUES (101, 11, 5000000), (201, 22, 3000000);
                    INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES
                        (101, 1, 44, 1, 63, '" + Effets + @"'),
                        (101, 2, 289, 10, 63, '[]'),
                        (101, 3, 45, 1, 1, '[]');";
                t.ExecuteNonQuery();
            }
            _stock = StockMaisons.Creer(_connexion, _cleCode);
            _stock.UidNeuf = () => ++_uid;
        }

        public void Dispose()
        {
            StockMaisons.Actuel = null!;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private long Scalaire(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            using var t = c.CreateCommand();
            t.CommandText = sql;
            return t.ExecuteScalar() is long v ? v : 0;
        }

        [Fact]
        public void Une_porte_donne_toujours_la_meme_maison_et_son_numero_ne_change_pas()
        {
            var a = _stock.Obtenir(Carte, Porte);
            var b = _stock.Obtenir(Carte, Porte);
            var autre = _stock.Obtenir(Carte + 1, Porte);
            Assert.Equal(a.Instance, b.Instance);
            Assert.NotEqual(a.Instance, autre.Instance);
            Assert.True(a.Libre);
            Assert.False(a.EnVente);
        }

        [Fact]
        public void Acheter_une_maison_libre_au_prix_des_donnees()
        {
            var m = _stock.Obtenir(Carte, Porte);
            var r = _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "alice", 5_000_000, 1_000_000, 1_000_000);
            Assert.Equal(StockMaisons.Achat.Fait, r.Issue);
            Assert.Equal(4_000_000, r.KamasApres);
            Assert.Equal(4_000_000, Scalaire("SELECT Kamas FROM Characters WHERE Id = 101"));
            var apres = _stock.ParInstance(m.Instance)!;
            Assert.Equal(CompteA, apres.Compte);
            Assert.Equal("Alice", apres.NomProprio);
            Assert.Equal(StockMaisons.Achat.DejaAVous, _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "alice", 4_000_000, 1_000_000, 1_000_000).Issue);
        }

        [Fact]
        public void Un_prix_different_de_celui_vu_ou_trop_cher_est_refuse_sans_rien_ecrire()
        {
            var m = _stock.Obtenir(Carte, Porte);
            Assert.Equal(StockMaisons.Achat.PrixChange, _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "", 5_000_000, 999, 1_000_000).Issue);
            Assert.Equal(StockMaisons.Achat.PasAssez, _stock.Acheter(m.Instance, CompteB, PersoB, "Bob", "", 3_000_000, 4_000_000, 4_000_000).Issue);
            Assert.True(_stock.ParInstance(m.Instance)!.Libre);
            Assert.Equal(5_000_000, Scalaire("SELECT Kamas FROM Characters WHERE Id = 101"));
        }

        [Fact]
        public void Revendre_l_argent_et_le_coffre_vont_a_la_banque_du_vendeur()
        {
            var m = _stock.Obtenir(Carte, Porte);
            _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "", 5_000_000, 1_000_000, 1_000_000);
            Assert.NotEqual(0, _stock.Deposer(m.Instance, PersoA, 1, 0));
            Assert.Equal(StockMaisons.Achat.PasAVendre, _stock.Acheter(m.Instance, CompteB, PersoB, "Bob", "", 3_000_000, 0, 1_000_000).Issue);
            Assert.False(_stock.MettreEnVente(m.Instance, CompteB, 2_000_000));   // pas à lui
            Assert.True(_stock.MettreEnVente(m.Instance, CompteA, 2_000_000));
            Assert.True(_stock.ChangerCode(m.Instance, CompteA, "1234"));

            var r = _stock.Acheter(m.Instance, CompteB, PersoB, "Bob", "", 3_000_000, 2_000_000, 1_000_000);
            Assert.Equal(StockMaisons.Achat.Fait, r.Issue);
            Assert.Equal(CompteA, r.Vendeur);
            Assert.Equal(1, r.ObjetsRendus);
            Assert.Equal(1_000_000, Scalaire("SELECT Kamas FROM Characters WHERE Id = 201"));
            Assert.Equal(2_000_000, Scalaire("SELECT Kamas FROM BanqueKamas WHERE Compte = 11"));
            Assert.Equal(1, Scalaire("SELECT COUNT(*) FROM BanqueObjets WHERE Compte = 11 AND Uid = 1"));
            Assert.Equal(0, Scalaire("SELECT COUNT(*) FROM MaisonCoffreObjets"));
            var apres = _stock.ParInstance(m.Instance)!;
            Assert.Equal(CompteB, apres.Compte);
            Assert.False(apres.EnVente);
            Assert.False(apres.AvecCode);   // le code de l'ancien propriétaire ne suit pas
        }

        [Fact]
        public void Le_coffre_garde_l_objet_identique_et_partage_une_pile()
        {
            var m = _stock.Obtenir(Carte, Porte);
            _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "", 5_000_000, 1_000_000, 1_000_000);

            Assert.Equal(1, _stock.Deposer(m.Instance, PersoA, 1, 0));              // pile entière : même uid
            Assert.Equal(Effets, _stock.DansLeCoffre(m.Instance, 1)!.Effets);       // ligne cachée intacte
            long part = _stock.Deposer(m.Instance, PersoA, 2, 4);                   // part de pile : uid neuf
            Assert.NotEqual(2, part);
            Assert.Equal(4, _stock.DansLeCoffre(m.Instance, part)!.Quantite);
            Assert.Equal(6, _stock.DansLeSac(PersoA, 2)!.Quantite);
            Assert.Equal(0, _stock.Deposer(m.Instance, PersoA, 3, 0));              // porté : refusé

            // « Après redémarrage » : un autre stock sur la même base relit le coffre.
            var relu = new StockMaisons(_connexion);
            Assert.Equal(2, relu.Coffre(m.Instance).Count);
            Assert.Equal(1, relu.Retirer(m.Instance, PersoA, 1, 0));
            Assert.Equal(Effets, relu.DansLeSac(PersoA, 1)!.Effets);
            Assert.Single(relu.Coffre(m.Instance));
        }

        [Fact]
        public void Code_et_guilde_disent_qui_entre_et_qui_ouvre_le_coffre()
        {
            var libre = new StockMaisons.Maison(1, Carte, Porte, 0, 0, "", "", 0, "", 0, 0);
            Assert.True(Maisons.EntreSansCode(libre, CompteB, 0));
            Assert.False(Maisons.OuvreLeCoffre(libre, CompteB, 0));

            var fermee = libre with { Compte = CompteA, Code = "4321" };
            Assert.True(Maisons.EntreSansCode(fermee, CompteA, 0));
            Assert.False(Maisons.EntreSansCode(fermee, CompteB, 7));
            Assert.True(Maisons.OuvreLeCoffre(fermee, CompteA, 0));
            Assert.False(Maisons.OuvreLeCoffre(fermee, CompteB, 7));

            var partagee = fermee with { Guilde = 7, DroitsGuilde = Maisons.DroitsParDefaut };
            Assert.True(Maisons.EntreSansCode(partagee, CompteB, 7));
            Assert.True(Maisons.OuvreLeCoffre(partagee, CompteB, 7));
            Assert.False(Maisons.EntreSansCode(partagee, CompteB, 8));
            var sansCoffre = partagee with { DroitsGuilde = Maisons.DroitPartage | Maisons.DroitEntrerGuilde };
            Assert.False(Maisons.OuvreLeCoffre(sansCoffre, CompteB, 7));
        }

        [Fact]
        public void Partager_avec_la_guilde_seulement_pour_le_proprietaire()
        {
            var m = _stock.Obtenir(Carte, Porte);
            Assert.False(_stock.PartagerAvecGuilde(m.Instance, CompteA, 7, 41));
            _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "", 5_000_000, 1_000_000, 1_000_000);
            Assert.True(_stock.PartagerAvecGuilde(m.Instance, CompteA, 7, 41));
            Assert.Equal(41, _stock.ParInstance(m.Instance)!.DroitsGuilde);
            Assert.True(_stock.PartagerAvecGuilde(m.Instance, CompteA, 0, 41));
            Assert.Equal(0, _stock.ParInstance(m.Instance)!.DroitsGuilde);
        }

        [Theory]
        [InlineData("1234", true)]
        [InlineData("12345678", true)]
        [InlineData("123456789", false)]
        [InlineData("12a4", false)]
        [InlineData("", false)]
        public void Un_code_est_de_1_a_8_chiffres(string code, bool valide) => Assert.Equal(valide, Maisons.CodeValide(code));

        private static GameSession Session(long compte, long perso)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = "Essai" + perso;
            s.EnterWorld();
            return s;
        }

        private static byte[] Trame(string type, byte[] corps)
            => ConnectionProtocol.Push(type, corps);

        [Fact]
        public void La_migration_hache_les_codes_existants_une_seule_fois()
        {
            var maison = _stock.Obtenir(Carte, Porte);
            var autre = _stock.Obtenir(Carte, Porte + 1);
            var sansCode = _stock.Obtenir(Carte, Porte + 2);
            var ancienCode = 2468.ToString();
            using (var connexion = new SqliteConnection(_connexion))
            {
                connexion.Open();
                using var commande = connexion.CreateCommand();
                commande.CommandText = "UPDATE Maisons SET Code = $code WHERE Instance IN ($maison, $autre);";
                commande.Parameters.AddWithValue("$code", ancienCode);
                commande.Parameters.AddWithValue("$maison", maison.Instance);
                commande.Parameters.AddWithValue("$autre", autre.Instance);
                Assert.Equal(2, commande.ExecuteNonQuery());
            }

            var migre = StockMaisons.Creer(_connexion, _cleCode);
            var relue = migre.ParInstance(maison.Instance)!;
            Assert.NotEqual(ancienCode, relue.Code);
            Assert.True(migre.VerifierCode(relue, ancienCode));
            Assert.False(migre.VerifierCode(relue, "1111"));
            Assert.NotEqual(relue.Code, migre.ParInstance(autre.Instance)!.Code);
            Assert.False(migre.ParInstance(sansCode.Instance)!.AvecCode);
            Assert.Equal(relue.Code, StockMaisons.Creer(_connexion, _cleCode).ParInstance(maison.Instance)!.Code);
        }

        [Fact]
        public async Task Le_code_change_par_le_proprietaire_puis_ferme_la_porte_aux_autres()
        {
            StockMaisons.Actuel = _stock;
            var porte = new Houses.Door(Carte, Porte, 100, 0, Interieur, 0, "", 0, 1, 1);
            Houses.PoserPourEssai(porte, new Houses.Exit(77, 200, 0, true));
            var m = _stock.Obtenir(Carte, Porte);
            _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "", 5_000_000, 1_000_000, 1_000_000);

            var alice = Session(CompteA, PersoA);
            using (SessionContext.Push(alice))
            {
                await Maisons.CompetencePorteAsync(alice, porte, Maisons.CompetenceCode);
                Assert.True(Maisons.DialogueOuvert(alice));
                await Maisons.CodeAsync(alice, null, "2468", changer: true);
                Assert.NotEqual("2468", _stock.ParInstance(m.Instance)!.Code);
                Assert.True(await Maisons.PeutEntrerAsync(alice, porte));
            }

            var bob = Session(CompteB, PersoB);
            using (SessionContext.Push(bob))
            {
                Assert.False(await Maisons.PeutEntrerAsync(bob, porte));         // la fenêtre du code s'ouvre
                await Maisons.CodeAsync(bob, null, "1111", changer: false);       // faux
                Assert.False(await Maisons.PeutEntrerAsync(bob, porte));
                await Maisons.CodeAsync(bob, null, "2468", changer: false);       // bon : la porte s'ouvre une fois
                Assert.True(await Maisons.PeutEntrerAsync(bob, porte));
                Assert.False(await Maisons.PeutEntrerAsync(bob, porte));

                // Bob ne peut ni vendre ni changer le code.
                await Maisons.FermerDialogueAsync(bob);
                await Maisons.CompetencePorteAsync(bob, porte, Maisons.CompetenceVendre);
                Assert.False(Maisons.DialogueOuvert(bob));
            }
        }

        [Fact]
        public async Task Mettre_en_vente_par_la_fenetre_puis_retirer()
        {
            StockMaisons.Actuel = _stock;
            var porte = new Houses.Door(Carte, Porte + 1, 100, 0, Interieur + 1, 0, "", 0, 1, 1);
            Houses.PoserPourEssai(porte, new Houses.Exit(78, 200, 0, true));
            var m = _stock.Obtenir(Carte, Porte + 1);
            _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "", 5_000_000, 1_000_000, 1_000_000);
            var alice = Session(CompteA, PersoA);
            using (SessionContext.Push(alice))
            {
                await Maisons.CompetencePorteAsync(alice, porte, Maisons.CompetenceVendre);
                Assert.True(Maisons.DialogueOuvert(alice));
                var jan = Pb.New().Var(1, 3_500_000).Var(2, m.Instance).Var(3, 1).Build();
                await Maisons.VendreAsync(alice, Trame(ProtocoleMaisons.Vendre, jan));
                Assert.Equal(3_500_000, _stock.ParInstance(m.Instance)!.Prix);
                var annule = Pb.New().Var(1, 3_500_000).Var(2, m.Instance).Build();
                await Maisons.VendreAsync(alice, Trame(ProtocoleMaisons.Vendre, annule));
                Assert.Equal(0, _stock.ParInstance(m.Instance)!.Prix);
            }
        }

        [Fact]
        public void La_plaque_porte_toujours_un_proprietaire_et_le_prix_seulement_en_vente()
        {
            var enVente = ProtoMessage.Parse(ProtocoleMaisons.PlaqueDe(5, 1_000_000, "", "", false)).Fields.Single(f => f.FieldNumber == 1);
            var lnx = ProtoMessage.Parse(enVente.BytesValue).Fields.ToList();
            Assert.Contains(lnx, f => f.FieldNumber == 7 && f.VarIntValue == 1_000_000);
            Assert.Contains(lnx, f => f.FieldNumber == 8 && f.WireType == 2);
            Assert.Contains(lnx, f => f.FieldNumber == 12 && f.VarIntValue == 5);

            var pasEnVente = ProtoMessage.Parse(ProtocoleMaisons.PlaqueDe(5, 0, "Alice", "alice", true)).Fields.Single(f => f.FieldNumber == 1);
            var lnx2 = ProtoMessage.Parse(pasEnVente.BytesValue).Fields.ToList();
            Assert.DoesNotContain(lnx2, f => f.FieldNumber == 7);
            Assert.Contains(lnx2, f => f.FieldNumber == 4 && f.VarIntValue == 1);
            var proprio = ProtoMessage.Parse(lnx2.Single(f => f.FieldNumber == 8).BytesValue).Fields.ToList();
            Assert.Equal("Alice", Encoding.UTF8.GetString(proprio.Single(f => f.FieldNumber == 1).BytesValue));
        }

        [Fact]
        public void L_ouverture_d_achat_dit_le_modele_l_instance_et_le_prix()
        {
            var khr = ProtoMessage.Parse(ProtocoleMaisons.Ouvrir(false, 263, 9, false, 1_000_000)).Fields.ToList();
            Assert.Equal(263, khr.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal(9, khr.Single(f => f.FieldNumber == 3).VarIntValue);
            Assert.DoesNotContain(khr, f => f.FieldNumber == 4);   // 0 = acheter
            Assert.Equal(1_000_000, khr.Single(f => f.FieldNumber == 5).VarIntValue);
            var vente = ProtoMessage.Parse(ProtocoleMaisons.Ouvrir(false, 263, 9, true, 0)).Fields.ToList();
            Assert.Equal(1, vente.Single(f => f.FieldNumber == 4).VarIntValue);
        }

        // ─── Correctif du 21/11 : la fenêtre d'achat plantait chez le client (NullReference khr / khx) ───

        private static ProtoField Seul(System.Collections.Generic.IEnumerable<ProtoField> champs, int n) => champs.Single(f => f.FieldNumber == n);
        private static System.Collections.Generic.List<ProtoField> Champs(byte[] b) => ProtoMessage.Parse(b).Fields.ToList();

        [Fact]
        public void Le_jss_porte_les_maisons_de_la_carte_et_khr_designe_l_une_d_elles()
        {
            StockMaisons.Actuel = _stock;
            var porte = new Houses.Door(Carte + 7, Porte, 100, 0, Interieur + 7, 263, "", 0, 1, 1);
            Houses.PoserPourEssai(porte, new Houses.Exit(79, 200, 0, true));

            var jss = Maisons.ComplementCarte(Carte + 7, CompteA)!;
            var lpx = Champs(Seul(Champs(jss), ProtocoleMaisons.ChampMaisonsDeLaCarte).BytesValue);
            int maison = (int)Seul(lpx, 2).VarIntValue;
            Assert.Equal(263, Seul(lpx, 4).VarIntValue);                          // modèle de HousesDataRoot
            var lpt = Champs(Seul(lpx, 7).BytesValue);                            // cas 7 de mz..ctor : sur la carte
            Assert.Equal(Porte, Seul(lpt, 1).VarIntValue);
            var lnx = Champs(Seul(lpt, 2).BytesValue);
            Assert.Equal(maison, Seul(lnx, 12).VarIntValue);
            Assert.Equal(2, Seul(lnx, 8).WireType);                               // my..ctor lit le propriétaire sans vérifier
            Assert.Equal(1_000_000, Seul(lnx, 7).VarIntValue);                    // libre : prix des données (modèle 263)

            // Ce que fait le client (eqx.bbny) : chercher f2 de khr parmi les maisons de la carte.
            var m = _stock.Obtenir(Carte + 7, Porte);
            var khr = Champs(Maisons.Dialogue(m, false, 1_000_000));
            Assert.Equal(maison, Seul(khr, 2).VarIntValue);
            Assert.Equal(m.Instance, Seul(khr, 3).VarIntValue);
            Assert.Null(Maisons.ComplementCarte(Carte + 8, CompteA));             // pas de porte : rien d'ajouté
        }

        [Fact]
        public void La_liste_du_compte_jaa_contient_la_maison_que_khx_designe()
        {
            StockMaisons.Actuel = _stock;
            var porte = new Houses.Door(Carte + 9, Porte, 100, 0, Interieur + 9, 0, "", 0, 1, 1);
            Houses.PoserPourEssai(porte, new Houses.Exit(80, 200, 0, true));
            Assert.Empty(Champs(Maisons.ListeDuCompte(CompteA)));                // vide, mais le client a sa liste

            var m = _stock.Obtenir(Carte + 9, Porte);
            _stock.Acheter(m.Instance, CompteA, PersoA, "Alice", "alice", 5_000_000, 1_000_000, 1_000_000);
            var lpx = Champs(Seul(Champs(Maisons.ListeDuCompte(CompteA)), 1).BytesValue);
            Assert.Equal(m.Instance, Seul(lpx, 2).VarIntValue);
            Assert.Equal(ReglagesMaisons.ModeleParDefaut(), Seul(lpx, 4).VarIntValue);
            Assert.DoesNotContain(lpx, f => f.FieldNumber == 1);                  // plus le cas 1 (lpu : sans sous-zone)
            var lps = Champs(Seul(lpx, 6).BytesValue);                            // cas 6 de mz..ctor : une maison du compte
            var lgl = Champs(Seul(lps, 1).BytesValue);                            // lgl (carte, position, sous-zone)
            Assert.Equal(Carte + 9, Seul(lgl, 1).VarIntValue);
            var lnx = Champs(Seul(lps, 2).BytesValue);
            Assert.Equal(m.Instance, Seul(lnx, 12).VarIntValue);
            var proprio = Champs(Seul(lnx, 8).BytesValue);
            Assert.Equal("Alice", Encoding.UTF8.GetString(Seul(proprio, 1).BytesValue));

            // Ce que fait le client (eqx.bbnz) : f2 = n° de maison, f6 = instance, dans la liste du compte.
            var khx = Champs(Maisons.Resultat(m.Instance, false, true, 1_000_000, false));
            Assert.Equal(m.Instance, Seul(khx, 2).VarIntValue);
            Assert.Equal(m.Instance, Seul(khx, 6).VarIntValue);
            Assert.Empty(Champs(Maisons.ListeDuCompte(CompteB)));
        }

        [Fact]
        public void Une_maison_du_compte_porte_sa_sous_zone_pour_la_carte_du_monde_du_client()
        {
            // Essai en jeu du 21/11 : sans sous-zone (cas 1, lpu), eui.bcqu cherche la sous-zone 0 → NullReference
            // du client à chaque jaa et khx. Le cas 6 (lps) porte lgl { f1 carte, f2 x, f4 sous-zone, f5 y }.
            var plaque = ProtocoleMaisons.Lnx(3, 0, "Alice", "alice", false);
            var lpx = Champs(ProtocoleMaisons.MaisonDuCompte(3, 388, 154132, -45, 20, 466, plaque).Build());
            Assert.Equal(3, Seul(lpx, 2).VarIntValue);
            Assert.Equal(388, Seul(lpx, 4).VarIntValue);
            var lps = Champs(Seul(lpx, 6).BytesValue);
            var lgl = Champs(Seul(lps, 1).BytesValue);
            Assert.Equal(154132, Seul(lgl, 1).VarIntValue);
            Assert.Equal(-45, (int)Seul(lgl, 2).VarIntValue);
            Assert.Equal(466, Seul(lgl, 4).VarIntValue);
            Assert.Equal(20, Seul(lgl, 5).VarIntValue);
            Assert.DoesNotContain(lgl, f => f.FieldNumber == 3);
            Assert.Equal(3, Seul(Champs(Seul(lps, 2).BytesValue), 12).VarIntValue);
        }

        [Fact]
        public void Revenu_dans_l_interieur_sans_la_porte_le_proprietaire_retrouve_sa_maison()
        {
            // Essai en jeu du 21/11 : après un redémarrage, le personnage se reconnecte dans l'intérieur (pas par la
            // porte) ; le coffre disait « pas de propriétaire » (porte de retour d'une autre maison du même intérieur).
            StockMaisons.Actuel = _stock;
            Houses.PoserPourEssai(new Houses.Door(Carte + 20, Porte, 100, 0, Interieur + 20, 0, "", 0, 1, 1), new Houses.Exit(81, 200, 0, true));
            Houses.PoserPourEssai(new Houses.Door(Carte + 21, Porte, 100, 0, Interieur + 20, 0, "", 0, 1, 1), new Houses.Exit(81, 200, 0, true));
            var sienne = _stock.Obtenir(Carte + 20, Porte);                       // la porte de retour est l'autre (Carte + 21)
            _stock.Acheter(sienne.Instance, CompteA, PersoA, "Alice", "alice", 5_000_000, 1_000_000, 1_000_000);

            var ecoute = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new System.Net.Sockets.TcpClient();
            client.Connect((System.Net.IPEndPoint)ecoute.LocalEndpoint);
            using var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            var s = new GameSession(serveur.GetStream());
            s.BindAccount(CompteA, 1);
            s.State.CharacterId = PersoA;
            s.State.MapId = Interieur + 20;

            Assert.Equal(sienne.Instance, Maisons.MaisonDeLInterieur(s)?.Instance);
            s.BindAccount(CompteB, 1);
            Assert.NotEqual(sienne.Instance, Maisons.MaisonDeLInterieur(s)?.Instance ?? 0);
        }

        [Fact]
        public void Le_complement_de_carte_s_ajoute_au_jss_et_un_complement_en_panne_est_saute()
        {
            byte[] jss = Pb.New().Var(2, 1234).Build();
            Astresang.Server.Ajouts.Commun.Accroches.AjouterComplementCarte("essai-maisons", (c, _) => Pb.New().Var(9, c).Build());
            Astresang.Server.Ajouts.Commun.Accroches.AjouterComplementCarte("essai-panne", (_, _) => throw new InvalidOperationException("panne"));
            try
            {
                var champs = Champs(Astresang.Server.Ajouts.Commun.Accroches.CompleterCarte(1234, CompteA, jss));
                Assert.Equal(1234, Seul(champs, 2).VarIntValue);
                Assert.Equal(1234, Seul(champs, 9).VarIntValue);
            }
            finally
            {
                Astresang.Server.Ajouts.Commun.Accroches.RetirerComplementCarte("essai-maisons");
                Astresang.Server.Ajouts.Commun.Accroches.RetirerComplementCarte("essai-panne");
            }
        }

        [Fact]
        public void Les_routes_des_maisons_sont_declarees()
        {
            var routes = new RoutesMaisons().Messages().ToList();
            foreach (string code in new[] { "izv", "jal", "jan", "izq", "khv", "khw", "jao", "kcr", "kee", "kla" })
                Assert.Contains(routes, r => r.Type == code);
        }

        [Fact]
        public void Le_fichier_des_textes_a_toutes_les_phrases()
        {
            string dir = AppContext.BaseDirectory;
            string? chemin = null;
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            {
                string essai = Path.Combine(d.FullName, "datos", TextesMaisons.Fichier);
                if (File.Exists(essai)) { chemin = essai; break; }
            }
            Assert.NotNull(chemin);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin!));
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesMaisons.Cles)
                    Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out _), $"{langue}.{cle}");
        }
    }
}

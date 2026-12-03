using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Percepteurs;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Percepteurs
{
    /// <summary>Étape D1b-18 : percepteurs, pose, collecte, récolte.</summary>
    [Collection("Percepteurs")]
    public sealed class PercepteursTests
    {
        private static readonly ReglesPercepteurs Altérya = new();

        private static DemandePose Bonne() => new()
        {
            Guilde = 7, Rang = 1, Carte = 1000, SousZone = 450, NiveauSousZone = 35,
            PotionsDuSac = new[] { 27635, 27905, 27912 },
        };

        // ─── Pose ───────────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Une_pose_correcte_prend_la_plus_petite_potion_qui_convient()
        {
            var (motif, potion) = RegleDePose.Verifier(Bonne(), Altérya);
            Assert.Equal(MotifRefusPose.Aucun, motif);
            Assert.Equal(27905, potion);   // niveau 40 pour une zone 35 ; pas la 20, pas la 200
        }

        [Fact]
        public void La_potion_double_cliquee_compte_seule()
        {
            Assert.Equal(27912, RegleDePose.Verifier(Bonne() with { PotionChoisie = 27912 }, Altérya).Potion);
            Assert.Equal(MotifRefusPose.SansPotion, RegleDePose.Verifier(Bonne() with { PotionChoisie = 27635 }, Altérya).Motif);
        }

        [Fact]
        public void Les_dix_potions_du_client_passent_par_la_route_de_pose()
        {
            int[] potions = [27635, 27905, 27906, 14553, 27907, 27908, 27909, 27910, 27911, 27912];
            using var contexte = SessionContext.Push(GameSession.SinSocket());
            for (int i = 0; i < potions.Length; i++)
            {
                long uid = i + 1;
                int modele = potions[i];
                Equipment.Add(uid, modele, 1, Equipment.Bag, "[]");
                var demande = Bonne() with
                {
                    NiveauSousZone = (i + 1) * 20,
                    PotionsDuSac = [modele],
                    PotionChoisie = modele,
                };
                var trame = ConnectionProtocol.Push("iuu", Pb.New().Var(3, uid).Build());
                Assert.Equal(uid, ServicePercepteurs.PotionUtilisee(trame));
                Assert.Equal((MotifRefusPose.Aucun, modele), RegleDePose.Verifier(demande, Altérya));
                Assert.Equal((MotifRefusPose.SansGuilde, 0), RegleDePose.Verifier(demande with { Guilde = 0 }, Altérya));
                Equipment.Remove(uid, 1);
                Assert.Equal(0, ServicePercepteurs.PotionUtilisee(trame));
            }
        }

        [Theory]
        [InlineData(MotifRefusPose.SansGuilde)]
        [InlineData(MotifRefusPose.Rang)]
        [InlineData(MotifRefusPose.GuildePleine)]
        [InlineData(MotifRefusPose.DejaSurLaCarte)]
        [InlineData(MotifRefusPose.DejaDansLaSousZone)]
        [InlineData(MotifRefusPose.LieuInterdit)]
        [InlineData(MotifRefusPose.EnCombat)]
        [InlineData(MotifRefusPose.SansPotion)]
        public void Chaque_regle_de_pose_refuse(MotifRefusPose attendu)
        {
            var d = attendu switch
            {
                MotifRefusPose.SansGuilde => Bonne() with { Guilde = 0 },
                MotifRefusPose.Rang => Bonne() with { Rang = 3 },
                MotifRefusPose.GuildePleine => Bonne() with { PercepteursDeLaGuilde = 10 },
                MotifRefusPose.DejaSurLaCarte => Bonne() with { PercepteurSurLaCarte = true },
                MotifRefusPose.DejaDansLaSousZone => Bonne() with { PercepteurDansLaSousZone = true },
                MotifRefusPose.LieuInterdit => Bonne() with { LieuInterdit = true },
                MotifRefusPose.EnCombat => Bonne() with { EnCombat = true },
                _ => Bonne() with { PotionsDuSac = new[] { 27635 } },
            };
            Assert.Equal(attendu, RegleDePose.Verifier(d, Altérya).Motif);
            Assert.False(string.IsNullOrEmpty(RegleDePose.Texte(attendu, "fr", Altérya, 35)));
        }

        [Fact]
        public void Les_reglages_changent_les_regles()
        {
            Assert.Equal(MotifRefusPose.Coupe, RegleDePose.Verifier(Bonne(), Altérya with { Actif = false }).Motif);
            Assert.Equal(MotifRefusPose.Aucun, RegleDePose.Verifier(Bonne() with { PercepteurDansLaSousZone = true }, Altérya with { UnParSousZone = false }).Motif);
            Assert.Equal(MotifRefusPose.Aucun, RegleDePose.Verifier(Bonne() with { PotionsDuSac = Array.Empty<int>() }, Altérya with { PotionObligatoire = false }).Motif);
            Assert.Equal(MotifRefusPose.Aucun, RegleDePose.Verifier(Bonne() with { Rang = 3 }, Altérya with { RangsPose = new HashSet<int> { 3 } }).Motif);
        }

        [Fact]
        public void Recolte_selon_les_droits()
        {
            var p = new Percepteur(1, Guilde: 7, Carte: 1, SousZone: 1, Case: 1, Orientation: 1, Prenom: 1, Nom: 1, PosePar: 42, PoseLe: 0, Kamas: 0, Xp: 0);
            Assert.True(RegleDePose.PeutRecolter(p, 7, 1, 99, Altérya));    // meneur
            Assert.True(RegleDePose.PeutRecolter(p, 7, 4, 42, Altérya));    // celui qui l'a posé
            Assert.False(RegleDePose.PeutRecolter(p, 7, 4, 99, Altérya));   // simple membre
            Assert.False(RegleDePose.PeutRecolter(p, 8, 1, 99, Altérya));   // autre guilde
        }

        [Fact]
        public void Les_noms_existent_dans_le_client()
        {
            Assert.Equal(151, RegleDePose.Prenoms.Length);
            Assert.DoesNotContain(114, RegleDePose.Prenoms);
            var hasard = new Random(3);
            for (int i = 0; i < 200; i++)
            {
                var (prenom, nom) = RegleDePose.TirerNom(hasard);
                Assert.Contains(prenom, RegleDePose.Prenoms);
                Assert.InRange(nom, 1, RegleDePose.Noms);
            }
        }

        // ─── Collecte ───────────────────────────────────────────────────────────────────────────

        private static List<MonsterDrop> Table(int monstre, int grade) => monstre switch
        {
            1 => new List<MonsterDrop>
            {
                new() { ObjectId = 100, PercentDrop = 50 },
                new() { ObjectId = 101, PercentDrop = 50, ReceiverCriterion = "Qa=1" },   // objet de quête : jamais
                new() { ObjectId = 102, PercentDrop = 50 },                                // clef : jamais
                new() { ObjectId = 103, PercentDrop = 50, Limite = 1 },                    // DropLimit 1
            },
            2 => new List<MonsterDrop>
            {
                new() { ObjectId = 200, PercentDrop = 1 },                                 // Dofus du boss : jamais
                new() { ObjectId = 201, PercentDrop = 1 },
            },
            _ => new List<MonsterDrop>(),
        };

        private static Dictionary<int, int> Tirer(IEnumerable<MonstreVaincu> m, int pods = 3000)
            => CollectePercepteurs.TirerButin(m, Table,
                gid => gid == 200 ? CollectePercepteurs.TypeDofus : 9,
                gid => gid == 102,
                l => 100,       // tout tombe : on regarde seulement ce qui est permis
                () => 0,
                gid => 10,
                pods);

        [Fact]
        public void Le_percepteur_ne_prend_ni_quete_ni_clef_et_respecte_la_limite()
        {
            var butin = Tirer(Enumerable.Repeat(new MonstreVaincu(1, 0, false), 3));
            Assert.Equal(3, butin[100]);
            Assert.False(butin.ContainsKey(101));
            Assert.False(butin.ContainsKey(102));
            Assert.Equal(1, butin[103]);    // la limite du combat compte pour lui
        }

        [Fact]
        public void Le_boss_hors_donjon_ne_donne_pas_son_Dofus()
        {
            var butin = Tirer(new[] { new MonstreVaincu(2, 4, true) });
            Assert.False(butin.ContainsKey(200));
            Assert.Equal(1, butin[201]);    // le reste du butin du boss, si
        }

        [Fact]
        public void Plein_il_ne_ramasse_plus()
        {
            var butin = Tirer(Enumerable.Repeat(new MonstreVaincu(1, 0, false), 10), pods: 25);
            Assert.Equal(2, butin.Values.Sum());   // 10 pods chacun, 25 libres
            Assert.Empty(Tirer(new[] { new MonstreVaincu(1, 0, false) }, pods: 0));
        }

        [Fact]
        public void La_part_des_kamas()
        {
            Assert.Equal(12, CollectePercepteurs.PartDesKamas(1234, 1));
            Assert.Equal(0, CollectePercepteurs.PartDesKamas(99, 1));
            Assert.Equal(0, CollectePercepteurs.PartDesKamas(1000, 0));
            Assert.Equal(1000, CollectePercepteurs.PartDesKamas(1000, 250));
        }

        // ─── Le magasin ─────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_magasin_pose_ajoute_prend_et_retire()
        {
            string chemin = Path.Combine(Path.GetTempPath(), $"percepteurs-{Guid.NewGuid():N}.db");
            var avant = MagasinPercepteurs.Chaine;
            try
            {
                string chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
                MagasinPercepteurs.Chaine = () => chaine;
                MagasinPercepteurs.Oublier();

                var p = MagasinPercepteurs.Poser(new Percepteur(0, 7, 1000, 450, 300, 1, 5, 6, 42, 123, 0, 0));
                Assert.True(p.Id > 0);
                Assert.Equal(p, MagasinPercepteurs.SurCarte(1000));
                Assert.Equal(p, MagasinPercepteurs.DansSousZone(450));
                Assert.Single(MagasinPercepteurs.DeLaGuilde(7));

                MagasinPercepteurs.Ajouter(p.Id, new Dictionary<int, int> { [289] = 3 }, 50, 0);
                MagasinPercepteurs.Ajouter(p.Id, new Dictionary<int, int> { [289] = 2, [400] = 1 }, 7, 0);
                Assert.Equal(new Dictionary<int, int> { [289] = 5, [400] = 1 }, MagasinPercepteurs.Objets(p.Id));
                Assert.Equal(57, MagasinPercepteurs.ParId(p.Id)!.Kamas);

                Assert.False(MagasinPercepteurs.Prendre(p.Id, 289, 6, 0));   // il n'en a que 5
                Assert.True(MagasinPercepteurs.Prendre(p.Id, 289, 5, 0));
                Assert.True(MagasinPercepteurs.Prendre(p.Id, 0, 0, 20));
                Assert.False(MagasinPercepteurs.Prendre(p.Id, 0, 0, 100));
                Assert.Equal(new Dictionary<int, int> { [400] = 1 }, MagasinPercepteurs.Objets(p.Id));
                Assert.Equal(37, MagasinPercepteurs.ParId(p.Id)!.Kamas);

                // Relu depuis la base, comme après un redémarrage.
                MagasinPercepteurs.Oublier();
                Assert.Equal(37, MagasinPercepteurs.ParId(p.Id)!.Kamas);

                Assert.True(MagasinPercepteurs.Retirer(p.Id));
                Assert.Null(MagasinPercepteurs.SurCarte(1000));
                Assert.Empty(MagasinPercepteurs.Objets(p.Id));
            }
            finally
            {
                MagasinPercepteurs.Chaine = avant;
                MagasinPercepteurs.Oublier();
                SqliteConnection.ClearAllPools();
                try { File.Delete(chemin); } catch { }
            }
        }

        // ─── La pose en une transaction (relecture D1b-192, E4) ─────────────────────────────────

        private static void AvecBase(Action<SqliteConnection> essai)
        {
            string chemin = Path.Combine(Path.GetTempPath(), $"percepteurs-{Guid.NewGuid():N}.db");
            var avant = MagasinPercepteurs.Chaine;
            try
            {
                string chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
                MagasinPercepteurs.Chaine = () => chaine;
                MagasinPercepteurs.Oublier();
                using var c = MagasinPercepteurs.Ouvrir();
                using var q = c.CreateCommand();
                q.CommandText = "CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER PRIMARY KEY, Gid INTEGER, " +
                                "Quantity INTEGER, Position INTEGER, Effects TEXT);";
                q.ExecuteNonQuery();
                essai(c);
            }
            finally
            {
                MagasinPercepteurs.Chaine = avant;
                MagasinPercepteurs.Oublier();
                SqliteConnection.ClearAllPools();
                try { File.Delete(chemin); } catch { }
            }
        }

        private static long Scalaire(SqliteConnection c, string texte)
        {
            using var q = c.CreateCommand();
            q.CommandText = texte;
            return q.ExecuteScalar() is long n ? n : 0;
        }

        private static Percepteur APoser(long guilde, long carte, int sousZone, long par)
            => new(0, guilde, carte, sousZone, 300, 1, 5, 6, par, 123, 0, 0);

        [Fact]
        public void La_pose_revalide_ses_limites_prend_la_potion_et_insere_ensemble()
        {
            AvecBase(c =>
            {
                Scalaire(c, $"INSERT INTO CharacterItems VALUES (42, 1, 27905, 2, {Equipment.Bag}, ''), " +
                            $"(43, 2, 27905, 1, {Equipment.Bag}, ''), (44, 3, 27905, 1, {Equipment.Bag}, ''), (45, 4, 27905, 1, 1, '');");
                long Potions(long uid) => Scalaire(c, $"SELECT Quantity FROM CharacterItems WHERE Uid = {uid};");
                var r = new ReglesPercepteurs { MaxParGuilde = 2 };

                var (pose, motif) = MagasinPercepteurs.PoserSousLimites(APoser(7, 1000, 450, 42), r, (42, 1));
                Assert.Equal(MotifRefusPose.Aucun, motif);
                Assert.Equal(pose, MagasinPercepteurs.SurCarte(1000));
                Assert.Equal(1, Potions(1));   // une seule potion de la pile de 2

                // Déjà un percepteur sur la carte, puis dans la sous-zone : refus, la potion de l'autre joueur reste.
                Assert.Equal((null, MotifRefusPose.DejaSurLaCarte), MagasinPercepteurs.PoserSousLimites(APoser(8, 1000, 451, 43), r, (43, 2)));
                Assert.Equal((null, MotifRefusPose.DejaDansLaSousZone), MagasinPercepteurs.PoserSousLimites(APoser(8, 1001, 450, 43), r, (43, 2)));
                Assert.Equal(1, Potions(2));

                // Sans la règle de sous-zone, la même guilde pose son deuxième ; le troisième dépasse son plafond.
                var libre = r with { UnParSousZone = false };
                Assert.NotNull(MagasinPercepteurs.PoserSousLimites(APoser(7, 1001, 450, 42), libre, (42, 1)).Pose);
                Assert.Equal(0, Potions(1));
                Assert.Equal((null, MotifRefusPose.GuildePleine), MagasinPercepteurs.PoserSousLimites(APoser(7, 1002, 452, 44), r, (44, 3)));
                Assert.Equal(1, Potions(3));

                // La potion d'un autre, ou portée ailleurs que dans le sac : pas de percepteur.
                Assert.Equal((null, MotifRefusPose.SansPotion), MagasinPercepteurs.PoserSousLimites(APoser(9, 1003, 453, 43), r, (43, 3)));
                Assert.Equal((null, MotifRefusPose.SansPotion), MagasinPercepteurs.PoserSousLimites(APoser(9, 1003, 453, 45), r, (45, 4)));
                Assert.Null(MagasinPercepteurs.SurCarte(1003));
                Assert.Equal((1, 1), (Potions(3), Potions(4)));

                // L'insertion refusée par la base annule aussi le débit.
                Scalaire(c, "CREATE TRIGGER pose_refusee BEFORE INSERT ON percepteurs WHEN NEW.Carte = 1004 " +
                            "BEGIN SELECT RAISE(ABORT, 'refus'); END;");
                Assert.Equal((null, MotifRefusPose.LieuInterdit), MagasinPercepteurs.PoserSousLimites(APoser(9, 1004, 454, 43), r, (43, 2)));
                Assert.Equal(1, Potions(2));
                Assert.Null(MagasinPercepteurs.SurCarte(1004));

                // Le staff pose sans potion, sous les mêmes limites.
                Assert.NotNull(MagasinPercepteurs.PoserSousLimites(APoser(9, 1005, 455, 43), r, null).Pose);
                Assert.Equal((null, MotifRefusPose.DejaSurLaCarte), MagasinPercepteurs.PoserSousLimites(APoser(9, 1005, 456, 43), r, null));

                MagasinPercepteurs.Oublier();
                Assert.Equal(3, MagasinPercepteurs.Liste().Count);
            });
        }

        [Fact]
        public void Des_poses_simultanees_ne_depassent_ni_la_carte_ni_le_plafond_de_guilde()
        {
            AvecBase(c =>
            {
                const int joueurs = 8;
                for (int i = 0; i < 2 * joueurs; i++)
                    Scalaire(c, $"INSERT INTO CharacterItems VALUES ({100 + i}, {100 + i}, 27905, 1, {Equipment.Bag}, '');");
                var r = new ReglesPercepteurs { MaxParGuilde = 3 };

                // Huit guildes sur la même carte : une seule pose, une seule potion.
                var memeCarte = new MotifRefusPose[joueurs];
                System.Threading.Tasks.Parallel.For(0, joueurs, i =>
                    memeCarte[i] = MagasinPercepteurs.PoserSousLimites(APoser(20 + i, 2000, 500, 100 + i), r, (100 + i, 100 + i)).Motif);
                Assert.Single(memeCarte, m => m == MotifRefusPose.Aucun);
                Assert.Equal(joueurs - 1, memeCarte.Count(m => m == MotifRefusPose.DejaSurLaCarte));
                Assert.Equal(1, Scalaire(c, "SELECT COUNT(*) FROM percepteurs WHERE Carte = 2000;"));
                Assert.Equal(joueurs - 1, Scalaire(c, $"SELECT COUNT(*) FROM CharacterItems WHERE Uid < {100 + joueurs};"));

                // Huit membres d'une même guilde sur huit cartes : trois poses, trois potions.
                var memeGuilde = new MotifRefusPose[joueurs];
                System.Threading.Tasks.Parallel.For(0, joueurs, i =>
                {
                    int n = 100 + joueurs + i;
                    memeGuilde[i] = MagasinPercepteurs.PoserSousLimites(APoser(99, 3000 + i, 600 + i, n), r, (n, n)).Motif;
                });
                Assert.Equal(3, memeGuilde.Count(m => m == MotifRefusPose.Aucun));
                Assert.Equal(joueurs - 3, memeGuilde.Count(m => m == MotifRefusPose.GuildePleine));
                Assert.Equal(3, MagasinPercepteurs.DeLaGuilde(99).Count);
                Assert.Equal(joueurs - 3, Scalaire(c, $"SELECT COUNT(*) FROM CharacterItems WHERE Uid >= {100 + joueurs};"));
            });
        }

        // ─── Le protocole ───────────────────────────────────────────────────────────────────────

        private static Dictionary<int, List<ProtoField>> Champs(byte[] message)
            => ProtoMessage.Parse(message).Fields.GroupBy(f => f.FieldNumber).ToDictionary(g => g.Key, g => g.ToList());

        [Fact]
        public void L_acteur_suit_le_client()
        {
            var guilde = new GuildStore.Guild { Id = 7, Name = "Les Vaillants", EmblemSymbol = 165, EmblemSymbolColor = 8, EmblemBackground = 16744448, EmblemSymbolRgb = 9476018 };
            var p = new Percepteur(12, 7, 1000, 450, 300, 3, 5, 6, 42, 123, 0, 0);
            var acteur = Champs(ProtocolePercepteurs.Acteur(p, guilde).Build());

            var position = Champs(acteur[1][0].BytesValue);
            Assert.Equal(300, position[1][0].VarIntValue);
            Assert.Equal(3, position[2][0].VarIntValue);
            Assert.Equal(p.IdSurCarte, acteur[3][0].VarIntValue);
            Assert.True(p.IdSurCarte < 0);
            Assert.Equal(12, Percepteur.IdDepuisCarte(p.IdSurCarte));
            Assert.Equal(0, Percepteur.IdDepuisCarte(-20000));   // un PNJ n'est pas un percepteur

            var info = Champs(acteur[2][0].BytesValue);
            var genre = Champs(info[1][0].BytesValue);
            Assert.Equal(new[] { 6 }, genre.Keys.ToArray());     // le percepteur, rien d'autre
            var identite = Champs(Champs(genre[6][0].BytesValue)[1][0].BytesValue);
            Assert.Equal(6, identite[2][0].VarIntValue);          // nom
            Assert.Equal(5, identite[5][0].VarIntValue);          // prénom
            Assert.Equal(42, identite[4][0].VarIntValue);         // posé par
            var alliance = Champs(identite[1][0].BytesValue);
            Assert.Equal("Les Vaillants", alliance[3][0].Texte());
            Assert.Equal("guilde-7", alliance[4][0].Texte());
            Assert.Equal("LESV", alliance[5][0].Texte());
            var look = Champs(info[3][0].BytesValue);
            Assert.Equal(714, look[3][0].VarIntValue);
        }

        [Fact]
        public void Les_uids_de_la_fenetre_disent_le_modele()
        {
            Assert.Equal(289, ProtocolePercepteurs.GidDe(ProtocolePercepteurs.UidDe(289)));
            Assert.Equal(0, ProtocolePercepteurs.GidDe(21000001));   // un objet du sac
        }
    }

    internal static class ExtensionsChamp
    {
        public static string Texte(this ProtoField f) => System.Text.Encoding.UTF8.GetString(f.BytesValue);
    }
}

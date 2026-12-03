using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>
    /// Étape D1b-68 : un familier obtenu en jeu démarre au niveau <c>familiers.niveau_depart</c> (0 :
    /// officiel, il monte avec l'XP, S5.34) ; les familiers déjà possédés ne changent pas.
    /// </summary>
    [Collection("familiers-en-base")]   // D1b-75 : mêmes réglages de test que EmpilageFamiliersTests
    public sealed class NaissanceFamiliersTests : IDisposable
    {
        private const int Chacha = 1728;          // familier (type 18) : 70 puissance (7 + 0,63/niveau), 40 fuite
        private const int Montilier = 12541;      // montilier (type 121)
        private const int Pain = 468;             // n'évolue pas
        private const long Alice = 101, Bob = 201;
        private const string ChachaComplet = "[[138,70,0,0],[752,40,0,0]]";   // ce qu'écrit le modèle (familier complet)

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "naissance-familiers-" + Guid.NewGuid().ToString("N"));
        private readonly string _connexion;

        public NaissanceFamiliersTests()
        {
            Directory.CreateDirectory(_dossier);
            _connexion = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            Executer(@"CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY AUTOINCREMENT, CharacterId INTEGER NOT NULL, Uid INTEGER NOT NULL UNIQUE,
                           Gid INTEGER NOT NULL, Quantity INTEGER NOT NULL DEFAULT 1, Position INTEGER NOT NULL DEFAULT 63, Effects TEXT);");
            NaissanceFamiliers.ConnexionPourTests = _connexion;
            NaissanceFamiliers.TypePourTests = gid => gid switch { Chacha => 18, Montilier => 121, _ => 9 };
        }

        public void Dispose()
        {
            NaissanceFamiliers.ConnexionPourTests = null;
            NaissanceFamiliers.TypePourTests = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private void Executer(string sql)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private void Poser(long perso, long uid, int gid, int quantite, string effets)
            => Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Effects) VALUES ({perso}, {uid}, {gid}, {quantite}, '{effets}');");

        private string? Effets(long uid)
        {
            using var c = new SqliteConnection(_connexion);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT Effects FROM CharacterItems WHERE Uid = {uid};";
            return cmd.ExecuteScalar() as string;
        }

        private static Dictionary<int, long> ParEffet(string? json)
            => Equipment.ParseEffects(json).ToDictionary(e => e.Effect, e => e.Value);

        [Fact]
        public void Un_familier_neuf_part_du_niveau_0_avec_son_bonus_de_depart_et_au_niveau_regle_sinon()
        {
            var modele = Equipment.ParseEffects(ChachaComplet);

            var neuf = new ReglesFamiliers().EffetsNeuf(Chacha, 18, modele)!;
            var d = neuf.ToDictionary(e => e.Effect, e => e.Value);
            Assert.Equal(0, d[ReglesFamiliers.EffetNiveau]);
            Assert.Equal(0, d[ReglesFamiliers.EffetXp]);
            Assert.Equal(7, d[138]);              // D1b-80 : niveau 0 = bonus de départ (Dofus 3), plus « aucun bonus »
            Assert.Equal(4, d[752]);
            var (niveau, xp, marque) = ReglesFamiliers.Lire(neuf);
            Assert.Equal((0, 0L, true), (niveau, xp, marque));
            // Il prend maintenant l'XP du combat (avant : compté complet, il ne prenait rien).
            Assert.NotNull(ServiceFamiliers.Calculer(Chacha, neuf, 1000, 1000, 30, new ReglesFamiliers { Actif = true }));
            Assert.Null(ServiceFamiliers.Calculer(Chacha, modele, 1000, 1000, 30, new ReglesFamiliers { Actif = true }));

            // Le réglage choisit un autre départ : niveau 10 = 7 + ⌊0,63 × 10⌋ puissance.
            var dix = new ReglesFamiliers { NiveauDepart = 10 }.EffetsNeuf(Chacha, 18, modele)!.ToDictionary(e => e.Effect, e => e.Value);
            Assert.Equal(10, dix[ReglesFamiliers.EffetNiveau]);
            Assert.Equal(DonneesFamiliers.XpParNiveau[10], dix[ReglesFamiliers.EffetXp]);
            Assert.Equal(7 + 6, dix[138]);

            // Un montilier aussi.
            Assert.Equal(0, new ReglesFamiliers().EffetsNeuf(Montilier, 121, Array.Empty<Equipment.ItemEffect>())!
                .Single(e => e.Effect == ReglesFamiliers.EffetNiveau).Value);
        }

        [Fact]
        public void Rien_ne_change_pour_un_familier_marque_un_objet_ordinaire_ou_le_reglage_a_100()
        {
            var modele = Equipment.ParseEffects(ChachaComplet);
            Assert.Null(new ReglesFamiliers { NiveauDepart = 100 }.EffetsNeuf(Chacha, 18, modele));   // retour en arrière : complet
            Assert.Null(new ReglesFamiliers().EffetsNeuf(Pain, 9, Array.Empty<Equipment.ItemEffect>()));
            Assert.Null(new ReglesFamiliers().EffetsNeuf(Chacha, 9, modele));                           // pas du type familier

            // Un familier qui porte déjà son niveau (déjà monté, ou remis par le staff) garde son XP.
            var monte = ReglesFamiliers.Effets(Chacha, modele, DonneesFamiliers.XpParNiveau[35]);
            Assert.Null(new ReglesFamiliers().EffetsNeuf(Chacha, 18, monte));

            // La décision : une pile qui grossit n'est pas un objet neuf.
            var ajout = new ObjetAjoute(Alice, 5, Chacha, 1);
            var pile = NaissanceFamiliers.Decider(ajout, new NaissanceFamiliers.Ligne(2, ChachaComplet), 18, () => null, new ReglesFamiliers());
            Assert.False(pile.Reecrit);
            var neuf = NaissanceFamiliers.Decider(ajout, new NaissanceFamiliers.Ligne(1, ChachaComplet), 18, () => null, new ReglesFamiliers());
            Assert.True(neuf.Reecrit);
            // Butin écrit sans effets : on part des effets du modèle.
            var butin = NaissanceFamiliers.Decider(ajout, new NaissanceFamiliers.Ligne(1, "[]"), 18, () => ChachaComplet, new ReglesFamiliers());
            Assert.True(butin.Reecrit);
            Assert.Equal(0, ParEffet(butin.Effets)[ReglesFamiliers.EffetNiveau]);
        }

        [Fact]
        public void Le_familier_neuf_est_reecrit_en_base_et_en_memoire_les_anciens_ne_bougent_pas()
        {
            ServiceFamiliers.Abonner();   // comme au démarrage (déclaration des commandes)

            Poser(Alice, 1000000501, Chacha, 1, ChachaComplet);   // possédé avant D1b-68 : jamais annoncé
            Poser(Bob, 1000000502, Chacha, 2, ChachaComplet);     // pile d'un ancien qui grossit
            Poser(Alice, 1000000503, Chacha, 1, ChachaComplet);   // vient d'être obtenu

            Accroches.PublierObjetAjoute(Bob, 1000000502, Chacha, 1);
            Accroches.PublierObjetAjoute(Alice, 1000000503, Chacha, 1);

            Assert.Equal(ChachaComplet, Effets(1000000501));
            Assert.Equal(ChachaComplet, Effets(1000000502));
            var neuf = ParEffet(Effets(1000000503));
            Assert.Equal(0, neuf[ReglesFamiliers.EffetNiveau]);
            Assert.Equal(0, neuf[ReglesFamiliers.EffetXp]);
            Assert.Equal(7, neuf[138]);           // D1b-80 : bonus de départ, plus les 70 du familier complet

            // Ce qui part au client avant la mémoire, puis la mémoire de la session : les mêmes effets.
            Assert.Equal(Effets(1000000503), NaissanceFamiliers.EffetsAJour(1000000503, ChachaComplet));
            var objet = Equipment.Add(1000000503, Chacha, 1, Equipment.Bag, ChachaComplet);
            try
            {
                Assert.Equal(0, objet.Effects.Single(e => e.Effect == ReglesFamiliers.EffetNiveau).Value);
                Assert.Equal(7, objet.Effects.Single(e => e.Effect == 138).Value);
            }
            finally { Equipment.Remove(1000000503, int.MaxValue); }
            // Attente levée : un autre objet au même uid (impossible en jeu) garderait ses effets.
            Assert.Equal(ChachaComplet, NaissanceFamiliers.EffetsEnMemoire(1000000503, ChachaComplet));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Managers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>
    /// Étape D1b-75 : un familier ne s'empile jamais sur un autre (chacun sa ligne, son niveau et son XP).
    /// Avant, le sac empilait par modèle : le familier neuf (niveau de départ, D1b-68) qui tombait sur un
    /// ancien identique s'y ajoutait et restait complet.
    /// </summary>
    /// <remarks>
    /// Même collection que <see cref="NaissanceFamiliersTests"/> : les deux règlent les mêmes réglages de
    /// test de la naissance des familiers. Les lignes sont écrites pour des personnages qui n'existent pas
    /// (9 075 000 00x) dans la base des tests, et effacées à la fin.
    /// </remarks>
    [Collection("familiers-en-base")]
    public sealed class EmpilageFamiliersTests : IDisposable
    {
        private const int Chacha = 1728;          // familier (type 18)
        private const int Montilier = 12541;      // montilier (type 121)
        private const int Pain = 468;             // n'évolue pas : s'empile comme avant
        private const string ChachaComplet = "[[138,70,0,0],[752,40,0,0]]";
        private static readonly long[] Persos = { 9_075_000_001, 9_075_000_002, 9_075_000_003 };

        public EmpilageFamiliersTests()
        {
            Nettoyer();
            Func<int, int?> types = gid => gid switch { Chacha => 18, Montilier => 121, _ => 9 };
            EmpilageFamiliers.TypePourTests = types;
            EmpilageFamiliers.EmpilerPourTests = () => false;
            NaissanceFamiliers.TypePourTests = types;
            NaissanceFamiliers.ConnexionPourTests = DatabaseManager.WorldConnectionString;
            ServiceFamiliers.Abonner();   // comme au démarrage : le familier neuf passe au niveau de départ
        }

        public void Dispose()
        {
            EmpilageFamiliers.TypePourTests = null;
            EmpilageFamiliers.EmpilerPourTests = null;
            NaissanceFamiliers.TypePourTests = null;
            NaissanceFamiliers.ConnexionPourTests = null;
            Nettoyer();
        }

        private static void Executer(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static void Nettoyer()
            => Executer($"DELETE FROM CharacterItems WHERE CharacterId IN ({string.Join(",", Persos)});");

        private static long Poser(long perso, int gid, int quantite, string effets)
        {
            long uid = DatabaseManager.NextItemUid();
            Executer($"INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) VALUES ({perso}, {uid}, {gid}, {quantite}, 63, '{effets}');");
            return uid;
        }

        private static List<(long Uid, int Quantite, string? Effets)> Sac(long perso, int gid)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT Uid, Quantity, Effects FROM CharacterItems WHERE CharacterId = {perso} AND Gid = {gid} ORDER BY Uid;";
            using var r = cmd.ExecuteReader();
            var lignes = new List<(long, int, string?)>();
            while (r.Read()) lignes.Add((r.GetInt64(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2)));
            return lignes;
        }

        private static (int Niveau, long Xp, bool Marque) Etat(string? effets)
            => ReglesFamiliers.Lire(Equipment.ParseEffects(effets));

        [Fact]
        public void Un_familier_neuf_ne_s_empile_pas_sur_un_ancien_identique_et_garde_son_niveau()
        {
            long alice = Persos[0];
            long ancien = Poser(alice, Chacha, 1, ChachaComplet);   // possédé avant : complet, sans niveau écrit

            // La récolte et les cadeaux d'une ligne (AddItemToInventory), puis le butin (AddItemsToInventory).
            var recu = DatabaseManager.AddItemToInventory(alice, Chacha, 1);
            var butin = DatabaseManager.AddItemsToInventory(alice, new Dictionary<int, int> { [Chacha] = 1 });

            Assert.NotEqual(ancien, recu.Uid);
            Assert.Single(butin);
            Assert.NotEqual(ancien, butin[0].Uid);

            var sac = Sac(alice, Chacha);
            Assert.Equal(3, sac.Count);
            Assert.All(sac, l => Assert.Equal(1, l.Quantite));
            // L'ancien ne bouge pas (ni sa quantité ni ses effets) ; les deux neufs sont au niveau de départ.
            Assert.Equal(ChachaComplet, sac.Single(l => l.Uid == ancien).Effets);
            foreach (var neuf in sac.Where(l => l.Uid != ancien))
                Assert.Equal((0, 0L, true), Etat(neuf.Effets));

            // Un objet qui n'évolue pas s'empile toujours sur sa pile.
            long pain = Poser(alice, Pain, 3, "[]");
            var pile = DatabaseManager.AddItemToInventory(alice, Pain, 2);
            Assert.Equal(pain, pile.Uid);
            Assert.Equal(5, Sac(alice, Pain).Single().Quantite);
        }

        [Fact]
        public void Deux_familiers_neufs_identiques_arrivent_sur_deux_lignes()
        {
            long bob = Persos[1];

            // Un butin de deux familiers identiques : deux lignes d'un, chacune annoncée et mise au niveau 0.
            var butin = DatabaseManager.AddItemsToInventory(bob, new Dictionary<int, int> { [Chacha] = 2, [Pain] = 4 });
            var chachas = Sac(bob, Chacha);
            Assert.Equal(2, chachas.Count);
            Assert.All(chachas, l => Assert.Equal(1, l.Quantite));
            Assert.All(chachas, l => Assert.Equal((0, 0L, true), Etat(l.Effets)));
            Assert.Equal(2, butin.Count(p => p.ItemId == Chacha));
            Assert.Equal(4, Sac(bob, Pain).Single().Quantite);

            // La même chose par AddItemToInventory, et un montilier aussi.
            DatabaseManager.AddItemToInventory(bob, Montilier, 2);
            Assert.Equal(new[] { 1, 1 }, Sac(bob, Montilier).Select(l => l.Quantite));

            // Le nombre de lignes pour un arrivage groupé (cadeaux en nombre, achat).
            Assert.Equal(2, EmpilageFamiliers.Lignes(Chacha, 2));
            Assert.Equal(1, EmpilageFamiliers.Lignes(Pain, 50));
            Assert.Equal(1, EmpilageFamiliers.Lignes(Chacha, 1));
        }

        [Fact]
        public void Des_familiers_de_niveaux_differents_restent_separes_et_l_atelier_ne_les_empile_pas()
        {
            long carl = Persos[2];
            string niveau35 = Forgemagic.Serialize(ReglesFamiliers.Effets(Chacha, Equipment.ParseEffects(ChachaComplet), DonneesFamiliers.XpParNiveau[35]));
            long monte = Poser(carl, Chacha, 1, niveau35);
            long vieillePile = Poser(carl, Chacha, 2, ChachaComplet);   // pile d'avant D1b-75 : laissée telle quelle

            DatabaseManager.AddItemsToInventory(carl, new Dictionary<int, int> { [Chacha] = 1 });

            var sac = Sac(carl, Chacha);
            Assert.Equal(3, sac.Count);
            Assert.Equal((35, DonneesFamiliers.XpParNiveau[35], true), Etat(sac.Single(l => l.Uid == monte).Effets));
            Assert.Equal((2, ChachaComplet), (sac.Single(l => l.Uid == vieillePile).Quantite, sac.Single(l => l.Uid == vieillePile).Effets));
            Assert.Equal((0, 0L, true), Etat(sac.Single(l => l.Uid != monte && l.Uid != vieillePile).Effets));

            // L'atelier et .receta empilent ce qui ne tire rien au sort (Forgemagic.Stacks) : pas un familier.
            var familier = new Forgemagic.Template { Gid = Chacha, Type = 18 };
            var pain = new Forgemagic.Template { Gid = Pain, Type = 9 };
            Assert.False(Forgemagic.Stacks(familier));
            Assert.True(Forgemagic.Stacks(pain));

            // La règle seule : le réglage familiers.empiler (oui) remet l'empilage d'avant.
            Assert.False(EmpilageFamiliers.Empilable(Chacha, 18, empiler: false));
            Assert.True(EmpilageFamiliers.Empilable(Chacha, 18, empiler: true));
            Assert.True(EmpilageFamiliers.Empilable(Pain, 9, empiler: false));
            Assert.True(EmpilageFamiliers.Empilable(Chacha, null, empiler: false));   // modèle inconnu : comme avant
            Assert.False(new ReglesFamiliers().Empiler);
            EmpilageFamiliers.EmpilerPourTests = () => true;
            Assert.True(EmpilageFamiliers.Empilable(Chacha));
        }
    }
}

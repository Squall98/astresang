using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>Étape D1b-134 (G061) : « Nourrir » (itw) et le message « objet modifié » (iuj), relevés avec le jeu.</summary>
    [Collection("Réglages du serveur")]
    public sealed class NourrirFenetreTests : IDisposable
    {
        private const long Perso = 9_134_100_001, Autre = 9_134_100_002;
        private const long UidFamilier = 8_134_100_001, UidCroquettes = 8_134_100_002;
        private const int Chacha = 1728, Croquette = 20125, PasDeLaNourriture = 1711;
        private const long XpCroquette = 500;

        /// <summary>Le itw du jeu (22/11/2026) : familier 1000000093, 27 croquettes de la pile 1000000068.</summary>
        private const string Releve = "08DD94EBDC03120810C494EBDC03181B";

        public NourrirFenetreTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Sql(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static long Un(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar() ?? -1L);
        }

        private static void Ligne(long perso, long uid, int gid, int quantite, int place)
            => Sql("INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) " +
                   $"VALUES ({perso}, {uid}, {gid}, {quantite}, {place}, '[]');");

        private static void Nettoyer() => Sql($"DELETE FROM CharacterItems WHERE CharacterId IN ({Perso}, {Autre});");

        private static Equipment.Item Familier(long xp, int quantite = 1)
        {
            var o = new Equipment.Item { Uid = UidFamilier, Template = Chacha, Position = Mounts.Slot, Quantity = quantite };
            o.Effects.AddRange(ReglesFamiliers.Effets(Chacha, Array.Empty<Equipment.ItemEffect>(), xp));
            return o;
        }

        private static Equipment.Item Croquettes(int quantite, int place = Equipment.Bag)
            => new() { Uid = UidCroquettes, Template = Croquette, Position = place, Quantity = quantite };

        private static RouteNourrir.Repas? Prevoir(Equipment.Item familier, Equipment.Item plat, int n,
                                                   long xp = XpCroquette, bool active = true)
            => RouteNourrir.Prevoir(familier, new[] { new RouteNourrir.Plat(plat, n, xp) },
                                    new ReglesFamiliers { Nourriture = active });

        [Fact]
        public void Le_message_du_jeu_se_lit()
        {
            var d = RouteNourrir.Lire(Convert.FromHexString(Releve));
            Assert.Equal(1000000093, d.Familier);
            Assert.Equal((1000000068L, 27), Assert.Single(d.Plats));
        }

        [Fact]
        public void La_route_est_declaree()
            => Assert.Equal(RouteNourrir.Message, Assert.Single(new RouteNourrir().Messages()).Type);

        [Fact]
        public void Trois_croquettes_donnent_1500_XP()
        {
            var r = Prevoir(Familier(0), Croquettes(5), 3)!;
            Assert.Equal(1500, r.Don.Recu);
            Assert.Equal(3, Assert.Single(r.Manges).Manges);
        }

        [Fact]
        public void Pres_du_maximum_les_croquettes_inutiles_restent()
        {
            var r = Prevoir(Familier(ReglesFamiliers.XpMax - 600), Croquettes(10), 10)!;
            Assert.Equal(600, r.Don.Recu);
            Assert.Equal(2, Assert.Single(r.Manges).Manges);
            Assert.Equal(100, r.Don.NiveauApres);
        }

        [Fact]
        public void Ce_qui_n_est_pas_valable_ne_mange_rien()
        {
            Assert.Null(Prevoir(Familier(0), Croquettes(5), 6));                      // plus que la pile
            Assert.Null(Prevoir(Familier(0), Croquettes(5, Mounts.Slot), 1));         // pas dans le sac
            Assert.Null(Prevoir(Familier(0), Croquettes(5), 1, xp: 0));               // pas de la nourriture
            Assert.Null(Prevoir(Familier(0), Croquettes(5), 1, active: false));       // réglage coupé
            Assert.Null(Prevoir(Familier(0, quantite: 2), Croquettes(5), 1));         // une pile de familiers
            Assert.Null(Prevoir(Familier(ReglesFamiliers.XpMax), Croquettes(5), 1));  // déjà complet
            Assert.Null(Prevoir(Familier(0), Familier(0), 1));                        // lui-même
        }

        [Fact]
        public void Seul_l_effet_2820_se_mange()
        {
            Assert.Equal(XpCroquette, RouteNourrir.XpDe(Croquette));
            Assert.Equal(0, RouteNourrir.XpDe(PasDeLaNourriture));
        }

        [Fact]
        public void La_base_change_d_un_coup()
        {
            Ligne(Perso, UidFamilier, Chacha, 1, Mounts.Slot);
            Ligne(Perso, UidCroquettes, Croquette, 5, Equipment.Bag);
            var f = Familier(0);
            Assert.True(RouteNourrir.Ecrire(Perso, f, Prevoir(f, Croquettes(5), 3)!));
            Assert.Equal(2, Un($"SELECT Quantity FROM CharacterItems WHERE Uid = {UidCroquettes};"));
            Assert.Equal(1, Un($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = {UidFamilier} AND Effects LIKE '%[2819,1500,0,0]%';"));
        }

        [Fact]
        public void La_pile_d_un_autre_ne_se_mange_pas_et_le_familier_ne_gagne_rien()
        {
            Ligne(Perso, UidFamilier, Chacha, 1, Mounts.Slot);
            Ligne(Autre, UidCroquettes, Croquette, 5, Equipment.Bag);
            var f = Familier(0);
            Assert.False(RouteNourrir.Ecrire(Perso, f, Prevoir(f, Croquettes(5), 3)!));
            Assert.Equal(5, Un($"SELECT Quantity FROM CharacterItems WHERE Uid = {UidCroquettes};"));
            Assert.Equal(1, Un($"SELECT COUNT(*) FROM CharacterItems WHERE Uid = {UidFamilier} AND Effects = '[]';"));
        }

        [Fact]
        public void L_objet_modifie_part_en_iuj_champ_1()
        {
            Assert.Equal("iuj", ServiceFamiliers.MessageObjetModifie);
            var champ = Assert.Single(ProtoMessage.Parse(ServiceFamiliers.ObjetModifie(Familier(500))).Fields);
            Assert.Equal(1, champ.FieldNumber);
        }
    }
}

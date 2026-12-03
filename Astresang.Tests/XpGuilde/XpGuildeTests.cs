using System;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.XpGuilde
{
    /// <summary>Étape D1b-33 : les calculs du don d'XP à la guilde.</summary>
    public sealed class ReglesXpGuildeTests
    {
        [Fact]
        public void La_part_donnee_est_le_pourcentage_du_gain_borne_au_maximum()
        {
            var r = new ReglesXpGuilde();
            Assert.Equal(100, r.PartDonnee(1000, 10));
            Assert.Equal(900, r.PartDonnee(1000, 95));   // au plus 90 %
            Assert.Equal(0, r.PartDonnee(1000, 0));
            Assert.Equal(0, r.PartDonnee(0, 50));
            Assert.Equal(0, (r with { Actif = false }).PartDonnee(1000, 10));
        }

        [Fact]
        public void La_guilde_recoit_moins_quand_le_personnage_la_depasse_de_loin()
        {
            var r = new ReglesXpGuilde();
            // Guilde niveau 1 = 10 niveaux de personnage.
            Assert.Equal(100, r.PartRecue(1000, 15, 1));   // écart 5 : 10 %
            Assert.Equal(80, r.PartRecue(1000, 25, 1));    // écart 15 : 8 %
            Assert.Equal(30, r.PartRecue(1000, 55, 1));    // écart 45 : 3 %
            Assert.Equal(10, r.PartRecue(1000, 200, 1));   // écart 190 : 1 %
            Assert.Equal(100, r.PartRecue(1000, 200, 20)); // écart 0 : 10 %
            Assert.Equal(1000, (r with { EcartActif = false }).PartRecue(1000, 200, 1));
        }

        [Fact]
        public void Les_paliers_donnent_le_niveau_et_la_barre()
        {
            var r = new ReglesXpGuilde();
            var p = r.PaliersParNiveau();
            Assert.Equal(21, p.Count);                     // niveaux 0 à 20
            Assert.Equal(19200, p[2]);
            Assert.Equal(1, r.NiveauPour(19199));
            Assert.Equal(2, r.NiveauPour(19200));
            Assert.Equal(20, r.NiveauPour(long.MaxValue / 2));
            Assert.Equal((19200L, 171000L), r.Bornes(2));
            Assert.Equal((p[20], p[20]), r.Bornes(20));     // au maximum : pas de palier suivant
            Assert.Equal(p[20], r.Plafonner(p[20] + 5));

            // Une table mal saisie ne redescend jamais et s'arrête au niveau max.
            var mal = new ReglesXpGuilde { PaliersTexte = "100, x, 50, 300", NiveauMax = 3 };
            Assert.Equal(new long[] { 0, 0, 100, 101 }, mal.PaliersParNiveau());
            Assert.Equal(3, mal.NiveauPour(101));
        }
    }

    /// <summary>Étape D1b-33 : le don pendant le partage de fin de combat, avec une vraie base.</summary>
    [Collection("guild raids")]
    public sealed class DonXpGuildeTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "xp-guilde-" + Guid.NewGuid().ToString("N"));
        private const long Alice = 101, Bob = 202;

        public DonXpGuildeTests()
        {
            Directory.CreateDirectory(_dossier);
            GuildStore.ConnectionStringOverride = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static long Valeur(string sql)
        {
            using var c = new SqliteConnection(GuildStore.ConnectionStringOverride);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        [Fact]
        public void Un_membre_a_10_pourcent_donne_10_pourcent_et_la_guilde_monte()
        {
            var guilde = GuildStore.Create(Alice, "Les Essais", 1, 1, 0, 0);
            MagasinXpGuilde.FixerPourcent(Alice, 10);

            // Niveau du personnage inconnu hors combat : 1 (écart nul, la guilde reçoit 10 % du don).
            var premier = new Reparto(null, Alice, true, 1_000_000, 50);
            ServiceXpGuilde.SurPartage(premier);
            Assert.Equal(900_000, premier.Experiencia);    // 10 % retirés du gain, une seule fois
            Assert.Equal(50, premier.Kamas);               // les kamas ne bougent pas
            Assert.Equal(10_000, Valeur($"SELECT Experience FROM Guilds WHERE Id = {guilde.Id}"));
            Assert.Equal(1, GuildStore.GuildOf(Alice).Level);

            var second = new Reparto(null, Alice, true, 1_000_000, 0);
            ServiceXpGuilde.SurPartage(second);
            Assert.Equal(900_000, second.Experiencia);
            var apres = GuildStore.GuildOf(Alice);
            Assert.Equal(20_000, apres.Experience);
            Assert.Equal(2, apres.Level);                  // palier du niveau 2 : 19 200
            Assert.Equal(20_000, GuildStore.MemberOf(Alice).Experience);
        }

        [Fact]
        public void Rien_n_est_pris_sans_guilde_sans_part_ou_apres_une_defaite()
        {
            var guilde = GuildStore.Create(Alice, "Les Essais", 1, 1, 0, 0);

            var aZero = new Reparto(null, Alice, true, 1000, 0);   // aucune part choisie
            ServiceXpGuilde.SurPartage(aZero);
            Assert.Equal(1000, aZero.Experiencia);

            MagasinXpGuilde.FixerPourcent(Alice, 50);
            var perdu = new Reparto(null, Alice, false, 1000, 0);
            ServiceXpGuilde.SurPartage(perdu);
            Assert.Equal(1000, perdu.Experiencia);

            MagasinXpGuilde.FixerPourcent(Bob, 50);                 // Bob n'a pas de guilde
            var sansGuilde = new Reparto(null, Bob, true, 1000, 0);
            ServiceXpGuilde.SurPartage(sansGuilde);
            Assert.Equal(1000, sansGuilde.Experiencia);

            Assert.Equal(0, Valeur($"SELECT Experience FROM Guilds WHERE Id = {guilde.Id}"));
        }

        [Fact]
        public void La_tete_de_la_fenetre_porte_la_barre_d_xp()
        {
            var guilde = GuildStore.Create(Alice, "Les Essais", 1, 1, 0, 0);
            var neuve = ProtoMessage.Parse(ServiceXpGuilde.Entete(guilde, 1)).Fields.Select(f => f.FieldNumber).ToList();
            Assert.Equal(new[] { 1, 3, 9, 10 }, neuve);     // comme la capture d'une guilde neuve

            MagasinXpGuilde.FixerPourcent(Alice, 10);
            ServiceXpGuilde.SurPartage(new Reparto(null, Alice, true, 1_000_000, 0));
            var g = GuildStore.GuildOf(Alice);
            var champs = ProtoMessage.Parse(ServiceXpGuilde.Entete(g, 1)).Fields
                .Where(f => f.WireType == 0).ToDictionary(f => f.FieldNumber, f => (long)f.VarIntValue);
            Assert.Equal(1, champs[3]);
            Assert.False(champs.ContainsKey(5));            // palier du niveau 1 : 0, omis
            Assert.Equal(10_000, champs[6]);
            Assert.Equal(19_200, champs[9]);                // le palier suivant est f9 (client, D1b-122)
            Assert.False(champs.ContainsKey(7));            // f7 : les kamas de guilde, aucun ici
        }
    }
}

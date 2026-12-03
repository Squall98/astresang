using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Server.Ajouts.MissionsGuilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.MissionsGuilde
{
    /// <summary>Étape D1b-281 : suivi des objectifs, jauge, jalons, XP de guilde, et messages de l'onglet Missions.</summary>
    [Collection("guild raids")]
    public sealed class ObjectifsMissionsGuildeTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "missions-objectifs-" + Guid.NewGuid().ToString("N"));
        private const long Alice = 401, Bob = 402;
        private const int BouftouRoyal = 147, CourDuBouftouRoyal = 2;
        private const long SalleDuBouftouRoyal = 120063489;

        public ObjectifsMissionsGuildeTests()
        {
            Directory.CreateDirectory(_dossier);
            GuildStore.ConnectionStringOverride = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            ServiceMissionsGuilde.Horloge = () => new DateTime(2026, 11, 30, 12, 0, 0);
            ServiceMissionsGuilde.Decalage = TimeSpan.Zero;
            ServiceMissionsGuilde.Donnees = Datos.Donnees;
            ServiceMissionsGuilde.Regles = () => new ReglesMissionsGuilde();
            ServiceMissionsGuilde.SemaineVue(null);
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            ServiceMissionsGuilde.Horloge = () => DateTime.Now;
            ServiceMissionsGuilde.Donnees = DonneesMissionsGuilde.Actuelles;
            ServiceMissionsGuilde.Regles = ReglagesMissionsGuilde.Actuelles;
            ServiceMissionsGuilde.SemaineVue(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static long Scalaire(string sql)
        {
            using var c = new SqliteConnection(GuildStore.ConnectionStringOverride);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        private static long GuildeAvec(int mission)
        {
            var g = GuildStore.Create(Alice, "Les Objectifs", 1, 1, 0, 0);
            GuildStore.Join(Bob, g.Id);
            var e = ServiceMissionsGuilde.SemaineDe(g.Id);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                MagasinMissionsGuilde.Poser(c, g.Id, e.Semaine, 1, mission);
            }
            return g.Id;
        }

        [Fact]
        public void Battre_le_Bouftou_Royal_dans_sa_salle_fait_la_mission_et_remplit_la_jauge()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            var a = ObjectifsMissionsGuilde.Compter(g, Bob, new[] { BouftouRoyal, 148 }, SalleDuBouftouRoyal, donjon: true);
            var x = Assert.Single(a);
            Assert.Equal((CourDuBouftouRoyal, 1, 1, 1, true), (x.Mission, x.Plus, x.Compte, x.Cible, x.MissionFaite));
            var e = ServiceMissionsGuilde.SemaineDe(g);
            Assert.True(e.Reserve.Single(p => p.Place == 1).Faite);
            Assert.Equal(100, e.Points);   // points de la mission 2 (client)
            // Une mission faite ne compte plus.
            Assert.Empty(ObjectifsMissionsGuilde.Compter(g, Alice, new[] { BouftouRoyal }, SalleDuBouftouRoyal, true));
            Assert.Equal(100, ServiceMissionsGuilde.SemaineDe(g).Points);
        }

        [Fact]
        public void Un_objectif_de_donjon_ne_compte_pas_hors_du_donjon()
        {
            var d = Datos.Donnees();
            var o = d.Objectifs[d.Missions[CourDuBouftouRoyal].Objectifs[0]];
            Assert.True(o.EnDonjon);
            Assert.False(ObjectifsMissionsGuilde.Compte(o, BouftouRoyal, 88212481, carteDeDonjon: false));
            Assert.True(ObjectifsMissionsGuilde.Compte(o, BouftouRoyal, SalleDuBouftouRoyal, carteDeDonjon: false));
            Assert.True(ObjectifsMissionsGuilde.Compte(o, BouftouRoyal, 1, carteDeDonjon: true));
            Assert.False(ObjectifsMissionsGuilde.Compte(o, 148, SalleDuBouftouRoyal, true));
        }

        [Fact]
        public void Un_objectif_de_famille_compte_chaque_monstre_jusqu_a_sa_quantite()
        {
            var d = Datos.Donnees();
            var o = d.Objectifs.Values.First(x => x.Monstre == 0 && x.MonstresFamille.Count > 0 && x.Quantite > 3 && !x.EnDonjon
                                                  && d.Missions[x.Mission].Objectifs.Count == 1);
            long g = GuildeAvec(o.Mission);
            int m = o.MonstresFamille[0];
            var a = Assert.Single(ObjectifsMissionsGuilde.Compter(g, Alice, new[] { m, m, 999_999 }, 1, false));
            Assert.Equal((2, 2, o.Quantite, false), (a.Plus, a.Compte, a.Cible, a.MissionFaite));
            var fin = Assert.Single(ObjectifsMissionsGuilde.Compter(g, Alice, Enumerable.Repeat(m, o.Quantite + 5).ToList(), 1, false));
            Assert.Equal((o.Quantite - 2, o.Quantite, true), (fin.Plus, fin.Compte, fin.MissionFaite));
            Assert.Equal(d.Missions[o.Mission].Points, ServiceMissionsGuilde.SemaineDe(g).Points);
        }

        [Fact]
        public void Chaque_jalon_paie_son_XP_de_guilde_une_seule_fois()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            Assert.Empty(ObjectifsMissionsGuilde.GagnerPoints(g, 4_999, Alice));
            var j = Assert.Single(ObjectifsMissionsGuilde.GagnerPoints(g, 1, Alice));
            Assert.Equal((1, 40L), (j.Jalon.Niveau, j.Xp));
            Assert.Equal(40, Scalaire($"SELECT Experience FROM Guilds WHERE Id = {g}"));
            Assert.Equal(40, Scalaire($"SELECT Experience FROM GuildMembers WHERE CharacterId = {Alice}"));
            Assert.Equal(10, ObjectifsMissionsGuilde.ReconnaissancesDe(g));
            Assert.Empty(ObjectifsMissionsGuilde.GagnerPoints(g, 0, Alice));
            // 25 000 points : les trois jalons suivants (4 XP chacun), la jauge plafonnée.
            var trois = ObjectifsMissionsGuilde.GagnerPoints(g, 100_000, Bob);
            Assert.Equal(new[] { 2, 3, 4 }, trois.Select(x => x.Jalon.Niveau));
            Assert.Equal(52, Scalaire($"SELECT Experience FROM Guilds WHERE Id = {g}"));
            Assert.Equal(25_000, ServiceMissionsGuilde.SemaineDe(g).Points);
            Assert.Equal(4, Scalaire($"SELECT COUNT(*) FROM GuildeMissionsJalons WHERE Guilde = {g}"));
        }

        [Fact]
        public void Le_multiplicateur_change_l_XP_des_jalons()
        {
            ServiceMissionsGuilde.Regles = () => new ReglesMissionsGuilde { MultiplicateurXp = 1000 };
            long g = GuildeAvec(CourDuBouftouRoyal);
            Assert.Equal(40_000, Assert.Single(ObjectifsMissionsGuilde.GagnerPoints(g, 5_000, Alice)).Xp);
        }

        // ─── Messages de l'onglet ────────────────────────────────────────────────

        private static Dictionary<int, List<ProtoField>> Champs(byte[] b)
            => ProtoMessage.Parse(b).Fields.GroupBy(f => f.FieldNumber).ToDictionary(x => x.Key, x => x.ToList());

        [Fact]
        public void La_carte_d_une_mission_porte_son_id_son_numero_et_le_compte_de_son_objectif()
        {
            var d = Datos.Donnees();
            var m = d.Missions[CourDuBouftouRoyal];
            var jdx = Champs(FenetreMissionsGuilde.CorpsMission(d, m, new Dictionary<int, int> { [m.Objectifs[0]] = 1 }));
            Assert.Equal("2", Encoding.UTF8.GetString(jdx[1][0].BytesValue));
            Assert.Equal(2, jdx[3][0].VarIntValue);
            var jdu = Champs(jdx[4][0].BytesValue);
            Assert.Equal(m.Objectifs[0], (int)jdu[4][0].VarIntValue);
            Assert.Equal(1, Champs(jdu[3][0].BytesValue)[1][0].VarIntValue);   // jdm { 1: compte }
        }

        [Fact]
        public void La_reserve_et_la_jauge_partent_dans_jei_et_jff()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            ObjectifsMissionsGuilde.GagnerPoints(g, 1_234, Alice);
            var e = ServiceMissionsGuilde.SemaineDe(g);
            var d = Datos.Donnees();
            var jei = Champs(FenetreMissionsGuilde.CorpsReserve(d, e, new Dictionary<int, int>()));
            var jdf = Champs(Champs(jei[1][0].BytesValue)[1][0].BytesValue);
            Assert.Equal(12, jdf[2].Count);
            var jfl = Champs(Champs(Champs(FenetreMissionsGuilde.CorpsSemaine(e))[2][0].BytesValue)[1][0].BytesValue);
            Assert.Equal((1L, 1_234L, 250L), (jfl[1][0].VarIntValue, jfl[2][0].VarIntValue, jfl[3][0].VarIntValue));
            var trames = FenetreMissionsGuilde.Trames(g, push: false, requete: -1);
            Assert.Equal(2, trames.Count);
            Assert.Contains("type.ankama.com/jei", Encoding.UTF8.GetString(trames[1]));
            Assert.Equal(3, ProtoMessage.Parse(trames[1]).Fields[0].FieldNumber);   // réponse (racine 3)
        }

        [Fact]
        public void Les_options_partent_dans_jgl_avec_les_rangs_et_categories()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            var e = ServiceMissionsGuilde.SemaineDe(g);
            var jgs = Champs(Champs(Champs(FenetreMissionsGuilde.CorpsConfiguration(e))[2][0].BytesValue)[1][0].BytesValue);
            var (rangs, cats) = RoutesMissionsGuilde.LireJgs(Champs(Champs(FenetreMissionsGuilde.CorpsConfiguration(e))[2][0].BytesValue)[1][0].BytesValue);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, rangs);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, cats);
            Assert.True(jgs.ContainsKey(1) && jgs.ContainsKey(2));
        }
    }
}

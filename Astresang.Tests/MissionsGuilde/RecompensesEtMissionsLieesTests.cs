using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.MissionsGuilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.MissionsGuilde
{
    /// <summary>
    /// Étape D1b-282 : critères des objectifs (PB, HS, Sc, Wv, Mt), anomalies, objets, quêtes, songes, missions d'événement,
    /// guildatons, récompenses de la semaine au coffre, inscrits et carte « faite » dans l'onglet.
    /// </summary>
    [Collection("guild raids")]
    public sealed class RecompensesEtMissionsLieesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "missions-recompenses-" + Guid.NewGuid().ToString("N"));
        private const long Alice = 501, Bob = 502, Carole = 503;
        private const int BouftouRoyal = 147, CourDuBouftouRoyal = 2;
        private readonly List<(long Perso, int Gid, int Quantite)> _auSac = new();
        private long _uid = 9_000_000;

        public RecompensesEtMissionsLieesTests()
        {
            Directory.CreateDirectory(_dossier);
            GuildStore.ConnectionStringOverride = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            ServiceMissionsGuilde.Horloge = () => new DateTime(2026, 11, 30, 12, 0, 0);
            ServiceMissionsGuilde.Decalage = TimeSpan.Zero;
            ServiceMissionsGuilde.Donnees = Datos.Donnees;
            ServiceMissionsGuilde.Regles = () => new ReglesMissionsGuilde();
            ServiceMissionsGuilde.SemaineVue(null);
            AccrochesMissionsGuilde.Oublier();
            AccrochesMissionsGuilde.SousZoneDe = _ => 0;
            RecompensesMissionsGuilde.AuSac = (p, objets) =>
            {
                foreach (var (gid, n) in objets) _auSac.Add((p, gid, n));
                return Task.FromResult(true);
            };
            RecompensesMissionsGuilde.NouvelUid = () => ++_uid;
            RecompensesMissionsGuilde.EntreDansLaGuilde = _ => 0;
            FenetreMissionsGuilde.NomDe = id => "Perso" + id;
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            ServiceMissionsGuilde.Horloge = () => DateTime.Now;
            ServiceMissionsGuilde.Donnees = DonneesMissionsGuilde.Actuelles;
            ServiceMissionsGuilde.Regles = ReglagesMissionsGuilde.Actuelles;
            ServiceMissionsGuilde.SemaineVue(null);
            AccrochesMissionsGuilde.Oublier();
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

        private static long GuildeAvec(params int[] missions)
        {
            var g = GuildStore.Create(Alice, "Les Récompenses", 1, 1, 0, 0);
            GuildStore.Join(Bob, g.Id);
            GuildStore.Join(Carole, g.Id);
            var e = ServiceMissionsGuilde.SemaineDe(g.Id);
            lock (MagasinMissionsGuilde.Verrou)
            {
                using var c = MagasinMissionsGuilde.Ouvrir();
                for (int i = 0; i < missions.Length; i++) MagasinMissionsGuilde.Poser(c, g.Id, e.Semaine, i + 1, missions[i]);
            }
            return g.Id;
        }

        private static DonneesMissionsGuilde.Objectif Obj(int id) => Datos.Donnees().Objectifs[id];

        // ─── Critères et faits ───────────────────────────────────────────────────

        [Fact]
        public void PB_demande_la_sous_zone_du_donjon_ou_la_carte_de_l_objectif()
        {
            var o = Obj(2);   // Cour du Bouftou Royal : PB=82, carte 120063489
            var dans = new FaitMission { Monstres = new[] { new MonstreBattu(BouftouRoyal) }, SousZone = 82, Carte = 1, Donjon = true };
            Assert.Equal(1, FaitsMissionsGuilde.Avance(o, dans));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, dans with { SousZone = 30 }));
            Assert.Equal(1, FaitsMissionsGuilde.Avance(o, dans with { SousZone = 30, Carte = 120063489 }));
        }

        [Fact]
        public void Les_monstres_sous_anomalie_comptent_avec_l_elixir_et_un_territoire_assez_haut()
        {
            var o = Obj(158);   // 50 monstres, territoire 20 ou +, HS=3383|HS=3384|HS=3385
            var monstres = new[] { new MonstreBattu(31), new MonstreBattu(32), new MonstreBattu(33) };
            var f = new FaitMission { Monstres = monstres, SousAnomalie = true, NiveauAnomalie = 30, Etats = new[] { 3384 } };
            Assert.Equal(3, FaitsMissionsGuilde.Avance(o, f));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { SousAnomalie = false }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { Etats = Array.Empty<int>() }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { NiveauAnomalie = 10 }));
        }

        [Fact]
        public void Un_gardien_de_donjon_sous_anomalie_compte_au_niveau_demande()
        {
            var o = Obj(221);   // gardien de donjon sous anomalie de niveau 30 ou +
            var f = new FaitMission { Monstres = new[] { new MonstreBattu(BouftouRoyal, 50, Boss: true) }, Donjon = true,
                                      SousAnomalie = true, Etats = new[] { 3385 } };
            Assert.Equal(1, FaitsMissionsGuilde.Avance(o, f));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { Monstres = new[] { new MonstreBattu(BouftouRoyal, 50) } }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { Monstres = new[] { new MonstreBattu(BouftouRoyal, 20, true) } }));
        }

        [Fact]
        public void Le_gardien_d_anomalie_passe_par_l_accroche_et_fait_la_mission()
        {
            long g = GuildeAvec(162);   // « Vaincre un gardien d'anomalie sous l'effet d'un élixir » (HS=3385)
            Assert.Empty(AccrochesMissionsGuilde.GardienDAnomalieBattu(Bob));   // sans l'élixir
            AccrochesMissionsGuilde.PoserEtatDEssai(Bob, 3385);
            var a = Assert.Single(AccrochesMissionsGuilde.GardienDAnomalieBattu(Bob));
            Assert.True(a.MissionFaite);
            Assert.True(ServiceMissionsGuilde.SemaineDe(g).Reserve.Single(p => p.Place == 1).Faite);
        }

        [Fact]
        public void Un_combat_sous_anomalie_d_essai_fait_avancer_la_mission_d_anomalie()
        {
            AccrochesMissionsGuilde.SousZoneDe = carte => carte == 777 ? 45 : 0;
            AccrochesMissionsGuilde.PoserAnomalieDEssai(45, 100);
            Assert.Equal((true, 100), AccrochesMissionsGuilde.AnomalieDe(Bob, 777));
            Assert.Equal((false, 0), AccrochesMissionsGuilde.AnomalieDe(Bob, 778));
        }

        [Fact]
        public void Un_objet_obtenu_dans_une_anomalie_compte_sa_quantite()
        {
            var o = Obj(413);   // 5 fragments d'anomalie (26870) dans une anomalie
            var f = new FaitMission { Genre = GenreFait.Objet, Objet = 26870, Quantite = 3, SousAnomalie = true };
            Assert.Equal(3, FaitsMissionsGuilde.Avance(o, f));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { SousAnomalie = false }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f with { Objet = 26871 }));
        }

        [Fact]
        public void Une_quete_finie_compte_pour_l_objectif_qui_la_cite()
        {
            var o = Obj(445);   // Réaliser la quête 2076
            Assert.Equal(1, FaitsMissionsGuilde.Avance(o, new FaitMission { Genre = GenreFait.Quete, Quete = 2076 }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, new FaitMission { Genre = GenreFait.Quete, Quete = 2077 }));
        }

        [Fact]
        public void Un_palier_de_songe_compte_a_son_intensite_et_l_epreuve_a_son_combat_final()
        {
            var palier = Datos.Donnees().Objectifs.Values.First(x => x.Etage == 2 && x.Intensite == 4);
            var f = new FaitMission { Genre = GenreFait.Songe, SongeIntensite = 4, SongePalier = 2 };
            Assert.Equal(1, FaitsMissionsGuilde.Avance(palier, f));
            Assert.Equal(1, FaitsMissionsGuilde.Avance(palier, f with { SongeIntensite = 6, SongePalier = 99 }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(palier, f with { SongePalier = 1 }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(palier, f with { SongeIntensite = 3 }));
            var epreuve = Obj(436);   // FONSOCAC (graine 8), Wv=1
            var fin = new FaitMission { Genre = GenreFait.Songe, SongeIntensite = 6, SongeEpreuve = 8, SongeFinal = true, SongePalier = 99 };
            Assert.Equal(1, FaitsMissionsGuilde.Avance(epreuve, fin));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(epreuve, fin with { SongeFinal = false }));
            Assert.Equal(0, FaitsMissionsGuilde.Avance(epreuve, fin with { SongeEpreuve = 14 }));
            // Un combat de songe n'est pas un « palier » pour un objectif de monstre.
            Assert.Equal(0, FaitsMissionsGuilde.Avance(Obj(2), fin));
        }

        [Fact]
        public void Une_mission_de_songe_de_la_reserve_avance_et_se_fait()
        {
            var o = Datos.Donnees().Objectifs.Values.First(x => x.Etage == 1 && x.Intensite == 1);
            long g = GuildeAvec(o.Mission);
            var a = Assert.Single(ObjectifsMissionsGuilde.Compter(g, Bob,
                new FaitMission { Genre = GenreFait.Songe, SongeIntensite = 2, SongePalier = 99, SongeFinal = true }, "songe"));
            Assert.True(a.MissionFaite);
        }

        [Fact]
        public void L_essai_songe_du_staff_fait_avancer_Plongee_en_Reve_I_au_palier_3()
        {
            long g = GuildeAvec(166);   // « Plongée en Rêve I » : palier 3 d'un songe, intensité 1 ou plus
            var f = CommandesMissionsGuilde.EssaiSonge(["songe", "2", "2"]);
            Assert.Equal((GenreFait.Songe, 2, 2, false), (f.Genre, f.SongeIntensite, f.SongePalier, f.SongeFinal));
            Assert.Empty(ObjectifsMissionsGuilde.Compter(g, Bob, f, "songe d'essai"));   // palier 2 : pas encore
            var a = Assert.Single(ObjectifsMissionsGuilde.Compter(g, Bob, CommandesMissionsGuilde.EssaiSonge(["songe", "1", "3"]), "songe d'essai"));
            Assert.Equal(166, a.Mission);
            Assert.True(a.MissionFaite);
            Assert.True(CommandesMissionsGuilde.EssaiSonge(["songe", "6", "99", "fin", "8"]) is { SongeFinal: true, SongeEpreuve: 8, SongeIntensite: 6 });
        }

        [Fact]
        public void Les_compteurs_des_succes_comptent_les_missions_faites_par_personnage_supercategorie_et_guilde()
        {
            long g = GuildeAvec(162);
            Assert.Equal(0, CompteursMissionsGuilde.MissionsFaitesPar(Bob));
            AccrochesMissionsGuilde.PoserEtatDEssai(Bob, 3385);
            Assert.Single(AccrochesMissionsGuilde.GardienDAnomalieBattu(Bob));
            Assert.Equal(1, CompteursMissionsGuilde.MissionsFaitesPar(Bob));
            Assert.Equal(0, CompteursMissionsGuilde.MissionsFaitesPar(Carole));
            Assert.Equal(1, CompteursMissionsGuilde.MissionsFaitesParSupercategorie(Bob)[3]);   // 3 = Anomalie
            Assert.Equal(1, CompteursMissionsGuilde.MissionsFaitesGuilde(g));
            Assert.Equal(0, CompteursMissionsGuilde.JalonsAtteints(g));
            ObjectifsMissionsGuilde.GagnerPoints(g, 5_000, Alice);
            Assert.Equal(1, CompteursMissionsGuilde.JalonsAtteints(g));
        }

        // ─── Événements ──────────────────────────────────────────────────────────

        [Fact]
        public void Un_evenement_ouvert_ajoute_ses_missions_puis_les_retire_a_la_fermeture()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            Assert.Empty(ServiceMissionsGuilde.SemaineDe(g).Speciales);
            AccrochesMissionsGuilde.OuvrirEvenement(945);   // Pwâk
            var sp = ServiceMissionsGuilde.SemaineDe(g).Speciales;
            Assert.NotEmpty(sp);
            Assert.All(sp, s => Assert.Equal(6, s.Mission.Supercategorie));
            Assert.Contains(sp, s => s.Mission.Id == 197);
            Assert.Equal(1, Scalaire("SELECT Ouvert FROM GuildeMissionsEvenements WHERE Evenement = 945"));
            // Battre la Pwâk (monstre 5666, PB=915&Sc=945) dans son donjon fait la mission d'événement.
            var o = Obj(197);
            var a = ObjectifsMissionsGuilde.Compter(g, Bob, new FaitMission
            {
                Monstres = new[] { new MonstreBattu(o.Monstre) }, SousZone = 915, Donjon = true,
            }, "essai");
            Assert.Contains(a, x => x.Mission == 197 && x.MissionFaite);
            Assert.Contains(ServiceMissionsGuilde.SemaineDe(g).Speciales, s => s.Mission.Id == 197 && s.Faite);
            AccrochesMissionsGuilde.FermerEvenement(945);
            Assert.Empty(ServiceMissionsGuilde.SemaineDe(g).Speciales);
        }

        [Fact]
        public void Sc_ferme_bloque_l_objectif_d_evenement()
        {
            var o = Obj(197);
            var f = new FaitMission { Monstres = new[] { new MonstreBattu(o.Monstre) }, SousZone = 915, Donjon = true };
            Assert.Equal(0, FaitsMissionsGuilde.Avance(o, f, _ => false));
            Assert.Equal(1, FaitsMissionsGuilde.Avance(o, f, e => e == 945));
        }

        // ─── Guildatons et récompenses de la semaine ─────────────────────────────

        [Fact]
        public async Task La_mission_faite_donne_ses_guildatons_aux_participants_et_ils_se_reclament_la_semaine_suivante()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            var e = ServiceMissionsGuilde.SemaineDe(g);
            ServiceMissionsGuilde.Inscrire(Carole, "2", true);   // inscrite, sans combattre
            ObjectifsMissionsGuilde.Compter(g, Bob, new[] { BouftouRoyal }, 120063489, donjon: true);
            int jetons = Datos.Donnees().Missions[CourDuBouftouRoyal].Jetons;   // 5
            Assert.Equal(jetons, RecompensesMissionsGuilde.JetonsDeLaSemaine(g, e.Semaine, Bob));
            Assert.Equal(jetons, RecompensesMissionsGuilde.JetonsDeLaSemaine(g, e.Semaine, Carole));
            Assert.Equal(0, RecompensesMissionsGuilde.JetonsDeLaSemaine(g, e.Semaine, Alice));
            // Rien à réclamer pendant la semaine.
            Assert.Equal(0, await RecompensesMissionsGuilde.ReclamerAsync(Bob));
            ServiceMissionsGuilde.Decalage = TimeSpan.FromDays(7);
            Assert.Equal(jetons, RecompensesMissionsGuilde.ARemettre(Bob));
            Assert.Equal(jetons, await RecompensesMissionsGuilde.ReclamerAsync(Bob));
            Assert.Contains((Bob, RecompensesMissionsGuilde.Guildaton, jetons), _auSac);
            Assert.Equal(0, await RecompensesMissionsGuilde.ReclamerAsync(Bob));   // une seule fois
            // D1b-297 : les succès NT (guildatons remis) et NC (missions faites, supercatégorie 1 Donjon).
            Assert.Equal(jetons, CompteursMissionsGuilde.GuildatonsRemis(Bob));
            Assert.Equal(0, CompteursMissionsGuilde.GuildatonsRemis(Carole));    // pas encore réclamés
            Assert.Equal(jetons, Astresang.Server.Ajouts.Succes.SourcesSucces.Lire("NT", Bob)[0]);
            Assert.Equal(1, Astresang.Server.Ajouts.Succes.SourcesSucces.Lire("NC", Bob)[1]);
        }

        [Fact]
        public void Les_guildatons_ont_un_plafond_et_attendent_24_h_dans_la_guilde()
        {
            ServiceMissionsGuilde.Regles = () => new ReglesMissionsGuilde { PlafondGuildatons = 3 };
            long g = GuildeAvec(CourDuBouftouRoyal);
            long maintenant = new DateTimeOffset(ServiceMissionsGuilde.Maintenant).ToUnixTimeMilliseconds();
            RecompensesMissionsGuilde.EntreDansLaGuilde = p => p == Carole ? maintenant - 3_600_000 : 0;   // Carole : 1 h
            ServiceMissionsGuilde.Inscrire(Carole, "2", true);
            ObjectifsMissionsGuilde.Compter(g, Bob, new[] { BouftouRoyal }, 120063489, donjon: true);
            var e = ServiceMissionsGuilde.SemaineDe(g);
            Assert.Equal(3, RecompensesMissionsGuilde.JetonsDeLaSemaine(g, e.Semaine, Bob));
            Assert.Equal(0, RecompensesMissionsGuilde.JetonsDeLaSemaine(g, e.Semaine, Carole));
        }

        [Fact]
        public void Un_second_membre_du_meme_combat_n_est_pas_paye_deux_fois()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            var e = ServiceMissionsGuilde.SemaineDe(g);
            var m = Datos.Donnees().Missions[CourDuBouftouRoyal];
            ObjectifsMissionsGuilde.Compter(g, Bob, new[] { BouftouRoyal }, 120063489, donjon: true);
            RecompensesMissionsGuilde.DonnerJetons(g, e.Semaine, m);
            RecompensesMissionsGuilde.DonnerJetons(g, e.Semaine, m);
            Assert.Equal(m.Jetons, RecompensesMissionsGuilde.JetonsDeLaSemaine(g, e.Semaine, Bob));
        }

        [Fact]
        public void A_la_remise_du_mardi_les_reconnaissances_de_la_semaine_vont_au_coffre_une_seule_fois()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            ObjectifsMissionsGuilde.GagnerPoints(g, 10_000, Alice);   // jalons 1 et 2 : 10 + 1 reconnaissances
            Assert.Equal(0, Scalaire($"SELECT COUNT(*) FROM sqlite_master WHERE name = 'CoffreGuildeObjets'") == 0 ? 0
                                   : Scalaire($"SELECT COUNT(*) FROM CoffreGuildeObjets WHERE Guilde = {g}"));
            ServiceMissionsGuilde.Decalage = TimeSpan.FromDays(7);
            ServiceMissionsGuilde.SemaineDe(g);
            Assert.Equal(11, Scalaire($"SELECT Quantite FROM CoffreGuildeObjets WHERE Guilde = {g} AND Onglet = 1 AND Gid = {RecompensesMissionsGuilde.Reconnaissance}"));
            Assert.Equal(1, Scalaire($"SELECT COUNT(*) FROM CoffreGuildeJournal WHERE Guilde = {g} AND Gid = {RecompensesMissionsGuilde.Reconnaissance}"));
            ServiceMissionsGuilde.VerifierLaSemaine();
            ServiceMissionsGuilde.SemaineDe(g);
            Assert.Null(RecompensesMissionsGuilde.VerserSemaine(g, SemaineMissions.Precedente(ServiceMissionsGuilde.SemaineDe(g).Semaine)));
            Assert.Equal(11, Scalaire($"SELECT SUM(Quantite) FROM CoffreGuildeObjets WHERE Guilde = {g}"));
        }

        // ─── L'onglet ────────────────────────────────────────────────────────────

        private static Dictionary<int, List<ProtoField>> Champs(byte[] b)
            => ProtoMessage.Parse(b).Fields.GroupBy(f => f.FieldNumber).ToDictionary(x => x.Key, x => x.ToList());

        [Fact]
        public void Une_carte_faite_montre_l_etat_2_et_ses_inscrits()
        {
            var d = Datos.Donnees();
            var m = d.Missions[CourDuBouftouRoyal];
            var jdx = Champs(FenetreMissionsGuilde.CorpsMission(d, m, new Dictionary<int, int> { [m.Objectifs[0]] = 1 }, faite: true,
                                                                 inscrits: new[] { Bob, Carole }));
            Assert.Equal(2, jdx[2].Count);
            var jdv = Champs(jdx[2][0].BytesValue);
            Assert.Equal((Bob, "Perso" + Bob), ((long)jdv[8][0].VarIntValue, Encoding.UTF8.GetString(jdv[2][0].BytesValue)));
            var jdu = Champs(jdx[4][0].BytesValue);
            Assert.True(jdu.ContainsKey(2));    // jdp : état 2
            Assert.False(jdu.ContainsKey(3));
        }

        [Fact]
        public void La_jauge_montre_les_guildatons_du_joueur_et_le_plafond()
        {
            long g = GuildeAvec(CourDuBouftouRoyal);
            ObjectifsMissionsGuilde.Compter(g, Bob, new[] { BouftouRoyal }, 120063489, donjon: true);
            var trames = FenetreMissionsGuilde.Trames(g, push: true, requete: -1, perso: Bob);
            byte[] jff = ConnectionProtocol.ReadPayload(trames[0], "jff")!;
            var jfl = Champs(Champs(Champs(jff)[2][0].BytesValue)[1][0].BytesValue);
            Assert.Equal((5L, 250L), (jfl[4][0].VarIntValue, jfl[3][0].VarIntValue));
        }
    }
}

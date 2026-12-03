using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Succes;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Achievements;
using Astresang.World.Fights;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-135, côté serveur : compteurs, registre par compte, paiement jamais deux fois ni perdu,
    /// liste envoyée au jeu. Sur une base temporaire à chaque test.
    /// </summary>
    public sealed class SuccesServeurTests : IDisposable
    {
        private const long Compte = 500, AutreCompte = 501;
        private const long Aine = 1000001, Cadet = 1000002, Etranger = 1000003;
        private const int Boss = 37, Objet = 886;

        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"succes-{Guid.NewGuid():N}.db");
        private readonly MagasinSucces _magasin;

        public SuccesServeurTests()
        {
            Sql(@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, ServerId INTEGER,
                      Level INTEGER, Experience INTEGER, Kamas INTEGER, RemainingPoints INTEGER);
                  CREATE TABLE CharacterAchievements (CharacterId INTEGER, AchievementId INTEGER,
                      Claimed INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (CharacterId, AchievementId));
                  CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER PRIMARY KEY, Gid INTEGER,
                      Quantity INTEGER, Position INTEGER, Effects TEXT);");
            Creer(Aine, Compte);
            Creer(Cadet, Compte);
            Creer(Etranger, AutreCompte);
            _magasin = new MagasinSucces($"Data Source={_fichier};Pooling=False");
            _magasin.CreerTables();
        }

        public void Dispose()
        {
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        private void Sql(string texte)
        {
            using var c = new SqliteConnection($"Data Source={_fichier};Pooling=False");
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = texte;
            q.ExecuteNonQuery();
        }

        private long Lire(string texte)
        {
            using var c = new SqliteConnection($"Data Source={_fichier};Pooling=False");
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = texte;
            return Convert.ToInt64(q.ExecuteScalar());
        }

        private void Creer(long personnage, long compte)
            => Sql($"INSERT INTO Characters VALUES ({personnage}, {compte}, 290, 10, 1000, 50, 0);");

        private void Effacer(long personnage)
            => Sql($@"DELETE FROM Characters WHERE Id = {personnage};
                      DELETE FROM CharacterAchievements WHERE CharacterId = {personnage};
                      DELETE FROM SuccesObtenus WHERE CharacterId = {personnage};");

        private SuiviSucces Suivi(long personnage, SessionState? etat = null)
        {
            var suivi = new SuiviSucces(personnage, etat ?? new SessionState(),
                new QuestLog(new QuestCatalogue(), () => 1, () => 0), _magasin, () => 0);
            suivi.Charger(Array.Empty<int>());
            return suivi;
        }

        // ─── Le registre et « une fois par compte » ───────────────────────────

        [Fact]
        public void Le_premier_du_compte_a_la_recompense_l_autre_non_et_un_autre_compte_oui()
        {
            Assert.NotNull(_magasin.Gagner(Aine, Boss, 30));
            Assert.NotNull(_magasin.Gagner(Cadet, Boss, 40));
            Assert.NotNull(_magasin.Gagner(Etranger, Boss, 50));

            Assert.False(Suivi(Aine).EarnedByAnotherOfTheAccount(Boss));     // l'aîné l'a eu avant
            Assert.True(Suivi(Cadet).EarnedByAnotherOfTheAccount(Boss));
            Assert.False(Suivi(Etranger).EarnedByAnotherOfTheAccount(Boss));
        }

        [Fact]
        public void Effacer_puis_recreer_le_personnage_ne_rend_pas_la_recompense_du_compte()
        {
            _magasin.Gagner(Cadet, Boss, 30);
            Effacer(Cadet);
            Creer(Cadet, Compte);                                           // le même identifiant, repris

            Assert.NotNull(_magasin.Gagner(Cadet, Boss, 30));
            Assert.True(Suivi(Cadet).EarnedByAnotherOfTheAccount(Boss));
        }

        [Fact]
        public void Un_succes_ne_se_gagne_qu_une_fois_et_garde_son_niveau_apres_redemarrage()
        {
            Assert.NotNull(_magasin.Gagner(Aine, Boss, 30));
            Assert.Null(_magasin.Gagner(Aine, Boss, 80));

            var relu = new MagasinSucces($"Data Source={_fichier};Pooling=False").Gagnes(Aine).Single();
            Assert.Equal(30, relu.Niveau);
            Assert.Equal(1, Lire("SELECT COUNT(*) FROM CharacterAchievements;"));
            Assert.Equal(0, Lire("SELECT Claimed FROM CharacterAchievements;"));
        }

        [Fact]
        public void Les_anciens_succes_entrent_au_registre_les_payes_d_abord_et_une_seule_fois()
        {
            Sql($@"INSERT INTO CharacterAchievements VALUES ({Aine}, {Boss}, 0);
                   INSERT INTO CharacterAchievements VALUES ({Cadet}, {Boss}, 1);");

            Assert.Equal(2, _magasin.InscrireLesAnciens());
            Assert.Equal(0, _magasin.InscrireLesAnciens());
            Assert.False(Suivi(Cadet).EarnedByAnotherOfTheAccount(Boss));
            Assert.True(Suivi(Aine).EarnedByAnotherOfTheAccount(Boss));
        }

        [Fact]
        public void Un_personnage_absent_ne_gagne_rien()
            => Assert.Null(_magasin.Gagner(999, Boss, 30));

        // ─── Le paiement ──────────────────────────────────────────────────────

        private long _uid;

        private void Donner(int combien)
            => Sql($"INSERT INTO CharacterItems VALUES ({Aine}, {++_uid}, {Objet}, {combien}, {Equipment.Bag}, '');");

        private Task<bool> Remettre(string part, int combien, bool empilable = true, bool regrouper = false,
                                   Func<RegroupementPiles.Arrivee, int, Task>? annoncer = null)
            => PaiementSucces.RemettreObjetAsync(_magasin, Aine, Boss, part, Objet, combien, "", empilable, regrouper,
                () => ++_uid, annoncer ?? ((_, _) => Task.CompletedTask));

        private long EnSac() => _magasin.Possede(Aine, Objet);

        [Fact]
        public async Task Une_part_n_est_remise_qu_une_fois_et_agrandit_la_pile_existante()
        {
            Donner(7);
            int appels = 0;
            Assert.True(await Remettre("objet:2:0", 2, regrouper: true, annoncer: (arrivee, n) =>
            {
                Assert.True(arrivee.Regroupe);
                Assert.Equal(9, arrivee.Total);
                Assert.Equal(2, n);
                appels++;
                return Task.CompletedTask;
            }));
            Assert.True(await Remettre("objet:2:0", 2, annoncer: (_, _) => throw new InvalidOperationException("déjà remis")));
            Assert.Equal(1, appels);
            Assert.Equal(9, EnSac());
        }

        [Fact]
        public async Task Une_sortie_du_sac_ne_change_pas_la_quantite_remise_par_le_succes()
        {
            Donner(4);
            Assert.True(await Remettre("p", 10, annoncer: (_, _) =>
            {
                Sql($"DELETE FROM CharacterItems WHERE CharacterId = {Aine} AND Gid = {Objet} AND Quantity = 4;");
                return Task.CompletedTask;
            }));
            Assert.Equal(10, _magasin.Part(Aine, Boss, "p").Donne);
            Assert.Equal(10, EnSac());
        }

        [Fact]
        public async Task Un_objet_refuse_reste_du()
        {
            Sql(@"CREATE TRIGGER refus BEFORE INSERT ON CharacterItems
                  BEGIN SELECT RAISE(IGNORE); END;");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Remettre("objet:2:0", 2));
            Assert.Equal(0, EnSac());
            Assert.False(_magasin.Part(Aine, Boss, "objet:2:0").Finie);
            Sql("DROP TRIGGER refus;");
            Assert.True(await Remettre("objet:2:0", 2));
            Assert.Equal(2, EnSac());
        }

        [Fact]
        public async Task Une_remise_a_moitie_complete_seulement_ce_qui_manque()
        {
            Sql(@"CREATE TRIGGER refus BEFORE INSERT ON CharacterItems
                  WHEN (SELECT COUNT(*) FROM CharacterItems) = 2
                  BEGIN SELECT RAISE(IGNORE); END;");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Remettre("p", 5, empilable: false));
            Assert.Equal(2, _magasin.Part(Aine, Boss, "p").Donne);
            Assert.Equal(2, EnSac());

            Sql("DROP TRIGGER refus;");
            Donner(4); // Une arrivée indépendante ne compte pas pour le paiement.
            Assert.True(await Remettre("p", 5, empilable: false));
            Assert.Equal(5, _magasin.Part(Aine, Boss, "p").Donne);
            Assert.Equal(9, EnSac());
        }

        [Fact]
        public async Task Une_coupure_apres_l_ecriture_ne_paie_pas_deux_fois()
        {
            await Assert.ThrowsAsync<IOException>(() => Remettre("p", 2,
                annoncer: (_, _) => throw new IOException("connexion coupée")));
            Assert.True(await Remettre("p", 2, annoncer: (_, _) => throw new InvalidOperationException("déjà donné")));
            Assert.Equal(2, EnSac());
        }

        [Fact]
        public async Task Une_marque_refusee_annule_l_ajout_au_sac()
        {
            Donner(3);
            Sql(@"CREATE TRIGGER refus BEFORE INSERT ON SuccesPaiements
                  BEGIN SELECT RAISE(IGNORE); END;");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Remettre("p", 2, regrouper: true));
            Assert.Equal(3, EnSac());
            Assert.False(_magasin.Part(Aine, Boss, "p").Finie);
        }

        [Theory]
        [InlineData(0, false)]          // arrêt avant l'écriture : toujours dû
        [InlineData(2, true)]           // arrêt juste après : déjà donné
        public void Un_arret_du_serveur_au_milieu_se_compte_a_la_reprise(int ecrits, bool finie)
        {
            Donner(4);
            _magasin.NoterPart(Aine, Boss, "p", new PartDePaiement(0, EnSac(), true, false));
            if (ecrits > 0) Donner(ecrits);

            var etat = PaiementSucces.Reprendre(_magasin, Aine, Boss, "p", Objet, 2);
            Assert.Equal(finie, etat.Finie);
            Assert.False(etat.EnCours);
        }

        [Fact]
        public void L_experience_et_les_kamas_partent_avec_leur_marque()
        {
            _magasin.NoterGains(Aine, Boss, PaiementSucces.PartGains, 12, 9000, 330, 10);
            Assert.True(_magasin.Part(Aine, Boss, PaiementSucces.PartGains).Finie);
            Assert.Equal(9000, Lire($"SELECT Experience FROM Characters WHERE Id = {Aine};"));
            Assert.Equal(330, Lire($"SELECT Kamas FROM Characters WHERE Id = {Aine};"));

            Assert.Throws<InvalidOperationException>(() => _magasin.NoterGains(999, Boss, PaiementSucces.PartGains, 1, 1, 1, 0));
            Assert.False(_magasin.Part(999, Boss, PaiementSucces.PartGains).Finie);   // rien à moitié
        }

        [Fact]
        public void Reclame_ne_s_ecrit_que_sur_un_succes_gagne()
        {
            Assert.Throws<InvalidOperationException>(() => _magasin.Reclamer(Aine, Boss));
            _magasin.Gagner(Aine, Boss, 30);
            _magasin.Reclamer(Aine, Boss);
            Assert.Equal(1, Lire("SELECT Claimed FROM CharacterAchievements;"));
        }

        [Fact]
        public void Les_lignes_sont_choisies_selon_le_compte_et_le_niveau()
        {
            _magasin.Gagner(Aine, Boss, 30);
            _magasin.Gagner(Cadet, Boss, 30);
            var livre = new AchievementCatalogue();
            var boss = livre.Of(Boss)!;
            int ligneObjet = boss.Rewards.Single(r => r.Items.Count > 0).Id;

            Assert.Contains(ligneObjet, Achievements.ChooseRows(new AchievementLog(livre, Suivi(Aine)), boss)!);
            var duCadet = Achievements.ChooseRows(new AchievementLog(livre, Suivi(Cadet)), boss)!;
            Assert.DoesNotContain(ligneObjet, duCadet);
            Assert.Equal(boss.Rewards.Count - 1, duCadet.Length);           // l'XP et les kamas restent à lui

            var parNiveau = livre.Of(570)!;                                 // dix lignes, une par tranche de niveau
            var choisies = Achievements.ChooseRows(
                new AchievementLog(livre, Suivi(Aine, new SessionState { CharacterLevel = 75 })), parNiveau)!;
            var tranches = parNiveau.Rewards.Where(r => r.Criterion.StartsWith("PL") && choisies.Contains(r.Id)).ToList();
            Assert.Equal("PL>69&PL<90", Assert.Single(tranches).Criterion);
        }

        [Fact]
        public void Une_recompense_illisible_ne_choisit_aucune_ligne()
        {
            var succes = new Achievement { Id = 1, Rewards = new[] { new AchievementReward { Id = 9, Criterion = "XX=1" } } };
            Assert.Null(Achievements.ChooseRows(new AchievementLog(new AchievementCatalogue(), Suivi(Aine)), succes));
        }

        [Fact]
        public void Toutes_les_recompenses_du_catalogue_se_lisent()
        {
            var livre = new AchievementCatalogue();
            var log = new AchievementLog(livre, Suivi(Aine));
            Assert.Empty(livre.Every.Where(a => a.Visibility.Length == 0 && Achievements.ChooseRows(log, a) == null).Select(a => a.Id));
        }

        // ─── Compteurs ────────────────────────────────────────────────────────

        [Fact]
        public void Les_compteurs_survivent_a_la_reconnexion()
        {
            var suivi = Suivi(Aine);
            suivi.Ajouter(new Dictionary<(string, int), long> { [("Ef", 168)] = 2 });
            suivi.Ajouter(new Dictionary<(string, int), long> { [("Ef", 168)] = 1 });
            suivi.Decouvrir(449);

            var relu = Suivi(Aine);
            Assert.Equal(3, relu.Count("Ef", 168));
            Assert.Equal(1, relu.Count("ES", 449));
            Assert.Equal(0, Suivi(Cadet).Count("Ef", 168));
        }

        [Fact]
        public void Une_zone_deja_vue_ne_reecrit_rien_et_ne_reveille_rien()
        {
            var suivi = Suivi(Aine);
            suivi.Decouvrir(449);
            Assert.Equal(new[] { new AchievementSignal("ES", 449) }, suivi.PrendreCeQuiEstARevoir());

            suivi.Decouvrir(449);
            Assert.Empty(suivi.PrendreCeQuiEstARevoir());
            Assert.Equal(1, Lire("SELECT Valeur FROM SuccesCompteurs;"));
        }

        [Fact]
        public void Le_journal_de_quetes_recharge_est_celui_qu_on_lit()
        {
            var etat = new SessionState();
            var livre = new QuestCatalogue();
            etat.Quests = new QuestLog(livre, () => 1, () => 0);
            var suivi = Suivi(Aine, etat);

            var recharge = new QuestLog(livre, () => 1, () => 0);       // ce que fait « .quete zero »
            recharge.Restore(2502, 3163, "", finished: true);
            etat.Quests = recharge;

            Assert.True(suivi.Finished(2502));
            Assert.Equal(1, suivi.FinishedQuests);
        }

        [Fact]
        public void Les_defis_de_donjon_deja_notes_comptent()
        {
            var suivi = new SuiviSucces(Aine, new SessionState(), new QuestLog(new QuestCatalogue(), () => 1, () => 0), _magasin, () => 0);
            suivi.Charger(new[] { 250 });
            Assert.Equal(1, suivi.Count("EH", 250));
            Assert.Equal(0, suivi.Count("EH", 251));
        }

        [Fact]
        public void Un_combat_gagne_compte_les_monstres_et_les_defis()
        {
            var compte = ComptageCombat.Compter(new VictoireSucces(new[] { 101, 101, 147 }, new[] { 250, 8 }, true, 90, 30, 0, 0));
            Assert.Equal(2, compte[("EM", 101)]);
            Assert.Equal(1, compte[("EMd", 147)]);
            Assert.Equal(2, compte[("Ef", 101)]);                           // deux défis, pas quatre
            Assert.Equal(1, compte[("EH", 250)]);
            Assert.Equal(2, compte[("EA", 0)]);
            Assert.Equal(2, compte[("Ea", 0)]);
            Assert.DoesNotContain(compte.Keys, k => k.Genre is "Et" or "Ez");
        }

        [Fact]
        public void Sans_defi_hors_donjon_ou_contre_plus_faible_rien_de_tout_ca()
        {
            var sansDefi = ComptageCombat.Compter(new VictoireSucces(new[] { 101 }, Array.Empty<int>(), false, 90, 30, 0, 0));
            Assert.Equal(new[] { ("EM", 101) }, sansDefi.Keys);

            var plusFaible = ComptageCombat.Compter(new VictoireSucces(new[] { 101 }, new[] { 8 }, true, 30, 30, 0, 0));
            Assert.DoesNotContain(plusFaible.Keys, k => k.Genre is "EA" or "Ea");   // « supérieur », pas égal
        }

        [Fact]
        public void Un_songe_compte_a_son_intensite()
        {
            var compte = ComptageCombat.Compter(new VictoireSucces(new[] { 1, 2, 3 }, Array.Empty<int>(), false, 1, 1, 4, 1));
            Assert.Equal(3, compte[("Et", 4)]);
            Assert.Equal(1, compte[("Ez", 4)]);
        }

        [Fact]
        public void Les_vagues_comptent_comme_monstres_battus_sans_relever_le_niveau_du_groupe()
        {
            var combat = new FightInstance(1, 0);
            combat.Rojo.Add(new Fighter { Id = -1, IsMonster = true, MonsterId = 101, Level = 90 });
            combat.StartFight();
            combat.Rojo.Add(new Fighter { Id = -2, IsMonster = true, MonsterId = 102, Level = 90 });
            combat.Rojo.Add(new Fighter { Id = -3, IsMonster = true, MonsterId = 103, Level = 90, CurrentHP = 1 });
            combat.ChallengesFixed.Add((250, 0, 0));
            combat.RetosFallidos = new HashSet<int>();

            var victoire = ServiceSucces.Victoire(combat, Aine, 120) with { EnDonjon = true };
            var compteurs = ComptageCombat.Compter(victoire);

            Assert.Equal(90, victoire.NiveauDuGroupe);
            Assert.Equal(1, compteurs[(AchievementCounters.Beaten, 102)]);
            Assert.DoesNotContain(103, victoire.Monstres);
            Assert.False(compteurs.ContainsKey((AchievementCounters.HardChallenge, AchievementCounters.Any)));
            Assert.False(compteurs.ContainsKey((AchievementCounters.HardDungeonChallenge, AchievementCounters.Any)));
        }

        [Fact]
        public void Une_victoire_laisse_de_cote_les_invocations_et_les_defis_rates()
        {
            var combat = new FightInstance(1, 0);
            combat.Rojo.Add(new Fighter { Id = -1, IsMonster = true, MonsterId = 101, Level = 10 });
            combat.Rojo.Add(new Fighter { Id = -2, IsMonster = true, MonsterId = 999, Level = 50, Invocador = -1 });
            combat.ChallengesFixed.Add((8, 20, 20));
            combat.ChallengesFixed.Add((250, 0, 0));
            combat.ChallengesBroken.Add(8);
            combat.ChallengesBroken.Add(250);                               // le moteur y met aussi les réussis
            combat.RetosFallidos = new HashSet<int> { 8 };

            var victoire = ServiceSucces.Victoire(combat, Aine, 5);
            Assert.Equal(new[] { 101 }, victoire.Monstres);
            Assert.Equal(new[] { 250 }, victoire.DefisReussis);
            Assert.Equal(10, victoire.NiveauDuGroupe);
        }

        [Fact]
        public void Un_combat_aux_defis_non_juges_n_en_reussit_aucun()
        {
            var combat = new FightInstance(2, 0);
            combat.Rojo.Add(new Fighter { Id = -1, IsMonster = true, MonsterId = 101, Level = 10 });
            combat.ChallengesFixed.Add((8, 20, 20));
            Assert.Empty(ServiceSucces.Victoire(combat, Aine, 5).DefisReussis);
        }

        // ─── Ce que le jeu reçoit ─────────────────────────────────────────────

        [Fact]
        public void La_liste_met_un_niveau_sur_ce_qui_reste_a_accepter_seulement()
        {
            _magasin.Gagner(Cadet, 3, 10);
            _magasin.Gagner(Aine, 415, 1);
            _magasin.Gagner(Aine, 3, 12);

            var suivi = Suivi(Aine);
            var log = new AchievementLog(new AchievementCatalogue(), suivi);
            log.Restore(3, claimed: false);
            log.Restore(415, claimed: true);

            Assert.Equal(new[] { (3, Aine, 12), (415, Aine, 0), (3, Cadet, 0) }, Achievements.ListOf(log, suivi, 50));
        }

        [Fact]
        public void Le_mft_a_la_forme_de_la_capture()
        {
            byte[] octets = AchievementProtocol.BuildList(new[] { (3, 7L, 12), (415, 7L, 0) });
            Assert.Equal("0A06080C10071803" + "0A051007189F03", Convert.ToHexString(octets));
        }
    }
}

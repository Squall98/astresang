using System;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Alignements;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Quests
{
    public class ModuleAlignementsTests
    {
        private static readonly QuestCatalogue Catalogue = new();
        private static readonly DonneesAlignement Data = DonneesAlignement.Lire(
            Paths.Resolve(DonneesAlignement.Fichier), Catalogue.All());

        [Fact]
        public void Apres_Morrie_la_quete_du_camp_en_cours_sort_du_suivi_par_un_ied()
        {
            // D1b-191 : la quête 55 prise chez Amayiro restait dans « Quêtes suivies » après le retour à la neutralité.
            var journal = new QuestLog(Catalogue, () => 30, () => 0);
            journal.StartAllowed = quete => ServiceAlignement.PeutPrendre(Data, true, 1, quete);
            journal.Alignment = () => (1, 0);
            journal.Rank = () => 1;
            Assert.NotNull(journal.Start(55));
            var suivies = ServiceAlignement.QuetesSuivies(journal, Data.QuetesDuCamp(1));
            Assert.Equal(new[] { 55 }, suivies);
            var trame = Assert.Single(ServiceAlignement.TramesDeRetraitDuSuivi(suivies));
            var ied = ConnectionProtocol.ReadPayload(trame, Astresang.Protocol.Op.Ied);
            Assert.NotNull(ied);
            Assert.Equal(55L, (long)ProtoMessage.Parse(ied!).Fields.Single(f => f.FieldNumber == 1).VarIntValue);
        }

        [Theory]
        [InlineData(1, 55, 375, 1)]
        [InlineData(2, 375, 55, 18)]
        public void Seul_le_bon_camp_prend_la_premiere_quete(int camp, int duCamp, int adverse, int rang)
        {
            var journal = new QuestLog(Catalogue, () => 30, () => 0);
            journal.StartAllowed = quete => ServiceAlignement.PeutPrendre(Data, true, camp, quete);
            journal.Alignment = () => (camp, 0);
            journal.Rank = () => rang;
            Assert.False(journal.CanStart(adverse, out _));
            Assert.NotNull(journal.Start(duCamp));
            var neutre = new QuestLog(Catalogue, () => 200, () => 0)
            {
                StartAllowed = q => ServiceAlignement.PeutPrendre(Data, true, 0, q)
            };
            Assert.All(Catalogue.All().Where(q => Data.CampDe(q) != 0), q => Assert.False(neutre.CanStart(q.Id, out _)));
        }

        [Fact]
        public void Pa_suit_la_chaine_de_son_camp_et_Pr_suit_la_promotion_du_bon_ordre()
        {
            var avant = new EtatAlignement(1);
            Assert.Equal(0, Data.AvecProgression(avant, id => id == 375).Niveau);
            Assert.Equal(1, Data.AvecProgression(avant, id => id == 55).Niveau);
            var finies = Data.QuetesDuCamp(1).Where(id => id != 434 && id != 435).ToHashSet();
            var experimente = Data.AvecProgression(avant, finies.Contains);
            Assert.Equal(100, experimente.Niveau);
            Assert.Equal(6, experimente.Rang);
            var log = new QuestLog(Catalogue, () => 200, () => 0)
            {
                Alignment = () => (1, experimente.Niveau),
                Rank = () => experimente.Rang
            };
            Assert.True(QuestCriterion.Judge("Ps=1&Pa>99&Pr=6", log).FullyJudged);
            Assert.False(QuestCriterion.Judge("Pr=7", log).Met);
        }

        [Fact]
        public void Les_missions_auxiliaires_de_Brakmar_ne_remplacent_pas_la_quete_du_niveau_65()
        {
            var finies = Data.QuetesDuCamp(2).Where(id => id != 310).ToHashSet();
            Assert.Equal(65, Data.AvecProgression(new EtatAlignement(2), finies.Contains).Niveau);
            finies.Add(310);
            Assert.Equal(100, Data.AvecProgression(new EtatAlignement(2), finies.Contains).Niveau);
        }

        [Fact]
        public void Un_seul_apprentissage_initial_d_ordre_peut_etre_en_cours()
        {
            var journal = new QuestLog(Catalogue, () => 200, () => 0)
            {
                Alignment = () => (1, 20),
                Rank = () => 1
            };
            journal.StartAllowed = q => ServiceAlignement.PeutPrendre(Data, true, 1, q, journal.Active);
            Assert.NotNull(journal.Start(434));
            Assert.False(journal.CanStart(433, out _));
            Assert.False(journal.CanStart(435, out _));
        }

        [Fact]
        public void Delai_et_tarifs_aux_bornes_annoncees()
        {
            const long depart = 100;
            var ancien = new EtatAlignement(1, 200, true, depart, 10, 2);
            Assert.False(ancien.PeutQuitter(depart + 14L * 86400 - 1, 14));
            Assert.True(ancien.PeutQuitter(depart + 14L * 86400, 14));
            Assert.Equal(500, Data.TarifDe(0)!.Prix);
            Assert.Equal(1000, Data.TarifDe(10)!.Prix);
            Assert.Equal(256000, Data.TarifDe(100)!.Prix);
            Assert.Equal(new EtatAlignement(2, DernierChangement: 500), ancien.ChangerDeCamp(2, 500));
        }

        [Fact]
        public void Honneur_borne_et_limite_dans_le_temps_ailes_seulement_pour_un_aligne()
        {
            var neutre = EtatAlignement.Neutre;
            Assert.Same(neutre, neutre.AvecAiles(true, 5));
            var actif = new EtatAlignement(1, Honneur: 19990, Ailes: true);
            var haut = actif.GagnerHonneur(50, 20000, 1000, 60);
            Assert.Equal(20000, haut.Honneur);
            Assert.Equal(10, Data.Grade(haut.Honneur));
            Assert.Equal(2, Data.Grade(500));
            Assert.Equal(1, Data.Grade(499));
            var replie = haut.AvecAiles(false, 5);
            Assert.Equal(19000, replie.Honneur);
            Assert.Same(replie, replie.GagnerHonneur(50, 20000, 9000, 60));
            var redeploye = replie.AvecAiles(true, 5);
            Assert.Same(redeploye, redeploye.GagnerHonneur(50, 20000, 4599, 60));
            Assert.Equal(19050, redeploye.GagnerHonneur(50, 20000, 4600, 60).Honneur);
        }

        [Fact]
        public void Defi_local_equilibre_entre_deux_comptes_de_camps_opposes_avec_ailes()
        {
            var bonta = new EtatAlignement(1, Ailes: true);
            var brakmar = new EtatAlignement(2, Ailes: true);
            Assert.True(HonneurEtAiles.DuelEligible(bonta, brakmar, 10, 11, 10, 10));
            Assert.False(HonneurEtAiles.DuelEligible(bonta, brakmar, 10, 11, 11, 10));
            Assert.False(HonneurEtAiles.DuelEligible(bonta, brakmar, 10, 10, 0, 10));
            Assert.False(HonneurEtAiles.DuelEligible(bonta, bonta, 10, 11, 0, 10));
            Assert.False(HonneurEtAiles.DuelEligible(bonta, brakmar with { Ailes = false }, 10, 11, 0, 10));
        }

        // Relecture D1b-192 (M4) : un défi terminé par un abandon ne rapporte pas d'honneur.
        [Fact]
        public void Un_defi_termine_par_un_abandon_n_est_pas_un_combat_dispute()
        {
            var joue = new Astresang.World.Fights.FightInstance(9_195_001, 1);
            var abandonne = new Astresang.World.Fights.FightInstance(9_195_002, 1);
            HonneurEtAiles.NoterAbandon(abandonne);
            Assert.True(HonneurEtAiles.FinDisputee(joue));
            Assert.False(HonneurEtAiles.FinDisputee(abandonne));
        }

        [Fact]
        public void Paquet_natif_conserve_le_neutre_et_transmet_camp_niveau_grade_honneur_et_ailes()
        {
            Assert.Equal(Pb.New().Var(2, 2).Msg(3, Pb.New().Var(3, 500)).Var(5, 1).Build(),
                ProtocoleAlignement.Fiche(EtatAlignement.Neutre, Data).Build());
            var fiche = ProtocoleAlignement.Fiche(new EtatAlignement(2, 1500, true, Niveau: 20), Data).Build();
            var campos = ProtoMessage.Parse(fiche).Fields;
            Assert.Equal(20, campos.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(4, campos.Single(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal(3, campos.Single(f => f.FieldNumber == 4).VarIntValue);
            var jcj = ProtoMessage.Parse(campos.Single(f => f.FieldNumber == 3).BytesValue).Fields;
            Assert.Equal(1500, jcj.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(1, jcj.Single(f => f.FieldNumber == 2).VarIntValue);
        }

        [Fact]
        public void Acteur_sur_la_carte_envoie_le_grade_des_ailes_seulement_ailes_deployees()
        {
            // D1b-277b : l'infobulle du client montre les ailes dès que camp ≥ 3 et grade > 0.
            int Grade(EtatAlignement e, bool acteur) => (int)(ProtoMessage.Parse(ProtocoleAlignement.Fiche(e, Data, 20, acteur).Build())
                .Fields.SingleOrDefault(f => f.FieldNumber == 4)?.VarIntValue ?? 0);
            var deployees = new EtatAlignement(1, 1500, true);
            var repliees = deployees with { Ailes = false };
            Assert.Equal(3, Grade(deployees, acteur: true));
            Assert.Equal(0, Grade(repliees, acteur: true));
            Assert.Equal(3, Grade(repliees, acteur: false));   // fiche du personnage : grade toujours
            Assert.Equal(0, Grade(EtatAlignement.Neutre with { Ailes = true }, acteur: true));
        }

        [Fact]
        public void Recrutement_identique_apres_relecture_et_depense_des_armes_une_seule_fois()
        {
            using var c = Base();
            var regle = Data.DuCamp(1)!;
            var avant = MagasinAlignements.Lire(c, 1);
            var apres = avant.ChangerDeCamp(1, 100);
            Assert.Equal(EtatAlignement.Neutre, avant);
            Ecrire(c, $"INSERT INTO CharacterItems VALUES (1, 1, {regle.Objet}, 9, {Equipment.Bag}), (2, 1, {regle.Objet}, 1, 1);");
            Assert.Null(MagasinAlignements.Changer(c, 1, avant, apres, regle));
            Ecrire(c, $"INSERT INTO CharacterItems VALUES (3, 1, {regle.Objet}, 2, {Equipment.Bag});");
            Assert.Equal(2, MagasinAlignements.Changer(c, 1, avant, apres, regle)!.Count);
            Assert.Null(MagasinAlignements.Changer(c, 1, avant, apres, regle));
            Assert.Equal(apres, MagasinAlignements.Lire(c, 1));
            Assert.Equal(2L, Lire(c, "SELECT SUM(Quantity) FROM CharacterItems;"));
            Assert.Equal(1L, Lire(c, "SELECT Quantity FROM CharacterItems WHERE Uid=2;"));
        }

        [Fact]
        public void Neutralisation_atomique_preserve_les_quetes_hors_camp()
        {
            using var c = Base();
            var neutre = EtatAlignement.Neutre;
            var aligne = new EtatAlignement(1, 50, true, DernierChangement: 100);
            Assert.NotNull(MagasinAlignements.Changer(c, 1, neutre, aligne));
            Ecrire(c, "INSERT INTO CharacterQuests VALUES (1,55),(1,375),(1,18),(2,55);");
            int[] ancienCamp = Data.QuetesDuCamp(1);
            var retour = aligne.ChangerDeCamp(0, 9000);
            Assert.Null(MagasinAlignements.Changer(c, 1, aligne, retour, solde: -1, quetesAbandonnees: ancienCamp));
            Assert.Equal(1000L, Lire(c, "SELECT Kamas FROM Characters WHERE Id=1;"));
            Assert.Equal(4L, Lire(c, "SELECT COUNT(*) FROM CharacterQuests;"));
            Assert.NotNull(MagasinAlignements.Changer(c, 1, aligne, retour, solde: 500, quetesAbandonnees: ancienCamp));
            Assert.Equal(500L, Lire(c, "SELECT Kamas FROM Characters WHERE Id=1;"));
            Assert.Equal(3L, Lire(c, "SELECT COUNT(*) FROM CharacterQuests;"));
            Assert.Equal(retour, MagasinAlignements.Lire(c, 1));
        }

        // Relecture D1b-192 (E3) : le solde n'a qu'un chemin d'écriture, le tour de la session que prennent aussi les
        // sauvegardes. Le tarif de Morrie attend ce tour et lit le solde une fois qu'il l'a.
        [Fact]
        public async Task Le_tarif_de_Morrie_attend_le_tour_de_la_session_et_part_du_solde_a_jour()
        {
            string chaine = $"Data Source=morrie-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            using var c = new SqliteConnection(chaine);
            c.Open();
            MagasinAlignements.Initialiser(c);
            Ecrire(c, """
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Kamas INTEGER);
                INSERT INTO Characters VALUES (1, 1000);
                CREATE TABLE CharacterItems (Uid INTEGER, CharacterId INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER);
                CREATE TABLE CharacterQuests (CharacterId INTEGER, QuestId INTEGER);
                """);
            var aligne = new EtatAlignement(1, DernierChangement: 100);
            Assert.NotNull(MagasinAlignements.Changer(c, 1, EtatAlignement.Neutre, aligne));
            int prix = ServiceAlignement.Donnees!.TarifDe(0)!.Prix;
            Assert.Equal(500, prix);

            var session = GameSession.SinSocket();
            using var contexte = SessionContext.Push(session);
            var etat = session.State;
            etat.CharacterId = 1;
            etat.Kamas = 1000;
            etat.Quests = new QuestLog(Catalogue, () => 200, () => 0);
            etat.Alignement = aligne;
            var chaineAvant = ServiceAlignement.Chaine;
            var attenteAvant = ServiceAlignement.AttenteDuTour;
            try
            {
                ServiceAlignement.Chaine = () => chaine;

                // Une sauvegarde tient le tour et ne le rend pas à temps : rien n'est écrit, rien n'est payé.
                await session.UnoCadaVez.WaitAsync();
                ServiceAlignement.AttenteDuTour = () => TimeSpan.FromMilliseconds(100);
                Assert.Null(await ServiceAlignement.MuterAsync(session, 0, prix: prix));
                Assert.Equal(1000L, Lire(c, "SELECT Kamas FROM Characters WHERE Id=1;"));
                Assert.Equal(aligne, MagasinAlignements.Lire(c, 1));
                Assert.Equal((1000L, 1), (etat.Kamas, etat.Alignement.Camp));

                // La sauvegarde écrit un gain (1200) puis rend le tour : le tarif part de ce solde-là, pas de l'ancien.
                ServiceAlignement.AttenteDuTour = () => TimeSpan.FromSeconds(20);
                var depart = ServiceAlignement.MuterAsync(session, 0, prix: prix);
                await Task.Delay(150);
                Assert.False(depart.IsCompleted);
                etat.Kamas = 1200;
                Ecrire(c, "UPDATE Characters SET Kamas = 1200 WHERE Id = 1;");
                session.UnoCadaVez.Release();
                var fait = Assert.IsType<ServiceAlignement.Changement>(await depart);
                Assert.Equal(700L, fait.Solde);
                Assert.Equal(700L, Lire(c, "SELECT Kamas FROM Characters WHERE Id=1;"));
                Assert.Equal((700L, 0), (etat.Kamas, etat.Alignement.Camp));
                Assert.Equal(0, MagasinAlignements.Lire(c, 1).Camp);

                // Le tour est rendu après le changement : la sauvegarde suivante le reprend.
                Assert.True(await session.UnoCadaVez.WaitAsync(0));
            }
            finally
            {
                if (session.UnoCadaVez.CurrentCount == 0) session.UnoCadaVez.Release();
                ServiceAlignement.Chaine = chaineAvant;
                ServiceAlignement.AttenteDuTour = attenteAvant;
            }
        }

        // Relecture D1b-192 (E2) : le départ efface le journal du camp, pas la trace de ce qu'il a déjà payé.
        [Theory]
        [InlineData(1728)]
        [InlineData(1725)]
        public void Le_depart_garde_la_trace_des_recompenses_deja_versees(int finie)
        {
            var quete = Catalogue.Of(finie)!;
            Assert.False(quete.Repeatable);
            int camp = Data.CampDe(quete);
            Assert.InRange(camp, 1, 2);
            int[] duCamp = Data.QuetesDuCamp(camp);
            var enCours = Catalogue.Of(duCamp.First(id => id != finie && Catalogue.Of(id)!.Steps.Count > 1))!;

            var journal = new QuestLog(Catalogue, () => 200, () => 0);
            journal.Restore(finie, 0, null, finished: true);
            journal.Restore(enCours.Id, enCours.Steps[1].Id, null, finished: false);
            int[] payees = ServiceAlignement.EtapesPayees(Catalogue, journal, duCamp);
            Assert.Equal(quete.Steps.Select(e => e.Id).Append(enCours.Steps[0].Id).Order(), payees.Order());

            using var c = Base();
            var aligne = new EtatAlignement(camp, 50, true, DernierChangement: 100);
            Assert.NotNull(MagasinAlignements.Changer(c, 1, EtatAlignement.Neutre, aligne));
            Ecrire(c, $"INSERT INTO CharacterQuests VALUES (1,{finie}),(1,{enCours.Id}),(1,18);");
            var retour = aligne.ChangerDeCamp(0, 9000);

            // Un départ refusé (solde négatif) ne laisse aucune trace.
            Assert.Null(MagasinAlignements.Changer(c, 1, aligne, retour, solde: -1, quetesAbandonnees: duCamp, etapesPayees: payees));
            Assert.Equal(0L, Lire(c, "SELECT COUNT(*) FROM CharacterQuestRewards;"));

            Assert.NotNull(MagasinAlignements.Changer(c, 1, aligne, retour, solde: 500, quetesAbandonnees: duCamp, etapesPayees: payees));
            Assert.Equal(1L, Lire(c, "SELECT COUNT(*) FROM CharacterQuests WHERE CharacterId=1;"));
            Assert.All(quete.Steps, e => Assert.True(MagasinAlignements.EtapeDejaPayee(c, 1, e.Id)));
            Assert.True(MagasinAlignements.EtapeDejaPayee(c, 1, enCours.Steps[0].Id));
            Assert.False(MagasinAlignements.EtapeDejaPayee(c, 1, enCours.Steps[1].Id));
            Assert.False(MagasinAlignements.EtapeDejaPayee(c, 2, quete.Steps[0].Id));

            // Revenu dans son camp puis reparti : la trace reste et ne se double pas.
            var revenu = retour.ChangerDeCamp(camp, 20000);
            Assert.NotNull(MagasinAlignements.Changer(c, 1, retour, revenu));
            Assert.NotNull(MagasinAlignements.Changer(c, 1, revenu, revenu.ChangerDeCamp(0, 30000), solde: 0,
                quetesAbandonnees: duCamp, etapesPayees: payees));
            Assert.Equal((long)payees.Length, Lire(c, "SELECT COUNT(*) FROM CharacterQuestRewards WHERE CharacterId=1;"));
        }

        [Fact]
        public void Une_etape_de_cite_deja_payee_ne_repaie_pas_et_les_autres_quetes_paient_toujours()
        {
            string chaine = $"Data Source=alignements-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            using var c = new SqliteConnection(chaine);
            c.Open();
            MagasinAlignements.Initialiser(c);
            var deCite = Catalogue.Of(1728)!.Steps[0];
            var horsCite = Catalogue.All().First(q => Data.CampDe(q) == 0 && q.Steps.Count > 0).Steps[0];
            Ecrire(c, $"INSERT INTO CharacterQuestRewards VALUES (1,{deCite.Id}),(1,{horsCite.Id});");
            var avant = ServiceAlignement.Chaine;
            try
            {
                ServiceAlignement.Chaine = () => chaine;
                Assert.True(ServiceAlignement.RecompenseDejaVersee(1, deCite));
                Assert.False(ServiceAlignement.RecompenseDejaVersee(2, deCite));
                Assert.False(ServiceAlignement.RecompenseDejaVersee(1, horsCite));
            }
            finally { ServiceAlignement.Chaine = avant; }
        }

        [Theory]
        [InlineData(1, 55, 921)]
        [InlineData(2, 375, 812)]
        public void Recruteur_sur_sa_carte_et_phrase_de_quete_reservee_au_donneur(int camp, int quete, long phrase)
        {
            var milice = Data.DuCamp(camp)!;
            var session = GameSession.SinSocket();
            using var contexte = SessionContext.Push(session);
            var etat = session.State;
            var menu = DialoguesAlignement.Ouvrir(etat, milice.Pnj, milice.Carte)!;
            Assert.Equal(milice.Recrutement, menu.Phrase);
            Assert.DoesNotContain(milice.Donner, menu.Reponses);
            Assert.Null(DialoguesAlignement.Ouvrir(etat, milice.Pnj, milice.Carte + 1));
            etat.Alignement = new EtatAlignement(camp);
            Assert.Null(DialoguesAlignement.Ouvrir(etat, milice.Pnj, milice.Carte));
            var q = Catalogue.Of(quete)!;
            Assert.Equal(phrase, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q,
                new Npcs.Template { Id = milice.Pnj }, null));
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q,
                new Npcs.Template { Id = milice.Pnj + 1 }, null));
        }

        [Theory]
        [InlineData(55, 1480, 286)]
        [InlineData(375, 1541, 369)]
        public void Le_combat_de_recrue_ferme_l_objectif_du_catalogue(int quete, int objectif, int monstre)
        {
            var combat = Assert.Single(Vagues.ChargerQuetes(Vagues.DossierDesCombatsSimples).Where(c => c.Quete == quete));
            var obj = Assert.Single(Catalogue.Step(combat.Etape)!.Objectives.Where(o => o.Id == objectif));
            Assert.Equal(new[] { objectif }, combat.Objectifs);
            Assert.Equal(monstre, obj.MonsterId);
            Assert.Equal(obj.MapId, combat.Carte);
            Assert.Equal(monstre, Vagues.Porteur(combat.LesVagues)!.Value.Monstruo);
            Assert.Equal(Vagues.RejoindreSiQuete, combat.Rejoindre);
        }

        private static SqliteConnection Base()
        {
            var c = new SqliteConnection("Data Source=:memory:");
            c.Open();
            MagasinAlignements.Initialiser(c);
            Ecrire(c, """
                CREATE TABLE Characters (Id INTEGER PRIMARY KEY, Kamas INTEGER);
                INSERT INTO Characters VALUES (1, 1000), (2, 1000);
                CREATE TABLE CharacterItems (Uid INTEGER, CharacterId INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER);
                CREATE TABLE CharacterQuests (CharacterId INTEGER, QuestId INTEGER);
                """);
            return c;
        }

        private static void Ecrire(SqliteConnection c, string texte)
        {
            using var sql = c.CreateCommand();
            sql.CommandText = texte;
            sql.ExecuteNonQuery();
        }

        private static object? Lire(SqliteConnection c, string texte)
        {
            using var sql = c.CreateCommand();
            sql.CommandText = texte;
            return sql.ExecuteScalar();
        }
    }
}

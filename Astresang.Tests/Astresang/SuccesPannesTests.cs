using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Succes;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Achievements;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-135 : une panne des succès ne casse ni une fabrication, ni un brisage, ni une montée de
    /// niveau, ni l'entrée en jeu. Chaque test provoque une vraie erreur, passe par le vrai chemin, et
    /// vérifie deux choses : rien ne remonte à l'appelant, et la panne est au journal.
    /// </summary>
    [Collection("forgemagic")]
    public sealed class SuccesPannesTests : IDisposable
    {
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"succes-pannes-{Guid.NewGuid():N}.db");
        private readonly TcpListener _ecoute = new(IPAddress.Loopback, 0);
        private readonly TcpClient _client = new();
        private readonly TcpClient _serveur;
        private readonly GameSession _session;
        private readonly long _personnage = Random.Shared.NextInt64(9_000_000_000, 9_999_999_999);
        private readonly string _marque = $"panne-{Guid.NewGuid():N}";
        private readonly ConcurrentQueue<string> _journal = new();
        private bool _enPanne = true;

        public SuccesPannesTests()
        {
            _ecoute.Start();
            _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();
            _session = new GameSession(_serveur.GetStream());
            _session.State.CharacterId = _personnage;
            PannesSucces.Notee += _journal.Enqueue;
        }

        public void Dispose()
        {
            PannesSucces.Notee -= _journal.Enqueue;
            _serveur.Dispose();
            _client.Dispose();
            _ecoute.Stop();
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

        /// <summary>Une base saine : le catalogue plante alors sur le type du serveur, en plein jugement.</summary>
        private MagasinSucces BaseSaine()
        {
            Sql($@"CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER, ServerId INTEGER);
                   CREATE TABLE CharacterAchievements (CharacterId INTEGER, AchievementId INTEGER,
                       Claimed INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (CharacterId, AchievementId));
                   INSERT INTO Characters VALUES ({_personnage}, 1, 290);");
            var magasin = new MagasinSucces($"Data Source={_fichier};Pooling=False");
            magasin.CreerTables();
            return magasin;
        }

        private SuiviSucces Poser(MagasinSucces magasin)
        {
            var suivi = new SuiviSucces(_personnage, _session.State, new QuestLog(new QuestCatalogue(), () => 1, () => 0),
                                        magasin, () => _enPanne ? throw new InvalidOperationException(_marque) : 0);
            _session.State.Achievements = new AchievementLog(new AchievementCatalogue(), suivi);
            return suivi;
        }

        /// <summary>Une base sans aucune table des succès.</summary>
        private MagasinSucces BaseCassee() => new($"Data Source={_fichier};Pooling=False");

        private void Journalisee(string morceau) => Assert.Contains(_journal, ligne => ligne.Contains(morceau));

        [Fact]
        public async Task Une_fabrication_finit_quand_le_jugement_plante()
        {
            using var _ = SessionContext.Push(_session);
            var suivi = Poser(BaseSaine());

            await ServiceSucces.FabriqueAsync(_serveur.GetStream(), 14038, 1);

            Assert.Equal(1, suivi.Count(AchievementCounters.Crafted, 14038));
            Journalisee(_marque);
        }

        [Fact]
        public async Task Une_fabrication_finit_quand_la_base_des_succes_est_cassee()
        {
            using var _ = SessionContext.Push(_session);
            var suivi = Poser(BaseCassee());

            await ServiceSucces.FabriqueAsync(_serveur.GetStream(), 14038, 1);

            Assert.Equal(0, suivi.Count(AchievementCounters.Crafted, 14038));
            Journalisee($"compteurs du personnage {_personnage}");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Une_fabrication_partielle_compte_trois_objets_meme_si_la_connexion_est_coupee(bool deconnecte)
        {
            using var contexte = SessionContext.Push(_session);
            var magasin = BaseSaine();
            var suivi = Poser(magasin);
            _enPanne = false;
            const int resultat = 90002, ingredient = 90003, competence = 90001;
            const long pile = 41;
            RecipeManager.Declare(new RecipeDefinition { ResultId = resultat, ResultLevel = 1,
                JobId = WorkshopHandler.BaseJob, SkillId = competence }, new RecipeIngredient(ingredient, 1));
            Forgemagic.Declare(new Forgemagic.Template { Gid = resultat, Level = 1, Type = 9,
                Lines = new[] { new Forgemagic.TemplateLine(118, 1, 3, 0) } });
            Sql($@"CREATE TABLE CharacterItems (Uid INTEGER PRIMARY KEY, CharacterId INTEGER, Gid INTEGER,
                    Position INTEGER, Quantity INTEGER, Effects TEXT);
                   INSERT INTO CharacterItems VALUES ({pile}, {_personnage}, {ingredient}, {Equipment.Bag}, 5, '');
                   CREATE TRIGGER refus_fabrication BEFORE INSERT ON CharacterItems
                   WHEN NEW.Gid = {resultat} AND (SELECT COUNT(*) FROM CharacterItems WHERE Gid = {resultat}) >= 3
                   BEGIN SELECT RAISE(ABORT, 'fabrication refusée'); END;");
            Equipment.Add(pile, ingredient, 5, Equipment.Bag, "");
            var atelier = new WorkshopHandler.Bench { SkillId = competence, Count = 5 };
            atelier.Slots.Add((pile, 1));
            _session.State.Workshop = atelier;
            var flux = _serveur.GetStream();
            if (deconnecte) flux.Dispose();
            try
            {
                Assert.True(await WorkshopHandler.CraftAsync(flux,
                    ConnectionProtocol.Push(Op.Kep, Pb.New().Var(1, 1).Build()), $"Data Source={_fichier};Pooling=False"));
                Assert.Equal(3, magasin.Possede(_personnage, resultat));
                Assert.Equal(2, magasin.Possede(_personnage, ingredient));
                Assert.Equal(2, Equipment.ByUid(pile)!.Quantity);
                Assert.Equal(3, suivi.Count(AchievementCounters.Crafted, resultat));
                Assert.Equal(3, suivi.Count(AchievementCounters.Crafted, AchievementCounters.Any));
                Assert.Contains(magasin.Compteurs(_personnage), c =>
                    c.Genre == AchievementCounters.Crafted && c.Cle == resultat && c.Valeur == 3);
                if (!deconnecte)
                {
                    using var limite = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                    byte[]? resultatAtelier;
                    do
                    {
                        var trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(_client.GetStream()).WaitAsync(limite.Token);
                        resultatAtelier = ConnectionProtocol.ReadPayload(trame, Op.Kdr);
                    } while (resultatAtelier == null);
                    var premier = Equipment.All.Where(o => o.Template == resultat).MinBy(o => o.Uid)!;
                    Assert.Equal(WorkshopProtocol.BuildCrafted(resultat, premier.Effects, 3, premier.Uid), resultatAtelier);
                }
            }
            finally { RecipeManager.Retirer(new[] { competence }); }
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Le_concasseur_valide_la_source_et_toutes_ses_runes_ensemble(bool refus, bool deconnecte)
        {
            using var contexte = SessionContext.Push(_session);
            var magasin = BaseSaine();
            var suivi = Poser(magasin);
            _enPanne = false;
            const int objet = 90012, refusee = 90013, accordee = 90014, force = 118, agilite = 119;
            const long uid = 42;
            Forgemagic.Declare(force, 1);
            Forgemagic.Declare(agilite, 1);
            Breaking.Declare(new Forgemagic.Rune(refusee, force, 1), new Forgemagic.Rune(accordee, agilite, 1));
            Forgemagic.Declare(new Forgemagic.Template { Gid = refusee, Level = 1, Type = Forgemagic.RuneType });
            Forgemagic.Declare(new Forgemagic.Template { Gid = accordee, Level = 1, Type = Forgemagic.RuneType });
            Forgemagic.Declare(new Forgemagic.Template { Gid = objet, Level = 200, Type = 9 });
            Sql($@"CREATE TABLE CharacterItems (Uid INTEGER PRIMARY KEY, CharacterId INTEGER, Gid INTEGER,
                    Position INTEGER, Quantity INTEGER, Effects TEXT);
                   INSERT INTO CharacterItems VALUES ({uid}, {_personnage}, {objet}, {Equipment.Bag}, 1, '');
                   CREATE TRIGGER refus_rune BEFORE INSERT ON CharacterItems WHEN NEW.Gid = {refusee} AND {(refus ? 1 : 0)} = 1
                   BEGIN SELECT RAISE(IGNORE); END;");
            string effets = Forgemagic.Serialize(new[] { new Equipment.ItemEffect(agilite, 100, 0, 0),
                                                         new Equipment.ItemEffect(force, 100, 0, 0) });
            Equipment.Add(uid, objet, 1, Equipment.Bag, effets);
            var atelier = new WorkshopHandler.Bench { Breaker = true };
            atelier.Slots.Add((uid, 1));
            _session.State.Workshop = atelier;
            var flux = _serveur.GetStream();
            if (deconnecte) flux.Dispose();
            await WorkshopHandler.BreakAsync(flux,
                ConnectionProtocol.Push(Op.Kbj, Pb.New().Var(2, 1).Build()), $"Data Source={_fichier};Pooling=False");

            long premieres = magasin.Possede(_personnage, refusee);
            long secondes = magasin.Possede(_personnage, accordee);
            Assert.Equal(refus ? 1 : 0, magasin.Possede(_personnage, objet));
            Assert.Equal(refus ? 0 : 1, suivi.Count(AchievementCounters.Broken, objet));
            Assert.Equal(refus, Equipment.ByUid(uid) != null);
            Assert.Equal(!refus, premieres > 0);
            Assert.Equal(!refus, secondes > 0);
            Assert.Equal(premieres + secondes, suivi.Count(AchievementCounters.Runes, AchievementCounters.Any));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Une_fabrication_depasse_la_premiere_pile_sans_depasser_le_plafond(bool autrePile)
        {
            using var contexte = SessionContext.Push(_session);
            const int produit = 90022, ingredient = 90023;
            const long pleine = 51, libre = 52, source = 53;
            Sql($@"CREATE TABLE CharacterItems (Uid INTEGER PRIMARY KEY, CharacterId INTEGER, Gid INTEGER,
                    Position INTEGER, Quantity INTEGER, Effects TEXT);
                   INSERT INTO CharacterItems VALUES ({pleine}, {_personnage}, {produit}, {Equipment.Bag}, {int.MaxValue - 1}, ''),
                       ({source}, {_personnage}, {ingredient}, {Equipment.Bag}, 2, '');");
            if (autrePile)
                Sql($"INSERT INTO CharacterItems VALUES ({libre}, {_personnage}, {produit}, {Equipment.Bag}, 1, '');");
            Equipment.Add(source, ingredient, 2, Equipment.Bag, "");
            string connexion = $"Data Source={_fichier};Pooling=False";

            var fabrication = Assert.IsType<FabricationAtelier.Resultat>(FabricationAtelier.Fabriquer(connexion, _personnage,
                produit, 2, 0, true, _ => "[]", new Dictionary<int, int> { [ingredient] = 1 }, Equipment.All.ToArray()));
            var arrivee = Assert.Single(fabrication.Sorties).Arrivee;
            Assert.Equal(autrePile, arrivee.Regroupe);
            Assert.Equal(autrePile ? 3 : 2, arrivee.Total);
            if (autrePile) Assert.Equal(libre, arrivee.Uid);
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT Quantity FROM CharacterItems WHERE Uid = {pleine};";
            Assert.Equal((long)int.MaxValue - 1, q.ExecuteScalar());
            q.CommandText = $"SELECT COUNT(*) FROM CharacterItems WHERE Uid = {source};";
            Assert.Equal(0L, q.ExecuteScalar());
        }

        [Fact]
        public async Task Une_ligne_du_concasseur_refusee_en_base_ne_compte_pas_comme_brisee()
        {
            using var contexte = SessionContext.Push(_session);
            var suivi = Poser(BaseSaine());
            _enPanne = false;
            const int anneau = 19622;
            long uid = _personnage;
            Equipment.Add(uid, anneau, 1, Equipment.Bag, "");
            var atelier = new WorkshopHandler.Bench { Breaker = true };
            atelier.Slots.Add((uid, 1));
            _session.State.Workshop = atelier;

            await WorkshopHandler.BreakAsync(_serveur.GetStream(),
                ConnectionProtocol.Push(Op.Kbj, Pb.New().Var(2, 1).Build()));

            Assert.Equal(0, suivi.Count(AchievementCounters.Broken, anneau));
            Assert.NotNull(Equipment.ByUid(uid));
        }

        [Fact]
        public async Task Un_brisage_finit_quand_le_jugement_plante()
        {
            using var _ = SessionContext.Push(_session);
            var suivi = Poser(BaseSaine());

            await ServiceSucces.BriseAsync(_serveur.GetStream(), new Dictionary<int, int> { [1728] = 1 }, 12);

            Assert.Equal(12, suivi.Count(AchievementCounters.Runes, AchievementCounters.Any));
            Journalisee(_marque);
        }

        [Fact]
        public async Task Un_brisage_finit_quand_la_base_des_succes_est_cassee()
        {
            using var _ = SessionContext.Push(_session);
            Poser(BaseCassee());

            await ServiceSucces.BriseAsync(_serveur.GetStream(), new Dictionary<int, int> { [1728] = 1 }, 12);

            Journalisee($"compteurs du personnage {_personnage}");
        }

        [Fact]
        public async Task Un_brisage_aux_donnees_impossibles_finit_aussi()
        {
            using var _ = SessionContext.Push(_session);
            Poser(BaseSaine());

            await ServiceSucces.BriseAsync(_serveur.GetStream(), null!, 0);

            Journalisee("(brisage)");
        }

        [Fact]
        public async Task Une_ecriture_de_gains_refusee_ne_debloque_pas_le_succes_de_niveau()
        {
            using var contexte = SessionContext.Push(_session);
            var magasin = BaseSaine();
            var suivi = Poser(magasin);
            _enPanne = false;
            var etat = _session.State;
            etat.CharacterLevel = 9;
            etat.Experience = ExperienceTable.LevelFloor(10) - 1;
            Sql(@"ALTER TABLE Characters ADD COLUMN Level INTEGER DEFAULT 9;
                  ALTER TABLE Characters ADD COLUMN Experience INTEGER;
                  ALTER TABLE Characters ADD COLUMN Kamas INTEGER;
                  ALTER TABLE Characters ADD COLUMN RemainingPoints INTEGER;
                  ALTER TABLE Characters ADD COLUMN VieManquante INTEGER;
                  CREATE TRIGGER refus_gains BEFORE UPDATE ON Characters
                  BEGIN SELECT RAISE(ABORT, 'écriture refusée'); END;");
            Achievements.Load();
            var recompense = new List<AchievementReward> { new() { ExperienceRatio = 1 } };
            var succes = new Achievement { Id = 100_001, Level = 10 };

            var refus = await Assert.ThrowsAsync<SqliteException>(() => Achievements.PayGainsAsync(
                _serveur.GetStream(), suivi, magasin, succes, recompense, 9));

            Assert.Contains("écriture refusée", refus.Message);
            Assert.Equal(9, etat.CharacterLevel);
            Assert.False(etat.Achievements!.Has(3));
            Assert.Empty(magasin.Gagnes(_personnage));
            Assert.False(magasin.Part(_personnage, succes.Id, PaiementSucces.PartGains).Finie);

            Sql("DROP TRIGGER refus_gains;");
            await Achievements.PayGainsAsync(_serveur.GetStream(), suivi, magasin, succes, recompense, 9);
            Assert.True(etat.Achievements!.Has(3));
            Assert.Contains(magasin.Gagnes(_personnage), g => g.Succes == 3);
            Assert.True(magasin.Part(_personnage, succes.Id, PaiementSucces.PartGains).Finie);
        }

        [Fact]
        public async Task Une_montee_de_niveau_finit_quand_les_succes_plantent()
        {
            using var _ = SessionContext.Push(_session);
            Poser(BaseSaine());
            long experience = ExperienceTable.LevelFloor(10);

            Assert.Equal(experience, await Experiencia.GanarAsync(_serveur.GetStream(), experience));

            Assert.Equal(10, _session.State.CharacterLevel);
            Assert.Equal(experience, _session.State.Experience);
            Journalisee(_marque);
        }

        [Fact]
        public async Task Une_montee_de_metier_finit_quand_les_succes_plantent()
        {
            using var _ = SessionContext.Push(_session);
            Poser(BaseSaine());

            await WorkshopHandler.SendLevelUpAsync(_serveur.GetStream(), 28, 10);

            Journalisee(_marque);
            Assert.True(_client.GetStream().ReadByte() >= 0);       // le isz est parti avant
        }

        [Fact]
        public async Task Un_jugement_coupe_ne_perd_aucun_succes()
        {
            using var _ = SessionContext.Push(_session);
            var magasin = BaseSaine();
            Poser(magasin);
            _session.State.CharacterLevel = 10;

            await Achievements.ReveillerAsync(_serveur.GetStream());
            Assert.False(_session.State.Achievements!.Has(3));      // rien en mémoire qui ne soit en base
            Assert.Empty(magasin.Gagnes(_personnage));

            _enPanne = false;
            await Achievements.ReveillerAsync(_serveur.GetStream());
            Assert.True(_session.State.Achievements!.Has(3));
            Assert.Contains(3, magasin.Gagnes(_personnage).Select(g => g.Succes));
        }

        [Fact]
        public void L_entree_en_jeu_continue_quand_les_succes_sont_illisibles()
        {
            using var _ = SessionContext.Push(_session);
            Achievements.Load();
            _session.State.Quests = new QuestLog(new QuestCatalogue(), () => 1, () => 0);
            var avant = MagasinSucces.Actuel;
            try
            {
                MagasinSucces.Actuel = BaseCassee();
                Achievements.LoadFrom(_personnage);
            }
            finally
            {
                MagasinSucces.Actuel = avant;
            }

            Assert.Null(_session.State.Achievements);
            Journalisee($"entrée en jeu du personnage {_personnage}");
        }

        [Fact]
        public async Task L_entree_en_jeu_continue_quand_la_liste_ne_part_pas()
        {
            using var _ = SessionContext.Push(_session);
            Poser(BaseSaine());

            // Un flux absent : la couche réseau avale une écriture sur un flux seulement fermé.
            await Achievements.SendListAsync(null!);

            Journalisee("liste à l'entrée en jeu");
        }

        [Fact]
        public void Le_demarrage_continue_sans_base_des_succes()
        {
            Assert.False(ServiceSucces.PreparerLaBase(() => throw new InvalidOperationException(_marque)));
            Journalisee(_marque);
        }

        [Fact]
        public async Task Une_demande_de_recompense_en_panne_ne_coupe_pas_la_connexion()
        {
            using var _ = SessionContext.Push(_session);
            Poser(BaseCassee());
            _session.State.Achievements!.Restore(3, claimed: false);

            await Achievements.ClaimAsync(_serveur.GetStream(), 3);

            Assert.False(_session.State.Achievements!.WasClaimed(3));
            Journalisee("demande de récompense");
        }
    }
}

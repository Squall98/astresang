using System;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Les micro-sauvegardes du jeu en ligne (étape D1b-03) : un personnage connecté dont la mémoire est en avance
    /// sur la base est écrit au passage suivant, et un serveur tué juste après le retrouve là où il était.
    /// Sur la vraie world.db des tests, avec un personnage à part, retiré à la fin.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class MicroSauvegardesTests : IDisposable
    {
        private const long Perso = 9_000_000_303, Compte = 9_303;
        private const long CarteDepart = 154010884, CarteApres = 154010883;

        private readonly GameSession _session;

        public MicroSauvegardesTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            using (var c = Ouvrir())
            {
                DatabaseManager.MoveScrollsOutOfTheBase(c);
                DatabaseManager.ColumnasDeVida(c);
                Executer(c, "DELETE FROM Characters WHERE Id = $id;");
                Executer(c, $"INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Look, MapId, CellId, Kamas, Experience, Level) " +
                            $"VALUES ($id, {Compte}, 'Essai-Sauvegarde', 8, 0, '', {CarteDepart}, 300, 1000, 0, 1);");
            }

            _session = GameSession.SinSocket();
            _session.BindAccount(Compte, 290);
            _session.State.CharacterId = Perso;
            _session.State.CharacterName = "Essai-Sauvegarde";
            _session.State.MapId = CarteDepart;
            _session.State.CellId = 300;
            _session.State.Kamas = 1000;
            _session.State.CharacterLevel = 1;
            _session.State.RegenerationStartedUtc = DateTime.UtcNow;
            Assert.True(SessionRegistry.Register(_session));
            _session.EnterWorld();
        }

        public void Dispose()
        {
            SessionRegistry.Unregister(_session);
            using (var c = Ouvrir()) Executer(c, "DELETE FROM Characters WHERE Id = $id;");
            ReglagesServeur.Remplacer(null);
        }

        private static SqliteConnection Ouvrir()
        {
            // Une connexion neuve, sans pool : ce que lirait un serveur relancé.
            var b = new SqliteConnectionStringBuilder(DatabaseManager.WorldConnectionString) { Pooling = false };
            var c = new SqliteConnection(b.ToString());
            c.Open();
            return c;
        }

        private static void Executer(SqliteConnection c, string sql)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$id", Perso);
            cmd.ExecuteNonQuery();
        }

        /// <summary>La ligne telle qu'un serveur relancé la lirait.</summary>
        private static (long Carte, long Case, long Kamas, long Xp, long Vie) EnBase()
        {
            using var c = Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT MapId, CellId, Kamas, Experience, VieManquante FROM Characters WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", Perso);
            using var r = cmd.ExecuteReader();
            Assert.True(r.Read());
            return (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4));
        }

        /// <summary>Ce que le joueur fait sans que rien ne l'écrive tout de suite.</summary>
        private void JouerSansEcrire()
        {
            _session.State.MapId = CarteApres;
            _session.State.CellId = 412;
            _session.State.Kamas = 4321;
            _session.State.Experience = 777;
            _session.State.VieManquante = 50;
            _session.State.RegenerationStartedUtc = DateTime.UtcNow.AddHours(1); // la vie ne remonte pas pendant le test
        }

        [Fact]
        public void Le_reglage_et_le_module_sont_declares()
        {
            var reglage = ReglagesServeur.Actuel.Definition(MicroSauvegardes.Minutes);
            Assert.Equal("5", reglage.Defaut);
            Assert.Equal(5, ReglagesServeur.Entier(MicroSauvegardes.Minutes));
            var module = new MicroSauvegardes().Modules().Single();
            Assert.Equal("MicroSauvegardes", module.Nom);
            Assert.Contains("Database", module.Apres);
        }

        [Fact]
        public void Arret_brutal_sans_passage_la_memoire_est_perdue()
        {
            // Le trou que les micro-sauvegardes bouchent : la mémoire seule ne survit pas au serveur tué.
            JouerSansEcrire();
            Assert.Equal((CarteDepart, 300L, 1000L, 0L, 0L), EnBase());
        }

        [Fact]
        public void Arret_brutal_apres_un_passage_rien_ne_revient_en_arriere()
        {
            var debut = DateTime.UtcNow;
            MicroSauvegardes.RemettreAZero(debut);
            JouerSansEcrire();

            // Avant le délai (5 min) : aucun passage.
            Assert.False(MicroSauvegardes.Tic(debut.AddMinutes(4)));
            Assert.Equal(CarteDepart, EnBase().Carte);

            // Le délai écoulé : le passage écrit la ligne depuis la mémoire.
            Assert.True(MicroSauvegardes.Tic(debut.AddMinutes(5)));
            Assert.True(MicroSauvegardes.Dernier!.Sauves >= 1);

            // « Serveur tué » : rien d'autre ne s'exécute ; une connexion neuve relit la base.
            Assert.Equal((CarteApres, 412L, 4321L, 777L, 50L), EnBase());

            // Et le passage suivant attend de nouveau 5 minutes.
            Assert.False(MicroSauvegardes.Tic(debut.AddMinutes(9)));
        }

        [Fact]
        public void Le_delai_se_regle_et_zero_coupe()
        {
            var debut = DateTime.UtcNow;
            MicroSauvegardes.RemettreAZero(debut);
            JouerSansEcrire();

            Assert.True(ReglagesServeur.Actuel.Changer(MicroSauvegardes.Minutes, "0", "test").Ok);
            Assert.False(MicroSauvegardes.Tic(debut.AddHours(3)));
            Assert.Equal(CarteDepart, EnBase().Carte);

            Assert.True(ReglagesServeur.Actuel.Changer(MicroSauvegardes.Minutes, "1", "test").Ok);
            Assert.True(MicroSauvegardes.Tic(debut.AddMinutes(1)));
            Assert.Equal(CarteApres, EnBase().Carte);
        }

        [Fact]
        public async Task Un_combattant_est_ecrit_sur_sa_carte_d_avant_le_combat()
        {
            JouerSansEcrire();
            _session.State.RoleplayMapId = CarteDepart;
            _session.State.RoleplayCellId = 300;
            _session.State.IsInFight = true;
            try
            {
                var bilan = await MicroSauvegardes.SauvegarderLesConnectesAsync(TimeSpan.FromSeconds(1));
                Assert.True(bilan.EnCombat >= 1);
                Assert.Equal(CarteDepart, EnBase().Carte); // pas la carte de l'arène
                Assert.Equal(4321L, EnBase().Kamas);       // et le reste est écrit (D1b-123)
            }
            finally { _session.State.IsInFight = false; _session.State.RoleplayMapId = 0; }
        }

        [Fact]
        public async Task Une_session_occupee_est_reprise_au_passage_suivant()
        {
            JouerSansEcrire();
            Assert.True(await _session.UnoCadaVez.WaitAsync(0));
            try
            {
                var bilan = await MicroSauvegardes.SauvegarderLesConnectesAsync(TimeSpan.FromMilliseconds(50));
                Assert.True(bilan.Occupes >= 1);
                Assert.Equal(CarteDepart, EnBase().Carte);
            }
            finally { _session.UnoCadaVez.Release(); }

            await MicroSauvegardes.SauvegarderLesConnectesAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(CarteApres, EnBase().Carte);
        }

        [Fact]
        public async Task Sorti_du_jeu_il_n_est_plus_ecrit_par_le_passage()
        {
            JouerSansEcrire();
            _session.LeaveWorld();
            await MicroSauvegardes.SauvegarderLesConnectesAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(CarteDepart, EnBase().Carte);
        }

        [Fact]
        public void La_routine_unique_ecrit_la_ligne_et_refuse_une_session_sans_personnage()
        {
            JouerSansEcrire();
            Assert.False(DatabaseManager.SauvegarderPersonnage(GameSession.SinSocket()));
            Assert.True(DatabaseManager.SauvegarderPersonnage(_session));
            Assert.Equal((CarteApres, 412L, 4321L, 777L, 50L), EnBase());
        }

        [Fact]
        public void L_arret_propre_ecrit_tout_le_monde()
        {
            JouerSansEcrire();
            MicroSauvegardes.AlArret();
            Assert.Equal(CarteApres, EnBase().Carte);
        }
    }
}

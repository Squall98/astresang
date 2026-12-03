using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Banque;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Pods
{
    /// <summary>
    /// Étape D1b-86 : un seul calcul du poids maximal (<see cref="PodsPersonnage"/>), avec le bonus
    /// du niveau de guilde, et chaque chemin du jeu qui envoie les pods passe par lui.
    /// Même collection que les autres tests de guilde : ils pointent tous <c>GuildStore</c> vers
    /// une base d'essai par le même interrupteur.
    /// </summary>
    [Collection("guild raids")]
    public sealed class PodsPersonnageTests : IDisposable
    {
        private const long Alice = 990_086_001, Bob = 990_086_002;
        private const long CompteA = 990_086_011, CompteB = 990_086_012;
        private const long Carte = 154010883;

        private readonly string _fichier = Path.Combine(Path.GetTempPath(), "pods-" + Guid.NewGuid().ToString("N") + ".db");
        private readonly List<IDisposable> _a_fermer = new();
        private readonly List<GameSession> _sessions = new();

        public PodsPersonnageTests()
        {
            GuildStore.ConnectionStringOverride = $"Data Source={_fichier};Pooling=False";
        }

        public void Dispose()
        {
            foreach (var s in _sessions) { EtatModules.Oublier(s); SessionRegistry.Unregister(s); }
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            GuildStore.ConnectionStringOverride = null;
            SqliteConnection.ClearAllPools();
            try { File.Delete(_fichier); } catch { }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────────

        /// <summary>Une guilde de ce niveau dont ce personnage est membre.</summary>
        private GuildStore.Guild Guilde(long perso, int niveau, string nom = "Essai pods")
        {
            var g = GuildStore.Create(perso, nom, 1, 1, 1, 1);
            using var c = new SqliteConnection(GuildStore.ConnectionStringOverride);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE Guilds SET Level = $n WHERE Id = $g;";
            cmd.Parameters.AddWithValue("$n", niveau);
            cmd.Parameters.AddWithValue("$g", g.Id);
            cmd.ExecuteNonQuery();
            g.Level = niveau;
            return g;
        }

        /// <summary>Un joueur dans le monde avec une vraie connexion locale ; rend aussi le côté client.</summary>
        private (GameSession Session, NetworkStream Client) Joueur(long compte, long perso, int force)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);

            var s = new GameSession(serveur.GetStream());
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.MapId = Carte;
            s.State.StatStrength = force;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _sessions.Add(s);
            return (s, client.GetStream());
        }

        /// <summary>Le premier message de ce type reçu par le client (corps).</summary>
        private static async Task<byte[]> Premier(NetworkStream client, string op)
        {
            for (int i = 0; i < 30; i++)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(client);
                var fini = await Task.WhenAny(lecture, Task.Delay(3000));
                Assert.True(fini == lecture, "aucun " + op + " reçu");
                byte[] trame = await lecture;
                if (Encoding.ASCII.GetString(trame).Contains(ConnectionProtocol.UriPrefix + op + "\u0012"))
                    return ConnectionProtocol.ReadPayload(trame, op) ?? Array.Empty<byte>();
            }
            throw new Xunit.Sdk.XunitException("aucun " + op + " dans les 30 premières trames");
        }

        private static long Champ(byte[] corps, int numero)
            => ProtoMessage.Parse(corps).Fields.FirstOrDefault(f => f.FieldNumber == numero && f.WireType == 0)?.VarIntValue ?? 0;

        /// <summary>Le keq de l'échange qui parle de soi (f2 vide), pas celui de l'autre.</summary>
        private static async Task<byte[]> SesPropresPods(NetworkStream client)
        {
            for (int i = 0; i < 4; i++)
            {
                byte[] keq = await Premier(client, ProtocoleEchange.PodsOp);
                if (Champ(keq, 2) == 0) return keq;
            }
            throw new Xunit.Sdk.XunitException("aucun keq sur ses propres pods");
        }

        /// <summary>La capacité (f3) d'un corps de iun.</summary>
        private static long Capacite(byte[] iun) => Champ(iun, 3);

        // ─── La fonction ────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Sans_guilde_le_poids_maximal_est_1000_plus_5_par_point_de_force()
        {
            Assert.Equal(1000, PodsPersonnage.Calculer(0, 0, 1000, 5));
            Assert.Equal(1500, PodsPersonnage.Calculer(100, 0, 1000, 5));
            // Rien de négatif ne fait baisser le total.
            Assert.Equal(1000, PodsPersonnage.Calculer(-50, -300, 1000, 5));
            // Réglages : une autre base, un autre gain par point.
            Assert.Equal(2300, PodsPersonnage.Calculer(100, 0, 2000, 3));
            // Personnage sans guilde (et sans numéro) : pas de bonus.
            Assert.Equal(PodsPersonnage.Calculer(40, 0), PodsPersonnage.Max(40, Alice));
            Assert.Equal(PodsPersonnage.Calculer(40, 0), PodsPersonnage.Max(40, 0));
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(4, 0)]
        [InlineData(5, 1000)]
        [InlineData(11, 1000)]
        [InlineData(12, 2000)]
        [InlineData(19, 3000)]
        [InlineData(200, 3000)]
        public void Avec_guilde_le_bonus_du_palier_atteint_s_ajoute(int niveau, long bonus)
        {
            Guilde(Alice, niveau);
            var etat = new SessionState { CharacterId = Alice, StatStrength = 100 };
            Assert.Equal(1000 + 5 * 100 + bonus, PodsPersonnage.Max(etat));
        }

        [Fact]
        public void Les_reglages_sont_declares_avec_les_valeurs_officielles()
        {
            var tous = ReglagesServeur.DeclaresDans(typeof(PodsPersonnage).Assembly);
            Assert.Equal("1000", tous.Single(r => r.Cle == PodsPersonnage.ReglageBase).Defaut);
            Assert.Equal("5", tous.Single(r => r.Cle == PodsPersonnage.ReglageParForce).Defaut);
            Assert.Equal(1000 + 5 * 7, PodsPersonnage.Calculer(7, 0));
        }

        // ─── Tous les endroits passent par la même fonction ─────────────────────────────────────

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        [Fact]
        public void Plus_aucun_fichier_du_serveur_ne_refait_le_calcul_des_pods()
        {
            string serveur = Path.Combine(Racine(), "Astresang.Server");
            var refait = new Regex(@"1000\s*\+\s*5L?\s*\*|\*\s*5L?\s*\+\s*1000|BasePods\s*\+|TotalStrength\s*\*\s*5\b|5L?\s*\*\s*\w+(\.\w+)*\.(TotalStrength|StatStrength)\b");
            var fautifs = new List<string>();
            foreach (var f in Directory.GetFiles(serveur, "*.cs", SearchOption.AllDirectories))
            {
                if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
                if (f.EndsWith("PodsPersonnage.cs", StringComparison.Ordinal)) continue;
                foreach (var (ligne, i) in File.ReadAllLines(f).Select((l, i) => (l, i + 1)))
                {
                    if (ligne.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                    if (refait.IsMatch(ligne)) fautifs.Add($"{Path.GetFileName(f)}:{i}");
                    // Chaque iun porte une capacité venue de la fonction unique.
                    if (ligne.Contains("BuildPods(0,") && !ligne.Contains("PodsPersonnage.Max") && !ligne.Contains("capacity"))
                        fautifs.Add($"{Path.GetFileName(f)}:{i} (BuildPods)");
                }
            }
            Assert.Empty(fautifs);
        }

        [Theory]
        [InlineData(@"Network\ConnectionProtocol.cs")]
        [InlineData(@"Network\WorldEntry.cs")]
        [InlineData(@"Network\ControlApi.cs")]
        [InlineData(@"Handlers\StatsHandler.cs")]
        [InlineData(@"Handlers\CharacteristicsHandler.cs")]
        [InlineData(@"Handlers\ChestHandler.cs")]
        [InlineData(@"Handlers\GatheringHandler.cs")]
        [InlineData(@"Handlers\WorkshopHandler.cs")]
        [InlineData(@"Handlers\NpcHandler.cs")]
        [InlineData(@"Handlers\DestroyItemHandler.cs")]
        [InlineData(@"Handlers\CommandHandler.cs")]
        [InlineData(@"Handlers\EquipmentHandler.cs")]
        [InlineData(@"Handlers\LotteryHandler.cs")]
        [InlineData(@"Handlers\ItemUseHandler.cs")]
        [InlineData(@"Astresang\Banque\Banque.cs")]
        [InlineData(@"Astresang\CoffreGuilde\CoffreGuilde.cs")]
        [InlineData(@"Astresang\Echange\Echange.cs")]
        [InlineData(@"Astresang\VentePnj\VentesPnj.cs")]
        [InlineData(@"Astresang\Percepteurs\ServicePercepteurs.cs")]
        [InlineData(@"Astresang\Hdv\GestesHdv.cs")]
        [InlineData(@"Astresang\XpGuilde\ServiceXpGuilde.cs")]
        [InlineData(@"Admin\Personnages\EnJeu.cs")]
        public void Chaque_endroit_qui_donne_les_pods_appelle_la_fonction_unique(string fichier)
        {
            string code = File.ReadAllText(Path.Combine(Racine(), "Astresang.Server",
                fichier.Replace('\\', Path.DirectorySeparatorChar)));
            Assert.Contains("PodsPersonnage.", code);
        }

        // ─── Les chemins du jeu ─────────────────────────────────────────────────────────────────

        [Fact]
        public void Connexion_le_iun_capture_est_remplace_par_les_pods_du_personnage()
        {
            Guilde(Alice, 12);
            var s = GameSession.SinSocket();
            s.State.CharacterId = Alice;
            s.State.StatStrength = 20;
            byte[] capture = ConnectionProtocol.Push(Op.Iun, ConnectionProtocol.BuildPods(14109, 25043));
            byte[]? refait;
            using (SessionContext.Push(s))
                refait = WorldEntry.Rebuilt(capture, "", new DatabaseManager.DbCharacter { Id = Alice });
            Assert.NotNull(refait);
            byte[] iun = ConnectionProtocol.ReadPayload(refait!, Op.Iun)!;
            Assert.Equal(1000 + 5 * 20 + 2000, Capacite(iun));
            Assert.NotEqual(14109, Champ(iun, 1));
        }

        [Fact]
        public void Connexion_la_caracteristique_40_de_la_fiche_compte_aussi_le_bonus()
        {
            Guilde(Alice, 5);
            var s = GameSession.SinSocket();
            s.State.CharacterId = Alice;
            s.State.StatStrength = 10;
            using (SessionContext.Push(s))
                Assert.Equal(1000 + 50 + 1000, PodsPersonnage.Max());
        }

        [Fact]
        public void Ajout_et_retrait_d_objet_le_poids_porte_change_et_le_maximum_garde_le_bonus()
        {
            // Un modèle d'objet inventé, de 7 pods (sans base d'objets dans les tests).
            const int Modele = 990_086;
            var poids = (System.Collections.Concurrent.ConcurrentDictionary<int, int>)typeof(DatabaseManager)
                .GetField("_pesoPorPlantilla", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null)!;
            poids[Modele] = 7;

            Guilde(Alice, 19);
            var (s, _) = Joueur(CompteA, Alice, 0);
            byte[] avec, sans;
            using (SessionContext.Push(s))
            {
                Equipment.Add(990_086_501, Modele, 3, 63, null);
                avec = ConnectionProtocol.ReadPayload(PodsPersonnage.Iun(s), Op.Iun)!;
                Equipment.Remove(990_086_501, 3);
                sans = ConnectionProtocol.ReadPayload(PodsPersonnage.Iun(s), Op.Iun)!;
            }
            Assert.Equal(21, Champ(avec, 1));
            Assert.Equal(0, Champ(sans, 1));
            Assert.Equal(1000 + 3000, Capacite(avec));
            Assert.Equal(1000 + 3000, Capacite(sans));
        }

        [Fact]
        public async Task Banque_les_pods_envoyes_comptent_le_bonus_de_guilde()
        {
            Guilde(Alice, 5);
            var (s, client) = Joueur(CompteA, Alice, 30);
            await Banque.EnvoyerPodsAsync(s);
            Assert.Equal(1000 + 150 + 1000, Capacite(await Premier(client, Op.Iun)));
        }

        [Fact]
        public async Task Echange_chacun_voit_son_maximum_et_celui_de_l_autre_avec_les_bonus()
        {
            Guilde(Alice, 12);
            var (a, ca) = Joueur(CompteA, Alice, 10);
            var (b, cb) = Joueur(CompteB, Bob, 0);

            await Echanges.DemanderAsync(a, ConnectionProtocol.Push(Op.Kbl, Pb.New().Var(1, Bob).Var(3, Echanges.TypeEchange).Build()));
            await Echanges.AccepterAsync(b);
            Assert.NotNull(Echanges.De(a));

            // Le premier keq chez Alice : le sien (f2 vide), 1000 + 50 + 2000 ; chez Bob : le sien, sans guilde.
            Assert.Equal(1000 + 50 + 2000, Champ(await SesPropresPods(ca), 1));
            Assert.Equal(1000, Champ(await SesPropresPods(cb), 1));
        }

        [Fact]
        public async Task Changement_de_niveau_de_guilde_les_membres_en_ligne_recoivent_le_nouveau_maximum()
        {
            var g = Guilde(Alice, 12);
            var (s, client) = Joueur(CompteA, Alice, 0);
            await ServiceXpGuilde.AnnoncerNiveauAsync(g.Id);
            Assert.Equal(1000 + 2000, Capacite(await Premier(client, Op.Iun)));
        }
    }
}

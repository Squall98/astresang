using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Pods
{
    /// <summary>
    /// Étape D1b-91 (suite de D1b-86) : entrer dans une guilde, la quitter, en être exclu ou la
    /// dissoudre envoie tout de suite le nouveau poids maximal (iun puis isf) ; les pods donnés par
    /// l'équipement porté (effet 158, panoplies comprises ; 159 retire) comptent dans le maximum,
    /// renvoyé à chaque équiper / déséquiper. La fiche (caractéristique 40) garde le maximum sans
    /// l'équipement, qui y voyage à part.
    /// Même collection que les autres tests de guilde (même interrupteur de base).
    /// </summary>
    [Collection("guild raids")]
    public sealed class PodsGuildeEtEquipementTests : IDisposable
    {
        private const long Alice = 990_091_001, Bob = 990_091_002;
        private const long CompteA = 990_091_011, CompteB = 990_091_012;
        private const long Carte = 154010883;

        /// <summary>Une cape de niveau 1, sans condition, qui donne des pods (effet 158) dans les données du jeu.</summary>
        private const int CapeAPods = 1697;
        private const int EmplacementCape = 7;

        private readonly string _fichier = Path.Combine(Path.GetTempPath(), "pods91-" + Guid.NewGuid().ToString("N") + ".db");
        private readonly List<IDisposable> _a_fermer = new();
        private readonly List<GameSession> _sessions = new();

        public PodsGuildeEtEquipementTests()
        {
            GuildStore.ConnectionStringOverride = $"Data Source={_fichier};Pooling=False";
        }

        public void Dispose()
        {
            RetirerLesLignes();
            foreach (var s in _sessions) { EtatModules.Oublier(s); SessionRegistry.Unregister(s); }
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            GuildStore.ConnectionStringOverride = null;
            SqliteConnection.ClearAllPools();
            try { File.Delete(_fichier); } catch { }
        }

        // ─── Outils ─────────────────────────────────────────────────────────────────────────────

        private static void Niveau(GuildStore.Guild g, int niveau)
        {
            using var c = new SqliteConnection(GuildStore.ConnectionStringOverride);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE Guilds SET Level = $n WHERE Id = $g;";
            cmd.Parameters.AddWithValue("$n", niveau);
            cmd.Parameters.AddWithValue("$g", g.Id);
            cmd.ExecuteNonQuery();
            g.Level = niveau;
        }

        private static GuildStore.Guild Guilde(long chef, int niveau, string nom = "Essai pods 91")
        {
            var g = GuildStore.Create(chef, nom, 1, 1, 1, 1);
            Niveau(g, niveau);
            return g;
        }

        private (GameSession Session, NetworkStream Client) Joueur(long compte, long perso, int force, string nom = "")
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
            s.State.CharacterName = nom;
            s.State.MapId = Carte;
            s.State.StatStrength = force;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _sessions.Add(s);
            return (s, client.GetStream());
        }

        /// <summary>Le premier message de ce type reçu par le client (corps), en sautant les autres.</summary>
        private static async Task<byte[]> Premier(NetworkStream client, string op)
        {
            for (int i = 0; i < 40; i++)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(client);
                var fini = await Task.WhenAny(lecture, Task.Delay(3000));
                Assert.True(fini == lecture, "aucun " + op + " reçu");
                byte[] trame = await lecture;
                if (Encoding.ASCII.GetString(trame).Contains(ConnectionProtocol.UriPrefix + op + "\u0012"))
                    return ConnectionProtocol.ReadPayload(trame, op) ?? Array.Empty<byte>();
            }
            throw new Xunit.Sdk.XunitException("aucun " + op + " dans les 40 premières trames");
        }

        private static long Champ(byte[] corps, int numero)
            => ProtoMessage.Parse(corps).Fields.FirstOrDefault(f => f.FieldNumber == numero && f.WireType == 0)?.VarIntValue ?? 0;

        /// <summary>La capacité (f3) d'un corps de iun.</summary>
        private static long Capacite(byte[] iun) => Champ(iun, 3);

        /// <summary>Le maximum (f2) d'un corps de isf.</summary>
        private static long MaxIsf(byte[] isf) => Champ(isf, 2);

        private static Equipment.Item Objet(SessionState etat, long uid, int modele, int position, params (int Effet, long Valeur)[] effets)
        {
            var objet = new Equipment.Item { Uid = uid, Template = modele, Position = position };
            foreach (var (effet, valeur) in effets) objet.Effects.Add(new Equipment.ItemEffect(effet, valeur, 0, 0));
            etat.EquipmentItems[uid] = objet;
            return objet;
        }

        private static void LigneEnBase(long uid) => Monde(
            "INSERT INTO CharacterItems (CharacterId, Uid, Gid, Quantity, Position, Effects) " +
            $"VALUES ({Alice}, {uid}, {CapeAPods}, 1, {Equipment.Bag}, '[[158,80,0,0]]');");

        private static void RetirerLesLignes() => Monde($"DELETE FROM CharacterItems WHERE CharacterId = {Alice};");

        private static void Monde(string sql)
        {
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static string Source(string fichier)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return File.ReadAllText(Path.Combine(d!.FullName, "Astresang.Server", fichier.Replace('\\', Path.DirectorySeparatorChar)));
        }

        // ─── D1b-91-02 : les pods de l'équipement ───────────────────────────────────────────────

        [Fact]
        public void Les_reglages_des_effets_de_pods_sont_declares_avec_les_effets_du_jeu()
        {
            var tous = ReglagesServeur.DeclaresDans(typeof(PodsPersonnage).Assembly);
            Assert.Equal("158", tous.Single(r => r.Cle == PodsPersonnage.ReglageEffetsAjout).Defaut);
            Assert.Equal("159", tous.Single(r => r.Cle == PodsPersonnage.ReglageEffetsRetrait).Defaut);
            Assert.Equal(new HashSet<int> { 158, 1081 }, PodsPersonnage.Lister("158, 1081"));
            Assert.Equal(new HashSet<int> { 158 }, PodsPersonnage.Lister("158;x;-3; 0"));
            Assert.Empty(PodsPersonnage.Lister(null!));
        }

        [Fact]
        public void Un_objet_porte_qui_donne_des_pods_s_ajoute_au_maximum_pas_dans_le_sac()
        {
            var etat = new SessionState { CharacterId = Alice, StatStrength = 20 };
            Objet(etat, 1, CapeAPods, EmplacementCape, (158, 80), (125, 30));   // vitalité : ne compte pas
            Objet(etat, 2, CapeAPods, Equipment.Bag, (158, 500));               // dans le sac : ne compte pas
            Assert.Equal(80, PodsPersonnage.Equipement(etat));
            Assert.Equal(1000 + 100 + 80, PodsPersonnage.Max(etat));
            Assert.Equal(1000 + 100, PodsPersonnage.MaxSansEquipement(etat));
        }

        [Fact]
        public void Un_effet_moins_pods_retire_mais_le_total_n_est_jamais_negatif()
        {
            var etat = new SessionState { CharacterId = Alice };
            Objet(etat, 1, 23078, 8, (159, 300));
            Assert.Equal(-300, PodsPersonnage.Equipement(etat));
            Assert.Equal(700, PodsPersonnage.Max(etat));
            Objet(etat, 2, 23078, 9, (159, 3000));
            Assert.Equal(0, PodsPersonnage.Max(etat));
            Assert.Equal(0, PodsPersonnage.Calculer(0, 0, 1000, 5, bonusEquipement: -5000));
        }

        [Fact]
        public void D1b133_la_fiche_compte_le_moins_pods_et_son_total_est_celui_de_la_jauge()
        {
            var etat = new SessionState { CharacterId = Alice };
            Objet(etat, 1, 23805, EmplacementCape, (159, 300));
            Objet(etat, 2, CapeAPods, 8, (158, 80));
            Assert.Equal(80, PodsPersonnage.AjoutsEquipement(etat));       // le champ 7 : les ajouts seuls
            Assert.Equal(700, PodsPersonnage.MaxSansEquipement(etat));
            Assert.Equal(PodsPersonnage.Max(etat),
                         PodsPersonnage.MaxSansEquipement(etat) + PodsPersonnage.AjoutsEquipement(etat));

            // La jauge bornée à zéro : le total de la fiche l'est aussi.
            Objet(etat, 3, 23805, 9, (159, 20000));
            Assert.Equal(0, PodsPersonnage.Max(etat));
            Assert.Equal(0, PodsPersonnage.MaxSansEquipement(etat) + PodsPersonnage.AjoutsEquipement(etat));
        }

        [Fact]
        public void Equipement_et_bonus_de_guilde_s_additionnent()
        {
            Guilde(Alice, 12);
            var etat = new SessionState { CharacterId = Alice, StatStrength = 10 };
            Objet(etat, 1, CapeAPods, EmplacementCape, (158, 100));
            Assert.Equal(1000 + 50 + 2000 + 100, PodsPersonnage.Max(etat));
        }

        [Fact]
        public void La_fiche_garde_le_maximum_sans_l_equipement_qui_voyage_dans_son_champ_7()
        {
            string code = Source(@"Network\ConnectionProtocol.cs");
            Assert.Contains("if (id == Stat.Pods) return Astresang.Server.Managers.PodsPersonnage.MaxSansEquipement();", code);
        }

        [Fact]
        public async Task Equiper_puis_desequiper_renvoie_le_maximum_avec_puis_sans_les_pods_de_l_objet()
        {
            var (s, client) = Joueur(CompteA, Alice, 0);
            const long Uid = 990_091_501;
            Objet(s.State, Uid, CapeAPods, Equipment.Bag, (158, 80));
            LigneEnBase(Uid);   // D1b-134 : seul un objet qui est en base au personnage se déplace

            bool pose;
            using (SessionContext.Push(s))
                pose = await EquipmentHandler.MoveItemAsync(s.Stream, Uid, EmplacementCape);
            Assert.True(pose, "la cape n'a pas été acceptée à l'emplacement 7");
            Assert.Equal(EmplacementCape, s.State.EquipmentItems[Uid].Position);
            Assert.Equal(1000 + 80, Capacite(await Premier(client, Op.Iun)));

            using (SessionContext.Push(s))
                Assert.True(await EquipmentHandler.MoveItemAsync(s.Stream, Uid, Equipment.Bag));
            Assert.Equal(Equipment.Bag, s.State.EquipmentItems[Uid].Position);
            Assert.Equal(1000, Capacite(await Premier(client, Op.Iun)));
        }

        [Fact]
        public void La_cape_des_essais_donne_bien_des_pods_dans_les_donnees()
        {
            // Garde-fou : si les données changent, le test d'équipement ci-dessus doit changer d'objet.
            using var c = new SqliteConnection(DatabaseManager.WorldConnectionString);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Type, Data FROM ItemTemplates WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", CapeAPods);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return;   // pas de base d'objets ici : rien à vérifier
            Assert.Equal(17, r.GetInt32(0));
            var effets = cmd.Connection!.CreateCommand();
            string data = r.GetString(1);
            var rids = System.Text.RegularExpressions.Regex.Matches(data, "\"rid\": (\\d+)").Select(m => long.Parse(m.Groups[1].Value)).ToList();
            effets.CommandText = $"SELECT COUNT(*) FROM ItemEffects WHERE EffectId = 158 AND Rid IN ({string.Join(",", rids)});";
            Assert.Equal(1L, (long)effets.ExecuteScalar()!);
        }

        // ─── D1b-91-01 : entrer ou quitter une guilde ───────────────────────────────────────────

        [Fact]
        public async Task Envoyer_les_pods_donne_iun_puis_isf_avec_le_meme_maximum()
        {
            Guilde(Alice, 5);
            var (s, client) = Joueur(CompteA, Alice, 20);
            await PodsPersonnage.EnvoyerAsync(Alice);
            Assert.Equal(1000 + 100 + 1000, Capacite(await Premier(client, Op.Iun)));
            Assert.Equal(1000 + 100 + 1000, MaxIsf(await Premier(client, Op.Isf)));
            // Hors ligne : rien, sans erreur.
            await PodsPersonnage.EnvoyerAsync(990_091_999);
        }

        [Fact]
        public async Task Quitter_sa_guilde_renvoie_tout_de_suite_le_maximum_sans_le_bonus()
        {
            var g = Guilde(Alice, 12);
            GuildStore.Join(Bob, g.Id);
            var (b, client) = Joueur(CompteB, Bob, 0);
            using (SessionContext.Push(b))
                await GuildHandler.LeaveAsync(b.Stream, Bob);
            Assert.Null(GuildStore.GuildOf(Bob));
            Assert.Equal(1000, Capacite(await Premier(client, Op.Iun)));
        }

        [Fact]
        public async Task Dissoudre_sa_guilde_en_partant_seul_renvoie_le_maximum_sans_le_bonus()
        {
            var g = Guilde(Alice, 19);
            var (a, client) = Joueur(CompteA, Alice, 0);
            using (SessionContext.Push(a))
            {
                Assert.Equal(1000 + 3000, PodsPersonnage.Max());
                await GuildHandler.LeaveAsync(a.Stream, Alice);
            }
            Assert.Null(GuildStore.GuildOf(Alice));
            Assert.Equal(1000, Capacite(await Premier(client, Op.Iun)));
        }

        [Fact]
        public async Task Entrer_par_invitation_renvoie_tout_de_suite_le_maximum_avec_le_bonus()
        {
            Guilde(Alice, 12);
            var (a, _) = Joueur(CompteA, Alice, 0, "Alicepodsquatrevingtonze");
            var (b, client) = Joueur(CompteB, Bob, 10, "Bobpodsquatrevingtonze");
            Assert.Null(await GuildHandler.InviteAsync(Alice, "Bobpodsquatrevingtonze"));
            using (SessionContext.Push(b))
                await GuildHandler.AnswerInvitationAsync(b.Stream, ConnectionProtocol.Push(Op.Jiz, Pb.New().Var(1, 1).Build()));
            Assert.NotNull(GuildStore.GuildOf(Bob));
            Assert.Equal(1000 + 50 + 2000, Capacite(await Premier(client, Op.Iun)));
        }

        [Fact]
        public async Task Un_exclu_recoit_le_meme_envoi_que_celui_qui_part()
        {
            // L'exclusion cherche la cible par son nom dans la base des personnages, absente ici :
            // on vérifie qu'elle appelle l'envoi, puis l'effet de cet envoi après la sortie.
            string code = Source(@"Handlers\GuildHandler.cs");
            int kick = code.IndexOf("public static async Task<string> KickAsync", StringComparison.Ordinal);
            int fin = code.IndexOf("private static async Task RefreshEveryoneAsync", StringComparison.Ordinal);
            Assert.True(kick > 0 && fin > kick);
            Assert.Contains("PodsPersonnage.EnvoyerAsync(kicked)", code.Substring(kick, fin - kick));

            var g = Guilde(Alice, 5);
            GuildStore.Join(Bob, g.Id);
            var (b, client) = Joueur(CompteB, Bob, 0);
            GuildStore.Leave(Bob);
            await PodsPersonnage.EnvoyerAsync(b);
            Assert.Equal(1000, Capacite(await Premier(client, Op.Iun)));
        }

        [Theory]
        [InlineData("private static async Task<string> FoundAsync", "PodsPersonnage.EnvoyerAsync(founderCharacterId)")]
        [InlineData("public static async Task LeaveAsync(NetworkStream stream, long who)", "PodsPersonnage.EnvoyerAsync(who)")]
        [InlineData("public static async Task AcceptApplicationAsync", "PodsPersonnage.EnvoyerAsync(applicant)")]
        [InlineData("public static async Task AnswerInvitationAsync", "PodsPersonnage.EnvoyerAsync(who)")]
        public void Chaque_entree_ou_sortie_de_guilde_envoie_les_pods(string methode, string appel)
        {
            string code = Source(@"Handlers\GuildHandler.cs");
            int debut = code.IndexOf(methode, StringComparison.Ordinal);
            Assert.True(debut > 0, methode);
            int suivante = code.IndexOf("\n        public static", debut + methode.Length, StringComparison.Ordinal);
            int privee = code.IndexOf("\n        private static", debut + methode.Length, StringComparison.Ordinal);
            int fin = new[] { suivante, privee, code.Length }.Where(i => i > 0).Min();
            Assert.Contains(appel, code.Substring(debut, fin - debut));
        }
    }
}

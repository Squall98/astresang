using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Staff
{
    /// <summary>Les outils de combat du staff : gagner, annuler, observer (étape D1a-15).</summary>
    public sealed class FightStaffTests
    {
        // ─── Les textes traduits (D1b-41) ───────────────────────────────────────

        [Fact]
        public void Chaque_texte_existe_dans_les_trois_langues()
        {
            var fr = FightStaff.Textes.Par["fr"];
            foreach (string langue in new[] { "es", "en" })
            {
                Assert.Equal(new SortedSet<string>(fr.Keys), new SortedSet<string>(FightStaff.Textes.Par[langue].Keys));
            }
        }

        [Fact]
        public void La_reponse_suit_la_langue_du_staff()
        {
            Assert.Equal("Combate n°3 anulado: sin ganador ni ganancias, cada uno ha vuelto a su mapa.",
                         FightStaff.TL("es", "annule", "n°3"));
            Assert.Equal("Fight n°3: nobody connected to watch.", FightStaff.TL("en-GB", "obs.personne", "n°3"));
            Assert.Equal("Observation terminée (fin du combat).",
                         FightStaff.TL("fr", "obs.terminee", FightStaff.TL("fr", "pourquoi.fin")));
            Assert.Equal("fr", FightStaff.Langue("de"));
        }

        // ─── Les commandes ──────────────────────────────────────────────────────

        [Fact]
        public void Les_trois_commandes_sont_connues_avec_leur_role()
        {
            Assert.True(FightStaff.Connait(".gagner"));
            Assert.True(FightStaff.Connait(".ANNULER"));
            Assert.True(FightStaff.Connait(".observer"));
            Assert.False(FightStaff.Connait(".garder"));

            Assert.Equal("combats.gagner", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".gagner", ""));
            Assert.Equal("combats.annuler", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".annuler", ""));
            Assert.Equal("combats.observer", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".observer", ""));
        }

        [Fact]
        public void Le_camp_se_lit_partout_dans_la_commande()
        {
            Assert.Equal(("Kekette", (int?)FightInstance.Rojos), FightStaff.Lire("Kekette rouge"));
            Assert.Equal(("12", (int?)FightInstance.Azules), FightStaff.Lire("bleus 12"));
            Assert.Equal(("", (int?)null), FightStaff.Lire(""));
            Assert.Equal(("Le Nom", (int?)null), FightStaff.Lire(" Le  Nom "));
        }

        [Fact]
        public void Le_camp_gagnant_est_celui_dit_puis_celui_du_joueur_puis_les_bleus()
        {
            var combat = CombatDeux();
            Assert.Equal(FightInstance.Rojos, FightStaff.CampGagnant(FightInstance.Rojos, combat, 7));
            Assert.Equal(FightInstance.Rojos, FightStaff.CampGagnant(null, combat, 8));   // le retadé
            Assert.Equal(FightInstance.Azules, FightStaff.CampGagnant(null, combat, 7));
            Assert.Equal(FightInstance.Azules, FightStaff.CampGagnant(null, combat, 0));  // par numéro
        }

        // ─── Le combat visé ─────────────────────────────────────────────────────

        [Fact]
        public void Sans_rien_c_est_son_propre_combat()
        {
            var combat = CombatDeux();
            var c = Trouver("", 7, combat);
            Assert.Same(combat, c.Combat);
            Assert.Equal(7, c.Joueur);

            var rien = Trouver("", 99, combat);
            Assert.Null(rien.Combat);
            Assert.Contains("pas en combat", rien.Erreur);
        }

        [Fact]
        public void Un_numero_est_d_abord_celui_du_journal_puis_l_identifiant()
        {
            var parJournal = CombatDeux();
            var parId = CombatDeux();
            var c = FightStaff.Trouver("n°12", 0, _ => null, _ => 0,
                                       n => n == 12 ? parJournal : null,
                                       n => n == 12 ? parId : null);
            Assert.Same(parJournal, c.Combat);

            var d = FightStaff.Trouver("#12", 0, _ => null, _ => 0, _ => null, n => n == 12 ? parId : null);
            Assert.Same(parId, d.Combat);

            var aucun = FightStaff.Trouver("13", 0, _ => null, _ => 0, _ => null, _ => null);
            Assert.Null(aucun.Combat);
            Assert.Contains("n°13", aucun.Erreur);
        }

        [Fact]
        public void Un_nom_vise_le_combat_de_ce_joueur()
        {
            var combat = CombatDeux();
            var c = Trouver("Rival", 7, combat);
            Assert.Same(combat, c.Combat);
            Assert.Equal(8, c.Joueur);

            Assert.Contains("n'est pas connecté", Trouver("Absent", 7, combat).Erreur);
        }

        private static FightStaff.Cible Trouver(string vise, long moi, FightInstance combat)
            => FightStaff.Trouver(vise, moi,
                                  id => combat.Buscar(id) != null ? combat : null,
                                  nom => nom == "Rival" ? 8 : 0,
                                  _ => null, _ => null);

        // ─── Gagner et annuler sans personne ────────────────────────────────────

        [Fact]
        public async Task Gagner_un_combat_sans_personne_de_connecte_est_refuse()
        {
            var combat = CombatDeux();
            combat.StartFight();
            string? refus = await FightHandler.GanarPorElStaffAsync(combat, FightInstance.Azules);
            Assert.Contains("personne", refus);
            Assert.True(combat.SigueVivo(FightInstance.Rojos));   // rien n'a bougé
        }

        // ─── Observer : ce qui part au spectateur ───────────────────────────────

        [Fact]
        public async Task Le_spectateur_recoit_le_combat_du_joueur_sauf_ce_qui_n_est_qu_a_lui()
        {
            using var joueur = new Paire();
            using var spectateur = new Paire();
            var sJoueur = new GameSession(joueur.Serveur);
            var sSpectateur = new GameSession(spectateur.Serveur);
            var m = FightStaff.Declarer(sSpectateur, sJoueur, 4242, activa: true);
            try
            {
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jzu, Array.Empty<byte>()));
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jyy, Array.Empty<byte>()));   // sa barre
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jyj, Array.Empty<byte>()));   // son tour
                FightStaff.Reflejar(spectateur.Serveur, ConnectionProtocol.Push(Op.Jwe, Array.Empty<byte>())); // pas regardé
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jwe, Array.Empty<byte>()));
                await m.Vider();

                Assert.Equal(new[] { Op.Jzu, Op.Jwe }, await spectateur.Lire(2));
            }
            finally
            {
                FightStaff.Oublier();
            }
        }

        /// <summary>
        /// D1b-233m (vu en D1a-15, D1a-74 et le 29/11) : à la fin du combat regardé, le spectateur
        /// recevait le jyg du joueur ; son jeu, qui cherche SON personnage dans la liste et ne l'y
        /// trouve pas, ouvrait « Combat terminé » à son nom, « Victoire », avec les gains de son
        /// combat d'avant. Il ne reçoit que le kuf, puis son retour : pas d'écran de résultat.
        /// </summary>
        [Fact]
        public async Task A_la_fin_le_spectateur_ne_recoit_pas_le_resultat_du_joueur()
        {
            Assert.Contains(Op.Jyg, FightStaff.NoSeReflejan);

            using var joueur = new Paire();
            using var spectateur = new Paire();
            var sSpectateur = new GameSession(spectateur.Serveur);
            sSpectateur.State.MapId = 191105024;
            var m = FightStaff.Declarer(sSpectateur, new GameSession(joueur.Serveur), 4245, activa: true);
            try
            {
                // La fin chez le joueur, dans l'ordre de FightRewards : kuf jyg jxo iua, puis kml.
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Kuf, Array.Empty<byte>()));
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jyg, Array.Empty<byte>()));
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jxo, Array.Empty<byte>()));
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Iua, Array.Empty<byte>()));
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Kml));
                await m.Vider();

                var recu = await spectateur.Lire(8);
                Assert.DoesNotContain(Op.Jyg, recu);
                Assert.Equal(new[] { Op.Kuf, Op.Kml, Op.Kmp, Op.Ktz, Op.Jru, Op.Lqu, Op.Kub, Op.Lqn }, recu);
            }
            finally
            {
                FightStaff.Oublier();
            }
        }

        /// <summary>
        /// D1a-74 : en spectateur, le cœur de vie du jeu montre le combattant DONT C'EST LE TOUR
        /// (lu dans le client : CharacterInformation.GetPlayerId rend fkf+0x178, posé par le jzc)
        /// et suit les changements de vie de ce combattant. Le début de tour et les fiches (jxw)
        /// doivent donc toujours partir au spectateur ; sinon le cœur reste figé.
        /// </summary>
        [Fact]
        public async Task Le_spectateur_recoit_les_debuts_de_tour_et_les_fiches_que_suit_son_coeur()
        {
            Assert.DoesNotContain(Op.Jzc, FightStaff.NoSeReflejan);
            Assert.DoesNotContain(Op.Jxw, FightStaff.NoSeReflejan);
            Assert.DoesNotContain(Op.Jxb, FightStaff.NoSeReflejan);

            using var joueur = new Paire();
            using var spectateur = new Paire();
            var sJoueur = new GameSession(joueur.Serveur);
            var sSpectateur = new GameSession(spectateur.Serveur);
            var m = FightStaff.Declarer(sSpectateur, sJoueur, 4243, activa: true);
            try
            {
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jzc, Array.Empty<byte>())); // tour de -1
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jxw, Array.Empty<byte>())); // sa vie baisse
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jyj, Array.Empty<byte>())); // « à toi » : non
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jzc, Array.Empty<byte>())); // tour du joueur
                await m.Vider();

                Assert.Equal(new[] { Op.Jzc, Op.Jxw, Op.Jzc }, await spectateur.Lire(3));
            }
            finally
            {
                FightStaff.Oublier();
            }
        }

        [Fact]
        public async Task Pas_encore_actif_il_ne_recoit_rien()
        {
            using var joueur = new Paire();
            using var spectateur = new Paire();
            var sSpectateur = new GameSession(spectateur.Serveur);
            var m = FightStaff.Declarer(sSpectateur, new GameSession(joueur.Serveur), 4243, activa: false);
            try
            {
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Jzu, Array.Empty<byte>()));
                await m.Vider();
                Assert.Same(m, FightStaff.MiradaDe(sSpectateur));
                Assert.Equal(0, spectateur.Client.Available);
            }
            finally
            {
                FightStaff.Oublier();
            }
        }

        [Fact]
        public async Task Quand_le_joueur_rentre_sur_sa_carte_le_spectateur_rentre_sur_la_sienne()
        {
            using var joueur = new Paire();
            using var spectateur = new Paire();
            var sSpectateur = new GameSession(spectateur.Serveur);
            sSpectateur.State.MapId = 154010883;
            sSpectateur.State.FightRejoinPending = true;
            var m = FightStaff.Declarer(sSpectateur, new GameSession(joueur.Serveur), 4244, activa: true);
            try
            {
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Kuf, Array.Empty<byte>()));
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.Push(Op.Kml));
                // Son retour à lui (vers SA carte) ne part pas au spectateur.
                FightStaff.Reflejar(joueur.Serveur, ConnectionProtocol.BuildLoadMap(1));
                await m.Vider();

                Assert.Equal(new[] { Op.Kuf, Op.Kml, Op.Kmp, Op.Ktz, Op.Jru, Op.Lqu, Op.Kub, Op.Lqn }, await spectateur.Lire(8));
                Assert.Null(FightStaff.MiradaDe(sSpectateur));
                Assert.False(sSpectateur.State.FightRejoinPending);
            }
            finally
            {
                FightStaff.Oublier();
            }
        }

        [Fact]
        public void Le_code_d_une_trame_se_lit_sans_le_prefixe()
        {
            Assert.Equal(Op.Kml, FightStaff.OpDe(ConnectionProtocol.Push(Op.Kml)));
            Assert.Null(FightStaff.OpDe(Array.Empty<byte>()));
        }

        // ─── Outils ─────────────────────────────────────────────────────────────

        /// <summary>Un combat de deux joueurs : 7 en bleu, 8 en rouge.</summary>
        private static FightInstance CombatDeux()
        {
            var combat = new FightInstance(1, 1);
            combat.AddPlayer(new Fighter { Id = 7, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100 });
            combat.AddMonster(new Fighter { Id = 8, TeamId = 1, CellId = 200, MaxHP = 100, CurrentHP = 100 });
            return combat;
        }

        /// <summary>Deux bouts d'une vraie connexion locale : le serveur écrit, le client lit.</summary>
        private sealed class Paire : IDisposable
        {
            private readonly TcpListener _ecoute;
            public TcpClient Client { get; }
            private readonly TcpClient _accepte;
            public NetworkStream Serveur { get; }

            public Paire()
            {
                _ecoute = new TcpListener(IPAddress.Loopback, 0);
                _ecoute.Start();
                Client = new TcpClient();
                var accepte = _ecoute.AcceptTcpClientAsync();
                Client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
                _accepte = accepte.GetAwaiter().GetResult();
                Serveur = _accepte.GetStream();
            }

            /// <summary>Les codes des <paramref name="combien"/> trames suivantes.</summary>
            public async Task<string[]> Lire(int combien)
            {
                var flux = Client.GetStream();
                var codes = new List<string>();
                for (int i = 0; i < combien; i++)
                {
                    int longueur = 0, decalage = 0, b;
                    do
                    {
                        b = await LireOctet(flux);
                        longueur |= (b & 0x7F) << decalage;
                        decalage += 7;
                    } while ((b & 0x80) != 0);

                    var corps = new byte[longueur];
                    int lu = 0;
                    while (lu < longueur) lu += await flux.ReadAsync(corps, lu, longueur - lu);
                    codes.Add(FightStaff.OpDe(corps) ?? "?");
                }
                return codes.ToArray();
            }

            private static async Task<int> LireOctet(NetworkStream flux)
            {
                var un = new byte[1];
                using var delai = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                int n = await flux.ReadAsync(un, 0, 1, delai.Token);
                if (n == 0) throw new InvalidOperationException("connexion fermée");
                return un[0];
            }

            public void Dispose()
            {
                Serveur.Dispose();
                _accepte.Dispose();
                Client.Dispose();
                _ecoute.Stop();
            }
        }
    }
}

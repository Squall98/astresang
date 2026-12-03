using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Boites;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Echange;
using Astresang.Server.Network;
using Xunit;
using static Astresang.Tests.Ajouts.OngletsApresAtelierTests;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-88 (suite de D1b-85) : l'échange entre joueurs envoyait 4 hlm vides (demande refusée,
    /// refusée par la garde, demande envoyée, fin de l'échange). Le client refait tous ses onglets
    /// d'inventaire à chaque hlm : ils disparaissaient jusqu'à la reconnexion. Chaque hlm porte
    /// maintenant les boîtes du joueur qui le reçoit.
    /// Même collection que la garde des transactions (DemandePin est partagé par tout le serveur).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class OngletsApresEchangeTests : IDisposable
    {
        private const long Alice = 990_088_001, Bob = 990_088_002;
        private const long CompteA = 990_088_011, CompteB = 990_088_012;
        private const long Carte = 154010883;
        private readonly List<IDisposable> _a_fermer = new();
        private readonly List<GameSession> _sessions = new();
        private readonly Func<Transaction, string?> _pinAvant = GardeTransactions.DemandePin;

        public OngletsApresEchangeTests() => Nettoyer();

        public void Dispose()
        {
            GardeTransactions.DemandePin = _pinAvant;
            foreach (var s in _sessions) { EtatModules.Oublier(s); SessionRegistry.Unregister(s); }
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            GardeTransactions.Vider();
            Nettoyer();
        }

        private static void Nettoyer()
        {
            foreach (long p in new[] { Alice, Bob })
                foreach (var b in MagasinBoites.De(p)) MagasinBoites.Retirer(p, b.Uuid);
        }

        /// <summary>Un joueur dans le monde, sur la carte, avec une vraie connexion locale ; rend aussi le côté client.</summary>
        private (GameSession Session, NetworkStream Client) Joueur(long compte, long perso)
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
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _sessions.Add(s);
            return (s, client.GetStream());
        }

        private static byte[] Demande(long cible)
            => ConnectionProtocol.Push(Op.Kbl, Pb.New().Var(1, cible).Var(3, Echanges.TypeEchange).Build());

        [Fact]
        public async Task Une_demande_refusee_l_autre_absent_renvoie_les_onglets()
        {
            string runes = CreerBoite(Alice, "Runes");
            var (a, ca) = Joueur(CompteA, Alice);

            await Echanges.DemanderAsync(a, Demande(Bob));   // Bob n'est pas connecté

            Assert.Equal(new[] { (runes, "Runes") }, Boites(await PremierHlm(ca)));
            Assert.Null(Echanges.De(a));
        }

        [Fact]
        public async Task Une_demande_refusee_par_la_garde_renvoie_les_onglets()
        {
            string runes = CreerBoite(Alice, "Runes");
            var (a, ca) = Joueur(CompteA, Alice);
            Joueur(CompteB, Bob);
            GardeTransactions.DemandePin = _ => "Code PIN demandé.";

            await Echanges.DemanderAsync(a, Demande(Bob));

            Assert.Equal(new[] { (runes, "Runes") }, Boites(await PremierHlm(ca)));
            Assert.Null(Echanges.De(a));
        }

        [Fact]
        public async Task Demander_un_echange_renvoie_les_onglets_du_demandeur()
        {
            string runes = CreerBoite(Alice, "Runes");
            string ressources = CreerBoite(Alice, "Ressources");
            var (a, ca) = Joueur(CompteA, Alice);
            var (b, _) = Joueur(CompteB, Bob);

            await Echanges.DemanderAsync(a, Demande(Bob));

            byte[] hlm = await PremierHlm(ca);
            Assert.NotEmpty(hlm);
            Assert.Equal(new[] { (runes, "Runes"), (ressources, "Ressources") }, Boites(hlm));
            Assert.Equal(ServiceBoites.ContenuPour(Alice), hlm);
            Assert.True(Echanges.AttendSaReponse(b));
        }

        [Fact]
        public async Task Fermer_un_echange_renvoie_a_chacun_ses_propres_onglets()
        {
            string runes = CreerBoite(Alice, "Runes");
            string butin = CreerBoite(Bob, "Butin");
            var (a, ca) = Joueur(CompteA, Alice);
            var (b, cb) = Joueur(CompteB, Bob);
            var e = new EchangeJoueurs(a, b) { Ouvert = true };
            EtatModules.De<EtatEchange>(a).Courant = e;
            EtatModules.De<EtatEchange>(b).Courant = e;

            await Echanges.AnnulerAsync(b);

            Assert.Equal(new[] { (runes, "Runes") }, Boites(await PremierHlm(ca)));
            Assert.Equal(new[] { (butin, "Butin") }, Boites(await PremierHlm(cb)));
            Assert.True(e.Fini);
        }

        // ─── Étape D1b-206 : le menu du joueur du vrai client envoie keu { f2: la cible } ───────────

        /// <summary>La trame telle que le client 3.6 l'envoie (journal du 24/11, 16:04:58) : keu { f2: cible }.</summary>
        private static (byte[] Payload, string Str) MenuEchange(long cible)
        {
            byte[] p = ConnectionProtocol.Push("keu", Pb.New().Var(2, cible).Build());
            return (p, System.Text.Encoding.UTF8.GetString(p));
        }

        private static async Task<Aiguillage.Issue> Envoyer(GameSession s, (byte[] Payload, string Str) trame)
        {
            using (SessionContext.Push(s))
                return await Aiguillage.TraiterAsync(s, null, trame.Payload, trame.Str);
        }

        [Fact]
        public async Task Le_menu_du_joueur_keu_propose_l_echange()
        {
            var (a, _) = Joueur(CompteA, Alice);
            var (b, _) = Joueur(CompteB, Bob);

            Assert.Equal(Aiguillage.Issue.Traite, await Envoyer(a, MenuEchange(Bob)));

            Assert.True(Echanges.AttendSaReponse(b));
            Assert.Same(Echanges.De(a), Echanges.De(b));
            Assert.Same(a, Echanges.De(b)!.Demandeur);
        }

        [Fact]
        public async Task Le_menu_du_joueur_keu_garde_les_memes_refus()
        {
            var (a, ca) = Joueur(CompteA, Alice);

            Assert.Equal(Aiguillage.Issue.Traite, await Envoyer(a, MenuEchange(Bob)));   // Bob absent
            Assert.Null(Echanges.De(a));
            Assert.NotNull(await PremierHlm(ca));

            await Envoyer(a, MenuEchange(Alice));                                         // soi-même
            Assert.Null(Echanges.De(a));

            var (b, _) = Joueur(CompteB, Bob);
            b.State.MapId = Carte + 1;                                                     // pas sur la carte
            await Envoyer(a, MenuEchange(Bob));
            Assert.Null(Echanges.De(a));
            Assert.Null(Echanges.De(b));
        }
    }
}

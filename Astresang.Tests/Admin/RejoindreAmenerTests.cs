using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// <c>.rejoindre</c> et <c>.amener</c> à deux joueurs (étape DP-36, reprise de DP-13b) : le bot ne pilote
    /// qu'un jeu, alors deux sessions simulées, chacune sur une vraie connexion locale, jouent le membre
    /// du staff et le joueur. On vérifie où chacun se trouve après la commande, ce que son client reçoit
    /// (le chargement de la carte) et ce qui est dit au staff.
    ///
    /// Dans la collection « Réglages du serveur » (jamais en parallèle) : <see cref="EnJeu.Faire"/>, que
    /// <c>.amener</c> appelle, est remplacé par d'autres tests de cette collection pendant qu'ils tournent.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class RejoindreAmenerTests : IDisposable
    {
        private const long CarteMj = 238553348;
        private const int CaseMj = 300;
        private const int CaseJoueur = 280;
        // Des numéros qui n'existent pas dans la base : la sauvegarde de la position ne touche à rien.
        private const long CompteMj = 9_036_001, PersoMj = 9_036_101;
        private const long CompteJoueur = 9_036_002, PersoJoueur = 9_036_102;

        private readonly List<IDisposable> _aFermer = new();
        private readonly List<string> _dits = new();
        private readonly long _carteJoueur = ReglagesDepart.CarteIncarnam;

        public RejoindreAmenerTests()
        {
            if (MapManager.GetMapInfo(CarteMj) == null || MapManager.GetMapInfo(_carteJoueur) == null) MapManager.Initialize();
            Assert.NotNull(MapManager.GetMapInfo(CarteMj));
            Assert.NotNull(MapManager.GetMapInfo(_carteJoueur));
        }

        public void Dispose()
        {
            for (int i = _aFermer.Count - 1; i >= 0; i--) { try { _aFermer[i].Dispose(); } catch { } }
        }

        // ─── .rejoindre ────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Rejoindre_pose_le_staff_sur_la_carte_et_la_case_du_joueur_puis_retour_le_ramene()
        {
            var (mj, clientMj) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, clientJoueur) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);
            int caseAttendue = MapManager.GetNearestWalkableCell(_carteJoueur, CaseJoueur);

            await Taper(mj, ".rejoindre", "essai-joueur-dp36");   // le nom sans majuscules suffit

            Assert.Equal(_carteJoueur, mj.State.MapId);
            Assert.Equal(caseAttendue, mj.State.CellId);
            Assert.Equal(_carteJoueur, joueur.State.MapId);        // le joueur, lui, ne bouge pas
            Assert.Contains(_dits, d => d.StartsWith("Tu rejoins Essai-Joueur-Dp36", StringComparison.Ordinal) && d.Contains($"case {caseAttendue}"));
            Assert.True(await Recoit(clientMj, ConnectionProtocol.BuildLoadMap(_carteJoueur)), "le client du staff charge la carte du joueur");
            Assert.False(await Recoit(clientJoueur, ConnectionProtocol.BuildLoadMap(_carteJoueur), attente: 200), "le client du joueur ne recharge rien");

            _dits.Clear();
            await Taper(mj, ".retour", "");
            Assert.Equal(CarteMj, mj.State.MapId);
            Assert.Equal(CaseMj, mj.State.CellId);
            Assert.Contains(_dits, d => d.StartsWith("De retour", StringComparison.Ordinal));
        }

        [Fact]
        public async Task Rejoindre_un_joueur_en_combat_est_permis_et_le_dit()
        {
            var (mj, _) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, _) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);
            joueur.State.IsInFight = true;

            await Taper(mj, ".rejoindre", "Essai-Joueur-Dp36");

            Assert.Equal(_carteJoueur, mj.State.MapId);
            Assert.Contains(_dits, d => d.Contains("(il est en combat)"));
        }

        // ─── .amener ───────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Amener_pose_le_joueur_sur_la_carte_et_la_case_du_staff_dans_sa_propre_session()
        {
            var (mj, clientMj) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, clientJoueur) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);
            int caseAttendue = MapManager.GetNearestWalkableCell(CarteMj, CaseMj);

            await Taper(mj, ".amener", "Essai-Joueur-Dp36");

            Assert.Equal(CarteMj, joueur.State.MapId);
            Assert.Equal(caseAttendue, joueur.State.CellId);
            Assert.Equal(CarteMj, mj.State.MapId);                 // le staff ne bouge pas
            Assert.Equal(CaseMj, mj.State.CellId);
            Assert.Contains(_dits, d => d.StartsWith("Essai-Joueur-Dp36 est amené à toi", StringComparison.Ordinal));
            Assert.True(await Recoit(clientJoueur, ConnectionProtocol.BuildLoadMap(CarteMj)), "le client du joueur charge la carte du staff");
            Assert.False(await Recoit(clientMj, ConnectionProtocol.BuildLoadMap(CarteMj), attente: 200), "le client du staff ne recharge rien");
            Assert.Equal(1, joueur.UnoCadaVez.CurrentCount);       // le tour du joueur est rendu
        }

        [Fact]
        public async Task Amener_un_joueur_en_combat_est_refuse_et_il_reste_ou_il_est()
        {
            var (mj, _) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, clientJoueur) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);
            joueur.State.IsInFight = true;

            await Taper(mj, ".amener", "Essai-Joueur-Dp36");

            Assert.Equal(_carteJoueur, joueur.State.MapId);
            Assert.Equal(CaseJoueur, joueur.State.CellId);
            Assert.Contains(_dits, d => d.StartsWith("Essai-Joueur-Dp36 n'a pas été amené", StringComparison.Ordinal) && d.Contains("combat"));
            Assert.False(await Recoit(clientJoueur, ConnectionProtocol.BuildLoadMap(CarteMj), attente: 200));
        }

        [Fact]
        public async Task Amener_trouve_aussi_le_nom_marque_du_staff()
        {
            var (mj, _) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, _) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);

            await Taper(mj, ".amener", "[MJ] Essai-Joueur-Dp36");

            Assert.Equal(CarteMj, joueur.State.MapId);
        }

        // ─── Les refus communs ─────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData(".rejoindre")]
        [InlineData(".amener")]
        public async Task Sans_nom_absent_hors_du_monde_ou_soi_meme_rien_ne_bouge(string commande)
        {
            var (mj, _) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, _) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);

            await Taper(mj, commande, "");
            Assert.Contains(_dits, d => d == $"Usage : {commande} <joueur>.");

            await Taper(mj, commande, "Personne-Dp36");
            Assert.Contains(_dits, d => d == "Personne-Dp36 n'est pas en jeu.");

            await Taper(mj, commande, "Essai-Mj-Dp36");
            Assert.Contains(_dits, d => d == "C'est toi.");

            joueur.LeaveWorld();
            await Taper(mj, commande, "Essai-Joueur-Dp36");
            Assert.Contains(_dits, d => d == "Essai-Joueur-Dp36 n'est pas en jeu.");

            Assert.Equal((CarteMj, CaseMj), (mj.State.MapId, mj.State.CellId));
            Assert.Equal((_carteJoueur, CaseJoueur), (joueur.State.MapId, joueur.State.CellId));
        }

        [Theory]
        [InlineData(".rejoindre")]
        [InlineData(".amener")]
        public async Task Le_staff_en_combat_ne_deplace_personne(string commande)
        {
            var (mj, _) = Session(CompteMj, PersoMj, "Essai-Mj-Dp36", CarteMj, CaseMj);
            var (joueur, _) = Session(CompteJoueur, PersoJoueur, "Essai-Joueur-Dp36", _carteJoueur, CaseJoueur);
            mj.State.IsInFight = true;

            await Taper(mj, commande, "Essai-Joueur-Dp36");

            Assert.Contains(_dits, d => d == $"{commande} : pas pendant un combat.");
            Assert.Equal(CarteMj, mj.State.MapId);
            Assert.Equal(_carteJoueur, joueur.State.MapId);
        }

        // ─── Le banc ───────────────────────────────────────────────────────────────────────────

        /// <summary>La commande comme le jeu la lance : dans la session du staff, par le registre.</summary>
        private async Task Taper(GameSession qui, string commande, string arguments)
        {
            var inscrite = RegistreCommandesJeu.Trouver(commande);
            Assert.NotNull(inscrite);
            using (SessionContext.Push(qui))
            {
                await inscrite!.Traiter(new ContexteCommande(qui.Stream!, inscrite.Fiche.Interne, arguments, qui.AccountId,
                    qui.CharacterId, "fr", t => { _dits.Add(t); return Task.CompletedTask; }));
            }
        }

        /// <summary>Une session sur une vraie connexion locale ; son client est l'autre bout.</summary>
        private (GameSession Session, NetworkStream Client) Session(long compte, long perso, string nom, long carte, int cellule)
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _aFermer.Add(client);
            _aFermer.Add(serveur);

            var s = new GameSession(serveur.GetStream());
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.State.MapId = carte;
            s.State.CellId = cellule;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _aFermer.Add(new Retrait(s));
            return (s, client.GetStream());
        }

        /// <summary>Si le client a reçu ce paquet (lu tel quel dans ce qui est arrivé).</summary>
        private static async Task<bool> Recoit(NetworkStream client, byte[] paquet, int attente = 2000)
        {
            var recu = new MemoryStream();
            var tampon = new byte[8192];
            var fin = DateTime.UtcNow.AddMilliseconds(attente);
            while (DateTime.UtcNow < fin)
            {
                if (client.DataAvailable)
                {
                    int n = await client.ReadAsync(tampon);
                    recu.Write(tampon, 0, n);
                    if (Contient(recu.ToArray(), paquet)) return true;
                }
                else await Task.Delay(20);
            }
            return Contient(recu.ToArray(), paquet);
        }

        private static bool Contient(byte[] tout, byte[] morceau)
        {
            for (int i = 0; i + morceau.Length <= tout.Length; i++)
            {
                int j = 0;
                while (j < morceau.Length && tout[i + j] == morceau[j]) j++;
                if (j == morceau.Length) return true;
            }
            return false;
        }

        private sealed class Retrait : IDisposable
        {
            private readonly GameSession _s;
            public Retrait(GameSession s) => _s = s;
            public void Dispose() => SessionRegistry.Unregister(_s);
        }
    }
}

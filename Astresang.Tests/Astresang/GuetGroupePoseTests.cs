using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Agression;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Tests.Combat;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-110 : un groupe agressif posé sur une carte (repousse, <c>.monstre</c>, <c>.repeupler</c>)
    /// relance le guet du joueur qui s'y tient sans bouger. Avant, après un <c>.vider</c> la veille s'arrêtait
    /// (plus aucun groupe capable) et seul un déplacement ou un affichage de carte la relançait : le groupe
    /// posé ensuite n'attaquait jamais (vu par le bot, D1a-82, agression-0005).
    /// </summary>
    [Collection(CombatsReseauCollection.Nom)]
    public sealed class GuetGroupePoseTests : IDisposable
    {
        // Un rappel de pose différé peut survivre à son test. Chaque cas a sa carte et son personnage.
        private static int _prochainEssai;
        private readonly int _essai = Interlocked.Increment(ref _prochainEssai);
        private long Carte => 999_000_110L + _essai;
        private long Perso => 9_110_101L + _essai;
        private const int CaseJoueur = 300;
        private const long Compte = 9_110_001;

        private readonly List<IDisposable> _aFermer = new();

        public GuetGroupePoseTests()
        {
            MobSpawnManager.EnsureMonsterData();
        }

        public void Dispose()
        {
            for (int i = _aFermer.Count - 1; i >= 0; i--) { try { _aFermer[i].Dispose(); } catch { } }
            MobSpawnManager.ViderDelStaff(Carte);
        }

        /// <summary>
        /// Un monstre des données qui attaque un personnage de niveau 1 à son premier grade, sans immunité ou
        /// avec celle du Touflage (que le personnage d'essai n'a pas).
        /// </summary>
        private static MobSpawnManager.MonsterData ToujoursAgressif()
        {
            var m = MobSpawnManager.Monstres.FirstOrDefault(m => m.Grades.Count > 0
                && Agression.FicheDe(m.Id) is { Agressif: true } f
                && Agression.NiveauPermet(f, m.Grades[0].Level, 1)
                && (string.IsNullOrWhiteSpace(f.Immunite) || f.Immunite == "PO=9910"));
            Assert.NotNull(m);
            return m!;
        }

        [Fact]
        public async Task Un_groupe_pose_apres_vider_alerte_le_joueur_reste_immobile()
        {
            Assert.True(Agression.Actif && Agression.AlerteActive && Agression.VeilleMs > 0, "réglages par défaut");
            var monstre = ToujoursAgressif();
            MobSpawnManager.ViderDelStaff(Carte);
            var (s, client) = Session();

            // Le joueur arrive sur la carte vide : pas de veille (aucun groupe ne peut l'attaquer).
            await Guetteur.SurCarteAfficheeAsync(s, Carte);
            Assert.False(Guetteur.VeilleEnCours(Perso));
            Assert.True(Guetteur.ARelancer(s, Carte));

            // Sous charge, le lecteur du client peut reprendre après l'heure de l'attaque.
            // L'horloge figée maintient le guet à l'étape de l'alerte pendant les assertions.
            const long maintenant = 1_700_000_000_000;
            var horloge = Guetteur.Horloge;
            void RelancerSurLaCarte(long carte) { if (carte == Carte) Guetteur.SurGroupePose(carte); }
            Guetteur.Horloge = () => maintenant;
            MobSpawnManager.GroupePose += RelancerSurLaCarte;
            try
            {
                var groupe = MobSpawnManager.PoserDelStaff(Carte, CaseJoueur, new[] { (monstre.Id, 0) });
                Assert.NotNull(groupe);

                var trame = await NetworkMessage.ReadFrameAsync(client).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.NotNull(trame);
                var message = LireChamp(LireChamp(ProtoMessage.Parse(trame), 1), 1);
                Assert.Equal(Op.Uri(Agression.OpAlerte), Encoding.UTF8.GetString(message.Fields.Single(f => f.FieldNumber == 1).BytesValue));
                var alerte = LireChamp(message, 2);
                Assert.Equal(groupe.MobId, alerte.Fields.Single(f => f.FieldNumber == 1).VarIntValue);
                Assert.Equal(Perso, alerte.Fields.Single(f => f.FieldNumber == 3).VarIntValue);
                Assert.Equal(maintenant, alerte.Fields.Single(f => f.FieldNumber == 5).VarIntValue);
                Assert.True(Guetteur.VeilleEnCours(Perso));
                Assert.False(Guetteur.ARelancer(s, Carte));   // la veille tourne : un autre groupe ne la remet pas à zéro
            }
            finally
            {
                MobSpawnManager.GroupePose -= RelancerSurLaCarte;
                s.LeaveWorld();
                Guetteur.Oublier(Perso);
                Guetteur.Horloge = horloge;
            }
        }

        [Fact]
        public void Seul_celui_qui_est_sur_la_carte_hors_combat_est_relance()
        {
            var (s, _) = Session();
            Assert.True(Guetteur.ARelancer(s, Carte));
            Assert.False(Guetteur.ARelancer(s, Carte + 1));
            s.State.IsInFight = true;
            Assert.False(Guetteur.ARelancer(s, Carte));
            s.State.IsInFight = false;
            Assert.False(Guetteur.ARelancer(GameSession.SinSocket(), Carte));   // sans connexion
        }

        [Fact]
        public void Les_poses_de_groupe_s_annoncent()
        {
            var monstre = ToujoursAgressif();
            var vues = new List<long>();
            void Noter(long c) { lock (vues) vues.Add(c); }
            MobSpawnManager.GroupePose += Noter;
            try
            {
                MobSpawnManager.ViderDelStaff(Carte);
                lock (vues) Assert.DoesNotContain(Carte, vues);   // vider ne pose rien
                MobSpawnManager.PoserDelStaff(Carte, CaseJoueur, new[] { (monstre.Id, 0) });
                MobSpawnManager.SpawnNamed(Carte, monstre.Id, 1);
                MobSpawnManager.SpawnComposed(Carte, new[] { (monstre.Id, 0) });
                lock (vues) Assert.Equal(3, vues.Count(c => c == Carte));
            }
            finally
            {
                MobSpawnManager.GroupePose -= Noter;
            }
        }

        // ─── Le banc ───────────────────────────────────────────────────────────────────────────

        /// <summary>Une session sur une vraie connexion locale ; son client est l'autre bout.</summary>
        private (GameSession Session, NetworkStream Client) Session()
        {
            using var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            _aFermer.Add(client);
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            _aFermer.Add(serveur);

            var s = new GameSession(serveur.GetStream());
            s.BindAccount(Compte, 1);
            s.State.CharacterId = Perso;
            s.State.CharacterName = "Essai-Guet-D1b110";
            s.State.CharacterLevel = 1;
            s.State.MapId = Carte;
            s.State.CellId = CaseJoueur;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _aFermer.Add(new Retrait(s));
            return (s, client.GetStream());
        }

        private sealed class Retrait : IDisposable
        {
            private readonly GameSession _s;
            public Retrait(GameSession s) => _s = s;
            public void Dispose()
            {
                _s.LeaveWorld();
                SessionRegistry.Unregister(_s);
            }
        }

        private static ProtoMessage LireChamp(ProtoMessage message, int champ)
            => ProtoMessage.Parse(message.Fields.Single(f => f.FieldNumber == champ).BytesValue);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.CombatsGroupe;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat.Suites
{
    /// <summary>
    /// Étape D1b-233v : à plusieurs, l'arrivée d'un joueur dans le combat (par l'épée, par le groupe) s'annonce
    /// à chacun des joueurs du combat avec la phrase « rejoint » du fichier de textes, dans sa langue.
    /// Deux sessions simulées, chacune sur une vraie connexion locale.
    /// </summary>
    [Collection("Textes des combats à plusieurs")]
    public sealed class AnnonceDeLArriveeTests : IDisposable
    {
        // Des numéros qui n'existent pas dans la base.
        private const long PersoA = 9_233_101, PersoB = 9_233_102;

        private readonly List<IDisposable> _aFermer = new();
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"textes-cg-{Guid.NewGuid():N}.json");

        public void Dispose()
        {
            TextesCombatsGroupe.CheminForce = null;
            for (int i = _aFermer.Count - 1; i >= 0; i--) { try { _aFermer[i].Dispose(); } catch { } }
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        [Fact]
        public async Task L_arrivee_d_un_joueur_s_annonce_a_chacun_avec_la_phrase_du_fichier_dans_sa_langue()
        {
            File.WriteAllText(_fichier, "{\"fr\":{\"rejoint\":\"{0} entre dans la bataille !\"},\"es\":{\"rejoint\":\"¡{0} entra en la batalla!\"}}");
            TextesCombatsGroupe.CheminForce = _fichier;
            var (a, clientA) = Session(9_233_001, PersoA, "Essai-A", "fr");
            var (b, clientB) = Session(9_233_002, PersoB, "Essai-B", "es");

            var fight = new FightInstance(9_233, 1);
            fight.AddPlayer(Joueur(PersoA, 300));
            fight.AddPlayer(Joueur(PersoB, 301));
            fight.AddOpponent(new Fighter { Id = -1, TeamId = 1, CellId = 330, MaxHP = 100, CurrentHP = 100, IsMonster = true });

            await (Task)typeof(FightHandler).GetMethod("AvisarAlCombateAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[] { fight, "rejoint", "Essai-B" })!;

            Assert.True(await Recoit(clientA, Annonce("Essai-B entre dans la bataille !")), "le premier, en français");
            Assert.True(await Recoit(clientB, Annonce("¡Essai-B entra en la batalla!")), "le nouveau, en espagnol");
        }

        [Fact]
        public void Les_deux_entrees_a_plusieurs_annoncent_la_phrase_rejoint()
        {
            // L'épée (RejoindreCombat → RejoindreLePlacementAsync) et l'entrée du groupe (EntradaDelGrupoAsync)
            // passent toutes les deux par l'annonce « rejoint » ; le texte vient du fichier livré.
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
                                                          "Astresang.Server", "Handlers", "FightHandler.cs"));
            int epee = source.IndexOf("public static async Task<bool> RejoindreLePlacementAsync", StringComparison.Ordinal);
            int groupe = source.IndexOf("private static async Task EntradaDelGrupoAsync", StringComparison.Ordinal);
            Assert.True(epee > 0 && groupe > 0);
            Assert.True(source.IndexOf("AvisarAlCombateAsync(fight, \"rejoint\"", epee, StringComparison.Ordinal) is int i1
                        && i1 > epee && i1 < source.IndexOf("internal static void PonerEnSuCampo", epee, StringComparison.Ordinal));
            Assert.True(source.IndexOf("AvisarAlCombateAsync(fight, \"rejoint\"", groupe, StringComparison.Ordinal) is int i2
                        && i2 > groupe && i2 < source.IndexOf("private static Task AvisarAlCombateAsync", groupe, StringComparison.Ordinal));
        }

        private static byte[] Annonce(string texte) => ConnectionProtocol.Push(Op.Lqn, ConnectionProtocol.BuildNotice(texte));

        private static Fighter Joueur(long id, int cell) => new()
        {
            Id = id, TeamId = 0, CellId = cell, MaxHP = 1000, CurrentHP = 1000, Level = 100, Name = "j" + id,
        };

        private (GameSession Session, NetworkStream Client) Session(long compte, long perso, string nom, string langue)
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
            s.State.Language = langue;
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

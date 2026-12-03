using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Ajouts.Canaux;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Étape DP-40 (reprise de DP-19) : les canaux fermés (équipe, guilde, alliance, groupe) passent par le même
    /// contrôle que les autres (muet, anti-flood, liens, mots), vont au journal du chat, et ne partent jamais sur
    /// Discord, même si le réglage de la copie les nomme. De bout en bout dans <c>ChatHandler</c>, avec de vraies
    /// connexions locales.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ChatCanauxFermesTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "chat-fermes-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinChat _magasin;
        private readonly CopieDiscordChat _copie;
        private readonly ServiceReglages _reglages;
        private readonly List<string> _alertes = new();
        private readonly List<IDisposable> _a_fermer = new();

        public ChatCanauxFermesTests()
        {
            Directory.CreateDirectory(_dossier);
            string conexion = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(conexion))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');";
                t.ExecuteNonQuery();
            }
            Restrictions.Actuel = new Restrictions(conexion, () => DateTime.UtcNow);
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            _magasin = new MagasinChat(Path.Combine(_dossier, "chat.db"), direct: true);
            // Une copie qui n'envoie rien nulle part : elle garde ce qu'on lui confie en file.
            _copie = new CopieDiscordChat((_, _) => Task.FromResult(false), () => false);
            ServiceChat.Brancher(_magasin, _copie);
            ServiceChat.PourLesTests(alerter: (sujet, texte, _, _) => _alertes.Add(sujet + " | " + texte));
        }

        public void Dispose()
        {
            ServiceChat.PourLesTests();
            ServiceChat.Brancher(null, null);
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            _magasin.Dispose();
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private (GameSession Session, NetworkStream Client) Joueur(long compte, long perso, string nom, long carte)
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
            s.State.MapId = carte;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _a_fermer.Add(new Retrait(s));
            return (s, client.GetStream());
        }

        private sealed class Retrait : IDisposable
        {
            private readonly GameSession _s;
            public Retrait(GameSession s) => _s = s;
            public void Dispose() => SessionRegistry.Unregister(_s);
        }

        private static byte[] Ktm(string texte, int canal)
        {
            using var corps = new MemoryStream();
            byte[] t = Encoding.UTF8.GetBytes(texte);
            corps.WriteByte(0x12); corps.WriteByte((byte)t.Length); corps.Write(t);
            corps.WriteByte(0x18); corps.WriteByte((byte)canal);
            byte[] b = corps.ToArray();
            byte[] uri = Encoding.ASCII.GetBytes("type.ankama.com/ktm");
            using var any = new MemoryStream();
            any.WriteByte(0x0a); any.WriteByte((byte)uri.Length); any.Write(uri);
            any.WriteByte(0x12); any.WriteByte((byte)b.Length); any.Write(b);
            return any.ToArray();
        }

        private static async Task<string> Recu(NetworkStream client, int ms = 400)
        {
            var tout = new MemoryStream();
            var buffer = new byte[8192];
            var fin = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < fin)
            {
                if (client.DataAvailable)
                {
                    int n = await client.ReadAsync(buffer);
                    if (n <= 0) break;
                    tout.Write(buffer, 0, n);
                }
                else await Task.Delay(20);
            }
            return Encoding.UTF8.GetString(tout.ToArray());
        }

        private static async Task Dire(GameSession qui, string texte, int canal)
        {
            using (SessionContext.Push(qui))
                await ChatHandler.HandleChannelMessageAsync(qui.Stream!, Ktm(texte, canal), qui.AccountId);
        }

        /// <summary>Un groupe de deux (l'auteur et un membre), le temps du test.</summary>
        private static (Parties.Party Groupe, Action Defaire) Groupe(GameSession auteur, GameSession membre)
        {
            var groupe = Parties.Create(auteur.CharacterId);
            Parties.Invite(groupe, membre.CharacterId, auteur.CharacterId);
            Parties.Accept(groupe, membre.CharacterId);
            return (groupe, () => Parties.Dissolve(groupe));
        }

        [Fact]
        public async Task Un_gros_mot_dit_au_groupe_arrive_masque_et_le_journal_garde_les_deux_versions()
        {
            var (auteur, auteurLit) = Joueur(940101, 8940101, "Chef", 1001);
            var (membre, membreLit) = Joueur(940102, 8940102, "Second", 2002);
            var (_, dehorsLit) = Joueur(940103, 8940103, "Dehors", 1001);
            var (_, defaire) = Groupe(auteur, membre);
            try
            {
                await Dire(auteur, "bande de connard", CanauxDuJeu.Groupe);

                string chezMembre = await Recu(membreLit);
                Assert.Contains("bande de *******", chezMembre);
                Assert.DoesNotContain("connard", chezMembre);
                Assert.DoesNotContain("connard", await Recu(auteurLit));        // son propre écho est masqué aussi
                Assert.DoesNotContain("bande de", await Recu(dehorsLit));

                var l = Assert.Single(_magasin.Chercher(new FiltreLignesChat(Compte: 940101)));
                Assert.Equal((CanauxDuJeu.Groupe, EtatMessage.Masque), (l.Canal, l.Etat));
                Assert.Equal("bande de connard", l.Texte);
                Assert.Equal("bande de *******", l.Envoye);
            }
            finally { defaire(); }
        }

        [Fact]
        public async Task Un_lien_dit_au_groupe_ne_part_pas_et_l_auteur_lit_pourquoi()
        {
            var (auteur, auteurLit) = Joueur(940111, 8940111, "Chef", 1001);
            var (membre, membreLit) = Joueur(940112, 8940112, "Second", 2002);
            var (_, defaire) = Groupe(auteur, membre);
            try
            {
                await Dire(auteur, "achete sur kamas-pas-cher.com", CanauxDuJeu.Groupe);

                Assert.Contains(ServiceChat.TexteLien("fr"), await Recu(auteurLit));
                Assert.DoesNotContain("kamas-pas-cher", await Recu(membreLit));
                var l = Assert.Single(_magasin.Chercher(new FiltreLignesChat(Compte: 940111)));
                Assert.Equal(EtatMessage.Lien, l.Etat);
                Assert.Equal("", l.Envoye);
                Assert.Contains(_alertes, a => a.StartsWith("chat.lien"));
            }
            finally { defaire(); }
        }

        [Fact]
        public async Task Le_flood_en_groupe_rend_muet_et_la_ligne_de_trop_n_arrive_pas()
        {
            var (auteur, auteurLit) = Joueur(940121, 8940121, "Bavard", 1001);
            var (membre, membreLit) = Joueur(940122, 8940122, "Second", 2002);
            var (_, defaire) = Groupe(auteur, membre);
            ServiceChat.OublierFlood(940121);
            try
            {
                for (int i = 1; i <= 5; i++) await Dire(auteur, $"ligne{i}x", CanauxDuJeu.Groupe);

                string chezMembre = await Recu(membreLit, 800);
                for (int i = 1; i <= 4; i++) Assert.Contains($"ligne{i}x", chezMembre);
                Assert.DoesNotContain("ligne5x", chezMembre);
                Assert.Contains("Trop de messages", await Recu(auteurLit, 200));

                var etats = _magasin.Chercher(new FiltreLignesChat(Compte: 940121)).OrderBy(x => x.N).Select(x => x.Etat).ToList();
                Assert.Equal(new[] { "envoye", "envoye", "envoye", "envoye", "flood" }, etats);

                // Muet maintenant : même le groupe est fermé pour lui.
                await Dire(auteur, "encore", CanauxDuJeu.Groupe);
                Assert.DoesNotContain("encore", await Recu(membreLit));
                Assert.Equal(EtatMessage.Muet, _magasin.Chercher(new FiltreLignesChat(Compte: 940121)).First().Etat);
            }
            finally { defaire(); ServiceChat.OublierFlood(940121); }
        }

        [Fact]
        public async Task Une_ligne_sans_destinataire_n_est_ni_comptee_ni_journalisee()
        {
            var (auteur, auteurLit) = Joueur(940131, 8940131, "Seul", 1001);

            await Dire(auteur, "personne en alliance", CanauxDuJeu.Alliance);
            await Dire(auteur, "personne en equipe", CanauxDuJeu.Equipe);

            string lu = await Recu(auteurLit);
            Assert.Contains(CanauxDuJeu.Texte(CanauxDuJeu.Refus.SansAlliance, "fr"), lu);
            Assert.Contains(CanauxDuJeu.Texte(CanauxDuJeu.Refus.PasEnCombat, "fr"), lu);
            Assert.Empty(_magasin.Chercher(new FiltreLignesChat(Compte: 940131)));
        }

        [Theory]
        [InlineData(CanauxDuJeu.Equipe)]
        [InlineData(CanauxDuJeu.Guilde)]
        [InlineData(CanauxDuJeu.Alliance)]
        [InlineData(CanauxDuJeu.Groupe)]
        public void Un_canal_ferme_est_journalise_filtre_et_jamais_recopie_sur_discord(int canal)
        {
            ServiceChat.OublierFlood(940141);
            // Le réglage de la copie nomme tous les canaux fermés : il est ignoré.
            _reglages.Changer(ReglagesChat.DiscordCopie, "true", "test", "");
            _reglages.Changer(ReglagesChat.DiscordCanaux, $"0=staff, {canal}=staff, 5=public", "test", "");

            var v = ServiceChat.Examiner(new MessageChat(940141, 8940141, "Chef", canal, "bande de connard"));
            Assert.True(v.Passe);
            Assert.Equal("bande de *******", v.Texte);

            var l = Assert.Single(_magasin.Chercher(new FiltreLignesChat(Compte: 940141)));
            Assert.Equal((canal, EtatMessage.Masque), (l.Canal, l.Etat));
            Assert.Equal(0, _copie.EnAttente(DestinationCopie.Staff));
            Assert.Equal(0, _copie.EnAttente(DestinationCopie.Public));

            ServiceChat.Examiner(new MessageChat(940141, 8940141, "Chef", CanauxChat.General, "bonjour"));
            Assert.Equal(1, _copie.EnAttente(DestinationCopie.Staff));   // le général, lui, part bien en file
        }

        [Fact]
        public void La_copie_Discord_est_eteinte_au_depart()
        {
            // Voie sûre de DP-40 : rien n'est recopié tant que le responsable n'a pas allumé la copie dans le panel.
            var neuf = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.False(neuf.Booleen(ReglagesChat.DiscordCopie));
        }
    }
}

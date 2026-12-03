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

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-30 : qui entend l'équipe, la guilde, l'alliance et le groupe.</summary>
    public sealed class CanauxDuJeuTests
    {
        private sealed class Faux : CanauxDuJeu.ISource
        {
            public IReadOnlyList<long>? Combat, Guilde, Groupe;
            public IReadOnlyList<long>? AlliesEnCombat(long p) => Combat;
            public IReadOnlyList<long>? MembresDeGuilde(long p) => Guilde;
            public IReadOnlyList<long>? MembresDuGroupe(long p) => Groupe;
        }

        [Fact]
        public void Les_numeros_sont_ceux_des_captures()
        {
            Assert.Equal(1, CanauxDuJeu.Equipe);
            Assert.Equal(2, CanauxDuJeu.Guilde);
            Assert.Equal(3, CanauxDuJeu.Alliance);
            Assert.Equal(4, CanauxDuJeu.Groupe);
            foreach (int c in new[] { 0, 5, 6, 9, 10, 11 }) Assert.False(CanauxDuJeu.EstFerme(c));
            foreach (int c in new[] { 1, 2, 3, 4 }) Assert.True(CanauxDuJeu.EstFerme(c));
        }

        [Fact]
        public void Le_groupe_va_aux_autres_membres_seulement()
        {
            var src = new Faux { Groupe = new long[] { 10, 11, 12, 11 } };
            var d = CanauxDuJeu.Destinataires(CanauxDuJeu.Groupe, 10, src);
            Assert.True(d.Part);
            Assert.Equal(new long[] { 11, 12 }, d.Personnages);
        }

        [Fact]
        public void La_guilde_va_aux_autres_membres_seulement()
        {
            var src = new Faux { Guilde = new long[] { 20, 21, 22 }, Groupe = new long[] { 20, 99 } };
            var d = CanauxDuJeu.Destinataires(CanauxDuJeu.Guilde, 21, src);
            Assert.Equal(new long[] { 20, 22 }, d.Personnages);
            Assert.DoesNotContain(99L, d.Personnages);
        }

        [Fact]
        public void L_equipe_va_aux_allies_du_combat()
        {
            var src = new Faux { Combat = new long[] { 30, 31 } };
            Assert.Equal(new long[] { 31 }, CanauxDuJeu.Destinataires(CanauxDuJeu.Equipe, 30, src).Personnages);
        }

        [Theory]
        [InlineData(CanauxDuJeu.Equipe, CanauxDuJeu.Refus.PasEnCombat)]
        [InlineData(CanauxDuJeu.Guilde, CanauxDuJeu.Refus.SansGuilde)]
        [InlineData(CanauxDuJeu.Groupe, CanauxDuJeu.Refus.SansGroupe)]
        [InlineData(CanauxDuJeu.Alliance, CanauxDuJeu.Refus.SansAlliance)]
        public void Sans_membres_la_ligne_ne_part_pas_et_le_joueur_lit_pourquoi(int canal, CanauxDuJeu.Refus attendu)
        {
            var d = CanauxDuJeu.Destinataires(canal, 1, new Faux());
            Assert.False(d.Part);
            Assert.Equal(attendu, d.Refus);
            Assert.Empty(d.Personnages);
            foreach (var langue in new[] { "fr", "es", "en", null })
                Assert.False(string.IsNullOrWhiteSpace(CanauxDuJeu.Texte(attendu, langue)));
            Assert.NotEqual(CanauxDuJeu.Texte(attendu, "fr"), CanauxDuJeu.Texte(attendu, "es"));
        }

        [Fact]
        public void Un_canal_ouvert_n_est_pas_a_ce_fichier()
        {
            var d = CanauxDuJeu.Destinataires(5, 1, new Faux());
            Assert.True(d.Part);
            Assert.Empty(d.Personnages);
        }

        [Fact]
        public void Un_groupe_sans_les_invites()
        {
            const long chef = -930001, membre = -930002, invite = -930003;
            var groupe = Parties.Create(chef);
            try
            {
                Assert.True(Parties.Invite(groupe, membre, chef));
                Assert.True(Parties.Accept(groupe, membre));
                Assert.True(Parties.Invite(groupe, invite, chef));

                var d = CanauxDuJeu.Destinataires(CanauxDuJeu.Groupe, chef, SourceCanauxServeur.Instance);
                Assert.Equal(new long[] { membre }, d.Personnages);
                // L'invité n'est pas encore dans le groupe : pas de canal de groupe pour lui.
                Assert.Equal(CanauxDuJeu.Refus.SansGroupe,
                             CanauxDuJeu.Destinataires(CanauxDuJeu.Groupe, invite, SourceCanauxServeur.Instance).Refus);
            }
            finally
            {
                Parties.Dissolve(groupe);
            }
        }

        [Fact]
        public void Hors_combat_pas_d_equipe()
            => Assert.Null(SourceCanauxServeur.Instance.AlliesEnCombat(-930101));
    }

    /// <summary>Étape D1b-30 : la guilde lue dans la base du monde (copie de l'atelier, persos fictifs).</summary>
    [Collection("guild raids")]
    public sealed class CanauxGuildeTests
    {
        [Fact]
        public void La_guilde_vient_de_la_base()
        {
            const long chef = -930201, membre = -930202, dehors = -930203;
            var guilde = GuildStore.Create(chef, "Essai D1b-30 " + Guid.NewGuid().ToString("N")[..6], 1, 1, 1, 1);
            try
            {
                GuildStore.Join(membre, guilde.Id);
                var d = CanauxDuJeu.Destinataires(CanauxDuJeu.Guilde, membre, SourceCanauxServeur.Instance);
                Assert.Equal(new long[] { chef }, d.Personnages);
                Assert.Equal(CanauxDuJeu.Refus.SansGuilde,
                             CanauxDuJeu.Destinataires(CanauxDuJeu.Guilde, dehors, SourceCanauxServeur.Instance).Refus);
            }
            finally
            {
                GuildStore.Leave(membre);
                GuildStore.Leave(chef);
            }
        }
    }

    /// <summary>Étape D1b-30 : le message <c>ktn</c> (réglages des canaux du client).</summary>
    public sealed class OngletsChatTests
    {
        private static byte[] Hex(string h) => Convert.FromHexString(h.Replace(" ", ""));

        [Fact]
        public void Les_listes_packed_vues_en_jeu_se_lisent()
        {
            // f1 = 5, 6, 9, 11, 15 ; f2 = 0, 1, 2, 3, 4, 8, 10 (le début vu dans un journal du serveur).
            var r = OngletsChat.Lire(Hex("0a05 05 06 09 0b 0f 1207 00 01 02 03 04 08 0a"));
            Assert.Equal(new[] { 5, 6, 9, 11, 15 }, r.Liste1);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 8, 10 }, r.Liste2);
            Assert.Empty(r.Liste3);
        }

        [Fact]
        public void Les_listes_non_packed_aussi()
        {
            var r = OngletsChat.Lire(Hex("1805 1806 0802"));
            Assert.Equal(new[] { 2 }, r.Liste1);
            Assert.Equal(new[] { 5, 6 }, r.Liste3);
        }

        [Fact]
        public void Un_corps_absent_ou_abime_ne_casse_rien()
        {
            Assert.Empty(OngletsChat.Lire(null).Liste1);
            var r = OngletsChat.Lire(Hex("0aff"));
            Assert.NotNull(r);
        }

        [Fact]
        public void D1b72_le_sens_lu_dans_le_client_f1_coupes_f2_actifs()
        {
            // Le ktn mesuré en jeu : commerce (5), recrutement (6), 9, 11, 15 coupés ; le reste actif.
            var r = OngletsChat.Lire(Hex("0a05 05 06 09 0b 0f 1207 00 01 02 03 04 08 0a"));
            Assert.Equal(new[] { 5, 6, 9, 11, 15 }, r.Coupes);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 8, 10 }, r.Actifs);
            Assert.False(r.Entend(5));
            Assert.False(r.Entend(6));
            Assert.True(r.Entend(0));
            Assert.True(r.Entend(2));
            Assert.Equal("chat.respecter_canaux_coupes", OngletsChat.ReglageRespecter);
            Assert.Contains(new OngletsChat().Declarer(), g => g.Cle == OngletsChat.ReglageRespecter);
        }

        [Fact]
        public void Le_message_est_aiguille_meme_avant_l_entree_dans_le_monde()
        {
            var route = new OngletsChat().Messages().Single();
            Assert.Equal("ktn", route.Type);
            Assert.False(route.DansLeMonde);
            Assert.False(route.AvantTicket);
        }
    }

    /// <summary>
    /// Étape D1b-30, de bout en bout dans <c>ChatHandler</c> : trois joueurs branchés par de vraies
    /// connexions locales ; une ligne de groupe arrive au membre, pas à celui qui est hors du groupe.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class CanauxChatHandlerTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "canaux-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinChat _magasin;
        private readonly List<IDisposable> _a_fermer = new();

        public CanauxChatHandlerTests()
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
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            _magasin = new MagasinChat(Path.Combine(_dossier, "chat.db"), direct: true);
            ServiceChat.Brancher(_magasin, null);
        }

        public void Dispose()
        {
            ServiceChat.Brancher(null, null);
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            _magasin.Dispose();
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        /// <summary>Une session branchée sur une vraie connexion locale ; on lit ce qu'elle reçoit par <c>Client</c>.</summary>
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

        /// <summary>Ce qui arrive sur la connexion pendant un court instant (texte brut, pour y chercher la ligne).</summary>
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

        [Fact]
        public async Task Une_ligne_de_groupe_arrive_au_membre_pas_a_celui_qui_est_dehors()
        {
            var (auteur, auteurLit) = Joueur(930401, 8930401, "Auteur", 1001);
            var (membre, membreLit) = Joueur(930402, 8930402, "Membre", 2002);   // ailleurs dans le monde
            var (dehors, dehorsLit) = Joueur(930403, 8930403, "Dehors", 1001);   // même carte, pas du groupe
            var groupe = Parties.Create(auteur.CharacterId);
            try
            {
                Parties.Invite(groupe, membre.CharacterId, auteur.CharacterId);
                Parties.Accept(groupe, membre.CharacterId);

                await Dire(auteur, "on se retrouve au zaap", CanauxDuJeu.Groupe);

                Assert.Contains("on se retrouve au zaap", await Recu(membreLit));
                Assert.DoesNotContain("on se retrouve au zaap", await Recu(dehorsLit));
                Assert.Contains("on se retrouve au zaap", await Recu(auteurLit));   // son écho
            }
            finally
            {
                Parties.Dissolve(groupe);
            }
        }

        [Fact]
        public async Task Sans_groupe_la_ligne_ne_part_pas_et_l_auteur_lit_pourquoi()
        {
            var (auteur, auteurLit) = Joueur(930411, 8930411, "Seul", 1001);
            var (_, voisinLit) = Joueur(930412, 8930412, "Voisin", 1001);

            await Dire(auteur, "personne ne m'entend", CanauxDuJeu.Groupe);

            string lu = await Recu(auteurLit);
            Assert.DoesNotContain("personne ne m'entend", lu);
            Assert.Contains(CanauxDuJeu.Texte(CanauxDuJeu.Refus.SansGroupe, "fr"), lu);
            Assert.DoesNotContain("personne ne m'entend", await Recu(voisinLit));
            // Et rien dans le journal du chat : la ligne n'est jamais partie.
            Assert.DoesNotContain(_magasin.Chercher(new FiltreLignesChat(Compte: 930411)), m => m.Texte.Contains("personne"));
        }

        [Fact]
        public async Task D1b72_le_commerce_ne_va_pas_a_qui_l_a_coupe()
        {
            var (auteur, _) = Joueur(930431, 8930431, "Marchand", 5005);
            var (coupe, coupeLit) = Joueur(930432, 8930432, "SansCommerce", 6006);
            var (_, ouvertLit) = Joueur(930433, 8930433, "AvecCommerce", 7007);
            OngletsChat.Retenir(coupe, OngletsChat.Lire(Convert.FromHexString("0a02050612020001")));

            await Dire(auteur, "vends bottes du bouftou", 5);

            Assert.Contains("vends bottes du bouftou", await Recu(ouvertLit));
            Assert.DoesNotContain("vends bottes du bouftou", await Recu(coupeLit));
        }

        [Fact]
        public async Task Le_general_reste_a_la_carte()
        {
            var (auteur, _) = Joueur(930421, 8930421, "Crieur", 3003);
            var (_, voisinLit) = Joueur(930422, 8930422, "Voisin", 3003);
            var (_, loinLit) = Joueur(930423, 8930423, "Loin", 4004);

            await Dire(auteur, "bonjour la carte", 0);

            Assert.Contains("bonjour la carte", await Recu(voisinLit));
            Assert.DoesNotContain("bonjour la carte", await Recu(loinLit));
        }
    }
}

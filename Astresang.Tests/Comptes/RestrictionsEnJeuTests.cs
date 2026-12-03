using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Comptes;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Comptes
{
    /// <summary>
    /// Étape DP-34 (reprise de DP-07) : chaque restriction de compte a un effet réel dans le chemin du jeu.
    /// Connexion jamais bloquée ; à l'entrée dans le monde, le motif ; puis les gestes refusés : chat
    /// (<c>ServiceChat</c>), échange et HDV (<c>GardeTransactions</c>), détruire un objet
    /// (<c>DestroyItemHandler</c>), supprimer un personnage (<c>CharacterDeletionHandler</c>).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class RestrictionsEnJeuTests : IDisposable
    {
        private const long Joueur = 4_034;
        private const long Autre = 4_035;
        private const long Perso = 403_400;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "dp34-" + Guid.NewGuid().ToString("N"));
        private readonly Restrictions _restrictions;
        private DateTime _maintenant = new(2026, 11, 19, 14, 0, 0, DateTimeKind.Utc);

        public RestrictionsEnJeuTests()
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
            _restrictions = new Restrictions(conexion, () => _maintenant);
            Restrictions.Actuel = _restrictions;
            RestrictionsEnJeu.Maintenant = () => _maintenant;
            RestrictionsEnJeu.AvisEntreeForce = () => true;
            GardeTransactions.Maintenant = () => _maintenant;
        }

        public void Dispose()
        {
            Restrictions.Actuel = null;
            RestrictionsEnJeu.Maintenant = () => DateTime.UtcNow;
            RestrictionsEnJeu.AvisEntreeForce = null;
            GardeTransactions.Vider();
            TextesRestrictions.CheminForce = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private void Poser(GenreRestriction genre, TimeSpan? duree, string motif = "Essai DP-34")
            => _restrictions.Poser(Joueur, genre, duree, motif, "test");

        private static Transaction Echange() => new(GenreTransaction.Echange, new Partie(Joueur, Perso), new Partie(Autre, Perso + 1),
            Array.Empty<ObjetTransfere>(), 10);

        private static Transaction VenteHdv() => new(GenreTransaction.Hdv, new Partie(Joueur, Perso), null, Array.Empty<ObjetTransfere>(), 0);

        // ─── Connexion et entrée en jeu ─────────────────────────────────────────────────────

        [Fact]
        public void Aucune_restriction_n_interdit_la_connexion_et_rien_n_est_dit_a_l_entree_sans_restriction()
        {
            // L'enum des actions contrôlées n'a pas de « se connecter » : un compte gelé entre pour lire son motif (S7.35).
            Assert.DoesNotContain(Enum.GetNames<ActionControlee>(), n => n.Contains("Connect", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(RestrictionsEnJeu.LignesEntree(Joueur, "fr"));
            Assert.Empty(RestrictionsEnJeu.PaquetsEntree(Joueur, "fr"));
        }

        [Fact]
        public void Compte_gele_voit_son_motif_en_entrant_dans_le_monde()
        {
            Poser(GenreRestriction.CompteGele, null, "Triche au donjon");

            var lignes = RestrictionsEnJeu.LignesEntree(Joueur, "fr");
            Assert.Equal(2, lignes.Count);
            Assert.Contains("Votre compte est gelé", lignes[0]);
            Assert.Contains("Triche au donjon", lignes[0]);
            Assert.Contains(".motif", lignes[1]);

            var paquets = RestrictionsEnJeu.PaquetsEntree(Joueur, "en");
            Assert.Equal(2, paquets.Count);
            string brut = Encoding.UTF8.GetString(paquets[0]);
            Assert.Contains("type.ankama.com/" + Op.Lqn, brut);
            Assert.Contains("Your account is frozen", brut);
        }

        [Fact]
        public void L_avis_d_entree_se_coupe_par_le_reglage_et_disparait_quand_la_restriction_est_levee()
        {
            Poser(GenreRestriction.GelRisque, TimeSpan.FromHours(1));
            RestrictionsEnJeu.AvisEntreeForce = () => false;
            Assert.Empty(RestrictionsEnJeu.PaquetsEntree(Joueur, "fr"));

            RestrictionsEnJeu.AvisEntreeForce = () => true;
            Assert.Equal(2, RestrictionsEnJeu.PaquetsEntree(Joueur, "fr").Count);

            _restrictions.Lever(Joueur, GenreRestriction.GelRisque, "staff");
            Assert.Empty(RestrictionsEnJeu.PaquetsEntree(Joueur, "fr"));
        }

        [Fact]
        public void Le_reglage_avis_entree_est_declare_et_allume_par_defaut()
        {
            var r = ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly).Single(x => x.Cle == ReglagesComptes.AvisEntree);
            Assert.Equal("true", r.Defaut, ignoreCase: true);
        }

        // ─── Une restriction, un effet ──────────────────────────────────────────────────────

        [Fact]
        public void Compte_gele_ne_parle_pas_n_echange_pas_ne_vend_pas_mais_peut_detruire()
        {
            Poser(GenreRestriction.CompteGele, null, "Vol de compte en cours d'examen");

            Assert.NotNull(RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "fr"));
            var echange = GardeTransactions.Verifier(Echange(), "fr");
            Assert.Equal(MotifRefus.Restriction, echange.Motif);
            Assert.Contains("gelé", echange.Texte);
            Assert.Equal(MotifRefus.Restriction, GardeTransactions.Verifier(VenteHdv(), "fr").Motif);
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.JeterDetruire, "fr"));
        }

        [Fact]
        public void Compte_gele_voit_son_message_refuse_dans_le_chat()
        {
            var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(reglages);
            ServiceChat.Brancher(null, null);
            ServiceChat.PourLesTests(() => _maintenant, (_, _) => false, (_, _, _, _) => { });
            ServiceChat.OublierFlood(Joueur);
            try
            {
                Poser(GenreRestriction.CompteGele, null, "Insultes répétées");
                var v = ServiceChat.Examiner(new MessageChat(Joueur, Perso, "Gelé", CanauxChat.General, "salut", "fr", 1));
                Assert.False(v.Passe);
                Assert.Contains("gelé", v.AuJoueur);
            }
            finally
            {
                ServiceChat.PourLesTests();
                ServiceChat.OublierFlood(Joueur);
                ReglagesServeur.Remplacer(null);
            }
        }

        [Fact]
        public void Delai_sensible_bloque_echange_et_hdv_seulement()
        {
            Poser(GenreRestriction.DelaiSensible, TimeSpan.FromHours(24));

            Assert.Equal(MotifRefus.Restriction, GardeTransactions.Verifier(Echange(), "fr").Motif);
            var hdv = GardeTransactions.Verifier(VenteHdv(), "fr");
            Assert.Equal(MotifRefus.Restriction, hdv.Motif);
            Assert.Contains("24 h", hdv.Texte);
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "fr"));
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.JeterDetruire, "fr"));
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.SupprimerPersonnage, "fr"));
        }

        [Fact]
        public async Task Gel_risque_empeche_de_detruire_un_objet_et_le_joueur_lit_le_motif()
        {
            Poser(GenreRestriction.GelRisque, TimeSpan.FromHours(1));
            using var tuyau = new Tuyau();
            var session = GameSession.SinSocket();
            session.BindAccount(Joueur, 1, "fr");

            byte[] iuw = ConnectionProtocol.Push(Op.Iuw, Pb.New().Msg(2, Pb.New().Var(2, 987_654_321L).Var(3, 1)).Build());
            using (SessionContext.Push(session))
                await DestroyItemHandler.DestroyAsync(tuyau.Serveur, iuw);

            string lu = tuyau.Lire();
            Assert.Contains("type.ankama.com/" + Op.Lqn, lu);
            Assert.Contains("Actions à risque bloquées", lu);
            Assert.DoesNotContain("type.ankama.com/" + Op.Ium, lu);
        }

        [Fact]
        public async Task Sans_restriction_la_destruction_n_est_pas_refusee_par_les_restrictions()
        {
            using var tuyau = new Tuyau();
            var session = GameSession.SinSocket();
            session.BindAccount(Joueur, 1, "fr");
            byte[] iuw = ConnectionProtocol.Push(Op.Iuw, Pb.New().Msg(2, Pb.New().Var(2, 987_654_322L).Var(3, 1)).Build());
            using (SessionContext.Push(session))
                await DestroyItemHandler.DestroyAsync(tuyau.Serveur, iuw);

            // L'objet n'existe pas dans ce test : le handler s'arrête plus loin, sans aucun motif de restriction.
            Assert.DoesNotContain("type.ankama.com/" + Op.Lqn, tuyau.Lire());
        }

        [Fact]
        public async Task Gel_risque_empeche_de_supprimer_un_personnage_au_clic_et_a_la_confirmation()
        {
            Poser(GenreRestriction.GelRisque, TimeSpan.FromHours(1));
            using var tuyau = new Tuyau();
            var session = GameSession.SinSocket();
            session.BindAccount(Joueur, 1, "es");

            using (SessionContext.Push(session))
            {
                Assert.False(await CharacterDeletionHandler.AskAsync(tuyau.Serveur,
                    ConnectionProtocol.Push(Op.Kwa, Pb.New().Var(2, Perso).Build()), Joueur, 1));
                Assert.False(await CharacterDeletionHandler.DeleteAsync(tuyau.Serveur,
                    ConnectionProtocol.Push(Op.Kvu, Pb.New().Var(1, Perso).Str(2, new string('a', 32)).Build()), Joueur, 1));
            }

            string lu = tuyau.Lire();
            Assert.Contains("Acciones de riesgo bloqueadas", lu);
            Assert.DoesNotContain("type.ankama.com/" + Op.Kvn, lu);   // le popup ne s'ouvre pas
            Assert.DoesNotContain("type.ankama.com/" + Op.Kvi, lu);   // aucune liste renvoyée : rien n'a été supprimé
            Assert.Equal(MotifRefus.Restriction, GardeTransactions.Verifier(Echange(), "fr").Motif);
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "fr"));
        }

        [Fact]
        public void Muet_ferme_le_chat_mais_pas_l_echange()
        {
            Poser(GenreRestriction.Muet, TimeSpan.FromMinutes(30));

            Assert.Contains("30 min", RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "fr"));
            Assert.NotNull(RestrictionsEnJeu.Refus(Joueur, ActionControlee.ParlerPublic, "fr"));
            Assert.True(GardeTransactions.Verifier(Echange(), "fr").Permis);
        }

        [Fact]
        public void Muet_public_ferme_seulement_les_canaux_publics()
        {
            Poser(GenreRestriction.MuetPublic, TimeSpan.FromHours(2));

            Assert.Contains("canaux publics", RestrictionsEnJeu.Refus(Joueur, ActionControlee.ParlerPublic, "fr"));
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "fr"));
            Assert.True(GardeTransactions.Verifier(Echange(), "fr").Permis);
        }

        [Fact]
        public void Une_restriction_finie_ne_bloque_plus_rien()
        {
            Poser(GenreRestriction.GelRisque, TimeSpan.FromHours(1));
            Assert.NotNull(RestrictionsEnJeu.Refus(Joueur, ActionControlee.JeterDetruire, "fr"));
            _maintenant = _maintenant.AddMinutes(61);
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.JeterDetruire, "fr"));
            Assert.Empty(RestrictionsEnJeu.LignesEntree(Joueur, "fr"));
        }

        [Fact]
        public void Sans_magasin_de_restrictions_rien_n_est_refuse_ni_annonce()
        {
            Restrictions.Actuel = null;
            Assert.Null(RestrictionsEnJeu.Refus(Joueur, ActionControlee.SupprimerPersonnage, "fr"));
            Assert.Empty(RestrictionsEnJeu.LignesEntree(Joueur, "fr"));
        }

        // ─── Les textes ─────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_fichier_des_textes_a_toutes_les_cles_dans_chaque_langue_et_prend_le_pas_sur_le_repli()
        {
            string chemin = Path.Combine(TrouverDepot(), "datos", "comptes", TextesRestrictions.Fichier);
            using (var doc = JsonDocument.Parse(File.ReadAllText(chemin)))
            {
                foreach (string langue in TextesRestrictions.Langues)
                {
                    var phrases = doc.RootElement.GetProperty(langue);
                    foreach (string cle in TextesRestrictions.Cles)
                        Assert.True(phrases.TryGetProperty(cle, out _), $"clé absente du fichier ({langue}) : {cle}");
                }
            }

            TextesRestrictions.CheminForce = Path.Combine(_dossier, "textes.json");
            File.WriteAllText(TextesRestrictions.CheminForce, "{\"fr\":{\"restriction.muet\":\"Silence encore {0}.\"}}");
            Poser(GenreRestriction.Muet, TimeSpan.FromMinutes(10));
            Assert.Equal("Silence encore 10 min.", RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "fr"));
            Assert.Equal("You cannot chat for 10 min.", RestrictionsEnJeu.Refus(Joueur, ActionControlee.Parler, "en"));   // repli du code
        }

        private static string TrouverDepot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Astresang.sln");
        }

        /// <summary>Une vraie connexion locale : le serveur écrit d'un côté, le test lit de l'autre.</summary>
        private sealed class Tuyau : IDisposable
        {
            private readonly TcpListener _ecoute;
            private readonly TcpClient _client;
            public NetworkStream Serveur { get; }

            public Tuyau()
            {
                _ecoute = new TcpListener(IPAddress.Loopback, 0);
                _ecoute.Start();
                _client = new TcpClient();
                _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
                Serveur = new NetworkStream(_ecoute.AcceptSocket(), ownsSocket: true);
            }

            public string Lire()
            {
                var lu = new MemoryStream();
                var tampon = new byte[8192];
                var flux = _client.GetStream();
                for (int i = 0; i < 5; i++)
                {
                    Thread.Sleep(60);
                    while (_client.Available > 0) lu.Write(tampon, 0, flux.Read(tampon, 0, tampon.Length));
                }
                return Encoding.UTF8.GetString(lu.ToArray());
            }

            public void Dispose()
            {
                Serveur.Dispose();
                _client.Dispose();
                _ecoute.Stop();
            }
        }
    }
}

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
using Astresang.Server.Admin.Droits;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-02 : l'aiguillage des messages.</summary>
    public sealed class AiguillageTests
    {
        private static (byte[] Payload, string Str) Trame(string type)
        {
            string s = "\n\u0013type.ankama.com/" + type + "\u0012\u0002\b\u0001";
            return (Encoding.UTF8.GetBytes(s), s);
        }

        private static GameSession Session(bool ticket, bool monde)
        {
            var s = GameSession.SinSocket();
            if (ticket) s.BindAccount(4242, 1);
            if (monde)
            {
                s.State.CharacterId = 777001;
                s.EnterWorld();
            }
            return s;
        }

        [Fact]
        public void Le_type_est_le_premier_de_la_trame()
        {
            Assert.Equal("kqz", Aiguillage.TypeDe("\n\u0013type.ankama.com/kqz\u0012\u0004\n\u0013type.ankama.com/abc"));
            Assert.Null(Aiguillage.TypeDe("rien d'utile"));
            Assert.Null(Aiguillage.TypeDe(""));
        }

        [Fact]
        public async Task Un_message_inconnu_n_est_pas_a_nous()
        {
            var (p, s) = Trame("zqx" + Random.Shared.Next(100, 999));
            var session = Session(ticket: true, monde: true);
            using (SessionContext.Push(session))
                Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(session, null, p, s));
        }

        [Fact]
        public async Task Un_message_declare_est_traite_et_seulement_lui()
        {
            string type = "zqa" + Random.Shared.Next(100, 999);
            var recus = new List<string>();
            Aiguillage.Inscrire(new RouteMessage(type, "essai", c => { recus.Add(c.Type); return Task.CompletedTask; }));
            try
            {
                var session = Session(ticket: true, monde: true);
                using (SessionContext.Push(session))
                {
                    var (p, s) = Trame(type);
                    Assert.Equal(Aiguillage.Issue.Traite, await Aiguillage.TraiterAsync(session, null, p, s));
                    var (p2, s2) = Trame(type + "x");
                    Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(session, null, p2, s2));
                }
                Assert.Equal(new[] { type }, recus);
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public async Task Avant_le_ticket_le_message_est_refuse()
        {
            string type = "zqb" + Random.Shared.Next(100, 999);
            int appels = 0;
            Aiguillage.Inscrire(new RouteMessage(type, "essai", _ => { appels++; return Task.CompletedTask; }));
            try
            {
                var session = Session(ticket: false, monde: false);
                using (SessionContext.Push(session))
                {
                    var (p, s) = Trame(type);
                    Assert.Equal(Aiguillage.Issue.RefuseAvantTicket, await Aiguillage.TraiterAsync(session, null, p, s));
                }
                Assert.Equal(0, appels);
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public async Task Sans_personnage_un_message_du_monde_est_refuse_sauf_route_permise()
        {
            string monde = "zqc" + Random.Shared.Next(100, 999), ecran = "zqd" + Random.Shared.Next(100, 999);
            int appels = 0;
            Aiguillage.Inscrire(new RouteMessage(monde, "essai", _ => { appels++; return Task.CompletedTask; }));
            Aiguillage.Inscrire(new RouteMessage(ecran, "essai", _ => { appels++; return Task.CompletedTask; }) { DansLeMonde = false });
            try
            {
                var session = Session(ticket: true, monde: false);
                using (SessionContext.Push(session))
                {
                    var (p, s) = Trame(monde);
                    Assert.Equal(Aiguillage.Issue.RefuseSansPersonnage, await Aiguillage.TraiterAsync(session, null, p, s));
                    var (p2, s2) = Trame(ecran);
                    Assert.Equal(Aiguillage.Issue.Traite, await Aiguillage.TraiterAsync(session, null, p2, s2));
                }
                Assert.Equal(1, appels);
            }
            finally { Aiguillage.Retirer(monde); Aiguillage.Retirer(ecran); }
        }

        [Fact]
        public async Task Une_route_qui_plante_ne_coupe_rien()
        {
            string type = "zqe" + Random.Shared.Next(100, 999);
            Aiguillage.Inscrire(new RouteMessage(type, "essai", _ => throw new InvalidOperationException("boum")));
            try
            {
                var session = Session(ticket: true, monde: true);
                using (SessionContext.Push(session))
                {
                    var (p, s) = Trame(type);
                    Assert.Equal(Aiguillage.Issue.Erreur, await Aiguillage.TraiterAsync(session, null, p, s));
                }
            }
            finally { Aiguillage.Retirer(type); }
        }

        [Fact]
        public void Deux_routes_pour_le_meme_message_sont_refusees()
        {
            string type = "zqf" + Random.Shared.Next(100, 999);
            Aiguillage.Inscrire(new RouteMessage(type, "un", _ => Task.CompletedTask));
            try
            {
                Assert.Throws<InvalidOperationException>(() => Aiguillage.Inscrire(new RouteMessage("type.ankama.com/" + type, "deux", _ => Task.CompletedTask)));
            }
            finally { Aiguillage.Retirer(type); }
        }
    }

    /// <summary>Étape D1b-02 : les accroches.</summary>
    public sealed class AccrochesTests
    {
        private sealed class EtatEssai { public int Compteur; }

        [Fact]
        public void L_etat_d_un_module_est_par_connexion_et_s_oublie()
        {
            var a = GameSession.SinSocket();
            var b = GameSession.SinSocket();
            EtatModules.De<EtatEssai>(a).Compteur = 3;
            Assert.Equal(3, EtatModules.De<EtatEssai>(a).Compteur);
            Assert.Equal(0, EtatModules.De<EtatEssai>(b).Compteur);
            EtatModules.Oublier(a);
            Assert.Null(EtatModules.SiPresent<EtatEssai>(a));
        }

        [Fact]
        public void Un_abonne_qui_plante_ne_gene_pas_les_autres()
        {
            long personnage = 990000 + Random.Shared.Next(1, 9999);
            var vus = new List<ObjetAjoute>();
            Action<ObjetAjoute> casse = o => { if (o.Personnage == personnage) throw new Exception("boum"); };
            Action<ObjetAjoute> bon = o => { if (o.Personnage == personnage) lock (vus) vus.Add(o); };
            Accroches.ObjetAjoute += casse;
            Accroches.ObjetAjoute += bon;
            try
            {
                Accroches.PublierObjetAjoute(personnage, 55, 10784, 2);
                Accroches.PublierObjetAjoute(personnage, 56, 10784, 0); // rien d'ajouté : pas d'annonce
            }
            finally
            {
                Accroches.ObjetAjoute -= casse;
                Accroches.ObjetAjoute -= bon;
            }
            Assert.Equal(new[] { new ObjetAjoute(personnage, 55, 10784, 2) }, vus);
        }

        [Fact]
        public void Un_filtre_de_visibilite_cache_et_on_se_voit_toujours()
        {
            var acteur = GameSession.SinSocket();
            acteur.BindAccount(5, 1);
            acteur.State.CharacterId = 880001;
            string nom = "essai-" + Guid.NewGuid().ToString("N");
            Accroches.AjouterFiltreVisibilite(nom, (obs, s) => !(s.CharacterId == 880001 && obs == 880002));
            try
            {
                Assert.False(Accroches.Voit(880002, acteur));
                Assert.True(Accroches.Voit(880003, acteur));
                Assert.True(Accroches.Voit(880001, acteur));
            }
            finally { Accroches.RetirerFiltreVisibilite(nom); }
            Assert.True(Accroches.Voit(880002, acteur));
        }

        [Fact]
        public void Un_filtre_en_panne_montre_au_lieu_de_cacher()
        {
            var acteur = GameSession.SinSocket();
            acteur.BindAccount(5, 1);
            acteur.State.CharacterId = 880011;
            string nom = "panne-" + Guid.NewGuid().ToString("N");
            Accroches.AjouterFiltreVisibilite(nom, (_, s) => s.CharacterId == 880011 ? throw new Exception("boum") : true);
            try { Assert.True(Accroches.Voit(880012, acteur)); }
            finally { Accroches.RetirerFiltreVisibilite(nom); }
        }
    }

    /// <summary>Étape D1b-02 : le registre des commandes, avec son droit.</summary>
    [Collection("Réglages du serveur")]
    public sealed class RegistreCommandesJeuTests
    {
        [Fact]
        public void Une_commande_inscrite_porte_son_droit_et_son_nom_francais()
        {
            string nom = ".essai" + Random.Shared.Next(1000, 9999);
            var c = new CommandeDeclaree(new CommandeCatalogue(nom, nom + "int", [nom + "alias"], CommandHandler.CategorieEssais, nom, "Essai.", false, ""),
                                         "serveur.regler", _ => Task.CompletedTask);
            RegistreCommandesJeu.Inscrire(c);
            try
            {
                Assert.Equal("serveur.regler", RegistreCommandes.Droit(nom + "alias", ""));
                Assert.True(RegistreCommandes.Connait(nom + "int"));
                Assert.Equal(nom + "int", CommandHandler.Canonique(nom + "alias"));
                Assert.Contains(CommandHandler.Catalogue, f => f.Nom == nom);
            }
            finally { RegistreCommandesJeu.Retirer(c); }
            Assert.Equal(RegistreCommandes.ParDefaut, RegistreCommandes.Droit(nom, ""));
        }

        [Fact]
        public void Un_nom_deja_pris_est_refuse()
        {
            string nom = ".double" + Random.Shared.Next(1000, 9999);
            var a = new CommandeDeclaree(new CommandeCatalogue(nom, nom, [], CommandHandler.CategorieEssais, nom, "A.", false, ""), null, _ => Task.CompletedTask);
            var b = new CommandeDeclaree(new CommandeCatalogue(nom + "b", nom + "b", [nom], CommandHandler.CategorieEssais, nom, "B.", false, ""), null, _ => Task.CompletedTask);
            RegistreCommandesJeu.Inscrire(a);
            try { Assert.Throws<InvalidOperationException>(() => RegistreCommandesJeu.Inscrire(b)); }
            finally { RegistreCommandesJeu.Retirer(a); }
        }

        [Fact]
        public void Motif_est_au_registre_ouverte_a_tous()
        {
            Assert.NotNull(RegistreCommandesJeu.Trouver(".motif"));
            Assert.NotNull(RegistreCommandesJeu.Trouver(".restrictions"));
            Assert.Null(RegistreCommandes.Droit(".motif", ""));
            Assert.Equal(".motif", CommandHandler.DuCatalogue(".restrictions")?.Nom);
        }

        [Fact]
        public async Task Le_chat_aiguille_une_commande_inscrite_vers_son_module()
        {
            string nom = ".ecouter" + Random.Shared.Next(1000, 9999);
            string? recu = null;
            var c = new CommandeDeclaree(new CommandeCatalogue(nom, nom, [], CommandHandler.CategorieEssais, nom, "Essai.", false, ""), null,
                async ctx => { recu = ctx.Arguments; await ctx.Repondre("reponse-" + nom); });
            RegistreCommandesJeu.Inscrire(c);
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)ecoute.LocalEndpoint).Port);
                using var serveur = await ecoute.AcceptTcpClientAsync();
                var session = GameSession.SinSocket();
                session.BindAccount(4243, 1);
                bool avale;
                using (SessionContext.Push(session))
                    avale = await CommandHandler.TryHandleAsync(serveur.GetStream(), nom + " un deux", 0, 4243);
                Assert.True(avale);
                Assert.Equal("un deux", recu);
                byte[]? trame = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(client.GetStream());
                Assert.NotNull(trame);
                Assert.Contains("reponse-" + nom, Encoding.UTF8.GetString(trame!));
            }
            finally
            {
                ecoute.Stop();
                RegistreCommandesJeu.Retirer(c);
            }
        }
    }

    /// <summary>Étape D1b-02 : les objets liés.</summary>
    public sealed class ObjetsLiesTests
    {
        private static readonly DateTime Maintenant = new(2026, 11, 4, 3, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Les_effets_et_le_modele_disent_la_liaison()
        {
            var avant = ObjetsLies.LireDrapeaux;
            ObjetsLies.LireDrapeaux = gid => gid switch { 100 => 1092, 200 => 1088, _ => null };
            try
            {
                Assert.Equal(Liaison.Libre, ObjetsLies.De(100, "[[125,1,0,0]]", Maintenant));
                Assert.Equal(Liaison.Compte, ObjetsLies.De(200, "[]", Maintenant));          // modèle non échangeable
                Assert.Equal(Liaison.Personnage, ObjetsLies.De(100, "[[981,0,0,0]]", Maintenant));
                Assert.Equal(Liaison.Compte, ObjetsLies.De(100, "[[982,0,0,0]]", Maintenant));
                Assert.Equal(Liaison.Libre, ObjetsLies.De(999, null, Maintenant));             // modèle inconnu
                // 983 : une vraie date à venir lie ; la valeur copiée du modèle (180) ne lie pas.
                long demain = new DateTimeOffset(Maintenant.AddDays(1)).ToUnixTimeSeconds();
                long hier = new DateTimeOffset(Maintenant.AddDays(-1)).ToUnixTimeSeconds();
                Assert.Equal(Liaison.Compte, ObjetsLies.De(100, $"[[983,{demain},0,0]]", Maintenant));
                Assert.Equal(Liaison.Libre, ObjetsLies.De(100, $"[[983,{hier},0,0]]", Maintenant));
                Assert.Equal(Liaison.Libre, ObjetsLies.De(100, "[[983,180,0,0]]", Maintenant));
                Assert.Equal(Liaison.Libre, ObjetsLies.De(100, "pas du json", Maintenant));
            }
            finally { ObjetsLies.LireDrapeaux = avant; }
        }
    }

    /// <summary>Étape D1b-02 : la garde des transactions. Pose Restrictions.Actuel et les réglages : pas en parallèle.</summary>
    [Collection("Réglages du serveur")]
    public sealed class GardeTransactionsTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "garde-" + Guid.NewGuid().ToString("N"));
        private readonly Restrictions _restrictions;
        private readonly Func<int, int?>? _drapeauxAvant;
        private DateTime _maintenant = new(2026, 11, 4, 3, 0, 0, DateTimeKind.Utc);

        private const long Alice = 101, Bob = 202, AliceBis = 101;
        private static readonly Partie DeAlice = new(Alice, 1);
        private static readonly Partie VersBob = new(Bob, 2);
        private static readonly Partie VersAliceBis = new(AliceBis, 3);

        private static readonly ObjetTransfere Libre = new(1, 100, 1, "[[125,1,0,0]]");
        private static readonly ObjetTransfere LiePerso = new(2, 100, 1, "[[981,0,0,0]]");
        private static readonly ObjetTransfere LieCompte = new(3, 100, 1, "[[982,0,0,0]]");
        private static readonly ObjetTransfere ModeleLie = new(4, 200, 1, "[]");

        public GardeTransactionsTests()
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
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            _drapeauxAvant = ObjetsLies.LireDrapeaux;
            ObjetsLies.LireDrapeaux = gid => gid switch { 100 => 1092, 200 => 1088, 300 => 1092, _ => null };
            GardeTransactions.Maintenant = () => _maintenant;
        }

        public void Dispose()
        {
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            ObjetsLies.LireDrapeaux = _drapeauxAvant;
            GardeTransactions.Vider();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static Transaction T(GenreTransaction g, Partie? vers, params ObjetTransfere[] objets) => new(g, DeAlice, vers, objets);

        [Fact]
        public void Un_echange_normal_passe()
            => Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Echange, VersBob, Libre)).Permis);

        [Theory]
        [InlineData(GenreTransaction.Echange)]
        [InlineData(GenreTransaction.Hdv)]
        [InlineData(GenreTransaction.ModeMarchand)]
        [InlineData(GenreTransaction.Coffre)]
        public void Un_objet_lie_au_compte_ne_sort_pas_du_compte(GenreTransaction genre)
        {
            var v = GardeTransactions.Verifier(T(genre, genre == GenreTransaction.Echange ? VersBob : null, LieCompte), "fr");
            Assert.False(v.Permis);
            Assert.Equal(MotifRefus.ObjetLie, v.Motif);
            Assert.Contains("lié à votre compte", v.Texte);
            Assert.Equal(MotifRefus.ObjetLie, GardeTransactions.Verifier(T(genre, genre == GenreTransaction.Echange ? VersBob : null, ModeleLie)).Motif);
        }

        [Fact]
        public void Un_objet_lie_au_compte_va_a_la_banque_et_entre_ses_personnages()
        {
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Banque, VersAliceBis, LieCompte)).Permis);
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Echange, VersAliceBis, LieCompte)).Permis);
        }

        [Fact]
        public void Un_objet_lie_au_personnage_ne_le_quitte_jamais()
        {
            var v = GardeTransactions.Verifier(T(GenreTransaction.Banque, VersAliceBis, LiePerso), "en");
            Assert.Equal(MotifRefus.ObjetLie, v.Motif);
            Assert.Contains("bound to your character", v.Texte);
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.VentePnj, null, LiePerso)).Permis);
        }

        [Fact]
        public void Les_objets_du_reglage_sont_lies_au_compte()
        {
            var o = new ObjetTransfere(9, 300, 5, "[]");
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Hdv, null, o)).Permis);
            ReglagesServeur.Actuel.Changer(ReglagesCommun.ObjetsLiesCompte, "12, 300", "test");
            Assert.Equal(MotifRefus.ObjetLie, GardeTransactions.Verifier(T(GenreTransaction.Hdv, null, o)).Motif);
        }

        [Fact]
        public void Le_delai_de_24_h_bloque_echange_hdv_et_mode_marchand_mais_pas_la_banque()
        {
            _restrictions.Poser(Alice, GenreRestriction.DelaiSensible, TimeSpan.FromHours(24), "email changé", "test");
            foreach (var g in new[] { GenreTransaction.Echange, GenreTransaction.Hdv, GenreTransaction.ModeMarchand })
            {
                var v = GardeTransactions.Verifier(T(g, g == GenreTransaction.Echange ? VersBob : null, Libre), "fr");
                Assert.Equal(MotifRefus.Restriction, v.Motif);
                Assert.Contains("ni échange ni HDV", v.Texte);
            }
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Banque, VersAliceBis, Libre)).Permis);
            _maintenant = _maintenant.AddHours(25);
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Echange, VersBob, Libre)).Permis);
        }

        [Fact]
        public void Un_compte_gele_en_face_bloque_l_echange_sans_dire_pourquoi()
        {
            _restrictions.Poser(Bob, GenreRestriction.CompteGele, null, "enquête en cours", "test");
            var v = GardeTransactions.Verifier(T(GenreTransaction.Echange, VersBob, Libre), "fr");
            Assert.Equal(MotifRefus.Restriction, v.Motif);
            Assert.Equal(Bob, v.CompteVise);
            Assert.DoesNotContain("enquête", v.Texte);
        }

        [Fact]
        public void Le_code_pin_est_vide_puis_branchable()
        {
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Echange, VersBob, Libre)).Permis);
            GardeTransactions.DemandePin = t => t.Genre == GenreTransaction.Hdv ? "Code PIN demandé." : null;
            Assert.Equal(MotifRefus.CodePin, GardeTransactions.Verifier(T(GenreTransaction.Hdv, null, Libre)).Motif);
            Assert.True(GardeTransactions.Verifier(T(GenreTransaction.Echange, VersBob, Libre)).Permis);
        }

        [Fact]
        public void Conclure_publie_chaque_objet_et_les_kamas()
        {
            var objets = new List<ChangementProprietaire>();
            var kamas = new List<ChangementKamas>();
            GardeTransactions.ObjetChangeDeProprietaire += o => { if (o.De == DeAlice) objets.Add(o); };
            GardeTransactions.ObjetChangeDeProprietaire += _ => throw new Exception("abonné cassé");
            GardeTransactions.KamasChangentDeMains += k => { if (k.De == DeAlice) kamas.Add(k); };
            GardeTransactions.Conclure(new Transaction(GenreTransaction.Echange, DeAlice, VersBob, new[] { Libre, LieCompte }, 5000));
            Assert.Equal(new long[] { 1, 3 }, objets.Select(o => o.Objet.Uid));
            Assert.All(objets, o => Assert.Equal(VersBob, o.Vers));
            Assert.Single(kamas);
            Assert.Equal(5000, kamas[0].Kamas);
        }

        [Fact]
        public void Motif_lit_ce_qui_pese_sur_le_compte()
        {
            Assert.Equal(new[] { "Aucune restriction sur votre compte." }, CommandeMotif.Lignes(Alice, "fr", _maintenant));
            _restrictions.Poser(Alice, GenreRestriction.CompteGele, null, "triche signalée", "test");
            var lignes = CommandeMotif.Lignes(Alice, "fr", _maintenant).ToList();
            Assert.Single(lignes);
            Assert.Contains("triche signalée", lignes[0]);
        }
    }

    /// <summary>Étape D1b-02 : le canal serveur → mod.</summary>
    public sealed class CanalModTests
    {
        [Fact]
        public void Un_sujet_publie_se_lit_et_la_liste_le_cite()
        {
            string sujet = "essai-" + Random.Shared.Next(1000, 9999);
            CanalMod.Publier(sujet, () => new { valeur = 42 });
            try
            {
                Assert.Equal("{\"valeur\":42}", CanalMod.Lire(CanalMod.Prefixe + sujet + ".json"));
                Assert.Contains(sujet, CanalMod.Lire(CanalMod.Prefixe + "sujets.json"));
                Assert.Null(CanalMod.Lire(CanalMod.Prefixe + "absent.json"));
                Assert.Null(CanalMod.Lire("/astresang/identite.json"));
                Assert.Null(CanalMod.Lire(CanalMod.Prefixe + "../secret.json"));
            }
            finally { CanalMod.Retirer(sujet); }
        }

        [Theory]
        [InlineData("Majuscule")]
        [InlineData("a/b")]
        [InlineData("sujets")]
        [InlineData("")]
        public void Un_nom_de_sujet_douteux_est_refuse(string nom)
            => Assert.Throws<ArgumentException>(() => CanalMod.Publier(nom, () => "{}"));
    }
}

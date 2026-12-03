using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Social;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;
using static Astresang.Server.Ajouts.Social.ProtocoleSocial;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-31 : amis, contacts, ennemis, ignorés et suivi dans le groupe.</summary>
    /// <remarks>
    /// D1b-237 (DV.184) : certains tests allument « social.statut_ignorer_envoi_connexion » (à non au départ)
    /// dans les réglages du serveur ; la classe va donc dans la collection qui ne tourne pas en parallèle.
    /// </remarks>
    [Collection("Réglages du serveur")]
    public sealed class SocialTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "astresang-social-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinSocial _magasin;

        public SocialTests()
        {
            Directory.CreateDirectory(_dossier);
            string monde = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            string comptes = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            Executer(monde, "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Name TEXT NOT NULL);" +
                            "INSERT INTO Characters VALUES (9001, 11, 'Alpha-Essai'), (9002, 22, 'Beta-Essai'), (9003, 33, 'Gamma-Essai');");
            Executer(comptes, "CREATE TABLE Accounts (Id INTEGER PRIMARY KEY, Nickname TEXT NOT NULL);" +
                              "INSERT INTO Accounts VALUES (11, 'compteA'), (22, 'compteB'), (33, 'compteC'), (44, 'compteB');");
            _magasin = new MagasinSocial(monde, comptes);
            ServiceSocial.Magasin = _magasin;
        }

        public void Dispose()
        {
            ReglagesServeur.Remplacer(null);
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
            ServiceSocial.OublierIgnores(11);
            ServiceSocial.OublierIgnores(22);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        private static void Executer(string conexion, string sql)
        {
            using var c = new SqliteConnection(conexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        /// <summary>Les trames envoyées, et leur code (« kqg »…).</summary>
        /// <summary>
        /// D1b-237 (DV.184) : l'envoi de connexion compte au départ, comme l'officiel. Les tests qui vérifient
        /// qu'il est ignoré allument le réglage (Dispose remet les valeurs de départ).
        /// </summary>
        private static void IgnorerLEnvoiDeConnexion()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.True(s.Changer(ReglagesStatut.IgnorerEnvoiConnexion, "oui", "test").Ok);
            ReglagesServeur.Remplacer(s);
        }

        private sealed class Boite
        {
            public readonly List<byte[]> Trames = new();
            public Task Envoyer(byte[] t) { Trames.Add(t); return Task.CompletedTask; }
            public List<string> Codes => Trames.Select(t => Aiguillage.TypeDe(Encoding.UTF8.GetString(t)) ?? "?").ToList();
            public byte[]? Charge(string code) => Trames.Select(t => ConnectionProtocol.ReadPayload(t, code)).LastOrDefault(p => p != null);
        }

        private static List<ProtoField> Champs(byte[] b) => ProtoMessage.Parse(b).Fields;

        // ─── Le protocole ──────────────────────────────────────────────────────────────────

        [Fact]
        public void La_cible_se_lit_par_le_nom_du_personnage_ou_le_pseudo_du_compte()
        {
            byte[] parNom = Pb.New().Msg(2, Pb.New().Var(1, 1).Msg(4, Pb.New().Str(1, "Beta-Essai"))).Build();
            var c1 = LireCible(parNom, 2);
            Assert.NotNull(c1);
            Assert.False(c1!.EstUnCompte);
            Assert.Equal("Beta-Essai", c1.Nom);

            byte[] parCompte = Pb.New().Msg(1, Pb.New().Var(1, 2).Msg(3, Pb.New().Str(1, "compteB").Str(3, "22"))).Build();
            var c2 = LireCible(parCompte, 1);
            Assert.True(c2!.EstUnCompte);
            Assert.Equal(("compteB", "22"), (c2.Nom, c2.Tag));

            Assert.Null(LireCible(Pb.New().Var(1, 5).Build(), 2));
            Assert.Equal(22, LireNombre(Pb.New().Var(2, 22).Build(), 2));
        }

        [Fact]
        public void Une_ligne_d_ami_montre_le_personnage_seulement_s_il_est_en_ligne()
        {
            var enLigne = new Personne(22, "compteB", "22", new PersoEnLigne(9002, "Beta-Essai", 57, 8, 1));
            var champs = Champs(LigneAmi(enLigne).Build());
            Assert.Equal(22, champs.First(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(EnJeu, champs.First(f => f.FieldNumber == 6).VarIntValue);
            var perso = Champs(champs.First(f => f.FieldNumber == 5).BytesValue);
            Assert.Equal("Beta-Essai", Encoding.UTF8.GetString(perso.First(f => f.FieldNumber == 14).BytesValue));
            Assert.Equal(57, perso.First(f => f.FieldNumber == 5).VarIntValue);
            Assert.Equal(9002, perso.First(f => f.FieldNumber == 11).VarIntValue);
            Assert.Equal(StatutDisponible, Champs(perso.First(f => f.FieldNumber == 1).BytesValue)[0].VarIntValue);

            var horsLigne = Champs(LigneAmi(enLigne with { Perso = null }).Build());
            Assert.DoesNotContain(horsLigne, f => f.FieldNumber == 5);
            Assert.Equal(HorsLigne, horsLigne.FirstOrDefault(f => f.FieldNumber == 6)?.VarIntValue ?? 0);

            // knn : la ligne au champ 2 (offset 0x20 lu par le client).
            Assert.Contains(Champs(NouvelAmi(enLigne)), f => f.FieldNumber == 2 && f.WireType == 2);
            // Les ennemis au champ 2 de koi (le champ 1 n'est pas lu).
            Assert.All(Champs(ProtocoleSocial.Ennemis(new[] { enLigne })), f => Assert.Equal(2, f.FieldNumber));
        }

        // ─── La base ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_liens_se_gardent_par_compte_et_par_genre()
        {
            Assert.True(_magasin.Ajouter(11, 22, GenreLien.Contact));
            Assert.False(_magasin.Ajouter(11, 22, GenreLien.Contact));
            Assert.True(_magasin.Ajouter(11, 33, GenreLien.Ennemi));
            Assert.Equal(new[] { 22L }, _magasin.Liste(11, GenreLien.Contact));
            Assert.Equal(new[] { 11L }, _magasin.QuiMa(33, GenreLien.Ennemi));
            Assert.True(_magasin.Retirer(11, 22, GenreLien.Contact));
            Assert.False(_magasin.Existe(11, 22, GenreLien.Contact));

            Assert.Equal(22, _magasin.CompteDuPersonnage("beta-essai"));
            Assert.Equal(0, _magasin.CompteDuPersonnage("Personne"));
            Assert.Equal("0022", MagasinSocial.TagDe(22));
            Assert.Equal("0007", MagasinSocial.TagDe(120007));
            Assert.Equal(22, _magasin.CompteDuPseudo("compteB", "0022"));
            Assert.Equal(44, _magasin.CompteDuPseudo("compteb", "0044"));
            Assert.Equal(0, _magasin.CompteDuPseudo("compteB", "0033"));
            Assert.Equal(0, _magasin.CompteDuPseudo("compteB", ""));   // deux comptes portent ce pseudo
            Assert.Equal(33, _magasin.CompteDuPseudo("compteC", ""));
        }

        // ─── Le service ────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Deux_contacts_qui_s_ajoutent_deviennent_amis()
        {
            var a = new Boite();
            await ServiceSocial.AjouterContactAsync(a.Envoyer, 11, new Cible("Beta-Essai", "", false));
            Assert.Equal(new[] { ContactAjoute }, a.Codes);
            Assert.Single(ServiceSocial.ContactsSimples(11));
            Assert.Empty(ServiceSocial.Amis(11));

            var b = new Boite();
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 22, new Cible("compteA", "0011", true));
            Assert.Equal(new[] { AmiAjoute }, b.Codes);
            Assert.True(ServiceSocial.SontAmis(11, 22));
            Assert.Equal(22, ServiceSocial.Amis(11).Single().Compte);
            Assert.Empty(ServiceSocial.ContactsSimples(11));

            // La liste demandée par la fenêtre : un ami, hors ligne (aucune session ici).
            var liste = new Boite();
            await ServiceSocial.EnvoyerAmisAsync(liste.Envoyer, 11);
            var kqg = Champs(liste.Charge(ListeAmis)!);
            Assert.Single(kqg);
            Assert.DoesNotContain(Champs(kqg[0].BytesValue), f => f.FieldNumber == 5);

            // Retiré : le client l'enlève (kpi), l'autre redevient un contact simple.
            var r = new Boite();
            await ServiceSocial.RetirerContactAsync(r.Envoyer, 11, 22);
            Assert.Equal(new[] { ContactRetire }, r.Codes);
            Assert.False(ServiceSocial.SontAmis(11, 22));
            Assert.Single(ServiceSocial.ContactsSimples(22));
        }

        [Fact]
        public async Task Une_cible_introuvable_ou_soi_meme_est_refusee_par_un_message()
        {
            var a = new Boite();
            await ServiceSocial.AjouterContactAsync(a.Envoyer, 11, new Cible("Inconnu", "", false));
            await ServiceSocial.AjouterContactAsync(a.Envoyer, 11, new Cible("Alpha-Essai", "", false));
            Assert.Equal(new[] { "lqn", "lqn" }, a.Codes);
            Assert.Empty(_magasin.Liste(11, GenreLien.Contact));
        }

        [Fact]
        public async Task Ignore_ou_bloque_refuse_les_messages_et_les_invitations()
        {
            Assert.False(ServiceSocial.Refuse(22, 11));

            var b = new Boite();
            await ServiceSocial.IgnorerAsync(b.Envoyer, 22, new Cible("Alpha-Essai", "", false));
            Assert.Equal(new[] { IgnoreAjoute }, b.Codes);
            Assert.True(ServiceSocial.Refuse(22, 11));
            Assert.False(ServiceSocial.Refuse(11, 22));   // dans un seul sens

            await ServiceSocial.NePlusIgnorerAsync(b.Envoyer, 22, 11);
            Assert.Equal(IgnoreRetire, b.Codes.Last());
            Assert.False(ServiceSocial.Refuse(22, 11));

            await ServiceSocial.AjouterEnnemiAsync(b.Envoyer, 22, new Cible("Alpha-Essai", "", false));
            Assert.Equal(EnnemiAjoute, b.Codes.Last());
            Assert.True(ServiceSocial.Refuse(22, 11));
            Assert.Single(ServiceSocial.Ennemis(22));

            await ServiceSocial.RetirerEnnemiAsync(b.Envoyer, 22, 11);
            Assert.Equal(EnnemiRetire, b.Codes.Last());
            Assert.False(ServiceSocial.Refuse(22, 11));
        }

        [Fact]
        public async Task D1b72_masquer_son_statut_le_cache_aux_amis_et_se_garde_en_base()
        {
            var a = new Boite();
            var b = new Boite();
            await ServiceSocial.AjouterContactAsync(a.Envoyer, 11, new Cible("Beta-Essai", "", false));
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 22, new Cible("Alpha-Essai", "", false));
            Assert.True(ServiceSocial.SontAmis(11, 22));
            Assert.False(ServiceSocial.StatutMasque(22));

            // kon { } (f2 absent = faux) : « masquer mon statut » coché.
            await ServiceSocial.PartagerStatutAsync(22, LireNombre(Array.Empty<byte>(), 2) != 0);
            Assert.True(ServiceSocial.StatutMasque(22));
            Assert.True(_magasin.Existe(22, 0, GenreLien.StatutMasque));
            Assert.Null(ServiceSocial.Personne(22, avecPerso: true).Perso);
            // Ce n'est pas une liste : les contacts et ennemis n'en voient rien.
            Assert.Equal(new[] { 11L }, _magasin.Liste(22, GenreLien.Contact));
            Assert.Empty(_magasin.Liste(22, GenreLien.Ennemi));

            // kon { f2: vrai } : décoché, le statut se montre de nouveau.
            await ServiceSocial.PartagerStatutAsync(22, LireNombre(new byte[] { 0x10, 0x01 }, 2) != 0);
            Assert.False(ServiceSocial.StatutMasque(22));
        }

        // ─── Étape D1b-100 : le kon que le jeu envoie à chaque connexion ─────────────────────────

        private static bool? PartageAnnonce(Boite b)
        {
            if (b.Codes.LastOrDefault() != EtatStatut) return null;
            var charge = b.Charge(EtatStatut) ?? Array.Empty<byte>();
            return LireNombre(charge, 1) != 0;
        }

        [Fact]
        public async Task D1b100_le_kon_vide_de_la_connexion_ne_masque_pas_et_le_jeu_recoit_l_etat()
        {
            IgnorerLEnvoiDeConnexion();   // D1b-237 (DV.184) : à non au départ
            var b = new Boite();
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 11, new Cible("Beta-Essai", "", false));
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 22, new Cible("Alpha-Essai", "", false));

            // Le jeu, à la connexion : kon { } (option shareStatus fausse d'origine).
            await ServiceSocial.RecevoirStatutAsync(b.Envoyer, 22, LireNombre(Array.Empty<byte>(), 2) != 0, envoiDeConnexion: true);
            Assert.False(ServiceSocial.StatutMasque(22));
            Assert.False(_magasin.Existe(22, 0, GenreLien.StatutMasque));
            Assert.True(PartageAnnonce(b));   // knz { f1 vrai } : la case « masquer » se décoche

            // Un vrai clic dans la fenêtre Amis compte, et se garde malgré l'envoi des connexions suivantes.
            await ServiceSocial.RecevoirStatutAsync(b.Envoyer, 22, partager: false, envoiDeConnexion: false);
            Assert.True(ServiceSocial.StatutMasque(22));
            Assert.False(PartageAnnonce(b));  // knz { } : la case reste cochée
            await ServiceSocial.RecevoirStatutAsync(b.Envoyer, 22, partager: true, envoiDeConnexion: true);
            Assert.True(ServiceSocial.StatutMasque(22));
            await ServiceSocial.RecevoirStatutAsync(b.Envoyer, 22, partager: true, envoiDeConnexion: false);
            Assert.False(ServiceSocial.StatutMasque(22));
        }

        [Fact]
        public void D1b100_knz_porte_le_statut_partage_en_f1()
        {
            Assert.Empty(EtatDuStatut(false));
            Assert.Equal(new byte[] { 0x08, 0x01 }, EtatDuStatut(true));
        }

        [Fact]
        public void D1b100_seul_le_premier_kon_de_l_entree_est_l_envoi_de_connexion()
        {
            var (s, _) = Joueur(22, 9002, "Beta-Essai");
            var t0 = new DateTime(2026, 11, 21, 18, 0, 0, DateTimeKind.Utc);
            var fenetre = TimeSpan.FromSeconds(30);
            ModuleSocial.NoterEntree(s, t0);
            Assert.True(ModuleSocial.EnvoiDeConnexion(s, t0.AddSeconds(1), fenetre));
            Assert.False(ModuleSocial.EnvoiDeConnexion(s, t0.AddSeconds(2), fenetre));    // un clic ensuite

            EtatModules.Oublier(s);                                                         // sortie du monde
            ModuleSocial.NoterEntree(s, t0.AddMinutes(5));
            Assert.False(ModuleSocial.EnvoiDeConnexion(s, t0.AddMinutes(10), fenetre));   // trop tard : un clic

            EtatModules.Oublier(s);
            Assert.True(ModuleSocial.EnvoiDeConnexion(s, t0, fenetre));                    // avant l'entrée : la connexion
        }

        [Fact]
        public async Task D1b100_l_ami_est_prevenu_de_la_connexion_malgre_le_kon_vide()
        {
            IgnorerLEnvoiDeConnexion();   // D1b-237 (DV.184) : à non au départ
            var b = new Boite();
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 11, new Cible("Beta-Essai", "", false));
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 22, new Cible("Alpha-Essai", "", false));
            var (alpha, clientAlpha) = Joueur(11, 9001, "Alpha-Essai");
            var (beta, _) = Joueur(22, 9002, "Beta-Essai");

            // Comme le jeu : l'envoi de connexion arrive avant que le serveur annonce l'entrée.
            await ServiceSocial.RecevoirStatutAsync(null, 22, partager: false,
                ModuleSocial.EnvoiDeConnexion(beta, DateTime.UtcNow, TimeSpan.FromSeconds(30)));
            await ServiceSocial.EntreeAsync(beta);

            string recu = Encoding.UTF8.GetString(await Recu(clientAlpha));
            Assert.Contains("lqn", recu);                       // « Beta-Essai est en ligne »
            Assert.Contains("Beta-Essai", recu);
            Assert.NotNull(ServiceSocial.Personne(22, avecPerso: true).Perso);
            GC.KeepAlive(alpha);
        }

        // ─── Étape D1b-133 : liste d'amis et options « me prévenir » ───────────────────────

        [Fact]
        public void D1b133_l_etat_de_la_ligne_vaut_2_seulement_au_combat()
        {
            var p = new PersoEnLigne(9002, "Beta-Essai", 57, 8, 1);
            long Etat(PersoEnLigne? qui)
                => Champs(LigneAmi(new Personne(22, "compteB", "22", qui)).Build())
                       .FirstOrDefault(f => f.FieldNumber == 6)?.VarIntValue ?? 0;

            // PlayerStateEnum : le bouton « rejoindre en spectateur » s'affiche si et seulement si l'état vaut 2.
            Assert.Equal(0, Etat(null));
            Assert.Equal(1, Etat(p));
            Assert.Equal(2, Etat(p with { AuCombat = true }));
        }

        [Fact]
        public void D1b133_la_ligne_porte_la_guilde_en_f6_et_les_succes_en_f8()
        {
            byte[] bloc = GuildProtocol.GuildBlock(new GuildStore.Guild { Id = 7, Name = "Guilde d'essai", Level = 4 }).Build();
            var p = new PersoEnLigne(9002, "Beta-Essai", 57, 8, 1, Guilde: bloc, PointsDeSucces: 1234);
            var perso = Champs(Champs(LigneAmi(new Personne(22, "compteB", "22", p)).Build())
                .First(f => f.FieldNumber == 5).BytesValue);

            var guilde = Champs(perso.First(f => f.FieldNumber == 6).BytesValue);
            Assert.Equal(7, guilde.First(f => f.FieldNumber == 2).VarIntValue);
            Assert.Equal("Guilde d'essai", Encoding.UTF8.GetString(guilde.First(f => f.FieldNumber == 3).BytesValue));
            Assert.Equal(1234, perso.First(f => f.FieldNumber == 8).VarIntValue);

            var sans = Champs(Champs(LigneAmi(new Personne(22, "compteB", "22", p with { Guilde = null, PointsDeSucces = 0 })).Build())
                .First(f => f.FieldNumber == 5).BytesValue);
            Assert.DoesNotContain(sans, f => f.FieldNumber is 6 or 8);
        }

        [Fact]
        public void D1b133_l_ami_en_combat_est_lu_dans_sa_session()
        {
            var (beta, _) = Joueur(22, 9002, "Beta-Essai");
            Assert.False(ServiceSocial.Personne(22, avecPerso: true).Perso!.AuCombat);
            beta.State.IsInFight = true;
            Assert.True(ServiceSocial.Personne(22, avecPerso: true).Perso!.AuCombat);
            beta.State.IsInFight = false;
            Assert.False(ServiceSocial.Personne(22, avecPerso: true).Perso!.AuCombat);
        }

        [Theory]
        [InlineData("koe", "knl", true)]
        [InlineData("knc", "kod", false)]
        [InlineData("kpb", "kof", false)]
        [InlineData("koc", "kpe", false)]
        public async Task D1b133_l_envoi_de_connexion_ne_change_rien_et_le_clic_se_garde(string demande, string etat, bool depart)
        {
            IgnorerLEnvoiDeConnexion();   // D1b-237 (DV.184) : à non au départ
            var option = OptionsSociales.Toutes.Single(o => o.Demande == demande);
            Assert.Equal((etat, depart), (option.Etat, option.Depart));

            // L'envoi de connexion contraire : rien ne change, le jeu reçoit l'état gardé.
            var b = new Boite();
            await ServiceSocial.RecevoirOptionAsync(b.Envoyer, 11, option, !depart, envoiDeConnexion: true);
            Assert.Equal(depart, ServiceSocial.OptionGardee(11, option));
            Assert.Equal(new[] { etat }, b.Codes);
            Assert.Equal(depart ? 1 : 0, Champs(b.Charge(etat)!).FirstOrDefault(f => f.FieldNumber == 1)?.VarIntValue ?? 0);

            // Un clic : gardé, sans réponse (elle relancerait l'envoi du jeu).
            var clic = new Boite();
            await ServiceSocial.RecevoirOptionAsync(clic.Envoyer, 11, option, !depart, envoiDeConnexion: false);
            Assert.Equal(!depart, ServiceSocial.OptionGardee(11, option));
            Assert.Empty(clic.Trames);
            Assert.Equal(depart, ServiceSocial.OptionGardee(22, option));   // par compte

            // Même valeur à la connexion suivante : rien à dire.
            var pareil = new Boite();
            await ServiceSocial.RecevoirOptionAsync(pareil.Envoyer, 11, option, !depart, envoiDeConnexion: true);
            Assert.Empty(pareil.Trames);

            await ServiceSocial.RecevoirOptionAsync(clic.Envoyer, 11, option, depart, envoiDeConnexion: false);
            Assert.Equal(depart, ServiceSocial.OptionGardee(11, option));
        }

        [Fact]
        public void D1b133_chaque_option_a_son_propre_envoi_de_connexion()
        {
            var s = GameSession.SinSocket();
            try
            {
                var t = DateTime.UtcNow;
                var fenetre = TimeSpan.FromSeconds(30);
                ModuleSocial.NoterEntree(s, t);
                Assert.True(ModuleSocial.EnvoiDeConnexion(s, t, fenetre));
                foreach (var option in OptionsSociales.Toutes)
                {
                    Assert.True(ModuleSocial.EnvoiDeConnexion(s, t, fenetre, option.Demande));
                    Assert.False(ModuleSocial.EnvoiDeConnexion(s, t, fenetre, option.Demande));
                }
            }
            finally { EtatModules.Oublier(s); }
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public async Task D1b133_l_avis_de_connexion_suit_l_option_et_la_liste_suit_toujours(bool veutEtrePrevenu, bool avisAttendu)
        {
            var b = new Boite();
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 11, new Cible("Beta-Essai", "", false));
            await ServiceSocial.AjouterContactAsync(b.Envoyer, 22, new Cible("Alpha-Essai", "", false));
            await ServiceSocial.RecevoirOptionAsync(null, 11, OptionsSociales.Connexion, veutEtrePrevenu, envoiDeConnexion: false);
            var (alpha, clientAlpha) = Joueur(11, 9001, "Alpha-Essai");
            var (beta, _) = Joueur(22, 9002, "Beta-Essai");

            await ServiceSocial.EntreeAsync(beta);

            string recu = Encoding.UTF8.GetString(await Recu(clientAlpha));
            Assert.Equal(avisAttendu, recu.Contains("ankama.com/lqn"));
            Assert.Contains("ankama.com/" + ListeAmis, recu);
            GC.KeepAlive(alpha);
        }

        [Fact]
        public async Task Le_nombre_d_amis_connectes_ne_compte_pas_ceux_dont_le_statut_est_masque()
        {
            var boite = new Boite();
            await ServiceSocial.AjouterContactAsync(boite.Envoyer, 11, new Cible("Beta-Essai", "", false));
            await ServiceSocial.AjouterContactAsync(boite.Envoyer, 22, new Cible("Alpha-Essai", "", false));
            var (beta, _) = Joueur(22, 9002, "Beta-Essai");
            await ServiceSocial.PartagerStatutAsync(22, partager: false);
            var (alpha, clientAlpha) = Joueur(11, 9001, "Alpha-Essai");

            await ServiceSocial.EntreeAsync(alpha);
            var sentinelle = ConnectionProtocol.Push(ListeAmis, Array.Empty<byte>());
            await alpha.SendAsync(sentinelle);
            var recu = await Astresang.Protocol.NetworkMessage.ReadFrameAsync(clientAlpha).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(sentinelle, recu);
            GC.KeepAlive(beta);
        }

        [Fact]
        public async Task D1b133_la_fenetre_amis_recoit_l_etat_de_sa_case_avec_sa_liste()
        {
            // INV-694, vu en jeu : la case naît cochée (option du jeu fausse) alors que le statut est partagé.
            var b = new Boite();
            await ServiceSocial.RepondreALaFenetreAsync(b.Envoyer, 11);
            Assert.Equal(new[] { ListeAmis, EtatStatut }, b.Codes);
            Assert.Equal(1, Champs(b.Charge(EtatStatut)!).First(f => f.FieldNumber == 1).VarIntValue);   // partagé

            await ServiceSocial.PartagerStatutAsync(11, partager: false);
            var masque = new Boite();
            await ServiceSocial.RepondreALaFenetreAsync(masque.Envoyer, 11);
            Assert.Empty(masque.Charge(EtatStatut)!);                                                    // masqué
        }

        [Fact]
        public async Task D1b133_rejoindre_en_spectateur_est_refuse_par_un_message()
        {
            Aiguillage.Decouvrir();
            Assert.Contains(Aiguillage.Toutes(), r => r.Type == RejoindreEnSpectateur);
            var b = new Boite();
            await ServiceSocial.RefuserSpectateurAsync(b.Envoyer, 11);
            Assert.Equal(new[] { "lqn" }, b.Codes);
            Assert.Contains(Champs(b.Charge("lqn")!), f => f.FieldNumber == 2 && f.VarIntValue == ServiceSocial.SpectateurImpossible);
        }

        private readonly List<IDisposable> _a_fermer = new();

        private sealed class Retrait : IDisposable
        {
            private readonly GameSession _s;
            public Retrait(GameSession s) => _s = s;
            public void Dispose() { SessionRegistry.Unregister(_s); EtatModules.Oublier(_s); }
        }

        private (GameSession Session, System.Net.Sockets.NetworkStream Client) Joueur(long compte, long perso, string nom)
        {
            var ecoute = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new System.Net.Sockets.TcpClient();
            client.Connect((System.Net.IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            var s = new GameSession(serveur.GetStream());
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _a_fermer.Add(new Retrait(s));
            return (s, client.GetStream());
        }

        private static async Task<byte[]> Recu(System.Net.Sockets.NetworkStream client, int ms = 400)
        {
            var tout = new MemoryStream();
            var tampon = new byte[8192];
            var fin = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < fin)
            {
                if (client.DataAvailable)
                {
                    int n = await client.ReadAsync(tampon);
                    tout.Write(tampon, 0, n);
                }
                else await Task.Delay(20);
            }
            return tout.ToArray();
        }

        // D1b100_les_statuts_masques_ecrits_par_la_connexion_s_oublient_une_fois : déplacé dans
        // SocialStatutReglageTests (plus bas), qui allume le réglage du serveur (D1b-237, DV.184).

        [Fact]
        public void D1b72_le_statut_et_les_reglages_sociaux_ont_leur_route()
        {
            Aiguillage.Decouvrir();
            var codes = Aiguillage.Toutes().Select(r => r.Type).ToHashSet();
            Assert.Contains(PartagerStatut, codes);
            // D1b-133 : les quatre ont un sens prouvé, knc compris (il n'est plus tu).
            foreach (var code in new[] { "koe", "knc", "kpb", "koc" }) Assert.Contains(code, codes);
        }

        [Fact]
        public void Les_routes_sont_declarees()
        {
            Aiguillage.Decouvrir();
            var codes = Aiguillage.Toutes().Select(r => r.Type).ToHashSet();
            foreach (var c in new[] { DemandeAmis, DemandeContacts, DemandeEnnemis, AjouterContact, RetirerContact,
                                      AjouterEnnemi, RetirerEnnemi, Ignorer, NePlusIgnorer, SuiviGroupe.Suivre, SuiviGroupe.NePlusSuivre })
                Assert.Contains(c, codes);
        }

        [Fact]
        public void L_entree_en_jeu_ne_previent_qu_une_fois_par_session()
        {
            var s = GameSession.SinSocket();
            Assert.True(ModuleSocial.PremiereEntree(s));
            Assert.False(ModuleSocial.PremiereEntree(s));
            EtatModules.Oublier(s);   // sortie du monde
            Assert.True(ModuleSocial.PremiereEntree(s));
        }

        // ─── Suivre un membre du groupe ────────────────────────────────────────────────────

        [Fact]
        public void La_fleche_et_l_etat_du_suivi_ont_la_forme_lue_dans_le_client()
        {
            var lsd = Champs(SuiviGroupe.Fleche(9002, true, 4, -18));
            Assert.Equal(SuiviGroupe.BoussoleGroupe, lsd.First(f => f.FieldNumber == 2).VarIntValue);
            var lsa = Champs(lsd.First(f => f.FieldNumber == 3).BytesValue);
            Assert.Equal(9002, lsa.First(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(1, lsa.First(f => f.FieldNumber == 3).VarIntValue);
            var lfe = Champs(lsd.First(f => f.FieldNumber == 4).BytesValue);
            Assert.Equal(4, lfe.First(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(-18, (int)lfe.First(f => f.FieldNumber == 2).VarIntValue);

            var ikf = Champs(SuiviGroupe.Etat(7, 9002, false));
            Assert.Equal(1, ikf.First(f => f.FieldNumber == 3).VarIntValue);   // accepté, sinon le client ignore
            Assert.DoesNotContain(ikf, f => f.FieldNumber == 4);
        }

        [Fact]
        public async Task Suivre_un_membre_du_groupe_puis_s_arreter_quand_il_part()
        {
            var chef = GameSession.SinSocket();
            chef.BindAccount(11, 1);
            chef.State.CharacterId = 819001;
            chef.State.CharacterName = "Chef-Essai";
            chef.EnterWorld();
            var membre = GameSession.SinSocket();
            membre.BindAccount(22, 1);
            membre.State.CharacterId = 819002;
            membre.State.CharacterName = "Membre-Essai";
            membre.EnterWorld();
            Assert.True(SessionRegistry.Register(chef));
            Assert.True(SessionRegistry.Register(membre));
            var groupe = Parties.Create(chef.CharacterId);
            try
            {
                Assert.True(Parties.Invite(groupe, membre.CharacterId, chef.CharacterId));
                Assert.True(Parties.Accept(groupe, membre.CharacterId));

                Assert.False(await SuiviGroupe.CommencerAsync(membre, chef.CharacterId, groupe.Id + 1));
                Assert.True(await SuiviGroupe.CommencerAsync(membre, chef.CharacterId, groupe.Id));
                Assert.Equal(chef.CharacterId, SuiviGroupe.QuiSuit(membre.CharacterId));
                Assert.Contains(membre.CharacterId, SuiviGroupe.Suiveurs(chef.CharacterId));

                Parties.Leave(groupe, membre.CharacterId);
                await SuiviGroupe.TourAsync();
                Assert.Equal(0, SuiviGroupe.QuiSuit(membre.CharacterId));
            }
            finally
            {
                SuiviGroupe.Oublier();
                if (Parties.Get(groupe.Id) is { } g) Parties.Dissolve(g);
                SessionRegistry.Unregister(chef);
                SessionRegistry.Unregister(membre);
            }
        }
    }

    /// <summary>
    /// D1b-237 (DV.184) : « ignorer l'envoi de connexion du statut » est à non au départ, comme l'officiel.
    /// L'oubli « social-2 » (D1b-100) ne se fait que si ce réglage est à oui : ces tests changent le
    /// réglage global du serveur, donc ils vont dans la collection qui ne tourne pas en parallèle.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SocialStatutReglageTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "astresang-social-statut-" + Guid.NewGuid().ToString("N"));

        public SocialStatutReglageTests() => Directory.CreateDirectory(_dossier);

        public void Dispose()
        {
            ReglagesServeur.Remplacer(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        private static void Executer(string conexion, string sql)
        {
            using var c = new SqliteConnection(conexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        private static void Ignorer(bool oui)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.True(s.Changer(ReglagesStatut.IgnorerEnvoiConnexion, oui ? "oui" : "non", "test").Ok);
            ReglagesServeur.Remplacer(s);
        }

        private (string Monde, string Comptes) AncienneBase(string nom)
        {
            string dossier = Path.Combine(_dossier, nom);
            Directory.CreateDirectory(dossier);
            string monde = $"Data Source={Path.Combine(dossier, "world.db").Replace('\\', '/')};Pooling=False";
            string comptes = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            // Une base d'avant : social-1 seulement, deux « statut masqué » écrits par l'envoi de connexion.
            Executer(monde, "CREATE TABLE AstresangMigrations (Name TEXT PRIMARY KEY, AppliedAt TEXT NOT NULL);" +
                            "INSERT INTO AstresangMigrations VALUES ('social-1', '2026-11-01');" +
                            "CREATE TABLE ContactsSociaux (Compte INTEGER NOT NULL, Cible INTEGER NOT NULL, Genre INTEGER NOT NULL, AjouteLe TEXT NOT NULL, PRIMARY KEY (Compte, Cible, Genre));" +
                            "INSERT INTO ContactsSociaux VALUES (11, 22, 1, 'x'), (22, 11, 1, 'x'), (11, 0, 3, 'x'), (22, 0, 3, 'x');");
            return (monde, comptes);
        }

        [Fact]
        public void D1b100_les_statuts_masques_ecrits_par_la_connexion_s_oublient_une_fois()
        {
            Ignorer(true);   // réglage à oui : l'envoi de connexion est ignoré, ses traces s'oublient
            var (monde, comptes) = AncienneBase("ancienne");
            var ancienne = new MagasinSocial(monde, comptes);
            Assert.False(ancienne.Existe(11, 0, GenreLien.StatutMasque));
            Assert.False(ancienne.Existe(22, 0, GenreLien.StatutMasque));
            Assert.True(ancienne.Existe(11, 22, GenreLien.Contact));      // les listes restent

            // Un choix fait ensuite se garde : l'oubli ne se fait qu'une fois.
            Assert.True(ancienne.Ajouter(22, 0, GenreLien.StatutMasque));
            Assert.True(new MagasinSocial(monde, comptes).Existe(22, 0, GenreLien.StatutMasque));
        }

        [Fact]
        public void D1b237_au_depart_l_envoi_de_connexion_compte_et_les_statuts_masques_restent()
        {
            // D1b-237 (DV.184) : au départ, comme l'officiel, l'envoi de connexion compte : rien ne s'oublie.
            var depart = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.False(depart.Booleen(ReglagesStatut.IgnorerEnvoiConnexion));
            ReglagesServeur.Remplacer(depart);
            var (monde, comptes) = AncienneBase("depart");
            var magasin = new MagasinSocial(monde, comptes);
            Assert.True(magasin.Existe(11, 0, GenreLien.StatutMasque));
            Assert.True(magasin.Existe(22, 0, GenreLien.StatutMasque));
        }
    }
}

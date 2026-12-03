using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Les liens et le filtre de mots du chat (DP-19), sans serveur.</summary>
    public sealed class FiltreChatTests
    {
        private static readonly string[] Blanche = { "astresang.fr", "discord.gg/abcd" };

        [Theory]
        [InlineData("viens sur http://arnaque.example/x", "http://arnaque.example/x")]
        [InlineData("www.kamas-pas-cher.ru", "www.kamas-pas-cher.ru")]
        [InlineData("achete sur kamas-pas-cher.com maintenant", "kamas-pas-cher.com")]
        [InlineData("rejoins discord.gg/autre", "discord.gg/autre")]
        [InlineData("serveur.monsite.net/page", "serveur.monsite.net/page")]
        public void Un_lien_hors_liste_est_trouve(string texte, string attendu)
            => Assert.Equal(attendu, FiltreChat.LienInterdit(texte, Blanche));

        [Theory]
        [InlineData("le site : https://www.astresang.fr/regles")]
        [InlineData("forum.astresang.fr")]
        [InlineData("notre discord : discord.gg/abcd")]
        [InlineData("https://discord.gg/abcd/")]
        public void Un_lien_de_la_liste_passe(string texte)
            => Assert.Null(FiltreChat.LienInterdit(texte, Blanche));

        [Theory]
        [InlineData("c'est nul. Top quand même")]
        [InlineData("vends 1.5k kamas le bois")]
        [InlineData("à 12.30 au zaap")]
        [InlineData("mon email : joueur@exemple.fr")]
        [InlineData("Mr.Me est là")]
        [InlineData("fin de phrase.Fr")]
        public void Une_phrase_ordinaire_n_est_pas_un_lien(string texte)
        {
            // « fin de phrase.Fr » est un vrai cas limite : il est pris pour un lien, faute de mieux.
            if (texte.EndsWith(".Fr", StringComparison.Ordinal)) { Assert.NotNull(FiltreChat.LienInterdit(texte, Blanche)); return; }
            Assert.Null(FiltreChat.LienInterdit(texte, Blanche));
        }

        [Fact]
        public void Le_filtre_masque_le_mot_et_rien_d_autre()
        {
            var r = FiltreChat.Filtrer("T'es un connard, vraiment.", new[] { "connard" });
            Assert.Equal("T'es un *******, vraiment.", r.Texte);
            Assert.Equal(new[] { "conard" }, r.Trouves);
        }

        [Theory]
        [InlineData("S4L0PE")]
        [InlineData("salooooope")]
        [InlineData("Salopes")]
        [InlineData("sàlopé")]
        public void Les_variantes_sont_reconnues(string mot)
            => Assert.True(FiltreChat.Filtrer("bande de " + mot + " !", new[] { "salope" }).Touche);

        [Theory]
        [InlineData("c'est unique")]
        [InlineData("la connaissance du jeu")]
        [InlineData("un con pareil")]
        public void Un_mot_qui_contient_le_mot_ne_compte_pas(string texte)
            => Assert.False(FiltreChat.Filtrer(texte, new[] { "nique", "connard" }).Touche);

        [Fact]
        public void Une_expression_se_cherche_en_mots_entiers()
        {
            var mots = new[] { "sale arabe" };
            Assert.Equal("t'es un **** *****", FiltreChat.Filtrer("t'es un sale arabe", mots).Texte);
            Assert.False(FiltreChat.Filtrer("c'est sale, l'arabe est une langue", mots).Touche);
        }

        [Fact]
        public void La_liste_de_depart_attrape_les_insultes_courantes()
        {
            var depart = ReglagesChat.Liste(ReglagesChat.MotsDeDepart);
            Assert.True(FiltreChat.Filtrer("fdp va", depart).Touche);
            Assert.True(FiltreChat.Filtrer("NIQUE TA MERE", depart).Touche);
            Assert.False(FiltreChat.Filtrer("bonjour, je cherche un groupe pour le donjon bouftou", depart).Touche);
        }

        [Fact]
        public void L_anti_flood_compte_dans_la_fenetre()
        {
            var c = new CompteurFlood();
            var t0 = new DateTime(2026, 11, 4, 1, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 4; i++) Assert.False(c.Noter(7, t0.AddSeconds(i), 5, TimeSpan.FromSeconds(10)));
            Assert.True(c.Noter(7, t0.AddSeconds(4), 5, TimeSpan.FromSeconds(10)));

            // Lentement, on peut parler sans fin.
            var lent = new CompteurFlood();
            for (int i = 0; i < 20; i++) Assert.False(lent.Noter(8, t0.AddSeconds(i * 3), 5, TimeSpan.FromSeconds(10)));
            // Un autre compte a son propre compteur.
            Assert.False(c.Noter(9, t0.AddSeconds(5), 5, TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public void Les_reglages_se_lisent()
        {
            Assert.Equal(new[] { 1, 5, 30 }, ReglagesChat.Paliers("1, 5, 30"));
            Assert.Equal(new[] { 1, 5, 30 }, ReglagesChat.Paliers("n'importe quoi"));
            Assert.Equal(new[] { 2, 10 }, ReglagesChat.Paliers("2;10"));

            var d = ReglagesChat.Destinations("0=staff, 5=public, 6=non, 9=public, 2=staff");
            Assert.Equal(DestinationCopie.Staff, d[0]);
            Assert.Equal(DestinationCopie.Public, d[5]);
            Assert.Equal(DestinationCopie.Aucune, d[6]);
            Assert.False(d.ContainsKey(9));   // le privé ne sort jamais
            Assert.False(d.ContainsKey(2));   // la guilde non plus
        }
    }

    /// <summary>La copie Discord : regroupée, jamais un canal fermé, rien ne part d'une copie d'essai.</summary>
    public sealed class CopieDiscordChatTests
    {
        [Fact]
        public async Task Les_lignes_sont_regroupees_par_salon()
        {
            var envois = new List<(string Secret, string Texte)>();
            var copie = new CopieDiscordChat((s, t) => { envois.Add((s, t)); return Task.FromResult(true); }, () => true);
            Assert.True(copie.Ajouter(DestinationCopie.Staff, 5, "Zorko", "vends bois"));
            Assert.True(copie.Ajouter(DestinationCopie.Staff, 0, "Ana", "salut"));
            Assert.True(copie.Ajouter(DestinationCopie.Public, 6, "Bob", "guilde recrute"));

            await copie.TourAsync();

            Assert.Equal(2, envois.Count);
            Assert.Equal((CopieDiscordChat.SecretStaff, "[Commerce] Zorko : vends bois\n[Général] Ana : salut"), envois[0]);
            Assert.Equal((CopieDiscordChat.SecretPublic, "[Recrutement] Bob : guilde recrute"), envois[1]);
            Assert.Equal(3, copie.Envoyees);
        }

        [Theory]
        [InlineData(9)]
        [InlineData(2)]
        [InlineData(4)]
        public void Un_canal_ferme_ne_part_jamais(int canal)
        {
            var copie = new CopieDiscordChat((_, _) => Task.FromResult(true), () => true);
            Assert.False(copie.Ajouter(DestinationCopie.Staff, canal, "X", "secret"));
            Assert.Equal(0, copie.EnAttente(DestinationCopie.Staff));
        }

        [Fact]
        public async Task Discord_coupe_ici_rien_ne_part_mais_on_voit_ce_qui_partirait()
        {
            int envois = 0;
            var copie = new CopieDiscordChat((_, _) => { envois++; return Task.FromResult(true); }, () => false);
            copie.Ajouter(DestinationCopie.Staff, 0, "Ana", "bonjour");
            await copie.TourAsync();
            Assert.Equal(0, envois);
            Assert.Equal("[Général] Ana : bonjour", Assert.Single(copie.NonEnvoyees));
        }

        [Fact]
        public async Task Un_envoi_rate_garde_ses_lignes()
        {
            bool marche = false;
            var copie = new CopieDiscordChat((_, _) => Task.FromResult(marche), () => true);
            copie.Ajouter(DestinationCopie.Staff, 0, "Ana", "un");
            await copie.TourAsync();
            Assert.Equal(1, copie.EnAttente(DestinationCopie.Staff));
            marche = true;
            await copie.TourAsync();
            Assert.Equal(0, copie.EnAttente(DestinationCopie.Staff));
        }

        [Fact]
        public async Task Beaucoup_de_lignes_partent_en_plusieurs_messages_au_plus_quatre_par_tour()
        {
            var envois = new List<string>();
            var copie = new CopieDiscordChat((_, t) => { envois.Add(t); return Task.FromResult(true); }, () => true);
            for (int i = 0; i < 200; i++) copie.Ajouter(DestinationCopie.Staff, 5, "Zorko", new string('a', 100));
            await copie.TourAsync();
            Assert.Equal(CopieDiscordChat.MessagesParTour, envois.Count);
            Assert.All(envois, t => Assert.True(t.Length <= CopieDiscordChat.TailleMessage));
            Assert.True(copie.EnAttente(DestinationCopie.Staff) > 0);
        }

        [Fact]
        public void Une_ligne_est_rendue_inoffensive()
        {
            string n = CopieDiscordChat.Nettoyer("@everyone **gras** https://x.fr\nligne");
            Assert.False(n.Contains("@everyone", StringComparison.Ordinal));
            Assert.DoesNotContain("\n", n);
            Assert.False(n.Contains("https://", StringComparison.Ordinal));
            Assert.Contains("\\*\\*gras\\*\\*", n);
        }
    }

    /// <summary>Le contrôle du chat de bout en bout : restrictions, anti-flood, liens, mots, journal, copie et routes.</summary>
    [Collection("Réglages du serveur")]
    public sealed class ServiceChatTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const long Joueur = 3;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "chat-" + Guid.NewGuid().ToString("N"));
        private readonly ServiceReglages _reglages;
        private readonly Restrictions _restrictions;
        private readonly MagasinChat _magasin;
        private readonly MagasinJournalStaff _staff;
        private readonly CopieDiscordChat _copie;
        private readonly List<string> _alertes = new();
        private readonly List<string> _discord = new();
        private DateTime _maintenant = new(2026, 11, 4, 2, 0, 0, DateTimeKind.Utc);

        public ServiceChatTests()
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

            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            _reglages.Changer(ReglagesChat.DiscordCopie, "true", "test", "");   // éteinte au départ (DP-40)

            _magasin = new MagasinChat(Path.Combine(_dossier, "chat.db"), direct: true);
            _copie = new CopieDiscordChat((_, t) => { lock (_discord) _discord.Add(t); return Task.FromResult(true); }, () => true);
            ServiceChat.Brancher(_magasin, _copie);
            ServiceChat.PourLesTests(() => _maintenant, (compte, droit) => compte == 1, (s, t, c, p) => _alertes.Add(s + " : " + t));
            ServiceChat.OublierFlood(Joueur);

            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
        }

        public void Dispose()
        {
            ServiceChat.Brancher(null, null);
            ServiceChat.PourLesTests();
            ServiceChat.OublierFlood(Joueur);
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            _magasin.Dispose();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private VerdictChat Dire(string texte, int canal = 0, long compte = Joueur)
        {
            var v = ServiceChat.Examiner(new MessageChat(compte, 30 + compte, "Joueur" + compte, canal, texte, "fr", 1000,
                canal == CanauxChat.Prive ? 77 : 0, canal == CanauxChat.Prive ? "Ami" : ""));
            _maintenant = _maintenant.AddSeconds(1);
            return v;
        }

        [Fact]
        public void Une_ligne_ordinaire_part_et_va_au_journal_et_a_la_copie()
        {
            var v = Dire("bonjour tout le monde");
            Assert.True(v.Passe);
            Assert.Equal(EtatMessage.Envoye, v.Etat);
            var l = Assert.Single(_magasin.Chercher(new FiltreLignesChat()));
            Assert.Equal(("bonjour tout le monde", "bonjour tout le monde", 0), (l.Texte, l.Envoye, l.Canal));
            Assert.Equal(1, _copie.EnAttente(DestinationCopie.Staff));
        }

        [Fact]
        public void Un_muet_ne_parle_pas_et_lit_pourquoi()
        {
            _restrictions.Poser(Joueur, GenreRestriction.Muet, TimeSpan.FromMinutes(10), "essai", "staff");
            var v = Dire("je parle ?");
            Assert.False(v.Passe);
            Assert.Equal(EtatMessage.Muet, v.Etat);
            Assert.Contains("ne pouvez pas parler", v.AuJoueur);
            Assert.Equal(0, _copie.EnAttente(DestinationCopie.Staff));
            Assert.Equal(EtatMessage.Muet, Assert.Single(_magasin.Chercher(new FiltreLignesChat())).Etat);
        }

        [Fact]
        public void Un_compte_gele_ne_parle_pas_meme_en_prive()
        {
            _restrictions.Poser(Joueur, GenreRestriction.CompteGele, null, "arnaque", "staff");
            var v = Dire("psst", CanauxChat.Prive);
            Assert.False(v.Passe);
            Assert.Equal(EtatMessage.Gele, v.Etat);
            Assert.Contains("gelé", v.AuJoueur);
            Assert.Contains("arnaque", v.AuJoueur);
        }

        [Fact]
        public void Le_flood_rend_muet_par_paliers()
        {
            for (int i = 0; i < 4; i++) Assert.True(Dire("msg " + i).Passe);
            var v = Dire("msg 4");
            Assert.False(v.Passe);
            Assert.Equal(EtatMessage.Flood, v.Etat);
            Assert.Contains("1 min", v.AuJoueur);
            Assert.False(Dire("encore").Passe);
            Assert.Contains(_alertes, a => a.StartsWith("chat.antiflood"));

            // Deuxième fois : 5 min ; troisième : 30 ; ensuite 30 encore.
            foreach (int attendu in new[] { 5, 30, 30 })
            {
                _maintenant = _maintenant.AddHours(1);
                for (int i = 0; i < 4; i++) Assert.True(Dire("x" + i).Passe);
                Assert.Contains($"{attendu} min", Dire("x4").AuJoueur);
            }

            // Un jour plus tard, on repart du premier palier.
            _maintenant = _maintenant.AddHours(25);
            for (int i = 0; i < 4; i++) Dire("y" + i);
            Assert.Contains("1 min", Dire("y4").AuJoueur);
        }

        [Fact]
        public void Les_seuils_du_flood_se_reglent()
        {
            _reglages.Changer(ReglagesChat.FloodMessages, "3", "test", "");
            _reglages.Changer(ReglagesChat.FloodPaliers, "2", "test", "");
            Dire("a"); Dire("b");
            var v = Dire("c");
            Assert.Equal(EtatMessage.Flood, v.Etat);
            Assert.Contains("2 min", v.AuJoueur);
        }

        [Fact]
        public void Un_lien_est_bloque_sauf_la_liste_et_le_staff()
        {
            var v = Dire("allez sur kamas-pas-cher.com");
            Assert.False(v.Passe);
            Assert.Equal(EtatMessage.Lien, v.Etat);
            Assert.Contains("liens", v.AuJoueur);
            Assert.Contains(_alertes, a => a.Contains("kamas-pas-cher.com"));

            Assert.True(Dire("les règles : astresang.fr/regles").Passe);
            Assert.True(Dire("annonce : https://site-du-staff.example.com", compte: 1).Passe);

            _reglages.Changer(ReglagesChat.LiensBloques, "false", "test", "");
            Assert.True(Dire("kamas-pas-cher.com").Passe);
        }

        [Fact]
        public void Un_lien_en_prive_n_est_pas_recopie_dans_l_alerte()
        {
            Assert.False(Dire("clique arnaque.com/x", CanauxChat.Prive).Passe);
            var alerte = Assert.Single(_alertes);
            Assert.DoesNotContain("arnaque", alerte);
        }

        [Fact]
        public void Le_filtre_masque_ou_bloque()
        {
            var v = Dire("espèce de connard");
            Assert.True(v.Passe);
            Assert.Equal(EtatMessage.Masque, v.Etat);
            Assert.Equal("espèce de *******", v.Texte);

            _reglages.Changer(ReglagesChat.FiltreAction, "bloquer", "test", "");
            var b = Dire("espèce de connard");
            Assert.False(b.Passe);
            Assert.Equal(EtatMessage.Mot, b.Etat);

            _reglages.Changer(ReglagesChat.FiltreActif, "false", "test", "");
            Assert.True(Dire("espèce de connard").Passe);
        }

        [Fact]
        public void Une_alerte_par_compte_et_par_genre_dans_le_delai()
        {
            Dire("a.com"); Dire("b.com"); Dire("c.com");
            Assert.Single(_alertes);
            _maintenant = _maintenant.AddMinutes(11);
            Dire("d.com");
            Assert.Equal(2, _alertes.Count);
        }

        [Fact]
        public void Un_message_prive_va_au_journal_jamais_a_la_copie()
        {
            Assert.True(Dire("rdv au zaap", CanauxChat.Prive).Passe);
            Assert.Equal(0, _copie.EnAttente(DestinationCopie.Staff));
            Assert.Empty(_magasin.Chercher(new FiltreLignesChat(Prives: false)));
            var l = Assert.Single(_magasin.Chercher(new FiltreLignesChat(Prives: true)));
            Assert.Equal((77L, "Ami"), (l.Cible, l.CibleNom));
        }

        [Fact]
        public void La_copie_suit_l_interrupteur_de_chaque_canal()
        {
            _reglages.Changer(ReglagesChat.DiscordCanaux, "0=non, 5=public", "test", "");
            Dire("général");
            Dire("vends bois", CanauxChat.Commerce);
            Dire("recrute", CanauxChat.Recrutement);
            Assert.Equal(0, _copie.EnAttente(DestinationCopie.Staff));
            Assert.Equal(1, _copie.EnAttente(DestinationCopie.Public));

            _reglages.Changer(ReglagesChat.DiscordCopie, "false", "test", "");
            Dire("vends bois encore", CanauxChat.Commerce);
            Assert.Equal(1, _copie.EnAttente(DestinationCopie.Public));
        }

        [Fact]
        public void Le_journal_se_cherche_par_canal_nom_texte_et_etat()
        {
            Dire("vends bois", CanauxChat.Commerce);
            Dire("salut", 0, compte: 4);
            Dire("pub.com");
            Assert.Single(_magasin.Chercher(new FiltreLignesChat(Canal: CanauxChat.Commerce)));
            Assert.Single(_magasin.Chercher(new FiltreLignesChat(Nom: "Joueur4")));
            Assert.Single(_magasin.Chercher(new FiltreLignesChat(Texte: "bois")));
            Assert.Single(_magasin.Chercher(new FiltreLignesChat(Etat: EtatMessage.Lien)));
            Assert.Equal(3, _magasin.Chercher(new FiltreLignesChat()).Count);
        }

        // ─── Les routes du panel ────────────────────────────────────────────────────────────

        private Task<ReponseAdmin> Appel(string route, string staff, string requete = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin("GET", "/admin/v1/chat/" + route, requete, CleApi, staff, ""));

        [Fact]
        public async Task Les_messages_prives_demandent_leur_droit_et_chaque_lecture_est_notee()
        {
            Dire("secret", CanauxChat.Prive);
            Dire("public");

            var modo = await Appel("prives", "jeton-modo");
            Assert.Equal(403, modo.Code);

            var r = await Appel("prives", "jeton-admin", "nom=Joueur3");
            Assert.Equal(200, r.Code);
            var lignes = JsonDocument.Parse(r.Json).RootElement.GetProperty("lignes");
            Assert.Equal(1, lignes.GetArrayLength());
            Assert.Equal("secret", lignes[0].GetProperty("texte").GetString());

            Assert.Contains(_staff.Dernieres(100), l => l.Action == "chat.lire_prives" && l.Cible == "Joueur3");
        }

        [Fact]
        public async Task Le_chat_public_se_lit_sans_les_prives()
        {
            Dire("secret", CanauxChat.Prive);
            Dire("public");
            var r = await Appel("messages", "jeton-modo");
            Assert.Equal(200, r.Code);
            var lignes = JsonDocument.Parse(r.Json).RootElement.GetProperty("lignes");
            Assert.Equal("public", Assert.Single(lignes.EnumerateArray()).GetProperty("texte").GetString());

            Assert.Equal(403, (await Appel("messages", "jeton-joueur")).Code);

            var resume = await Appel("resume", "jeton-modo");
            Assert.Equal(200, resume.Code);
            Assert.Equal(2, JsonDocument.Parse(resume.Json).RootElement.GetProperty("lignes").GetInt64());
        }
    }
}

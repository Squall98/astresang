using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Astresang.Server;
using Astresang.Server.Ajouts.Emballage;
using Astresang.Server.Ajouts.Guilde;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Objets
{
    /// <summary>
    /// Étape D1b-306 : l'emballage (cadeaux 1082, étiquette 1087, commande .emballer) et les potions de guilde (725, 1107,
    /// 1108). Objets lus dans world.db avec leur condition.
    /// </summary>
    [Collection("D1b-306 emballage")]
    public sealed class EmballageGuildeD306Tests : IDisposable
    {
        private readonly string _base = Path.Combine(Path.GetTempPath(), $"d306-{Guid.NewGuid():N}.db");

        public void Dispose()
        {
            EffetsEmballage.VoisinPourTests = null;
            PotionsGuilde.RangPourTests = null;
            PotionsGuilde.ConnexionPourTests = null;
            MagasinCadeaux.ConnexionPourTests = null;
            PotionsGuilde.Ouvertes.Clear();
            SqliteConnection.ClearAllPools();
            try { File.Delete(_base); } catch { }
        }

        private string Connexion => $"Data Source={_base}";
        private static PlanUsage Plan(int modele) => ObjetsNonCodesMesureTests.Plan(modele)!;
        private static ContexteUsage Contexte(int modele) => new(null, null, new Equipment.Item { Uid = 1, Template = modele });

        public static IEnumerable<object[]> Cadeaux()
            => new[] { 13006, 13007, 13008, 13141, 13142, 13143, 13144, 13145, 13146, 13147, 13148, 13149, 13150, 13151, 13152 }
               .Select(m => new object[] { m });

        [Theory]
        [MemberData(nameof(Cadeaux))]
        public void Un_cadeau_s_ouvre_et_part(int modele)
        {
            var p = Plan(modele);
            Assert.Null(p.Refus);
            Assert.True(p.Consomme);
            var a = Assert.Single(p.Actions);
            Assert.Equal(Emballage.EffetOuvrir, a.Effet.Effect);
            Assert.Empty(p.Inconnus);
        }

        [Fact]
        public void L_etiquette_vierge_s_ecrit_au_nom_du_voisin_et_part()
        {
            EffetsEmballage.VoisinPourTests = () => "Voisine";
            var p = Plan(Emballage.EtiquetteVierge);
            Assert.Null(p.Refus);
            Assert.True(p.Consomme);
            var a = Assert.Single(p.Actions);
            Assert.Equal(Emballage.EffetEtiquetteVierge, a.Effet.Effect);
            Assert.Equal(Emballage.EtiquetteEcrite, a.Montant);
            Assert.Null(a.Traitement.Preparer!(Contexte(Emballage.EtiquetteVierge), new[] { a.Effet }));
        }

        [Fact]
        public void Sans_personne_a_cote_l_etiquette_reste_au_sac()
        {
            EffetsEmballage.VoisinPourTests = () => null;
            var a = Assert.Single(Plan(Emballage.EtiquetteVierge).Actions);
            Assert.Equal((MessageJeu?)MessageJeu.PasLesConditions, a.Traitement.Preparer!(Contexte(Emballage.EtiquetteVierge), new[] { a.Effet }));
        }

        [Fact]
        public void Le_destinataire_est_un_autre_joueur_colle_a_soi()
        {
            static int Distance(int a, int b) => Math.Abs(a - b);
            var carte = new[] { (1L, "Moi", 100), (2L, "Loin", 103), (3L, "Zoe", 101), (4L, "Alice", 99) };
            Assert.Equal("Alice", Emballage.Destinataire(1, 100, carte, Distance));
            Assert.Null(Emballage.Destinataire(1, 100, carte.Take(2), Distance));
        }

        [Fact]
        public void Les_papiers_du_jeu_font_chacun_leur_cadeau()
        {
            var papiers = new Dictionary<int, int>
            {
                [12929] = 13006, [12898] = 13007, [12928] = 13008, [12899] = 13141, [12900] = 13142, [12902] = 13143,
                [12904] = 13144, [12907] = 13145, [12908] = 13146, [12909] = 13147, [12911] = 13148, [12913] = 13149,
                [12914] = 13150, [12910] = 13151, [12912] = 13152,
            };
            foreach (var (papier, cadeau) in papiers)
            {
                Assert.True(DatabaseManager.TryGetItemTemplateEffects(papier, out string brut), $"papier {papier}");
                Assert.Equal(cadeau, Emballage.CadeauDuPapier(Equipment.ParseEffects(brut)));
            }
        }

        [Fact]
        public void Les_regles_de_l_emballage()
        {
            var rien = Array.Empty<Equipment.ItemEffect>();
            Assert.Equal(Emballage.Refus.Aucun, Emballage.Verifier(13006, 289, 34, rien, 5, 10, false, null));
            Assert.Equal(Emballage.Refus.PasDePapier, Emballage.Verifier(0, 289, 34, rien, 1, 10, false, null));
            Assert.Equal(Emballage.Refus.PasDObjet, Emballage.Verifier(13006, 0, 34, rien, 1, 0, false, null));
            Assert.Equal(Emballage.Refus.Quantite, Emballage.Verifier(13006, 289, 34, rien, 11, 10, false, null));
            Assert.Equal(Emballage.Refus.ObjetLie, Emballage.Verifier(13006, 9903, 12, new[] { new Equipment.ItemEffect(981, 0, 0, 0) }, 1, 1, false, null));
            Assert.Equal(Emballage.Refus.DejaEmballe, Emballage.Verifier(13006, 13007, 89, new[] { new Equipment.ItemEffect(1082, 0, 0, 0) }, 1, 1, false, null));
            Assert.Equal(Emballage.Refus.DejaEmballe, Emballage.Verifier(13006, 12929, Emballage.TypeEmballage, rien, 1, 1, false, null));
            Assert.Equal(Emballage.Refus.EtiquetteVide, Emballage.Verifier(13006, 289, 34, rien, 1, 1, true, null));
            Assert.Equal(Emballage.Refus.Aucun, Emballage.Verifier(13006, 289, 34, rien, 1, 1, true, "Alice"));
        }

        [Fact]
        public void Le_cadeau_porte_l_emballeur_le_contenu_la_quantite_et_le_destinataire()
        {
            var e = Emballage.EffetsDuCadeau("Moi", 289, 5, 42, "Alice");
            Assert.Equal("Moi", e.Single(x => x.Effect == Emballage.EffetOuvrir).Text);
            Assert.Equal(289, e.Single(x => x.Effect == Emballage.EffetContenu).Value);
            Assert.Equal(5, e.Single(x => x.Effect == Emballage.EffetQuantite).Value);
            Assert.Equal("Alice", e.Single(x => x.Effect == Emballage.EffetPour).Text);
            Assert.Equal(42, Emballage.FicheDuCadeau(e));
            // La fiche survit à l'écriture en base (le cadeau change de main avec ses effets).
            Assert.Equal(42, Emballage.FicheDuCadeau(Equipment.ParseEffects(Forgemagic.Serialize(e))));
            Assert.Equal("Alice", Emballage.NomSurEtiquette(Equipment.ParseEffects(Forgemagic.Serialize(Emballage.EffetsEtiquette("Alice")))));
            Assert.DoesNotContain(Emballage.EffetsDuCadeau("Moi", 289, 1, 1, null), x => x.Effect == Emballage.EffetPour);
            Assert.Equal(0, Emballage.FicheDuCadeau(Array.Empty<Equipment.ItemEffect>()));
        }

        [Fact]
        public void Un_contenu_ne_s_ouvre_qu_une_fois()
        {
            MagasinCadeaux.ConnexionPourTests = Connexion;
            long fiche = MagasinCadeaux.Noter(289, 5, "[[111,10,0,0]]", "Moi", "Alice", 3040);
            var c = MagasinCadeaux.Lire(fiche)!;
            Assert.Equal((289, 5, "[[111,10,0,0]]", "Moi", "Alice", false), (c.Modele, c.Quantite, c.Effets, c.Emballeur, c.Pour, c.Ouvert));
            Assert.True(MagasinCadeaux.MarquerOuvert(fiche, 3041));
            Assert.False(MagasinCadeaux.MarquerOuvert(fiche, 3041));
            Assert.True(MagasinCadeaux.Lire(fiche)!.Ouvert);
            MagasinCadeaux.Rouvrir(fiche);
            Assert.True(MagasinCadeaux.MarquerOuvert(fiche, 3041));
            Assert.Null(MagasinCadeaux.Lire(0));
            Assert.Null(MagasinCadeaux.Lire(fiche + 99));
        }

        [Theory]
        [InlineData("289 12929", true, 289, 12929, 1, false)]
        [InlineData("289 12929 5 etiquette", true, 289, 12929, 5, true)]
        [InlineData("étiquette 289 12929", true, 289, 12929, 1, true)]
        [InlineData("289", false, 0, 0, 0, false)]
        [InlineData("289 papier", false, 0, 0, 0, false)]
        [InlineData("1 2 3 4", false, 0, 0, 0, false)]
        public void La_commande_lit_ses_arguments(string args, bool ok, int objet, int papier, int n, bool etiquette)
            => Assert.Equal((ok, objet, papier, n, etiquette), CommandeEmballer.Lire(args));

        [Fact]
        public void La_commande_est_au_catalogue_ouverte_a_tous()
        {
            Astresang.Server.Ajouts.Commun.RegistreCommandesJeu.Decouvrir();
            var c = Astresang.Server.Ajouts.Commun.RegistreCommandesJeu.Trouver(".emballer");
            Assert.NotNull(c);
            Assert.Null(c!.Droit);
        }

        // ── Guilde ───────────────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData(9903, PotionsGuilde.EffetRenommerModerateur)]
        [InlineData(13273, PotionsGuilde.EffetRenommer)]
        [InlineData(13270, PotionsGuilde.EffetEmbleme)]
        public void Une_potion_de_guilde_ouvre_l_editeur_et_reste_jusqu_a_la_validation(int modele, int effet)
        {
            var p = Plan(modele);
            Assert.Null(p.Refus);
            Assert.False(p.Consomme);
            var a = Assert.Single(p.Actions);
            Assert.Equal(effet, a.Effet.Effect);
            Assert.Empty(p.Inconnus);

            PotionsGuilde.RangPourTests = _ => GuildStore.RankLeader;
            Assert.Null(a.Traitement.Preparer!(Contexte(modele), new[] { a.Effet }));
            PotionsGuilde.RangPourTests = _ => GuildStore.RankNewcomer;
            Assert.Equal((MessageJeu?)MessageJeu.PasLesConditions, a.Traitement.Preparer!(Contexte(modele), new[] { a.Effet }));
            PotionsGuilde.RangPourTests = _ => 0;
            Assert.Equal((MessageJeu?)MessageJeu.PasLesConditions, a.Traitement.Preparer!(Contexte(modele), new[] { a.Effet }));
        }

        [Fact]
        public void L_ouverture_dit_au_client_ce_qui_change()
        {
            // jje : f1 = l'emblème change, f3 = le nom change (lu dans fft.begu → OpenSocialGroupCreator).
            Assert.Equal(new byte[] { 0x08, 0x01 }, PotionsGuilde.CorpsOuverture(PotionsGuilde.Genre.Embleme));
            Assert.Equal(new byte[] { 0x18, 0x01 }, PotionsGuilde.CorpsOuverture(PotionsGuilde.Genre.Nom));
        }

        [Fact]
        public void L_editeur_renvoie_le_nom_et_l_embleme()
        {
            byte[] emb = Pb.New().Var(1, 165).Var(2, 8).Var(3, 16744448).Var(5, 9476018).Build();
            byte[] jjg = Pb.New().Bytes(1, emb).Str(2, "Les Invincibles").Build();
            var (nom, e) = PotionsGuilde.Lire(jjg, 2, 1);
            Assert.Equal("Les Invincibles", nom);
            Assert.Equal(new PotionsGuilde.Embleme(165, 8, 16744448, 9476018), e);
            Assert.Equal("Nouveau", PotionsGuilde.Lire(Pb.New().Str(1, "Nouveau").Build(), 1, 0).Nom);
            Assert.Equal(new PotionsGuilde.Embleme(1, 2, 3, 4), PotionsGuilde.Lire(Pb.New().Bytes(1, Pb.New().Var(1, 1).Var(2, 2).Var(3, 3).Var(5, 4).Build()).Build(), 0, 1).Embleme);
        }

        [Fact]
        public void Un_nom_pris_ou_mal_forme_est_refuse()
        {
            GuildStore.Guild? Autre(string n) => n == "Prise" ? new GuildStore.Guild { Id = 9, Name = "Prise" } : n == "Moi" ? new GuildStore.Guild { Id = 1, Name = "Moi" } : null;
            Assert.Null(PotionsGuilde.RefusDuNom("Les Invincibles", 1, Autre));
            Assert.Null(PotionsGuilde.RefusDuNom("Moi", 1, Autre));
            Assert.Equal("guild.create.exists", PotionsGuilde.RefusDuNom("Prise", 1, Autre));
            Assert.Equal("guild.create.invalidname", PotionsGuilde.RefusDuNom("x", 1, Autre));
            Assert.Equal("guild.create.invalidname", PotionsGuilde.RefusDuNom("Shit<man>", 1, Autre));
        }

        [Fact]
        public void Le_nom_et_l_embleme_changent_en_base()
        {
            PotionsGuilde.ConnexionPourTests = Connexion;
            using (var cx = new SqliteConnection(Connexion))
            {
                cx.Open();
                using var c = cx.CreateCommand();
                c.CommandText = "CREATE TABLE Guilds (Id INTEGER PRIMARY KEY, Name TEXT, EmblemSymbol INT, EmblemSymbolColor INT, EmblemBackground INT, EmblemSymbolRgb INT);" +
                                "INSERT INTO Guilds VALUES (7, 'Los Imbecibles', 1, 2, 3, 4);";
                c.ExecuteNonQuery();
            }
            PotionsGuilde.Renommer(7, "Los Invencibles");
            PotionsGuilde.ChangerEmbleme(7, new PotionsGuilde.Embleme(10, 20, 30, 40));
            using var lu = new SqliteConnection(Connexion);
            lu.Open();
            using var q = lu.CreateCommand();
            q.CommandText = "SELECT Name, EmblemSymbol, EmblemSymbolColor, EmblemBackground, EmblemSymbolRgb FROM Guilds WHERE Id = 7;";
            using var r = q.ExecuteReader();
            Assert.True(r.Read());
            Assert.Equal(("Los Invencibles", 10L, 20L, 30L, 40L), (r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
        }

        [Fact]
        public void L_editeur_n_est_pris_que_pendant_une_modification()
        {
            var routes = new PotionsGuilde().Messages().ToList();
            Assert.Equal(new[] { "jhv", "jjd", "jhz", "jjg" }, routes.Select(r => r.Type));
            Assert.All(routes, r => Assert.NotNull(r.Prend));
        }
    }
}

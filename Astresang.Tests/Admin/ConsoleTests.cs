using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Commandes;
using Astresang.Server.Admin.Droits;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Tests.Comptes;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Le catalogue des commandes et ses noms français (DP-13).</summary>
    /// <remarks>
    /// CommandesEnLotTests et RegistreCommandesJeuTests inscrivent des commandes d'essai au catalogue partagé :
    /// tous trois dans « Réglages du serveur », qui ne tourne avec personne (D1b-270w).
    /// </remarks>
    [Collection("Réglages du serveur")]
    public sealed class CatalogueCommandesTests
    {
        [Fact]
        public void Chaque_commande_du_catalogue_a_son_droit_au_registre()
        {
            foreach (var c in CommandHandler.Catalogue)
            {
                Assert.True(RegistreCommandes.Connait(c.Interne) || c.Interne == ".taux",
                    $"{c.Nom} ({c.Interne}) n'a pas de ligne dans RegistreCommandes : elle demanderait {RegistreCommandes.ParDefaut}.");
            }
        }

        [Fact]
        public void Chaque_nom_mene_a_une_seule_commande()
        {
            var vus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in CommandHandler.Catalogue)
            {
                foreach (string nom in c.Alias.Append(c.Nom).Append(c.Interne).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    Assert.StartsWith(".", nom);
                    if (vus.TryGetValue(nom, out string? autre))
                        Assert.True(autre == c.Interne, $"{nom} mène à {autre} et à {c.Interne}.");
                    vus[nom] = c.Interne;
                    Assert.Equal(c.Interne, CommandHandler.Canonique(nom));
                }
            }
        }

        [Theory]
        [InlineData(".niveau", ".level")]
        [InlineData(".NIVEAU", ".level")]
        [InlineData(".boutique", ".shop")]
        [InlineData(".taille", ".size")]
        [InlineData(".objet", ".item")]
        [InlineData(".panoplie", ".itemset")]
        [InlineData(".recette", ".receta")]
        [InlineData(".paquets", ".packets")]
        [InlineData(".guilde", ".gremio")]
        [InlineData(".metier", ".oficio")]
        [InlineData(".métiers", ".oficios")]
        [InlineData(".forgedieu", ".forjadios")]
        [InlineData(".reve", ".sueno")]
        [InlineData(".level", ".level")]
        [InlineData(".inconnue", ".inconnue")]
        public void Les_noms_francais_de_D1a_09_sont_acceptes(string tape, string interne)
            => Assert.Equal(interne, CommandHandler.Canonique(tape));

        [Fact]
        public void Tous_les_alias_de_textes_json_sont_acceptes()
        {
            string fichier = Path.Combine(Raiz(), "datos", "identite", "textes.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            foreach (var alias in doc.RootElement.GetProperty("alias_de_commandes").GetProperty("commandes").EnumerateObject())
            {
                Assert.NotNull(CommandHandler.DuCatalogue(alias.Name));
                string cible = alias.Value.GetString()!;
                if (!cible.StartsWith('(')) Assert.Equal(CommandHandler.Canonique(cible), CommandHandler.Canonique(alias.Name));
            }
        }

        [Theory]
        [InlineData(".gremio", "quitter", "salir")]
        [InlineData(".gremio", "exclure Lina", "expulsar Lina")]
        [InlineData(".gremio", "créer Les Astres", "crear Les Astres")]
        [InlineData(".raid", "classement 2", "clasificacion 2")]
        [InlineData(".raid", "acheter 1", "comprar 1")]
        [InlineData(".raid", "comprar 1", "comprar 1")]
        [InlineData(".level", "quitter", "quitter")]
        public void Les_mots_francais_apres_la_commande_sont_traduits(string interne, string reste, string attendu)
            => Assert.Equal(attendu, CommandHandler.TraduireMots(interne, reste));

        [Theory]
        [InlineData("10k", "10000")]
        [InlineData("1m", "1000000")]
        [InlineData("2,5m", "2500000")]
        [InlineData("2.5M", "2500000")]
        [InlineData("-50k", "-50000")]
        [InlineData("10784 1", "10784 1")]
        [InlineData("[-1,0]", "[-1,0]")]
        [InlineData("Lina 10k", "Lina 10000")]
        [InlineData("1mk", "1mk")]
        public void Les_gros_chiffres_en_raccourci(string tape, string attendu)
            => Assert.Equal(attendu, RoutesConsole.Raccourcis(tape));

        [Fact]
        public void La_documentation_cite_chaque_commande_et_chaque_nom()
        {
            string doc = File.ReadAllText(Path.Combine(Raiz(), "docs", "commandes-astresang.md"));
            foreach (var c in CommandHandler.Catalogue)
            {
                Assert.True(doc.Contains("`" + c.Nom, StringComparison.Ordinal), $"La doc ne cite pas {c.Nom}.");
                foreach (string alias in c.Alias)
                    Assert.True(doc.Contains("`" + alias + "`", StringComparison.Ordinal), $"La doc ne cite pas l'alias {alias} de {c.Nom}.");
            }
        }

        [Fact]
        public void Le_redemarrage_ne_part_jamais_de_la_console()
        {
            foreach (var c in CommandHandler.Catalogue.Where(c => c.Console))
                Assert.NotEqual("serveur.piloter", RegistreCommandes.Droit(c.Interne, ""));
        }

        private static string Raiz()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }
    }

    /// <summary>La console du panel par la vraie API, avec de vrais droits et une fausse exécution.</summary>
    [Collection("Réglages du serveur")]
    public sealed class ConsolePanelTests : IDisposable
    {
        private const string Cle = "cle";

        private readonly Banc _b = new();
        private readonly JournalJetable _journal = new();
        private readonly MagasinDroits _magasin;
        private readonly ApiAdmin _api;
        private readonly List<string> _faits = new();
        private readonly Dictionary<string, GameSession> _enJeu = new(StringComparer.OrdinalIgnoreCase);

        public ConsolePanelTests()
        {
            RoutesConsole.Oublier();
            JournalStaff.Brancher(_journal.Magasin);
            _magasin = new MagasinDroits(_b.Magasin.Conexion);
            _magasin.Semer();
            Autorisations.Brancher(_magasin);
            var validation = new DoubleValidation(_magasin, () => _b.Maintenant);
            _api = new ApiAdmin(() => Cle, new ComptesAvecDroits(), new ActionsFausses(), null, () => validation);

            _enJeu["Lina"] = Session(7, "Lina");
            _enJeu["Moi"] = Session(2, "Moi");
            RoutesConsole.Trouver = nom => _enJeu.TryGetValue(nom, out var s) ? s : null;
            RoutesConsole.Joueurs = () => _enJeu.Values.Select(s => (object)new { nom = s.State.CharacterName });
            RoutesConsole.Executer = (interne, reste, cible, qui) =>
            {
                _faits.Add($"{interne} {reste}".Trim() + $" @{cible?.State.CharacterName ?? "-"}");
                return Task.FromResult(new ResultatConsole(true, new[] { $"fait : {interne} {reste}" }));
            };
        }

        private static GameSession Session(long compte, string nom)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterName = nom;
            return s;
        }

        public void Dispose()
        {
            RoutesConsole.Trouver = nom => SessionRegistry.FindByName(nom);
            RoutesConsole.Executer = (interne, reste, cible, qui) => cible != null
                ? CommandHandler.DepuisConsoleAsync(interne, reste, cible, qui)
                : CommandHandler.CombatDepuisConsoleAsync(interne, reste, qui);
            Autorisations.Brancher(null);
            JournalStaff.Brancher(null);
            _journal.Dispose();
            _b.Dispose();
        }

        private Task<ReponseAdmin> Lancer(string? jeton, string cible, string ligne)
            => _api.RepondreAsync(new DemandeAdmin("POST", "/admin/v1/console", "", Cle, jeton,
                JsonSerializer.Serialize(new { cible, ligne })));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement.Clone();

        private List<LigneStaff> Lignes() => _journal.Magasin.Dernieres(100).OrderBy(l => l.N).ToList();

        [Fact]
        public async Task Niveau_lance_depuis_le_panel_est_fait_et_note_comme_geste_de_MJ()
        {
            var r = await Lancer("admin", "Lina", ".niveau 150");

            Assert.Equal(200, r.Code);
            Assert.Equal(new[] { ".level 150 @Lina" }, _faits);
            Assert.Equal("fait : .level 150", Json(r).GetProperty("lignes")[0].GetString());

            var ligne = Assert.Single(Lignes(), l => l.Action == "console");
            Assert.Equal("console", ligne.Origine);
            Assert.Equal("Lina", ligne.Cible);
            Assert.Contains(".niveau", ligne.Details);
            Assert.Contains("150", ligne.Details);

            // L'onglet des gestes des MJ lit le jeu et la console ensemble.
            Assert.Single(_journal.Magasin.Chercher("jeu,console", "", 100), l => l.Action == "console");
            Assert.Empty(_journal.Magasin.Chercher("jeu", "", 100));
        }

        [Fact]
        public async Task Sans_le_droit_de_la_console_rien_n_est_fait()
        {
            var r = await Lancer("modo", "Lina", ".niveau 150");
            Assert.Equal(403, r.Code);
            Assert.Empty(_faits);
            Assert.Contains(Lignes(), l => l.Action == "refus.console");
        }

        [Fact]
        public async Task Le_droit_de_la_console_ne_remplace_pas_celui_du_geste()
        {
            // Le chef modo a la console, pas la progression.
            var r = await Lancer("chef", "Lina", ".niveau 150");
            Assert.Equal(403, r.Code);
            Assert.Empty(_faits);
        }

        [Fact]
        public async Task Un_geste_a_deux_attend_le_deuxieme_membre()
        {
            var r = await Lancer("admin", "Lina", ".panoplie 1");
            Assert.Equal(202, r.Code);
            Assert.Empty(_faits);
        }

        [Fact]
        public async Task Le_fondateur_passe_tout_de_suite()
        {
            var r = await Lancer("fondateur", "Lina", ".objet 10784 2");
            Assert.Equal(200, r.Code);
            Assert.Equal(new[] { ".item 10784 2 @Lina" }, _faits);
        }

        [Theory]
        [InlineData("Lina", ".inconnue 3", 400, "commande")]
        [InlineData("Lina", "niveau 3", 400, "ligne")]
        [InlineData("Lina", ".reglage taux.xp 2", 400, "hors-console")]
        [InlineData("Lina", ".redemarrage 5", 400, "hors-console")]
        [InlineData("Lina", ".guilde quitter", 400, "hors-console")]
        [InlineData("Absent", ".niveau 3", 404, "personnage-deconnecte")]
        [InlineData("", ".niveau 3", 400, "cible")]
        public async Task Ce_que_la_console_refuse(string cible, string ligne, int code, string motif)
        {
            var r = await Lancer("fondateur", cible, ligne);
            Assert.Equal(code, r.Code);
            Assert.Equal(motif, Json(r).GetProperty("code").GetString());
            Assert.Empty(_faits);
        }

        [Fact]
        public async Task Les_raccourcis_de_chiffres_passent_au_geste()
        {
            var r = await Lancer("fondateur", "Lina", ".kamas 10k");
            Assert.Equal(200, r.Code);
            Assert.Equal(new[] { ".kamas 10000 @Lina" }, _faits);
        }

        [Fact]
        public async Task Gagner_un_combat_vise_le_joueur_choisi()
        {
            var r = await Lancer("fondateur", "Lina", ".gagner");
            Assert.Equal(200, r.Code);
            Assert.Equal(new[] { ".gagner @Lina" }, _faits);
        }

        [Fact]
        public async Task Le_catalogue_dit_ce_que_chacun_peut_lancer_et_garde_l_historique()
        {
            await Lancer("admin", "Lina", ".niveau 150");
            var r = await _api.RepondreAsync(new DemandeAdmin("GET", "/admin/v1/console", "", Cle, "admin", ""));
            Assert.Equal(200, r.Code);
            var j = Json(r);

            var commandes = j.GetProperty("commandes").EnumerateArray().ToList();
            Assert.Equal(CommandHandler.Catalogue.Count, commandes.Count);
            bool Permis(string nom) => commandes.Single(c => c.GetProperty("nom").GetString() == nom).GetProperty("permis").GetBoolean();
            Assert.True(Permis(".niveau"));
            Assert.False(Permis(".reglage"));      // hors console
            Assert.Contains(j.GetProperty("joueurs").EnumerateArray(), x => x.GetProperty("nom").GetString() == "Lina");

            var h = Assert.Single(j.GetProperty("historique").EnumerateArray());
            Assert.Equal(".niveau 150", h.GetProperty("ligne").GetString());
            Assert.Equal("Lina", h.GetProperty("cible").GetString());

            // Un autre membre du staff ne voit pas cet historique.
            var autre = Json(await _api.RepondreAsync(new DemandeAdmin("GET", "/admin/v1/console", "", Cle, "fondateur", "")));
            Assert.Empty(autre.GetProperty("historique").EnumerateArray());
        }

        [Fact]
        public void Un_don_a_un_autre_joueur_part_aux_alertes()
        {
            var don = RoutesConsole.Don(2, "Moi", 3, "Lina", ".kamas", "5000");
            Assert.NotNull(don);
            Assert.Equal(5000, don!.Kamas);
            Assert.Equal("console", don.Origine);
            Assert.Null(RoutesConsole.Don(2, "Moi", 3, "Lina", ".level", "200"));
            Assert.Equal(10784, RoutesConsole.Don(2, "Moi", 3, "Lina", ".item", "10784 3")!.Gid);
        }
    }
}

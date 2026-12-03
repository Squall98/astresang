using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Server.Admin.DiscordDuJeu;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Étape D1b-243 : <c>.bug &lt;texte&gt;</c> (<c>Network\LauncherApi\CommandeBug.cs</c>) envoie au panel un bug complet
    /// (<c>POST /api/bugs/declare</c>) avec ce qu'il faut pour le reproduire, et le rappel à l'entrée en jeu se règle.
    /// Le panel est un faux. Même collection que les autres tests de « Signaler un bug » (réglages et points d'essai statiques).
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class CommandeBugTests : IDisposable
    {
        private const long Compte = 4243;
        private const long Perso = 78;

        private readonly ServiceReglages _reglages;
        private readonly FauxPanel _panel = new();
        private readonly IRelaisPanel _panelAvant = BugsLanceur.Panel;
        private readonly Func<long, string> _pseudoAvant = BugsLanceur.PseudoDe;
        private readonly Func<CommandeBug.Lieu?> _lieuAvant = CommandeBug.LieuActuel;

        private static readonly CommandeBug.Lieu Ici =
            new(Perso, "Essaitrois", 42, 153092354, 287, 3, false, 0, 4, -18, 95);

        public CommandeBugTests()
        {
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
            BugsLanceur.Oublier();
            BugsLanceur.Panel = _panel;
            BugsLanceur.PseudoDe = c => c == Compte ? "Testeur Basile" : "";
            CommandeBug.LieuActuel = () => Ici;
        }

        public void Dispose()
        {
            BugsLanceur.Oublier();
            BugsLanceur.Panel = _panelAvant;
            BugsLanceur.PseudoDe = _pseudoAvant;
            CommandeBug.LieuActuel = _lieuAvant;
            ReglagesServeur.Remplacer(null);
        }

        private static (List<string> Dits, ContexteCommande Contexte) Commande(string args, long compte = Compte)
        {
            var dits = new List<string>();
            return (dits, new ContexteCommande(null!, ".bug", args, compte, Perso, "fr", t => { dits.Add(t); return Task.CompletedTask; }));
        }

        [Fact]
        public void La_commande_est_au_catalogue_avec_ses_alias_ouverte_a_tous()
        {
            var d = new CommandeBug().Commandes().Single();
            Assert.Equal(".bug", d.Fiche.Nom);
            Assert.Contains(".bogue", d.Fiche.Alias);
            Assert.Contains(".signalerbug", d.Fiche.Alias);
            Assert.DoesNotContain(".report", d.Fiche.Alias);   // déjà pris par .signaler (un joueur)
            Assert.Null(d.Droit);
        }

        [Fact]
        public async Task Le_bug_part_complet_au_panel_avec_la_carte_la_case_et_l_heure()
        {
            var (dits, c) = Commande("le PNJ Klasmor ne répond plus\nquand je clique dessus");
            await CommandeBug.TraiterAsync(c);

            string json = Assert.Single(_panel.Declares);
            using var doc = JsonDocument.Parse(json);
            var e = doc.RootElement;
            Assert.Equal("jeu", e.GetProperty("source").GetString());
            Assert.Equal(Compte, e.GetProperty("compte").GetInt64());
            Assert.Equal(Perso, e.GetProperty("personnage").GetInt64());
            Assert.Equal("Essaitrois", e.GetProperty("nomPersonnage").GetString());
            Assert.Equal(153092354, e.GetProperty("carte").GetInt64());
            Assert.Equal("Testeur Basile", e.GetProperty("pseudo").GetString());
            Assert.Equal("le PNJ Klasmor ne répond plus", e.GetProperty("titre").GetString());
            Assert.Equal("Autre", e.GetProperty("categorie").GetString());
            string description = e.GetProperty("description").GetString()!;
            Assert.StartsWith("le PNJ Klasmor ne répond plus\nquand je clique dessus", description);
            Assert.Contains("153092354", description);
            Assert.Contains("[4,-18]", description);
            Assert.Contains("287", description);
            Assert.True(DateTime.TryParse(e.GetProperty("heureJeu").GetString(), out _));
            var ctx = e.GetProperty("contexte");
            Assert.Equal("commande .bug", ctx.GetProperty("origine").GetString());
            Assert.Equal(287, ctx.GetProperty("case").GetInt32());
            Assert.Equal(42, ctx.GetProperty("niveau").GetInt32());
            Assert.False(ctx.GetProperty("enCombat").GetBoolean());

            Assert.Contains("n° 12", Assert.Single(dits));
        }

        [Fact]
        public async Task En_combat_le_bug_va_dans_la_categorie_combat_avec_le_numero_du_combat()
        {
            CommandeBug.LieuActuel = () => Ici with { EnCombat = true, Combat = 1007 };
            await CommandeBug.TraiterAsync(Commande("le sort ne part pas").Contexte);

            using var doc = JsonDocument.Parse(Assert.Single(_panel.Declares));
            Assert.Equal("Combat", doc.RootElement.GetProperty("categorie").GetString());
            Assert.Equal(1007, doc.RootElement.GetProperty("contexte").GetProperty("combat").GetInt64());
        }

        [Fact]
        public async Task Sans_texte_elle_dit_comment_faire_avec_la_touche_reglee_et_n_envoie_rien()
        {
            _reglages.Changer(ReglagesBugsJeu.Touche, "Alt+F11", "test");
            var (dits, c) = Commande("   ");
            await CommandeBug.TraiterAsync(c);

            Assert.Empty(_panel.Declares);
            Assert.Contains(".bug", Assert.Single(dits));
            Assert.Contains("Alt+F11", dits[0]);
        }

        [Fact]
        public async Task Coupee_par_le_reglage_elle_n_envoie_rien()
        {
            _reglages.Changer(ReglagesBugsJeu.Actif, "false", "test");
            var (dits, c) = Commande("un bug");
            await CommandeBug.TraiterAsync(c);

            Assert.Empty(_panel.Declares);
            Assert.Equal(TextesBugsJeu.Get("fr", TextesBugsJeu.Coupe), Assert.Single(dits));
        }

        [Fact]
        public async Task La_limite_par_heure_est_la_meme_que_celle_de_la_touche()
        {
            _reglages.Changer(ReglagesBugsJeu.ParHeure, "2", "test");
            for (int i = 0; i < 3; i++) await CommandeBug.TraiterAsync(Commande("bug " + i).Contexte);

            Assert.Equal(2, _panel.Declares.Count);
            Assert.False(BugsLanceur.Reserver(Compte, BugsLanceur.Horloge(), out int max));
            Assert.Equal(2, max);
        }

        [Fact]
        public async Task Un_panel_muet_rend_la_place_et_le_dit_au_joueur()
        {
            _reglages.Changer(ReglagesBugsJeu.ParHeure, "1", "test");
            _panel.Code = 0;
            var (dits, c) = Commande("un bug");
            await CommandeBug.TraiterAsync(c);
            Assert.Equal(TextesBugsJeu.Get("fr", TextesBugsJeu.PanelAbsent), Assert.Single(dits));

            _panel.Code = 200;
            await CommandeBug.TraiterAsync(Commande("un bug").Contexte);
            Assert.Single(_panel.Declares);
        }

        [Fact]
        public void Un_long_texte_est_borne_et_le_titre_reste_court()
        {
            string json = CommandeBug.Preparer(Compte, Perso, "fr", new string('a', 5000), Ici, "", DateTime.UtcNow);
            using var doc = JsonDocument.Parse(json);
            Assert.True(doc.RootElement.GetProperty("titre").GetString()!.Length <= CommandeBug.TitreMax);
            Assert.StartsWith(new string('a', CommandeBug.TexteMax) + "\n", doc.RootElement.GetProperty("description").GetString());
            Assert.DoesNotContain(new string('a', CommandeBug.TexteMax + 1), doc.RootElement.GetProperty("description").GetString());
        }

        [Fact]
        public void Le_rappel_a_l_entree_dit_la_commande_et_la_touche_et_se_coupe()
        {
            string? texte = ModuleRappelBugs.Texte("fr");
            Assert.NotNull(texte);
            Assert.Contains(".bug", texte);
            Assert.Contains(ReglagesBugsJeu.ToucheDefaut, texte);

            _reglages.Changer(ReglagesBugsJeu.MessageConnexion, "false", "test");
            Assert.Null(ModuleRappelBugs.Texte("fr"));
            _reglages.Changer(ReglagesBugsJeu.MessageConnexion, "true", "test");
            _reglages.Changer(ReglagesBugsJeu.Actif, "false", "test");
            Assert.Null(ModuleRappelBugs.Texte("fr"));
        }

        [Fact]
        public void Les_phrases_nouvelles_sont_dans_le_fichier_en_trois_langues()
        {
            string chemin = Astresang.Launcher.Paths.Resolve(TextesBugsJeu.Fichier);
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(chemin));
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in new[] { TextesBugsJeu.CommandeUsage, TextesBugsJeu.CommandeMerci, TextesBugsJeu.CommandeLieu, TextesBugsJeu.Connexion })
                    Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty(langue).GetProperty(cle).GetString()), $"{langue}/{cle}");
        }

        private sealed class FauxPanel : IRelaisPanel
        {
            public int Code { get; set; } = 200;
            public List<string> Declares { get; } = new();

            public Task<ReponsePanel> BrouillonAsync(string json, CancellationToken arret = default)
                => Task.FromResult(new ReponsePanel(404, ""));

            public Task<ReponsePanel> DeclarerAsync(string json, CancellationToken arret = default)
            {
                if (Code == 0) return Task.FromResult(new ReponsePanel(0, ""));
                if (Code != 200) return Task.FromResult(new ReponsePanel(Code, "{\"code\":\"json\"}"));
                lock (Declares) Declares.Add(json);
                return Task.FromResult(new ReponsePanel(200, "{\"id\":12,\"etat\":\"Nouveau\"}"));
            }
        }
    }
}

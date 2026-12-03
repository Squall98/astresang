using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Actualites;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin.Actualites
{
    /// <summary>
    /// Les actualités et notes de mise à jour (étape DP-18) : écrites une fois dans le panel, publiées pour le site et le
    /// launcher, résumées sur Discord à la première publication seulement, jamais effacées ; l'annonce à tous recopiée sur
    /// Discord. Discord n'est jamais contacté : un faux envoi, ou « coupé ici » comme dans une copie d'essai.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class ActualitesTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "actualites-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinActualites _magasin;
        private readonly MagasinJournalStaff _staff;
        private readonly List<(string Secret, string Texte)> _envoyes = new();
        private bool _permis;
        private readonly ActionsFausses _actions = new();
        private DateTime _maintenant = new(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);

        public ActualitesTests()
        {
            Directory.CreateDirectory(_dossier);
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            ReglagesServeur.Actuel.Changer(ReglagesComptes.AdresseSite, "https://astresang.test/", "test");
            _magasin = new MagasinActualites($"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False");
            ServiceActualites.PourLesTests(_magasin, () => _maintenant,
                (secret, texte) => { lock (_envoyes) _envoyes.Add((secret, texte)); return Task.FromResult(true); },
                () => _permis);
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
        }

        public void Dispose()
        {
            ServiceActualites.PourLesTests(null);
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private Task<ReponseAdmin> Api(string methode, string route, string staff = "jeton-admin", object? corps = null)
            => new ApiAdmin(() => CleApi, new ComptesFaux(), _actions)
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", CleApi, staff, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        private static readonly string Corps = "Les Failles s'ouvrent ce soir.\n\n## Ce qui change\n- Trois nouvelles salles\n- Un boss à la fin";

        private async Task<long> Ecrire(string titre = "Les Failles s'ouvrent", string genre = "actualite", string resume = "", string version = "")
        {
            var r = await Api("POST", "actualites", corps: new { id = 0, genre, titre, resume, corps = Corps, version });
            Assert.Equal(200, r.Code);
            return Json(r).GetProperty("actualite").GetProperty("id").GetInt64();
        }

        private static ReponseAdmin Site(string chemin, string requete = "") => RoutesActualites.Site.Repondre("GET", chemin, requete);

        [Fact]
        public async Task Ecrite_en_brouillon_elle_reste_invisible_puis_publiee_le_site_et_le_launcher_la_lisent()
        {
            long id = await Ecrire();
            Assert.Equal(0, Json(Site("actualites")).GetProperty("actualites").GetArrayLength());
            Assert.Equal(404, Site("actualites/" + id).Code);

            var p = await Api("POST", $"actualites/{id}/publier", corps: new { discord = false });
            Assert.Equal(200, p.Code);
            Assert.Equal("", Json(p).GetProperty("discord").GetString());   // sans Discord demandé : rien ne part
            Assert.Empty(_envoyes);

            var liste = Json(Site("actualites")).GetProperty("actualites");
            Assert.Equal(1, liste.GetArrayLength());
            var a = liste[0];
            Assert.Equal("Les Failles s'ouvrent", a.GetProperty("titre").GetString());
            Assert.Equal(Corps, a.GetProperty("corps").GetString());
            Assert.Equal($"https://astresang.test/actualites/{id}", a.GetProperty("lien").GetString());
            Assert.False(a.TryGetProperty("creePar", out _));   // rien sur le staff côté public
            Assert.Equal(200, Site("actualites/" + id).Code);

            // Chaque geste est au journal du staff.
            var actions = _staff.Dernieres(50).Select(l => l.Action).ToList();
            Assert.Contains("actualite.ecrire", actions);
            Assert.Contains("actualite.publier", actions);
        }

        [Fact]
        public async Task Discord_coupe_ici_le_resume_et_le_lien_sont_gardes_sans_rien_envoyer()
        {
            _permis = false;
            long id = await Ecrire();
            var p = Json(await Api("POST", $"actualites/{id}/publier", corps: new { discord = true }));
            Assert.Equal(EtatDiscord.NonEnvoye, p.GetProperty("discord").GetString());
            Assert.Empty(_envoyes);

            var a = _magasin.Lire(id)!;
            Assert.Equal(EtatDiscord.NonEnvoye, a.Discord);
            Assert.Contains("**Les Failles s'ouvrent**", a.DiscordTexte);
            Assert.Contains("Les Failles s'ouvrent ce soir. Trois nouvelles salles · Un boss à la fin", a.DiscordTexte);   // résumé fait depuis le texte, sans l'intertitre
            Assert.Contains($"<https://astresang.test/actualites/{id}>", a.DiscordTexte);
            Assert.Contains(a.DiscordTexte, ServiceActualites.NonEnvoyees);
        }

        [Fact]
        public async Task Discord_permis_le_resume_part_une_seule_fois_dans_le_salon_des_annonces()
        {
            _permis = true;
            long id = await Ecrire(titre: "Notes de la V70", genre: "notes", resume: "Corrections du Kolizéum.", version: "V70");
            var p = Json(await Api("POST", $"actualites/{id}/publier", corps: new { discord = true }));
            Assert.Equal(EtatDiscord.Envoye, p.GetProperty("discord").GetString());
            var (secret, texte) = Assert.Single(_envoyes);
            Assert.Equal("discord-annonces", secret);
            Assert.StartsWith("🛠️ **Notes de mise à jour V70** · Notes de la V70\nCorrections du Kolizéum.", texte);

            // Retirée puis remise en ligne : pas de second message, la date de publication reste.
            var premiere = _magasin.Lire(id)!.PublieLe;
            _maintenant = _maintenant.AddHours(2);
            Assert.Equal(200, (await Api("POST", $"actualites/{id}/retirer")).Code);
            Assert.Equal(EtatActualite.Retiree, _magasin.Lire(id)!.Etat);
            Assert.Equal(404, Site("actualites/" + id).Code);
            Assert.Equal(200, (await Api("POST", $"actualites/{id}/publier", corps: new { discord = true })).Code);
            Assert.Single(_envoyes);
            Assert.Equal(premiere, _magasin.Lire(id)!.PublieLe);
            Assert.Equal(1, _magasin.Compter());   // jamais effacée : toujours une seule ligne

            // La route du launcher donne la dernière note à part (S8.15 : résumé de la dernière mise à jour).
            var site = Json(Site("actualites", "genre=notes&max=5"));
            Assert.Equal("V70", site.GetProperty("derniereNote").GetProperty("version").GetString());
        }

        [Fact]
        public async Task Le_reglage_coupe_discord_sans_toucher_a_la_publication()
        {
            _permis = true;
            ReglagesServeur.Actuel.Changer(ReglagesActualites.Discord, "false", "test");
            long id = await Ecrire();
            var p = Json(await Api("POST", $"actualites/{id}/publier", corps: new { discord = true }));
            Assert.Equal(EtatDiscord.Coupe, p.GetProperty("discord").GetString());
            Assert.Empty(_envoyes);
            Assert.True(_magasin.Lire(id)!.Publiee);
        }

        [Fact]
        public async Task Une_correction_d_une_actu_publiee_se_voit_tout_de_suite_sans_repartir_sur_discord()
        {
            _permis = true;
            long id = await Ecrire();
            await Api("POST", $"actualites/{id}/publier", corps: new { discord = true });
            var r = await Api("POST", "actualites", corps: new { id, genre = "actualite", titre = "Les Failles s'ouvrent demain", resume = "", corps = Corps, version = "" });
            Assert.Equal(200, r.Code);
            Assert.Equal("Les Failles s'ouvrent demain", Json(Site("actualites/" + id)).GetProperty("actualite").GetProperty("titre").GetString());
            Assert.Single(_envoyes);
            Assert.Contains("actualite.corriger", _staff.Dernieres(50).Select(l => l.Action));
        }

        [Fact]
        public async Task Sans_le_droit_ni_lecture_ni_ecriture()
        {
            Assert.Equal(403, (await Api("GET", "actualites", "jeton-joueur")).Code);
            Assert.Equal(403, (await Api("POST", "actualites", "jeton-joueur", new { titre = "x", corps = "y" })).Code);
            Assert.Equal(0, _magasin.Compter());
        }

        [Theory]
        [InlineData("", "texte", "Donnez un titre.")]
        [InlineData("Titre", "", "Le texte est vide.")]
        public async Task Un_texte_incomplet_est_refuse(string titre, string corps, string attendu)
        {
            var r = await Api("POST", "actualites", corps: new { titre, corps });
            Assert.Equal(400, r.Code);
            Assert.Equal(attendu, Json(r).GetProperty("message").GetString());
            Assert.Equal(0, _magasin.Compter());
        }

        [Fact]
        public void Le_resume_fait_depuis_le_texte_est_coupe_au_dernier_mot_a_la_longueur_reglee()
        {
            ReglagesServeur.Actuel.Changer(ReglagesActualites.ResumeMax, "80", "test");
            string corps = string.Join(' ', Enumerable.Repeat("Une phrase assez longue pour tout remplir,", 10));
            var a = new Actualite(1, "actualite", "T", "", corps, "", EtatActualite.Publiee, _maintenant, "", _maintenant, "", _maintenant, "", "", "", null);
            string resume = ServiceActualites.Resume(a);
            Assert.True(resume.Length <= 81, resume);
            Assert.EndsWith("…", resume);
            Assert.DoesNotContain("  ", resume);
        }

        [Fact]
        public async Task L_annonce_a_tous_est_recopiee_sur_discord_ou_gardee_si_discord_est_coupe()
        {
            _permis = false;
            var r = Json(await Api("POST", "annonce", corps: new { texte = "Redémarrage à 18 h" }));
            Assert.Equal(EtatDiscord.NonEnvoye, r.GetProperty("discord").GetString());
            Assert.Contains("📢 **Annonce** · Redémarrage à 18 h", ServiceActualites.NonEnvoyees);
            Assert.Contains("annonce:Redémarrage à 18 h", _actions.Faits);   // l'annonce en jeu part toujours

            _permis = true;
            r = Json(await Api("POST", "annonce", corps: new { texte = "Bon jeu" }));
            Assert.Equal(EtatDiscord.Envoye, r.GetProperty("discord").GetString());
            Assert.Equal(("discord-annonces", "📢 **Annonce** · Bon jeu"), Assert.Single(_envoyes));
        }

        [Fact]
        public void Le_fichier_des_textes_a_toutes_les_cles_du_code()
        {
            string chemin = Path.Combine(TrouverDepot(), "datos", TextesActualites.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (var cle in TextesActualites.Cles)
                Assert.True(fr.TryGetProperty(cle, out _), $"clé absente du fichier : {cle}");

            TextesActualites.CheminForce = Path.Combine(_dossier, "textes.json");
            try
            {
                File.WriteAllText(TextesActualites.CheminForce, "{\"fr\":{\"erreur.titre_vide\":\"Il faut un titre.\"}}");
                Assert.Equal("Il faut un titre.", TextesActualites.Fr(TextesActualites.TitreVide));
                Assert.Equal("Le texte est vide.", TextesActualites.Fr(TextesActualites.CorpsVide));   // repli du code
            }
            finally { TextesActualites.CheminForce = null; }
        }

        private static string TrouverDepot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Astresang.sln");
        }
    }
}

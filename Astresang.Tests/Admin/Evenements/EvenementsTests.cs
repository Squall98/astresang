using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Actualites;
using Astresang.Server.Admin.Evenements;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Comptes;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin.Evenements
{
    /// <summary>
    /// Le socle des événements et le planificateur d'annonces (étape DP-33, S2.19, S2.20) : lancer, programmer, arrêter ;
    /// annonce cochée (en jeu et sur Discord, compte à rebours si programmé) ou surprise ; le bonus de taux qui programme
    /// l'événement de D1a-19 ; les annonces programmées ; la liste publique du site, sans les surprises. Ni joueurs ni Discord
    /// réels : de faux joueurs (les lignes dites, par langue) et un faux Discord.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class EvenementsTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "evenements-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinEvenements _magasin;
        private readonly MagasinJournalStaff _staff;
        private readonly List<(string Secret, string Texte)> _discord = new();
        private readonly List<(string Fr, string Es)> _jeu = new();
        private bool _permis = true;
        private DateTime _maintenant = new(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc);

        public EvenementsTests()
        {
            Directory.CreateDirectory(_dossier);
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            TextesEvenements.CheminForce = Path.Combine(TrouverDepot(), "datos", TextesEvenements.Fichier);
            ModelesEvenements.Remettre();
            _magasin = new MagasinEvenements($"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False");
            ServiceEvenements.PourLesTests(_magasin, () => _maintenant,
                texte => { lock (_jeu) _jeu.Add((texte("fr"), texte("es"))); return Task.FromResult(2); },
                (secret, texte) => { lock (_discord) _discord.Add((secret, texte)); return Task.FromResult(true); },
                () => _permis);
            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
        }

        public void Dispose()
        {
            ServiceEvenements.PourLesTests(null);
            TextesEvenements.CheminForce = null;
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private Task<ReponseAdmin> Api(string methode, string route, string staff = "jeton-admin", object? corps = null)
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/" + route, "", CleApi, staff, corps == null ? "" : JsonSerializer.Serialize(corps)));

        private static JsonElement Json(ReponseAdmin r) => JsonDocument.Parse(r.Json).RootElement;

        /// <summary>Une date tapée dans le panel (heure de Paris), depuis une heure UTC.</summary>
        private static string Panel(DateTime utc)
            => TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris")).ToString("yyyy-MM-dd'T'HH:mm");

        private async Task<long> Programmer(DateTime? debutUtc, long minutes = 120, bool annonce = true, string titre = "Week-end XP ×2",
                                            object? parametres = null)
        {
            var r = await Api("POST", "evenements", corps: new
            {
                modele = "bonus_taux", titre, parametres = parametres ?? new { xp = "2", butin = "1,5" },
                debut = debutUtc is { } d ? Panel(d) : "", dureeMinutes = minutes, annonce,
            });
            Assert.True(r.Code == 200, r.Json);
            return Json(r).GetProperty("evenement").GetProperty("id").GetInt64();
        }

        private async Task Avancer(TimeSpan duree)
        {
            _maintenant += duree;
            await ServiceEvenements.TicAsync();
        }

        private decimal TauxXp() => RegistreTaux.AvecLesSourcesDeBase().Calculer(GainTaux.Xp,
            new ContexteTaux { Niveau = 100, Maintenant = _maintenant.ToLocalTime() }).Total;

        private static JsonElement Site() => JsonDocument.Parse(RoutesEvenements.Site.Repondre("GET", "evenements").Json).RootElement;

        [Fact]
        public async Task Un_x2_programme_et_annonce_dit_la_date_en_jeu_et_sur_Discord_puis_compte_a_rebours_commence_et_finit()
        {
            decimal avant = TauxXp();   // XP du serveur au niveau 100 : x2
            DateTime debut = _maintenant.AddHours(2);
            long id = await Programmer(debut);

            // Tout de suite : l'annonce de départ, en jeu (langue de chaque joueur) et sur Discord, avec le compte à rebours de Discord.
            var (fr, es) = Assert.Single(_jeu);
            Assert.Equal("📅 Événement « Week-end XP ×2 » (XP x2, butin x1,5) : il commence dans 2 h, vendredi 20 novembre à 13h00, pour 2 h.", fr);
            Assert.StartsWith("📅 Evento «Week-end XP ×2» (XP x2, botín x1,5): empieza dentro de", es);
            var (secret, discord) = Assert.Single(_discord);
            Assert.Equal("discord-annonces", secret);
            long unix = new DateTimeOffset(debut).ToUnixTimeSeconds();
            Assert.Equal($"📅 **Week-end XP ×2** · XP x2, butin x1,5\nCommence <t:{unix}:R> (<t:{unix}:F>), pour 2 h.", discord);
            Assert.Equal(avant, TauxXp());   // pas encore commencé

            // Les paliers du compte à rebours (60, 30, 10, 5, 1 min ; 1440 est déjà passé), plus un rappel Discord à 60 min.
            var annonces = _magasin.Annonces(id);
            Assert.Equal(new[] { 60, 30, 10, 5, 1 }, annonces.Where(a => a.Genre == GenreAnnonce.Rebours)
                .Select(a => (int)(debut - a.Quand).TotalMinutes).OrderByDescending(m => m));
            Assert.Single(annonces, a => a.Genre == GenreAnnonce.Rappel && a.Discord && !a.Jeu);

            await Avancer(TimeSpan.FromMinutes(60));
            Assert.Equal("⏳ Événement « Week-end XP ×2 » (XP x2, butin x1,5) : il commence dans 1 h !", _jeu[^1].Fr);
            Assert.Equal($"⏳ **Week-end XP ×2** · XP x2, butin x1,5\nCommence <t:{unix}:R> !", _discord[^1].Texte);
            await Avancer(TimeSpan.FromMinutes(50) + TimeSpan.FromSeconds(4));   // un tour du planificateur plus tard : on dit le palier
            Assert.Equal("⏳ Événement « Week-end XP ×2 » (XP x2, butin x1,5) : il commence dans 10 minutes !", _jeu[^1].Fr);

            // À l'heure : le bonus est là (le calcul de D1a-19, couche Événement), annoncé en jeu et sur Discord.
            await Avancer(TimeSpan.FromMinutes(10));
            Assert.Equal(EtatEvenement.EnCours, _magasin.LireEvenement(id)!.Etat);
            Assert.Equal(avant * 2, TauxXp());
            Assert.Equal("Week-end XP ×2", ReglagesServeur.Valeur("taux.evenement.nom"));
            Assert.Equal("1.5", ReglagesServeur.Valeur("taux.evenement.butin"));
            Assert.Equal("🎉 L'événement « Week-end XP ×2 » commence : XP x2, butin x1,5, jusqu'à 15h00.", _jeu[^1].Fr);
            Assert.StartsWith("🎉 **Week-end XP ×2** commence ! XP x2, butin x1,5, jusqu'à <t:", _discord[^1].Texte);
            Assert.Contains(CommandesTaux.Lignes("", 100, 1, "fr", maintenant: _maintenant.ToLocalTime()), l => l.Contains("Week-end XP ×2 x2"));

            // Au bout : fini, taux revenus à 1, dit en jeu (Discord : non, par le réglage de départ).
            int discordAvant = _discord.Count;
            await Avancer(TimeSpan.FromMinutes(120));
            Assert.Equal(EtatEvenement.Fini, _magasin.LireEvenement(id)!.Etat);
            Assert.Equal(avant, TauxXp());
            Assert.Equal("1", ReglagesServeur.Valeur("taux.evenement.xp"));
            Assert.Equal("L'événement « Week-end XP ×2 » est terminé. Merci à tous !", _jeu[^1].Fr);
            Assert.Equal(discordAvant, _discord.Count);
            Assert.All(_magasin.Annonces(id).Where(a => a.Genre is GenreAnnonce.Programme or GenreAnnonce.Debut or GenreAnnonce.Fin),
                a => Assert.Equal(EtatAnnonce.Partie, a.Etat));
            Assert.DoesNotContain(_magasin.Annonces(id), a => a.Etat == EtatAnnonce.Attente);

            var actions = _staff.Dernieres(50).Select(l => l.Action).ToList();
            Assert.Contains("evenement.programmer", actions);
        }

        [Fact]
        public async Task Le_debut_indique_le_jour_de_fin_si_l_evenement_passe_minuit_a_Paris()
        {
            DateTime debut = _maintenant.Date.AddHours(22);
            await Programmer(debut, minutes: 120);
            await Avancer(debut - _maintenant);

            Assert.EndsWith("jusqu’au samedi 21 novembre à 01h00.", _jeu[^1].Fr);
            long fin = new DateTimeOffset(debut.AddHours(2)).ToUnixTimeSeconds();
            Assert.EndsWith($"jusqu'à <t:{fin}:F>.", _discord[^1].Texte);
        }

        [Fact]
        public async Task Une_surprise_n_est_annoncee_nulle_part_et_absente_du_site_mais_le_bonus_compte()
        {
            decimal avant = TauxXp();
            long annonce = await Programmer(_maintenant.AddHours(3), titre: "Soirée butin");
            _jeu.Clear(); _discord.Clear();
            long surprise = await Programmer(null, minutes: 60, annonce: false, titre: "Surprise du soir", parametres: new { xp = "3" });

            Assert.Empty(_jeu);
            Assert.Empty(_discord);
            Assert.Empty(_magasin.Annonces(surprise));
            Assert.Equal(EtatEvenement.EnCours, _magasin.LireEvenement(surprise)!.Etat);
            Assert.Equal(avant * 3, TauxXp());

            // Le site : l'annoncé à venir, jamais la surprise (ni en cours, ni à venir, ni finie).
            var site = Site();
            Assert.Equal("Soirée butin", Assert.Single(site.GetProperty("aVenir").EnumerateArray()).GetProperty("titre").GetString());
            Assert.Empty(site.GetProperty("enCours").EnumerateArray());
            Assert.DoesNotContain("Surprise", site.GetRawText());
            Assert.DoesNotContain("creePar", site.GetRawText());   // rien sur le staff
            await Avancer(TimeSpan.FromMinutes(61));
            Assert.DoesNotContain("Surprise", Site().GetRawText());

            // Le panel, lui, voit tout.
            var panel = Json(await Api("GET", "evenements"));
            Assert.Contains(panel.GetProperty("termines").EnumerateArray(), e => e.GetProperty("titre").GetString() == "Surprise du soir");
            Assert.Contains(panel.GetProperty("programmes").EnumerateArray(), e => e.GetProperty("titre").GetString() == "Soirée butin");
            Assert.Equal("bonus_taux", panel.GetProperty("modeles")[0].GetProperty("cle").GetString());
            Assert.Equal(4, panel.GetProperty("modeles")[0].GetProperty("champs").GetArrayLength());
            Assert.True(annonce > 0);
        }

        [Fact]
        public async Task Arreter_un_evenement_en_cours_le_finit_tout_de_suite_et_annuler_un_programme_annonce_le_dit()
        {
            decimal avant = TauxXp();
            long id = await Programmer(null, minutes: 180);
            Assert.Equal(avant * 2, TauxXp());
            Assert.StartsWith("🎉 L'événement « Week-end XP ×2 » commence", _jeu[^1].Fr);   // lancé maintenant : pas de « dans … »

            await Avancer(TimeSpan.FromMinutes(30));
            var r = await Api("POST", $"evenements/{id}/arreter");
            Assert.Equal(200, r.Code);
            var e = _magasin.LireEvenement(id)!;
            Assert.Equal(EtatEvenement.Arrete, e.Etat);
            Assert.Equal(_maintenant, e.Fin);
            Assert.Equal(avant, TauxXp());
            Assert.Equal("L'événement « Week-end XP ×2 » est terminé. Merci à tous !", _jeu[^1].Fr);
            Assert.Equal(400, (await Api("POST", $"evenements/{id}/arreter")).Code);   // déjà terminé

            long prevu = await Programmer(_maintenant.AddDays(1), titre: "Dimanche ×2");
            _jeu.Clear(); _discord.Clear();
            Assert.Equal(200, (await Api("POST", $"evenements/{prevu}/arreter")).Code);
            Assert.Equal(EtatEvenement.Annule, _magasin.LireEvenement(prevu)!.Etat);
            Assert.StartsWith("L'événement « Dimanche ×2 » prévu samedi 21 novembre à 11h30 est annulé.", Assert.Single(_jeu).Fr);
            Assert.StartsWith("❌ **Dimanche ×2**, prévu <t:", Assert.Single(_discord).Texte);
            await Avancer(TimeSpan.FromDays(1));
            Assert.Equal(avant, TauxXp());   // jamais commencé
            Assert.DoesNotContain(_magasin.Annonces(prevu), a => a.Etat == EtatAnnonce.Attente);

            var actions = _staff.Dernieres(50).Select(l => l.Action).ToList();
            Assert.Contains("evenement.lancer", actions);
            Assert.Contains("evenement.arreter", actions);
            Assert.Contains("evenement.annuler", actions);
        }

        [Fact]
        public async Task Les_refus_un_seul_bonus_a_la_fois_facteur_duree_date_et_droit()
        {
            await Programmer(_maintenant.AddHours(1), minutes: 120);
            var r = await Api("POST", "evenements", corps: new { modele = "bonus_taux", titre = "Autre", parametres = new { xp = "2" },
                debut = Panel(_maintenant.AddHours(2)), dureeMinutes = 60, annonce = true });
            Assert.Equal(400, r.Code);
            Assert.Contains("un seul à la fois", Json(r).GetProperty("message").GetString());

            async Task<string> Refus(object corps) => Json(await Api("POST", "evenements", corps: corps)).GetProperty("message").GetString()!;
            Assert.Contains("il faut un nombre de 1 à 10", await Refus(new { modele = "bonus_taux", titre = "x", parametres = new { xp = "20" }, debut = "", dureeMinutes = 60, annonce = true }));
            Assert.Contains("La durée", await Refus(new { modele = "bonus_taux", titre = "x", parametres = new { }, debut = Panel(_maintenant.AddDays(5)), dureeMinutes = 0, annonce = true }));
            Assert.Equal("Cette date est déjà passée.", await Refus(new { modele = "bonus_taux", titre = "x", parametres = new { }, debut = Panel(_maintenant.AddHours(-2)), dureeMinutes = 60, annonce = true }));
            Assert.Equal("Ce modèle d'événement n'existe pas.", await Refus(new { modele = "ombre", titre = "x", dureeMinutes = 60 }));
            Assert.Equal("Donnez un nom à l'événement.", await Refus(new { modele = "bonus_taux", titre = " ", dureeMinutes = 60 }));

            // Un joueur n'entre pas ; rien n'est créé.
            var joueur = await Api("POST", "evenements", staff: "jeton-joueur", corps: new { modele = "bonus_taux", titre = "x", dureeMinutes = 60 });
            Assert.True(joueur.Code is 401 or 403, joueur.Json);
            Assert.Equal(1, _magasin.CompterEvenements());
        }

        [Fact]
        public async Task Une_annonce_programmee_part_a_son_heure_en_jeu_et_sur_Discord_et_s_annule_avant()
        {
            _permis = false;   // comme une copie d'essai : rien ne part sur Discord, le texte est gardé
            var r = Json(await Api("POST", "evenements/annonces", corps: new
            {
                texte = "Maintenance demain à 8 h.", quand = Panel(_maintenant.AddMinutes(30)), jeu = true, discord = true,
            }));
            long id = r.GetProperty("annonce").GetProperty("id").GetInt64();
            long autre = Json(await Api("POST", "evenements/annonces", corps: new { texte = "Jamais dite", quand = Panel(_maintenant.AddHours(1)), jeu = true, discord = false }))
                .GetProperty("annonce").GetProperty("id").GetInt64();
            Assert.Empty(_jeu);

            Assert.Equal(200, (await Api("POST", $"evenements/annonces/{autre}/annuler")).Code);
            await Avancer(TimeSpan.FromMinutes(30));
            Assert.Equal("📢 Maintenance demain à 8 h.", Assert.Single(_jeu).Fr);
            Assert.Empty(_discord);
            var a = _magasin.LireAnnonce(id)!;
            Assert.Equal(EtatAnnonce.Partie, a.Etat);
            Assert.Equal(2, a.Dits);
            Assert.Equal(EtatDiscord.NonEnvoye, a.DiscordEtat);
            Assert.Equal("📢 **Annonce** · Maintenance demain à 8 h.", a.DiscordTexte);
            Assert.Contains(a.DiscordTexte, ServiceEvenements.NonEnvoyees);

            await Avancer(TimeSpan.FromHours(1));
            Assert.Single(_jeu);   // l'annulée n'est jamais partie
            Assert.Equal(EtatAnnonce.Annulee, _magasin.LireAnnonce(autre)!.Etat);
            Assert.Equal(400, (await Api("POST", $"evenements/annonces/{id}/annuler")).Code);   // déjà partie
            Assert.Equal(400, (await Api("POST", "evenements/annonces", corps: new { texte = "x", jeu = false, discord = false })).Code);
        }

        [Fact]
        public async Task Serveur_eteint_un_compte_a_rebours_en_retard_ne_part_plus_et_un_evenement_entierement_passe_est_manque()
        {
            DateTime debut = _maintenant.AddHours(2);
            long id = await Programmer(debut, minutes: 60);
            long rate = await Programmer(_maintenant.AddHours(5), minutes: 30, titre: "Jamais vu");
            _jeu.Clear();

            // Le serveur « se rallume » 3 min avant le début : des paliers 60, 30, 10 et 5 min, seul le plus récent part, avec le
            // temps qui reste vraiment ; le rappel Discord (60 min) est trop vieux. Le palier 1 min part ensuite à l'heure.
            _maintenant = debut.AddMinutes(-3);
            await ServiceEvenements.TicAsync();
            Assert.Contains("il commence dans 3 minutes", Assert.Single(_jeu).Fr);
            Assert.Equal(3, _magasin.Annonces(id).Count(a => a.Genre == GenreAnnonce.Rebours && a.Etat == EtatAnnonce.Manquee));
            Assert.Equal(EtatAnnonce.Manquee, _magasin.Annonces(id).Single(a => a.Genre == GenreAnnonce.Rappel).Etat);
            await Avancer(TimeSpan.FromMinutes(2));
            Assert.Contains("il commence dans 1 minute", _jeu[^1].Fr);
            await Avancer(TimeSpan.FromMinutes(1));
            Assert.Equal(EtatEvenement.EnCours, _magasin.LireEvenement(id)!.Etat);

            // Rallumé bien après « Jamais vu » : il n'a jamais commencé.
            _maintenant = _maintenant.AddHours(6);
            await ServiceEvenements.TicAsync();
            Assert.Equal(EtatEvenement.Manque, _magasin.LireEvenement(rate)!.Etat);
            Assert.Equal(EtatEvenement.Fini, _magasin.LireEvenement(id)!.Etat);
            Assert.Equal("1", ReglagesServeur.Valeur("taux.evenement.xp"));
        }

        [Fact]
        public void Le_fichier_des_textes_a_toutes_les_cles_du_code_et_une_date_se_lit_a_l_heure_de_Paris()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(TextesEvenements.CheminForce!));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (var cle in TextesEvenements.Cles)
                Assert.True(fr.TryGetProperty(cle, out _), $"clé absente du fichier : {cle}");

            Assert.True(ServiceEvenements.LireDate("2026-11-21T21:00", out var utc));
            Assert.Equal(new DateTime(2026, 11, 21, 20, 0, 0, DateTimeKind.Utc), utc);   // heure d'hiver : UTC+1
            Assert.True(ServiceEvenements.LireDate("21/07/2026 21:00", out utc));
            Assert.Equal(new DateTime(2026, 7, 21, 19, 0, 0, DateTimeKind.Utc), utc);    // heure d'été : UTC+2
            Assert.True(ServiceEvenements.LireDate("2026-11-21T21:00:00Z", out utc));
            Assert.Equal(21, utc.Hour);
            Assert.False(ServiceEvenements.LireDate("samedi soir", out _));
            Assert.Equal("60,30,10", ReglagesEvenements.Minutes("10, 60;30", false));
            Assert.Null(ReglagesEvenements.Minutes("10,abc", false));
        }

        private static string TrouverDepot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Astresang.sln");
        }
    }
}

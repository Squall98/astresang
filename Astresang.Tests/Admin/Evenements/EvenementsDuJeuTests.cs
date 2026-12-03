using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin.Evenements;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.ZonesQuetes;
using Astresang.Server.Reglages;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Admin.Evenements
{
    /// <summary>
    /// Les événements du jeu (étape D1b-272) : le calendrier (plages, nouvel an, rotation), le catalogue mesuré dans le client
    /// (Vulkania = Sc 979, région 50, juillet-août ; saisons d'Osavora = WE 228-230 et 252-255), l'état forcé par le staff
    /// (.evenement ouvrir/fermer/auto, modèle du panel), les critères WE et Sc des quêtes jugés sur cet état, la zone fermée
    /// hors dates et le renvoi des joueurs. Ni joueurs ni serveur : un faux annonceur et un faux renvoi.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class EvenementsDuJeuTests : IDisposable
    {
        private readonly List<(string Fr, string Es)> _annonces = new();
        private readonly List<string> _renvois = new();
        private DateTime _maintenant = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

        public EvenementsDuJeuTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            string depot = TrouverDepot();
            TextesEvenements.CheminForce = Path.Combine(depot, "datos", TextesEvenements.Fichier);
            EvenementsDuJeu.CheminForce = Path.Combine(depot, "datos", EvenementsDuJeu.Fichier);
            ModelesEvenements.Remettre();
            ServiceEvenements.PourLesTests(null, () => _maintenant);
            EvenementsDuJeu.PourLesTests(null,
                texte => { lock (_annonces) _annonces.Add((texte("fr"), texte("es"))); return Task.FromResult(1); },
                e => { lock (_renvois) _renvois.Add(e.Cle); return Task.FromResult(0); });
        }

        public void Dispose()
        {
            EvenementsDuJeu.PourLesTests(null);
            EvenementsDuJeu.CheminForce = null;
            ServiceEvenements.PourLesTests(null);
            TextesEvenements.CheminForce = null;
            ReglagesServeur.Remplacer(null);
        }

        private static string TrouverDepot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "datos", EvenementsDuJeu.Fichier))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("dépôt introuvable");
        }

        private static EvenementJeu Vulkania => EvenementsDuJeu.Trouver("vulkania")!;

        /// <summary>Un joueur de niveau 200 qui a fini 2515 ; les événements sont dits par qui on veut.</summary>
        private sealed class Faits : IQuestFacts
        {
            public Func<int, bool?> WE { get; init; } = _ => null;
            public Func<int, bool?> Sc { get; init; } = _ => null;
            public int Level => 200;
            public long MapId => 0;
            public bool Finished(int questId) => questId == 2515;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
            public bool? WorldEventActive(int worldEventId) => WE(worldEventId);
            public bool? StaticCriterion(int criterionId) => Sc(criterionId);
            public long? HeldItems(int itemId) => 0;
        }

        // ─── Le calendrier ──────────────────────────────────────────────────────────

        [Fact]
        public void Le_calendrier_se_lit_en_plages_nouvel_an_et_rotation()
        {
            Assert.Equal("07-01..08-31", CalendrierEvenement.Normaliser(" 7-1..8-31 "));
            Assert.Equal("", CalendrierEvenement.Normaliser("jamais"));
            Assert.Equal("toujours", CalendrierEvenement.Normaliser("Toujours"));
            Assert.Equal("rotation:7:1/3", CalendrierEvenement.Normaliser("rotation:7:1/3"));
            Assert.Null(CalendrierEvenement.Normaliser("07-01..13-31"));
            Assert.Null(CalendrierEvenement.Normaliser("02-30..03-01"));
            Assert.Null(CalendrierEvenement.Normaliser("rotation:7:3/3"));
            Assert.Null(CalendrierEvenement.Normaliser("l'été"));

            Assert.True(CalendrierEvenement.Ouvert("07-01..08-31", new DateTime(2026, 7, 1)));
            Assert.True(CalendrierEvenement.Ouvert("07-01..08-31", new DateTime(2026, 8, 31, 23, 59, 0)));
            Assert.False(CalendrierEvenement.Ouvert("07-01..08-31", new DateTime(2026, 9, 1)));
            Assert.False(CalendrierEvenement.Ouvert("07-01..08-31", new DateTime(2026, 11, 30)));
            Assert.True(CalendrierEvenement.Ouvert("12-15..01-05", new DateTime(2027, 1, 3)));
            Assert.True(CalendrierEvenement.Ouvert("12-15..01-05", new DateTime(2026, 12, 20)));
            Assert.False(CalendrierEvenement.Ouvert("12-15..01-05", new DateTime(2026, 6, 20)));
            Assert.False(CalendrierEvenement.Ouvert("", new DateTime(2026, 7, 14)));
            Assert.True(CalendrierEvenement.Ouvert("toujours", new DateTime(2026, 7, 14)));
            Assert.Null(CalendrierEvenement.Ouvert("n'importe quoi", new DateTime(2026, 7, 14)));

            // Rotation d'une semaine sur trois cases depuis le lundi 5 janvier 2026 : une seule saison ouverte à la fois,
            // et avant l'origine aussi.
            foreach (var jour in new[] { new DateTime(2026, 1, 5), new DateTime(2026, 1, 12), new DateTime(2026, 11, 30), new DateTime(2025, 12, 31) })
                Assert.Equal(1, Enumerable.Range(0, 3).Count(r => CalendrierEvenement.Ouvert($"rotation:7:{r}/3", jour) == true));
            Assert.True(CalendrierEvenement.Ouvert("rotation:7:0/3", new DateTime(2026, 1, 11)));
            Assert.True(CalendrierEvenement.Ouvert("rotation:7:1/3", new DateTime(2026, 1, 12)));
            Assert.True(CalendrierEvenement.Ouvert("rotation:7:2/3", new DateTime(2026, 1, 4)));
        }

        // ─── Le catalogue ───────────────────────────────────────────────────────────

        [Fact]
        public void Le_catalogue_porte_vulkania_et_les_saisons_mesurees_dans_le_client()
        {
            var v = Vulkania;
            Assert.Equal(15, v.CalendrierClient);
            Assert.Equal(new[] { 979 }, v.Statiques);
            Assert.Equal(new[] { 50 }, v.Regions);
            Assert.Equal("07-01..08-31", v.Calendrier);
            Assert.Equal(68420098, v.CarteRenvoi);
            Assert.Equal("Vulkania", v.Nom("fr"));
            Assert.True(v.Couvre(new Lieu(762, 50)));
            Assert.False(v.Couvre(new Lieu(1, 0)));

            Assert.Equal(new[] { 229, 254 }, EvenementsDuJeu.Trouver("osavora_chasse")!.WorldEvents);
            var tousLesWE = EvenementsDuJeu.Catalogue.SelectMany(e => e.WorldEvents).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { 228, 229, 230, 252, 254, 255 }, tousLesWE);
        }

        // ─── L'état, le staff et la commande ────────────────────────────────────────

        [Fact]
        public async Task Vulkania_suit_son_calendrier_et_le_staff_le_force()
        {
            Assert.False(EvenementsDuJeu.Ouvert(Vulkania));            // 30 novembre
            Assert.False(EvenementsDuJeu.Statique(979));
            Assert.Null(EvenementsDuJeu.Statique(702));                 // pas un événement : laissé passer, comme avant

            _maintenant = new DateTime(2026, 7, 14, 12, 0, 0, DateTimeKind.Utc);
            Assert.True(EvenementsDuJeu.Statique(979));

            _maintenant = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);
            Assert.Equal("", await EvenementsDuJeu.ChangerAsync("vulkania", "ouvrir", "essai"));
            Assert.True(EvenementsDuJeu.Statique(979));
            Assert.Equal("vulkania=ouvert", ReglagesServeur.Valeur(ReglagesEvenementsJeu.Forces));
            Assert.Equal("", await EvenementsDuJeu.ChangerAsync("Vulkania", "fermer", "essai"));
            Assert.False(EvenementsDuJeu.Statique(979));
            Assert.Equal("", await EvenementsDuJeu.ChangerAsync("vulkania", "auto", "essai"));
            Assert.Equal("", ReglagesServeur.Valeur(ReglagesEvenementsJeu.Forces));

            Assert.Contains("inconnu", await EvenementsDuJeu.ChangerAsync("pandala", "ouvrir", "essai"));

            // Le réglage du calendrier remplace celui du fichier.
            Assert.True(ReglagesServeur.Actuel.Changer(ReglagesEvenementsJeu.Calendriers, "vulkania=11-01..12-31", "essai").Ok);
            Assert.True(EvenementsDuJeu.Statique(979));
            Assert.False(ReglagesServeur.Actuel.Changer(ReglagesEvenementsJeu.Calendriers, "vulkania=l'été", "essai").Ok);

            // Coupé : comme avant, rien de jugé.
            Assert.True(ReglagesServeur.Actuel.Changer(ReglagesEvenementsJeu.Actif, "non", "essai").Ok);
            Assert.Null(EvenementsDuJeu.Statique(979));
            Assert.Null(EvenementsDuJeu.Bloque(new Lieu(1, 0), new Lieu(762, 50)));
        }

        [Fact]
        public async Task Ouvrir_et_fermer_se_disent_au_journal_en_jeu_et_ramenent_les_joueurs()
        {
            var journal = new StringWriter();
            var avant = Console.Out;
            Console.SetOut(TextWriter.Synchronized(journal));
            try
            {
                await EvenementsDuJeu.SurveillerAsync(_maintenant);           // premier tour : noté, pas annoncé
                Assert.Empty(_annonces);
                Assert.Contains("vulkania", _renvois);                        // fermé, avec une zone : on ramène qui y est
                _renvois.Clear();

                Assert.Equal("", await EvenementsDuJeu.ChangerAsync("vulkania", "ouvrir", "essai"));
                Assert.Contains("[Événements] Vulkania commence (forcé par le staff).", journal.ToString());
                Assert.Contains(_annonces, a => a.Fr == "🎉 Vulkania commence !" && a.Es == "🎉 ¡Empieza Vulkania!");
                Assert.DoesNotContain("vulkania", _renvois);

                Assert.Equal("", await EvenementsDuJeu.ChangerAsync("vulkania", "fermer", "essai"));
                Assert.Contains("[Événements] Vulkania se termine (forcé par le staff).", journal.ToString());
                Assert.Contains(_annonces, a => a.Fr == "Vulkania est terminé. À la prochaine !");
                Assert.Contains("vulkania", _renvois);

                // Rendu au calendrier en novembre : il reste fermé, rien de plus n'est annoncé.
                int dits = _annonces.Count;
                Assert.Equal("", await EvenementsDuJeu.ChangerAsync("vulkania", "auto", "essai"));
                Assert.Equal(dits, _annonces.Count);

                // Le 1er juillet, le calendrier l'ouvre seul.
                _maintenant = new DateTime(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc);
                await EvenementsDuJeu.SurveillerAsync(_maintenant);
                Assert.Contains("[Événements] Vulkania commence (calendrier « 07-01..08-31 »).", journal.ToString());
            }
            finally
            {
                Console.SetOut(avant);
            }
        }

        [Fact]
        public void La_zone_de_vulkania_est_fermee_hors_dates_sauf_pour_qui_est_deja_dedans()
        {
            var madrestam = new Lieu(1, 0);
            var port = new Lieu(762, 50);
            Assert.True(EvenementsDuJeu.GardeDesZones);
            Assert.Equal("vulkania", EvenementsDuJeu.Bloque(madrestam, port)?.Cle);
            Assert.Null(EvenementsDuJeu.Bloque(port, new Lieu(771, 50)));     // déjà sur l'archipel : il bouge et repart
            Assert.Null(EvenementsDuJeu.Bloque(port, madrestam));
            Assert.Null(EvenementsDuJeu.Bloque(madrestam, new Lieu(10, 0)));

            _maintenant = new DateTime(2026, 8, 15, 12, 0, 0, DateTimeKind.Utc);
            Assert.Null(EvenementsDuJeu.Bloque(madrestam, port));
            Assert.Equal("Vulkania est fermé en ce moment : revenez pendant l'événement.",
                TextesEvenements.Get("fr", "evenement_jeu.zone_fermee", Vulkania.Nom("fr")));
        }

        [Fact]
        public async Task La_commande_evenement_dit_l_etat_et_le_change()
        {
            var commande = RegistreCommandesJeu.Trouver(".evenement");
            Assert.NotNull(commande);
            Assert.Equal("evenements.gerer", commande!.Droit);
            Assert.Same(commande, RegistreCommandesJeu.Trouver(".event"));

            var dit = new List<string>();
            ContexteCommande C(string args) => new(null!, ".evenement", args, 7, 0, "fr", s => { dit.Add(s); return Task.CompletedTask; });

            await commande.Traiter(C(""));
            Assert.Contains("Vulkania (vulkania) : fermé, calendrier « 07-01..08-31 ».", dit.Last());
            await commande.Traiter(C("ouvrir vulkania"));
            Assert.Equal("Vulkania (vulkania) : ouvert, forcé par le staff.", dit.Last());
            Assert.True(EvenementsDuJeu.Statique(979));
            await commande.Traiter(C("ouvrir"));
            Assert.StartsWith("Événements du jeu : .evenement", dit.Last());
            await commande.Traiter(C("bouger vulkania"));
            Assert.StartsWith("Pas fait : Événements du jeu", dit.Last());
            await commande.Traiter(C("auto vulkania"));
            Assert.Equal("Vulkania (vulkania) : fermé, calendrier « 07-01..08-31 ».", dit.Last());
        }

        [Fact]
        public void Le_modele_du_panel_ouvre_puis_rend_au_calendrier()
        {
            var modele = ModelesEvenements.Trouver(ModeleEvenementJeu.CleModele);
            Assert.NotNull(modele);
            Assert.Equal("bonus_taux", ModelesEvenements.Tous[0].Cle);

            var (refus, erreur) = modele!.Verifier(new Dictionary<string, string> { ["evenement"] = "pandala" });
            Assert.Null(refus);
            Assert.Contains("vulkania", erreur);
            var (propres, _) = modele.Verifier(new Dictionary<string, string> { ["evenement"] = " Vulkania " });
            Assert.Equal("vulkania", propres!["evenement"]);
            Assert.Equal("Vulkania ouvert", modele.Resume("fr", propres));

            var e = new EvenementServeur(3, ModeleEvenementJeu.CleModele, "Vulkania", JsonSerializer.Serialize(propres), _maintenant, _maintenant.AddHours(2),
                                          true, EtatEvenement.EnCours, _maintenant, "essai", null, "");
            modele.Commencer(e, _maintenant, "planificateur");
            Assert.True(EvenementsDuJeu.Statique(979));
            modele.Terminer(e, _maintenant, "planificateur");
            Assert.False(EvenementsDuJeu.Statique(979));
        }

        // ─── Les critères WE et Sc des quêtes ───────────────────────────────────────

        /// <summary>Quête 2525 du client : une des saisons d'Osavora (WE=229 ou son « perturbé » 254) doit être ouverte.</summary>
        private const string Quete2525 = "PL>179&Qf=2515&(WE=229|WE=254)&(DD>7,31745|PO!31745)";

        [Fact]
        public void Une_quete_WE_ne_se_prend_que_si_sa_saison_est_ouverte()
        {
            Assert.True(QuestCriterion.Judge(Quete2525, new Faits { WE = id => id == 229 }).Met);
            Assert.True(QuestCriterion.Judge(Quete2525, new Faits { WE = id => id == 254 }).Met);
            var fermee = QuestCriterion.Judge(Quete2525, new Faits { WE = _ => false });
            Assert.False(fermee.Met);
            Assert.DoesNotContain(fermee.Skipped, s => s.StartsWith("WE", StringComparison.Ordinal));

            // Personne ne sait (outils, réglage coupé) : laissé passer et dit, comme avant.
            var inconnue = QuestCriterion.Judge(Quete2525, new Faits());
            Assert.True(inconnue.Met);
            Assert.Contains("WE=229", inconnue.Skipped);

            Assert.False(QuestCriterion.Judge("WE!229", new Faits { WE = _ => true }).Met);
        }

        [Fact]
        public void Une_quete_Sc_suit_l_evenement_du_serveur()
        {
            // « Prise de sang » (1566) : Sc=979&PL>99 ; « Premier Contact » (724) : BT=1&Sc=979.
            Assert.True(QuestCriterion.Judge("Sc=979&PL>99", new Faits { Sc = id => id == 979 }).Met);
            Assert.False(QuestCriterion.Judge("Sc=979&PL>99", new Faits { Sc = _ => false }).Met);
            Assert.True(QuestCriterion.Judge("PL>149&Sc=702", new Faits { Sc = _ => null }).Met);
        }

        [Fact]
        public async Task Les_saisons_d_osavora_tournent_et_jugent_les_quetes_2525_a_2528()
        {
            var faits = new Faits { WE = EvenementsDuJeu.WorldEvent, Sc = EvenementsDuJeu.Statique };
            // Le 30 novembre 2026 : 47 semaines depuis le 5 janvier, case 47 % 3 = 2 : la saison du Repos (230, 255).
            Assert.True(EvenementsDuJeu.WorldEvent(230));
            Assert.False(EvenementsDuJeu.WorldEvent(229));
            Assert.False(QuestCriterion.Judge(Quete2525, faits).Met);
            Assert.True(QuestCriterion.Judge("PL>179&Qf=2515&Qf=2516&(WE=230|WE=255)", new Faits
            {
                WE = EvenementsDuJeu.WorldEvent,
            }).Met == false);   // 2516 pas finie : refusée pour une autre raison

            Assert.Equal("", await EvenementsDuJeu.ChangerAsync("osavora_chasse", "ouvrir", "essai"));
            Assert.True(QuestCriterion.Judge(Quete2525, faits).Met);
            Assert.Equal("", await EvenementsDuJeu.ChangerAsync("osavora_chasse", "fermer", "essai"));
            Assert.False(QuestCriterion.Judge(Quete2525, faits).Met);
        }

        // ─── L'accès : le capitaine Jeanne Heuway ───────────────────────────────────

        [Fact]
        public void Le_capitaine_emmene_de_madrestam_a_vulkania_et_ramene()
        {
            string depot = TrouverDepot();
            using var dialogues = JsonDocument.Parse(File.ReadAllText(Path.Combine(depot, "content", "npcs", "dialogues.json")));
            var capitaine = dialogues.RootElement.GetProperty("dialogues").EnumerateArray()
                .Where(d => d.GetProperty("npc").GetInt32() == 1452)
                .ToDictionary(d => d.GetProperty("map").GetInt64(),
                              d => d.GetProperty("lines")[0].GetProperty("choices").EnumerateArray()
                                    .Where(c => c.TryGetProperty("teleport", out _)).Select(c => c.GetProperty("teleport").GetInt64()).Single());
            Assert.Equal(76287498, capitaine[68420098]);
            Assert.Equal(68420098, capitaine[76287498]);

            using var spawns = JsonDocument.Parse(File.ReadAllText(Path.Combine(depot, "content", "npcs", "spawns.json")));
            Assert.Contains(spawns.RootElement.GetProperty("spawns").EnumerateArray(),
                s => s.GetProperty("npc").GetInt32() == 1452 && s.GetProperty("map").GetInt64() == 68420098);
        }
    }
}

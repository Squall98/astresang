using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Quests;
using Xunit;
using Xunit.Abstractions;
using QuestsServeur = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-43 : les 43 quêtes à vagues se prennent chez leur donneur et se finissent.
    /// <c>datos/meca-donjon/quetes/prise.json</c> dit qui les donne, quelles quêtes d'avant ne se
    /// jouent pas ici, et quels objectifs le serveur ne voit pas ; le banc les joue toutes avec le
    /// vrai catalogue, en ne faisant à la place du joueur que ce que le serveur sait fermer.
    /// </summary>
    public class PriseQuetesAVaguesTests
    {
        private readonly ITestOutputHelper _sortie;
        public PriseQuetesAVaguesTests(ITestOutputHelper sortie) => _sortie = sortie;

        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static readonly Lazy<Dictionary<int, Vagues.PriseDeQuete>> Prises =
            new(() => Vagues.ChargerPrises(Path.Combine(Depot(), "datos", "meca-donjon", "quetes", "prise.json")));

        private static readonly Lazy<List<Vagues.CombatDeQuete>> Combats =
            new(() => Vagues.ChargerQuetes(Path.Combine(Depot(), "datos", "meca-donjon", "quetes")));

        private static bool Catalogue => File.Exists(Paths.QuestsJson);

        [Fact]
        public void Les_43_quetes_ont_un_donneur_et_une_reponse()
        {
            Assert.Equal(43, Prises.Value.Count);
            Assert.Equal(Combats.Value.Select(c => c.Quete).Distinct().OrderBy(q => q), Prises.Value.Keys.OrderBy(q => q));
            foreach (var p in Prises.Value.Values)
            {
                Assert.NotEmpty(p.Donneurs);
                foreach (var d in p.Donneurs)
                {
                    Assert.True(d.Pnj > 0 && d.Carte > 0 && d.Reponse > 0, $"quête {p.Quete}");
                }
            }
        }

        [Fact]
        public void Le_fichier_de_prise_n_est_pas_lu_comme_une_fiche_de_combat()
        {
            Assert.Equal(47, Combats.Value.Count);
        }

        [Fact]
        public void On_passe_dans_l_ordre_jusqu_au_premier_objectif_que_le_serveur_sait_fermer()
        {
            var aPasser = new HashSet<int> { 1, 2, 4, 6 };
            Assert.Equal(new[] { 1, 2 }, Vagues.APasserMaintenant(new[] { 1, 2, 3, 4, 5, 6 }, new HashSet<int>(), aPasser));
            Assert.Equal(new[] { 4 }, Vagues.APasserMaintenant(new[] { 1, 2, 3, 4, 5, 6 }, new HashSet<int> { 1, 2, 3 }, aPasser));
            Assert.Empty(Vagues.APasserMaintenant(new[] { 1, 2, 3, 4, 5, 6 }, new HashSet<int> { 1, 2 }, aPasser));
            Assert.Equal(new[] { 6 }, Vagues.APasserMaintenant(new[] { 1, 2, 3, 4, 5, 6 }, new HashSet<int> { 1, 2, 3, 4, 5 }, aPasser));
        }

        [Fact]
        public void Un_objectif_ferme_par_un_combat_n_est_jamais_passe()
        {
            foreach (var c in Combats.Value)
                foreach (int o in c.Objectifs)
                    Assert.DoesNotContain(o, Prises.Value[c.Quete].APasser);
        }

        [Fact]
        public void Sans_le_reglage_une_quete_dont_celle_d_avant_ne_se_joue_pas_ne_se_prend_pas()
        {
            if (!Catalogue) return;
            var book = new QuestCatalogue();
            var log = new QuestLog(book, () => 200, () => 0);
            Assert.False(log.CanStart(2534, out _));   // Qf=2515

            log.FactsFor = q => new QuestsServeur.FaitsSansQuetesDAvant(log, Prises.Value[2534].QuetesDAvantLevees, book);
            Assert.True(log.CanStart(2534, out _));
        }

        [Fact]
        public void Une_quete_d_avant_qui_est_elle_meme_a_vagues_reste_demandee()
        {
            if (!Catalogue) return;
            // Cultures et turpitudes (2487) demande Les derniers d'entre nous (2486) et Par ce serment (2408).
            Assert.Contains(2486, Prises.Value.Keys);
            Assert.DoesNotContain(2486, Prises.Value[2487].QuetesDAvantLevees);
            var book = new QuestCatalogue();
            var log = new QuestLog(book, () => 200, () => 0);
            log.FactsFor = q => Prises.Value.TryGetValue(q, out var p)
                ? new QuestsServeur.FaitsSansQuetesDAvant(log, p.QuetesDAvantLevees, book, p.SuccesLeves) : null;
            Assert.False(log.CanStart(2487, out _));
        }

        /// <summary>
        /// Le banc : chaque quête prise au niveau 200, puis jouée en ne fermant à la place du joueur
        /// que ce que le serveur voit lui-même (parler, apporter, découvrir, battre, le combat à
        /// vagues) ; tout le reste doit passer seul, dans l'ordre. Chacune doit finir.
        /// </summary>
        [Fact]
        public void Banc_les_43_quetes_se_prennent_et_se_finissent()
        {
            if (!Catalogue) return;
            var book = new QuestCatalogue();
            var log = new QuestLog(book, () => 200, () => 0);
            log.FactsFor = q => Prises.Value.TryGetValue(q, out var p)
                ? new QuestsServeur.FaitsSansQuetesDAvant(log, p.QuetesDAvantLevees, book, p.SuccesLeves) : null;

            // Dans l'ordre des quêtes d'avant gardées : une quête à vagues qui en demande une autre la suit.
            var restantes = new List<int>(Prises.Value.Keys.OrderBy(q => q));
            var finies = new List<string>();
            int tours = 0;
            while (restantes.Count > 0 && tours++ < 10)
            {
                foreach (int quete in restantes.ToList())
                {
                    if (log.Run(quete) == null)   // lot 7 : déjà prise pendant l'objectif d'une autre (Qo=)
                    {
                        if (!log.CanStart(quete, out _)) continue;
                        Assert.NotNull(log.Start(quete));
                    }
                    var prise = Prises.Value[quete];
                    int parLeJoueur = 0, passes = 0;
                    for (int garde = 0; garde < 500; garde++)
                    {
                        var run = log.Run(quete)!;
                        if (run.Finished) break;
                        var etape = book.Step(run.StepId)!;
                        var ids = etape.Objectives.Select(o => o.Id).ToList();
                        var passer = Vagues.APasserMaintenant(ids, run.Done, prise.APasser);
                        if (passer.Count > 0)
                        {
                            foreach (int o in passer) log.Tick(quete, o);
                            passes += passer.Count;
                            continue;
                        }
                        // Le prochain que le serveur sait fermer : le joueur le fait.
                        var suivant = etape.Objectives.First(o => !run.Done.Contains(o.Id));
                        Assert.DoesNotContain(suivant.Id, prise.APasser);
                        // Étape D1b-235 (lot 7) : une quête qui ne se prend que pendant cet objectif (Qo=, 2012 pendant
                        // l'objectif 14272 de 2011) : le joueur la prend avant de le faire.
                        foreach (int autre in restantes)
                            if (autre != quete && log.Run(autre) == null && log.CanStart(autre, out _)) log.Start(autre);
                        var avant = run.Done.Count;
                        log.Tick(quete, suivant.Id, suivant.Needed);
                        Assert.True(log.Run(quete)!.Finished || log.Run(quete)!.Done.Count > avant || log.Run(quete)!.StepId != etape.Id,
                                    $"quête {quete} bloquée sur l'objectif {suivant.Id}");
                        parLeJoueur++;
                    }
                    Assert.True(log.Run(quete)!.Finished, $"quête {quete} pas finie");
                    finies.Add($"{quete} {book.Of(quete)?.Name} : {parLeJoueur} par le joueur, {passes} passés");
                    restantes.Remove(quete);
                }
            }
            foreach (var f in finies) _sortie.WriteLine(f);
            Assert.True(restantes.Count == 0, "jamais prises : " + string.Join(", ", restantes));
        }
    }
}

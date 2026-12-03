using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Content
{
    /// <summary>
    /// Étape D1b-235 : les objectifs-repères des quêtes de camp Kohrog / Lantamaï (datos/quetes_camps.json),
    /// contre le vrai catalogue.
    /// </summary>
    public class QuetesDeCampTests
    {
        private const int Kohrog = 934, Lantamai = 935;
        private const long CarteFranklin = 76284416, CarteElmouth = 76286989;

        private static string Fichier => Paths.Resolve("quetes_camps.json");
        private static bool Available => File.Exists(Paths.QuestsJson) && File.Exists(Fichier);

        private static QuestLog Journal(int niveau, long carte, int camp, out QuestCatalogue book)
        {
            book = new QuestCatalogue();
            var log = new QuestLog(book, () => niveau, () => carte);
            if (camp != 0) log.Restore(camp, 0, null, true);
            return log;
        }

        [Fact]
        public void Le_fichier_couvre_les_quatorze_quetes_et_ses_objectifs_sont_dans_leur_etape()
        {
            if (!Available) return;

            var livre = QuetesDeCamp.Lire(Fichier);
            var book = new QuestCatalogue();
            Assert.Equal(new[] { Kohrog, Lantamai }, livre.Camps);
            Assert.Equal(new[] { 926, 927, 928, 929, 930, 931, 932, 933, 937, 2457, 2458, 2459, 2460, 2461 },
                         livre.Regles.Select(r => r.Quete).ToArray());

            foreach (var regle in livre.Regles)
            {
                var quete = book.Of(regle.Quete);
                Assert.NotNull(quete);
                var ids = quete!.Steps.SelectMany(s => s.Objectives).ToDictionary(o => o.Id);
                Assert.True(ids.ContainsKey(regle.Repere), $"repère {regle.Repere} hors de la quête {regle.Quete}");
                Assert.Equal(0, ids[regle.Repere].TypeId);   // texte libre, sans carte
                // L'objectif de Kohrog chez Franklin Gon (76284416), celui de Lantamaï chez Elmouth Arde (76286989).
                Assert.Equal(CarteFranklin, ids[regle.ParCamp[Kohrog]].MapId);
                Assert.Equal(CarteElmouth, ids[regle.ParCamp[Lantamai]].MapId);
            }
        }

        [Fact]
        public void Kohrog_ferme_le_repere_et_l_objectif_de_Lantamai_pas_le_sien()
        {
            if (!Available) return;

            var log = Journal(10, CarteFranklin, Kohrog, out var book);
            Assert.NotNull(log.Start(930));   // Gare aux krokilles juvéniles, chez Franklin Gon

            var aFermer = QuetesDeCamp.AFermer(log, book, QuetesDeCamp.Lire(Fichier));
            Assert.Equal(new[] { (930, 8617), (930, 8618) }, aFermer.OrderBy(x => x.Objectif).ToArray());
        }

        [Fact]
        public void Lantamai_ferme_le_repere_et_l_objectif_de_Kohrog_du_Kilukru()
        {
            if (!Available) return;

            var log = Journal(10, CarteElmouth, Lantamai, out var book);
            Assert.NotNull(log.Start(926));   // Kilukru pour touriste, chez Elmouth Arde

            var aFermer = QuetesDeCamp.AFermer(log, book, QuetesDeCamp.Lire(Fichier));
            Assert.Equal(new[] { (926, 5661), (926, 8631) }, aFermer.OrderBy(x => x.Objectif).ToArray());
        }

        [Fact]
        public void Sans_camp_rien_ne_se_ferme()
        {
            if (!Available) return;

            var log = Journal(10, CarteFranklin, 0, out var book);
            log.Restore(930, 1546, null, false);   // quête en cours sans camp : la condition l'interdit, on ne tranche pas

            Assert.Empty(QuetesDeCamp.AFermer(log, book, QuetesDeCamp.Lire(Fichier)));
        }

        [Fact]
        public void Une_fois_fermes_l_objectif_du_clan_finit_la_quete()
        {
            if (!Available) return;

            var log = Journal(10, CarteFranklin, Kohrog, out var book);
            Assert.NotNull(log.Start(930));
            var livre = QuetesDeCamp.Lire(Fichier);

            foreach (var (quete, objectif) in QuetesDeCamp.AFermer(log, book, livre))
                Assert.False(log.Tick(quete, objectif).QuestFinished);
            Assert.Empty(QuetesDeCamp.AFermer(log, book, livre));   // rien deux fois

            // Rapporter les sangs à Franklin Gon (8616, liaison « talk » du lot E) : la quête finit.
            Assert.True(log.Tick(930, 8616).QuestFinished);
            Assert.True(log.Finished(930));
        }

        [Fact]
        public void Les_deux_camps_finis_ne_tranchent_pas()
        {
            if (!Available) return;

            var log = Journal(10, CarteFranklin, Kohrog, out var book);
            log.Restore(Lantamai, 0, null, true);
            Assert.Equal(0, QuetesDeCamp.CampDe(log, QuetesDeCamp.Lire(Fichier)));
        }

        [Fact]
        public void Fichier_absent_aucune_regle()
        {
            var livre = QuetesDeCamp.Lire(Path.Combine(Path.GetTempPath(), "absent-quetes-camps-d1b235.json"));
            Assert.Empty(livre.Regles);
        }
    }
}

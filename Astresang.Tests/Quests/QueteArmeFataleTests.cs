using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-92 : la vraie quête « L'arme fatale » (1939). Le bloc de nécronyx brut se prend sur la
    /// pierre de [-10,-31], la poupée se finit en parlant à la Prêtresse de Sadida, les Sacrifices
    /// (effet 30) ferment leur objectif à l'usage, et la fin de quête apprend Nécronyx (9348).
    /// </summary>
    public class QueteArmeFataleTests
    {
        private const int Quete = 1939;
        private const int Etape = 2579;
        private const long PierreCarte = 186908932;
        private const int PierreElement = 511912;
        private const long DomaineDesDieux = 188220416;

        // ── Les liaisons de content/quests/objectives.json ─────────────────────────────────────

        [Fact]
        public void La_pierre_de_moins10_moins31_donne_le_bloc_de_necronyx_brut()
        {
            string fichier = Paths.ContentFile(QuestBindingContent.AuthoredFile);
            if (!File.Exists(fichier)) return;
            var book = QuestBindingContent.Load(fichier);

            var bloc = book.Of(13473);
            Assert.NotNull(bloc);
            Assert.Equal(Quete, bloc!.QuestId);
            Assert.Equal(QuestBindingKind.Click, bloc.Kind);
            Assert.Contains((PierreCarte, PierreElement), bloc.Elements);
            Assert.Contains((19396, 1), bloc.Gives);
            Assert.Contains(bloc, book.At(PierreCarte, PierreElement));
        }

        [Fact]
        public void La_poupee_se_finit_en_parlant_a_la_pretresse_de_sadida()
        {
            string fichier = Paths.ContentFile(QuestBindingContent.AuthoredFile);
            if (!File.Exists(fichier)) return;
            var poupee = QuestBindingContent.Load(fichier).Of(13484);

            Assert.NotNull(poupee);
            Assert.Equal(QuestBindingKind.Talk, poupee!.Kind);
            Assert.Equal(4208, poupee.NpcId);
            Assert.Equal(DomaineDesDieux, poupee.MapId);
            Assert.Contains((19397, 1), poupee.Gives);
        }

        [Fact]
        public void Les_deux_objectifs_lies_sont_du_texte_libre_de_l_etape_2579()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var step = new QuestCatalogue().Step(Etape);
            Assert.NotNull(step);
            Assert.Equal(Quete, step!.QuestId);
            foreach (int id in new[] { 13473, 13484, 13485, 13486, 13487, 13488 })
            {
                var o = step.Objectives.Single(x => x.Id == id);
                Assert.Equal(0, o.NpcId);   // type 0 : rien ne le fermait
            }
        }

        [Fact]
        public void La_pierre_est_le_seul_element_de_sa_carte()
        {
            string fichier = Path.Combine(Paths.Root, "datos", "interactive_elements.json");
            if (!File.Exists(fichier)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            Assert.True(doc.RootElement.TryGetProperty(PierreCarte.ToString(), out var elements));
            var ids = elements.EnumerateArray().Select(e => e.GetProperty("e").GetInt32()).ToList();
            Assert.Equal(new[] { PierreElement }, ids);
        }

        // ── Effet 30 : les Sacrifices ──────────────────────────────────────────────────────────

        [Fact]
        public void Un_sacrifice_ne_sert_que_si_son_objectif_attend()
        {
            var liste = new HashSet<int> { 13485 };

            Assert.Equal(1, EffetObjectifQuete.Prevoir(13485, liste, _ => true).Montant);
            Assert.Equal(0, EffetObjectifQuete.Prevoir(13485, liste, _ => false).Montant);   // pas en cours : reste
            // Hors liste (D1b-235) : l'objectif qui attend se ferme, mais l'objet reste dans le sac.
            Assert.Equal(1, EffetObjectifQuete.Prevoir(9999, liste, _ => true).Montant);
            Assert.True(EffetObjectifQuete.Prevoir(9999, liste, _ => true).Garde);
            Assert.Equal(0, EffetObjectifQuete.Prevoir(9999, liste, _ => false).Montant);    // hors liste, n'attend pas : rien
            Assert.Equal(0, EffetObjectifQuete.Prevoir(0, liste, _ => true).Montant);
            Assert.Equal(MessageJeu.PasLesConditions, EffetObjectifQuete.Prevoir(13485, liste, _ => false).SiRien);
        }

        [Fact]
        public void La_liste_des_objets_a_effet_30_tient_les_quatre_sacrifices()
        {
            string fichier = Path.Combine(Paths.Root, "datos", "objets_objectif_quete.json");
            if (!File.Exists(fichier)) return;
            var ids = EffetObjectifQuete.Lire(fichier);
            Assert.Equal(new[] { 9805, 13485, 13486, 13487, 13488 }, ids.OrderBy(i => i).ToArray());   // 9805 : la recette de la galette (D1b-127)
        }

        [Fact]
        public void Fichier_absent_aucun_objectif()
        {
            Assert.Empty(EffetObjectifQuete.Lire(Path.Combine(Path.GetTempPath(), "absent-d1b92.json")));
        }

        [Fact]
        public void L_effet_30_est_inscrit_au_registre()
        {
            Assert.NotNull(UsageObjets.Traitement(EffetObjectifQuete.FermeObjectif));
        }

        [Fact]
        public void La_quete_qui_attend_un_objectif_est_celle_de_l_etape_en_cours()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var cat = new QuestCatalogue();
            if (!cat.Ready) return;
            var log = new QuestLog(cat, () => 200, () => DomaineDesDieux);

            Assert.Equal(0, Astresang.Server.Managers.Quests.QueteQuiAttend(log, cat, 13485));      // quête pas prise

            log.Restore(Quete, Etape, null, false);
            Assert.Equal(Quete, Astresang.Server.Managers.Quests.QueteQuiAttend(log, cat, 13485));
            Assert.Equal(0, Astresang.Server.Managers.Quests.QueteQuiAttend(log, cat, 9656));       // objectif d'une autre quête

            log.Tick(Quete, 13485);
            Assert.Equal(0, Astresang.Server.Managers.Quests.QueteQuiAttend(log, cat, 13485));      // déjà fait : le sacrifice reste
        }

        // ── Le sort de fin de quête ────────────────────────────────────────────────────────────

        [Fact]
        public void L_arme_fatale_apprend_necronyx_en_finissant()
        {
            string fichier = Path.Combine(Paths.Root, "datos", "sorts_de_quetes.json");
            if (!File.Exists(fichier)) return;
            var fins = SortsDeQuetes.Lire(fichier).Where(f => f.Quete == Quete).ToList();
            Assert.Single(fins);
            Assert.Equal(9348, fins[0].Sort);
        }

        [Fact]
        public void Sorts_de_quetes_absent_ou_illisible_aucun_sort()
        {
            Assert.Empty(SortsDeQuetes.Lire(Path.Combine(Path.GetTempPath(), "absent-d1b92-sorts.json")));
            string casse = Path.Combine(Path.GetTempPath(), $"casse-d1b92-{System.Guid.NewGuid():N}.json");
            File.WriteAllText(casse, "{ pas du json");
            try { Assert.Empty(SortsDeQuetes.Lire(casse)); }
            finally { File.Delete(casse); }
        }

        // ── Les PNJ ────────────────────────────────────────────────────────────────────────────

        [Fact]
        public void La_deesse_feca_est_posee_la_ou_la_colere_des_dieux_l_attend()
        {
            string fichier = Paths.ContentFile("npcs/spawns.json");
            if (!File.Exists(fichier) || !File.Exists(Paths.QuestsJson)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            var feca = doc.RootElement.GetProperty("spawns").EnumerateArray()
                .Where(s => s.GetProperty("npc").GetInt32() == 4209).ToList();
            Assert.Single(feca);

            var objectif = new QuestCatalogue().Of(1938)!.Steps.SelectMany(s => s.Objectives).Single(o => o.Id == 13490);
            Assert.Equal(4209, objectif.NpcId);
            Assert.Equal(objectif.MapId, feca[0].GetProperty("map").GetInt64());
        }

        [Fact]
        public void Gobanos_donne_la_quete_sur_la_ligne_que_declare_son_etape()
        {
            string fichier = Paths.ContentFile("npcs/dialogues.json");
            if (!File.Exists(fichier)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            var gobanos = doc.RootElement.GetProperty("dialogues").EnumerateArray()
                .Single(t => t.GetProperty("npc").GetInt32() == 4199);
            var ligne = gobanos.GetProperty("lines").EnumerateArray()
                .Single(l => l.GetProperty("choices").EnumerateArray()
                    .Any(c => c.TryGetProperty("startsQuest", out var q) && q.GetInt32() == Quete));
            Assert.Equal(30122, ligne.GetProperty("message").GetInt64());
        }
    }
}

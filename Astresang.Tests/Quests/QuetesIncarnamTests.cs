using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-127 (P1-01) : la première quête se bloquait au zaap, et toute sa famille avec elle.
    /// Chaque objectif des quêtes d'Incarnam a quelque chose qui le ferme, et ce quelque chose existe.
    /// </summary>
    public class QuetesIncarnamTests
    {
        private const int CategorieIncarnam = 19;

        /// <summary>« Réponses à tout » se joue dans le Temple Céleste, hors du départ (« Incarnam sans tutoriel »).</summary>
        private const int ReponsesATout = 1631;

        /// <summary>« La fin du règne » : catégorie Krosmoz, mais donnée et jouée à Incarnam.</summary>
        private const int LaFinDuRegne = 826;

        private const long CarteTernette = 154010371;
        private const long CarteDuZaap = 153879813;
        private const int ElementDuZaap = 538794;
        private const long CarteDuPortail = 153880835;
        private const int Portail = 4398;
        private const int TonneauPresDuPortail = 509478;
        private const long GrilleDeLAntre = 153881088;
        private const int DessinDesVestiges = 32613;

        private static readonly int[] TypesQueLeMoteurFerme =
        {
            1, QuestCatalogue.ShowItems, QuestCatalogue.BringItems, 9, 12,
            QuestCatalogue.BeatInOneFight, QuestCatalogue.BeatAnywhere, QuestCatalogue.BeatOnMap,
            QuestCatalogue.CraftItem,
        };

        private static QuestBindingBook Liaisons()
            => QuestBindingContent.Load(Paths.ContentFile(QuestBindingContent.AuthoredFile));

        private static QuestSupplements Complements()
            => QuestSupplements.Load(Paths.ContentFile(QuestSupplements.AuthoredFile));

        private static List<Vagues.CombatDeQuete> Combats() => Vagues.ChargerQuetes(Vagues.DossierDesCombatsSimples);

        private static List<Quest> QuetesDIncarnam(QuestCatalogue cat)
            => cat.All().Where(q => (q.CategoryId == CategorieIncarnam && q.Id != ReponsesATout) || q.Id == LaFinDuRegne).ToList();

        private static Dictionary<long, List<(int Element, int Dessin)>> Elements()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Paths.Root, "datos", "interactive_elements.json")));
            var cartes = new Dictionary<long, List<(int, int)>>();
            foreach (var carte in doc.RootElement.EnumerateObject())
            {
                if (!long.TryParse(carte.Name, out long id) || carte.Value.ValueKind != JsonValueKind.Array) continue;
                cartes[id] = carte.Value.EnumerateArray()
                    .Select(e => (e.GetProperty("e").GetInt32(), e.GetProperty("g").GetInt32())).ToList();
            }
            return cartes;
        }

        // ── Toute la famille ──────────────────────────────────────────────────────────────────

        [Fact]
        public void Chaque_objectif_des_quetes_d_Incarnam_a_de_quoi_se_fermer()
        {
            var cat = new QuestCatalogue();
            Assert.True(cat.Ready);
            var liaisons = Liaisons();
            var complements = Complements();
            var parUsage = EffetObjectifQuete.Lire(Path.Combine(Paths.Root, "datos", "objets_objectif_quete.json"));
            var parCombat = Combats().SelectMany(c => c.Objectifs).ToHashSet();
            var quetes = QuetesDIncarnam(cat);
            Assert.True(quetes.Count >= 20);

            var sansRien = new List<string>();
            foreach (var quete in quetes)
                foreach (var objectif in quete.Steps.SelectMany(s => s.Objectives))
                {
                    bool ferme = parCombat.Contains(objectif.Id)
                                 || TypesQueLeMoteurFerme.Contains(objectif.TypeId)
                                 || parUsage.Contains(objectif.Id)
                                 || complements.DiscoverMapOf(objectif) != 0;
                    var lien = liaisons.Of(objectif.Id);
                    if (lien != null)
                    {
                        ferme |= lien.Kind switch
                        {
                            QuestBindingKind.Click => lien.Elements.Count > 0,
                            QuestBindingKind.Talk => lien.NpcId != 0,
                            QuestBindingKind.Enter => lien.MapId != 0,
                            QuestBindingKind.Beat => lien.MonsterId != 0,
                            _ => false,
                        };
                    }
                    if (!ferme) sansRien.Add($"quête {quete.Id}, objectif {objectif.Id}");
                }

            Assert.Empty(sansRien);
        }

        [Fact]
        public void Chaque_element_lie_est_vraiment_sur_sa_carte()
        {
            var cat = new QuestCatalogue();
            var liaisons = Liaisons();
            var elements = Elements();
            foreach (var objectif in QuetesDIncarnam(cat).SelectMany(q => q.Steps).SelectMany(s => s.Objectives))
            {
                var lien = liaisons.Of(objectif.Id);
                if (lien == null) continue;
                foreach (var (carte, element) in lien.Elements)
                    Assert.Contains(elements[carte], e => e.Element == element);
            }
        }

        [Fact]
        public void Chaque_PNJ_demande_est_pose_sur_la_carte_de_son_objectif()
        {
            var cat = new QuestCatalogue();
            var liaisons = Liaisons();
            var poses = NpcSpawnContent.Load(Paths.WorldNpcsJson, Paths.ContentFile(NpcSpawnContent.AuthoredFile),
                                             null, Paths.WorldNpcsDerivedJson).Values
                                       .Select(p => (p.MapId, p.NpcId)).ToHashSet();

            var absents = new List<string>();
            foreach (var objectif in QuetesDIncarnam(cat).SelectMany(q => q.Steps).SelectMany(s => s.Objectives))
            {
                if (objectif.NpcId != 0 && objectif.MapId != 0 && !poses.Contains((objectif.MapId, objectif.NpcId)))
                    absents.Add($"objectif {objectif.Id}, PNJ {objectif.NpcId}, carte {objectif.MapId}");

                var lien = liaisons.Of(objectif.Id);
                // Le portail (4398) est posé par l'étape D1b-132, qui a la sortie d'Incarnam.
                if (lien != null && lien.Kind == QuestBindingKind.Talk && lien.NpcId != Portail
                    && !poses.Contains((lien.MapId, lien.NpcId)))
                    absents.Add($"objectif {objectif.Id}, PNJ lié {lien.NpcId}, carte {lien.MapId}");
            }
            Assert.Empty(absents);
        }

        [Fact]
        public void Les_arbres_des_PNJ_n_emploient_que_les_phrases_et_les_reponses_de_leur_modele()
        {
            if (!File.Exists(Paths.WorldDb)) return;
            using var cx = new SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly");
            cx.Open();
            using var json = JsonDocument.Parse(File.ReadAllText(Paths.ContentFile("npcs/dialogues.json")));
            var corriges = new HashSet<int> { 2904, 2908, 2894, 2911, 2898, 2938, 4360, 1513 };
            int vus = 0;
            foreach (var arbre in json.RootElement.GetProperty("dialogues").EnumerateArray())
            {
                int pnj = arbre.GetProperty("npc").GetInt32();
                if (!corriges.Contains(pnj)) continue;
                using var q = cx.CreateCommand();
                q.CommandText = "SELECT Data FROM NpcTemplates WHERE Id = $id;";
                q.Parameters.AddWithValue("$id", pnj);
                if (q.ExecuteScalar() is not string data) continue;
                using var modele = JsonDocument.Parse(data);
                HashSet<long> Ids(string cle) => modele.RootElement.GetProperty(cle).GetProperty("Array").EnumerateArray()
                    .Select(v => v.GetProperty("values").GetProperty("Array")[0].GetInt64()).ToHashSet();
                var phrases = Ids("dialogMessages");
                var reponses = Ids("dialogReplies");

                var lignes = arbre.GetProperty("lines").EnumerateArray().ToList();
                var ecrites = lignes.Select(l => l.GetProperty("message").GetInt64()).ToHashSet();
                foreach (var ligne in lignes)
                {
                    Assert.Contains(ligne.GetProperty("message").GetInt64(), phrases);
                    foreach (var choix in ligne.GetProperty("choices").EnumerateArray())
                    {
                        Assert.Contains(choix.GetProperty("reply").GetInt64(), reponses);
                        if (choix.TryGetProperty("next", out var suite)) Assert.Contains(suite.GetInt64(), ecrites);
                    }
                }
                vus++;
            }
            Assert.Equal(corriges.Count, vus);
        }

        // ── La première quête ─────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_zaap_des_paturages_ferme_9815_sans_se_declarer_deux_fois()
        {
            var zaap = Liaisons().Of(9815);
            Assert.NotNull(zaap);
            Assert.Equal(1639, zaap!.QuestId);
            Assert.True(zaap.Continues);   // le zaap s'ouvre quand même
            Assert.Equal(new[] { (CarteDuZaap, ElementDuZaap) }, zaap.Elements.ToArray());
        }

        [Fact]
        public void Transport_peu_commun_se_finit_avec_ses_trois_objectifs()
        {
            var cat = new QuestCatalogue();
            var log = new QuestLog(cat, () => 1, () => CarteTernette);
            Assert.True(log.CanStart(1639, out _));
            Assert.NotNull(log.Start(1639));
            log.Tick(1639, 9814);
            log.Tick(1639, 9816);
            Assert.True(log.Active(1639));   // avant le zaap : toujours ouverte
            log.Tick(1639, 9815);
            Assert.True(log.Finished(1639));
            Assert.True(log.CanStart(1640, out _));
        }

        // ── Les vestiges ──────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_cinq_objectifs_des_vestiges_se_partagent_les_douze_vestiges_et_aucune_sortie()
        {
            var liaisons = Liaisons();
            var elements = Elements();
            var tous = elements.SelectMany(c => c.Value).Where(e => e.Dessin == DessinDesVestiges)
                               .Select(e => e.Element).ToHashSet();
            Assert.Equal(12, tous.Count);

            var lies = new List<int>();
            foreach (int objectif in new[] { 9817, 9818, 9819, 9820, 9821 })
            {
                var ids = new HashSet<int>();
                foreach (var (carte, element) in liaisons.Of(objectif)!.Elements)
                {
                    Assert.Equal(DessinDesVestiges, elements[carte].Single(e => e.Element == element).Dessin);
                    ids.Add(element);
                }
                lies.AddRange(ids);
            }
            Assert.Equal(12, lies.Count);   // aucun dans deux zones
            Assert.Equal(tous.OrderBy(i => i), lies.OrderBy(i => i));
        }

        // ── La sortie vers Astrub ─────────────────────────────────────────────────────────────

        [Fact]
        public void Le_portail_est_le_PNJ_4398_et_le_tonneau_ne_mene_nulle_part()
        {
            var lien = Liaisons().Of(13931)!;
            Assert.Equal(QuestBindingKind.Talk, lien.Kind);
            Assert.Equal(Portail, lien.NpcId);
            Assert.Equal(CarteDuPortail, lien.MapId);

            using var json = JsonDocument.Parse(File.ReadAllText(Paths.ContentFile("interactives/teleports.json")));
            Assert.DoesNotContain(json.RootElement.GetProperty("passages").EnumerateArray(), p =>
                p.GetProperty("map").GetInt64() == CarteDuPortail && p.GetProperty("element").GetInt32() == TonneauPresDuPortail);
        }

        [Theory]
        [InlineData(2911, 25003)]   // Milimilou : « S'enfuir de la crypte. »
        [InlineData(2898, 25014)]   // Hargnok : « Quitter la crypte du Milimilou. »
        public void Les_deux_sorties_de_l_antre_sont_lues_par_le_serveur(int pnj, long reponse)
        {
            // Lu par le lecteur du serveur : une clé mal écrite y est ignorée sans message (vu par D1b-132).
            var arbres = NpcDialogueContent.Load(Paths.ContentFile("npcs/dialogues.json"));
            var arbre = NpcDialogueContent.For(arbres, pnj, 152836096)!;
            Assert.Equal(GrilleDeLAntre, arbre.First()!.Choice(reponse)!.TeleportsTo);
        }

        [Fact]
        public void La_chaine_jusqu_a_Astrub_se_prend_dans_l_ordre()
        {
            var cat = new QuestCatalogue();
            var log = new QuestLog(cat, () => 10, () => CarteTernette);
            foreach (int quete in new[] { 1632, 1634, 1635, 2004 })
            {
                Assert.True(log.CanStart(quete, out _), $"quête {quete}");
                log.Start(quete);
                log.FinishStep(quete);
                Assert.True(log.Finished(quete), $"quête {quete}");
            }
        }

        // ── Les combats lancés par une réponse ────────────────────────────────────────────────

        [Fact]
        public void Les_cinq_combats_d_Incarnam_ont_un_seul_monstre_et_ferment_leur_objectif()
        {
            var cat = new QuestCatalogue();
            var quetes = QuetesDIncarnam(cat).Select(q => q.Id).ToHashSet();
            var combats = Combats().Where(c => quetes.Contains(c.Quete)).ToList();
            Assert.Equal(new[] { 1634, 1635, 1642, 1647, 1648 }, combats.Select(c => c.Quete).OrderBy(i => i).ToArray());
            foreach (var combat in combats)
            {
                Assert.NotEqual(0, combat.Pnj);
                Assert.NotEqual(0, combat.Reponse);
                Assert.NotEqual(0, combat.Carte);
                Assert.Equal(Vagues.RejoindreSiQuete, combat.Rejoindre);
                Assert.True(combat.FermeLObjectif);
                var etape = cat.Step(combat.Etape)!;
                Assert.Equal(combat.Quete, etape.QuestId);
                foreach (int objectif in combat.Objectifs) Assert.Contains(etape.Objectives, o => o.Id == objectif);
                Assert.Single(combat.LesVagues.Liste);
                foreach (int joueurs in new[] { 1, 4, 8 })
                    Assert.Single(Vagues.Tirer(combat.LesVagues, 1, joueurs, new System.Random(1)));
            }
        }

        [Fact]
        public void Les_combats_a_vagues_restent_lus_a_cote_des_combats_simples()
        {
            var vagues = Vagues.ChargerQuetes(Vagues.DossierDesQuetes);
            Assert.NotEmpty(vagues);
            var attendus = vagues.Concat(Combats()).Select(c => c.Cle).OrderBy(cle => cle);
            Assert.Equal(attendus, Vagues.DesQuetes.Select(c => c.Cle).OrderBy(cle => cle));
        }

        // ── Fabriquer ─────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Fabriquer_l_objet_demande_ferme_l_objectif_et_rien_d_autre()
        {
            const int Pain = 468;
            var cat = new QuestCatalogue();
            var log = new QuestLog(cat, () => 5, () => CarteTernette);
            Assert.Empty(Astresang.Server.Managers.Quests.FabricationsAttendues(log, cat, Pain, 1));   // quête pas prise

            log.Start(1649);
            Assert.Equal(new[] { (1649, 9863) },
                         Astresang.Server.Managers.Quests.FabricationsAttendues(log, cat, Pain, 1).ToArray());
            Assert.Empty(Astresang.Server.Managers.Quests.FabricationsAttendues(log, cat, 8545, 1));   // autre recette

            log.Tick(1649, 9863);
            Assert.Empty(Astresang.Server.Managers.Quests.FabricationsAttendues(log, cat, Pain, 1));   // déjà fait
        }

        // ── La recette de la galette ──────────────────────────────────────────────────────────

        [Fact]
        public void La_recette_se_relit_et_reste_dans_le_sac()
        {
            string fichier = Path.Combine(Paths.Root, "datos", "objets_objectif_quete.json");
            var documents = EffetObjectifQuete.LireDocuments(fichier);
            Assert.Equal(437, documents[9805]);
            Assert.Single(documents);   // les Sacrifices, eux, se consomment

            var liste = EffetObjectifQuete.Lire(fichier);
            foreach (bool attend in new[] { true, false })
            {
                var lu = EffetObjectifQuete.Prevoir(9805, liste, _ => attend, documents);
                Assert.Equal(1, lu.Montant);
                Assert.True(lu.Garde);
            }
            Assert.False(EffetObjectifQuete.Prevoir(13485, liste, _ => true, documents).Garde);
            Assert.Contains((16517, 1), Complements().OnStart(1637));
        }

        // ── Les compléments ───────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_complements_rendent_les_objets_que_l_objectif_suivant_demande()
        {
            var cat = new QuestCatalogue();
            var complements = Complements();
            var suites = new[] { (Quete: 1637, Rend: 9809, Demande: 9810), (Quete: 826, Rend: 5247, Demande: 5248),
                                 (Quete: 826, Rend: 5248, Demande: 5249) };
            foreach (var suite in suites)
            {
                var demande = cat.Of(suite.Quete)!.Steps.SelectMany(s => s.Objectives).Single(o => o.Id == suite.Demande);
                Assert.Contains((demande.ItemId, demande.ItemCount), complements.OnHandover(suite.Rend));
            }
        }

        [Fact]
        public void Un_complement_ne_remplace_jamais_la_carte_du_catalogue_et_n_en_devine_aucune()
        {
            var cat = new QuestCatalogue();
            var complements = Complements();
            var percy = cat.Of(1648)!.Steps.SelectMany(s => s.Objectives).Single(o => o.Id == 9856);
            Assert.Equal(0, percy.DiscoverMapId);
            Assert.Equal(153356288, complements.DiscoverMapOf(percy));

            foreach (var o in cat.All().SelectMany(q => q.Steps).SelectMany(s => s.Objectives))
            {
                if (o.Id == percy.Id) continue;
                // Une carte que le catalogue porte n'est jamais remplacée. Depuis D1b-235 (lot L), 107 objectifs
                // « Découvrir la carte » sans carte au catalogue en ont une, chacune avec sa source dans supplements.json.
                if (o.DiscoverMapId != 0 || o.TypeId != QuestCatalogue.DiscoverMap)
                    Assert.Equal(o.DiscoverMapId, complements.DiscoverMapOf(o));
            }
        }
    }
}

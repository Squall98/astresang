using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using GestionQuetes = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-235c (lot 10, p/176) : ce que le fichier des liaisons sait dire de plus : variantes par classe (1936, 2194),
    /// groupes d'éléments (2488), ordre imposé et réplique (2138), sorte « equip » (2511), fins de quête comptées (876),
    /// tirage par personnage (2526).
    /// </summary>
    public sealed class LiaisonsLot10Tests
    {
        private static QuestBindingBook Lire(string json)
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"liaisons-lot10-{Guid.NewGuid():N}.json");
            File.WriteAllText(fichier, json);
            try { return QuestBindingContent.Load(fichier); }
            finally { File.Delete(fichier); }
        }

        private static string? Probleme(string json)
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"liaisons-lot10-{Guid.NewGuid():N}.json");
            File.WriteAllText(fichier, json);
            string? dit = null;
            try { QuestBindingContent.Load(fichier, m => dit = m); }
            finally { File.Delete(fichier); }
            return dit;
        }

        // ── Classes ──

        private const string Temple = @"{""bindings"": [
            {""objective"": 16292, ""quest"": 2194, ""why"": ""maitre du temple"",
             ""classes"": {""feca"": {""kind"": ""talk"", ""npc"": 101, ""map"": 11},
                           ""8"": {""kind"": ""talk"", ""npc"": 108, ""map"": 88, ""why"": ""Iop""}}}]}";

        [Fact]
        public void Chaque_classe_a_sa_variante_et_une_autre_n_a_rien()
        {
            var livre = Lire(Temple);
            var feca = livre.Of(16292, 0, 1)!;
            Assert.Equal(101, feca.NpcId);
            Assert.Equal(1, feca.Breed);
            Assert.Equal("maitre du temple", feca.Why);
            Assert.Equal(2194, feca.QuestId);
            var iop = livre.Of(16292, 2, 8)!;
            Assert.Equal(108, iop.NpcId);
            Assert.Equal("Iop", iop.Why);
            Assert.Null(livre.Of(16292, 1, 9));
            Assert.True(feca.AppliesTo(0, 1));
            Assert.False(feca.AppliesTo(0, 8));
            Assert.False(livre.Of(16292)!.AppliesTo(0, 1));
        }

        [Fact]
        public void Une_ligne_avec_sa_sorte_vaut_pour_les_classes_sans_variante()
        {
            var livre = Lire(@"{""bindings"": [{""objective"": 5, ""quest"": 6, ""kind"": ""beat"", ""monster"": 7, ""why"": ""x"",
                ""classes"": {""cra"": {""kind"": ""beat"", ""monster"": 9}}}]}");
            Assert.Equal(7, livre.Of(5, 0, 1)!.MonsterId);
            Assert.Equal(9, livre.Of(5, 0, 9)!.MonsterId);
            Assert.True(livre.Of(5)!.AppliesTo(0, 1));
            Assert.False(livre.Of(5)!.AppliesTo(0, 9));
        }

        [Fact]
        public void Les_elements_des_variantes_de_classe_se_trouvent_par_carte()
        {
            var livre = Lire(@"{""bindings"": [{""objective"": 7, ""quest"": 8, ""why"": ""x"",
                ""classes"": {""1"": {""kind"": ""click"", ""elements"": [{""map"": 11, ""element"": 1}]}}}]}");
            var ici = Assert.Single(livre.At(11, 1));
            Assert.True(ici.AppliesTo(0, 1));
            Assert.False(ici.AppliesTo(0, 2));
        }

        [Fact]
        public void Camps_et_classes_ensemble_sont_refuses()
            => Assert.Contains("camps et classes", Probleme(@"{""bindings"": [{""objective"": 1, ""quest"": 2, ""why"": ""x"",
                ""camps"": {""bonta"": {""kind"": ""enter"", ""map"": 3}}, ""classes"": {""iop"": {""kind"": ""enter"", ""map"": 4}}}]}"));

        [Theory]
        [InlineData("feca", 1)]
        [InlineData("Xélor", 5)]
        [InlineData("crâ", 9)]
        [InlineData("ouginak", 18)]
        [InlineData("12", 12)]
        [InlineData("0", -1)]
        [InlineData("bonta", -1)]
        public void Les_noms_des_classes_sont_ceux_du_client(string nom, int classe)
            => Assert.Equal(classe, QuestBindingContent.ClassNumber(nom));

        // ── Groupes ──

        private const string Saisons = @"{""bindings"": [{""objective"": 18968, ""quest"": 2488, ""kind"": ""click"", ""distinct"": 4, ""why"": ""x"",
            ""elements"": [{""map"": 1, ""element"": 475745}, {""map"": 1, ""element"": 475746}, {""map"": 2, ""element"": 479595},
                           {""map"": 3, ""element"": 480354}, {""map"": 4, ""element"": 480539}],
            ""groups"": [[475745, 475746], [479595], [480354], [480539]]}]}";

        [Fact]
        public void Un_groupe_compte_pour_une_cible()
        {
            var b = Lire(Saisons).Of(18968)!;
            Assert.Equal(4, b.TargetCount);
            Assert.Equal(1, b.Cible(475745));
            Assert.Equal(1, b.Cible(475746));
            Assert.Equal(4, b.Cible(480539));
            Assert.Equal(0, b.Cible(999));
            Assert.Equal(new[] { 1, 2, 3, 4 }, b.Targets);
        }

        [Fact]
        public void Un_groupe_qui_nomme_un_element_absent_est_refuse()
            => Assert.Contains("absent des éléments", Probleme(@"{""bindings"": [{""objective"": 1, ""quest"": 2, ""kind"": ""click"", ""why"": ""x"",
                ""elements"": [{""map"": 1, ""element"": 5}], ""groups"": [[5, 6]]}]}"));

        // ── Ordre et réplique ──

        [Fact]
        public void L_ordre_suit_la_liste_et_la_replique_se_lit_par_pnj()
        {
            var b = Lire(@"{""bindings"": [{""objective"": 16172, ""quest"": 2138, ""kind"": ""talk"", ""distinct"": 4, ""ordered"": true, ""why"": ""x"",
                ""reply"": 70, ""npcs"": [{""npc"": 1, ""map"": 9, ""reply"": 71}, {""npc"": 2, ""map"": 9}, {""npc"": 3, ""map"": 9}, {""npc"": 4, ""map"": 9}]}]}").Of(16172)!;
            Assert.True(b.Ordered);
            Assert.True(b.IsNext(1, 0));
            Assert.False(b.IsNext(2, 0));
            Assert.True(b.IsNext(4, 3));
            Assert.False(b.IsNext(4, 4));
            Assert.Equal(71, b.ReplyFor(1));
            Assert.Equal(70, b.ReplyFor(2));
        }

        [Fact]
        public void Un_ordre_sans_distinct_est_refuse()
            => Assert.Contains("ordered sans distinct", Probleme(@"{""bindings"": [{""objective"": 1, ""quest"": 2, ""kind"": ""talk"", ""ordered"": true,
                ""why"": ""x"", ""npcs"": [{""npc"": 1}, {""npc"": 2}]}]}"));

        // ── Fins comptées ──

        [Fact]
        public void Une_fin_parmi_plusieurs_quetes_et_comptee()
        {
            var livre = Lire(@"{""bindings"": [
                {""objective"": 5387, ""quest"": 876, ""kind"": ""questdone"", ""dones"": [881, 887, 888], ""fresh"": true, ""why"": ""1re""},
                {""objective"": 5389, ""quest"": 876, ""kind"": ""questdone"", ""dones"": [881, 887, 888], ""distinct"": 3, ""why"": ""3e""},
                {""objective"": 9, ""quest"": 10, ""kind"": ""questdone"", ""done"": 11, ""why"": ""ancienne""}]}");
            var premiere = livre.Of(5387)!;
            Assert.True(premiere.WaitsForQuest(887));
            Assert.False(premiere.WaitsForQuest(876));
            Assert.True(premiere.Fresh);
            var troisieme = livre.Of(5389)!;
            Assert.Equal(3, troisieme.Needed);
            Assert.True(troisieme.Fresh);
            var ancienne = livre.Of(9)!;
            Assert.Equal(11, ancienne.DoneQuestId);
            Assert.False(ancienne.Fresh);
        }

        // ── Tirage ──

        private const string Pieges = @"{""bindings"": [{""objective"": 19385, ""quest"": 2526, ""kind"": ""click"", ""distinct"": 5, ""draw"": 5, ""why"": ""x"",
            ""elements"": [{""map"": 1, ""element"": 1001}, {""map"": 1, ""element"": 1002}, {""map"": 1, ""element"": 1003}, {""map"": 1, ""element"": 1004},
                           {""map"": 2, ""element"": 1005}, {""map"": 2, ""element"": 1006}, {""map"": 2, ""element"": 1007}, {""map"": 2, ""element"": 1008},
                           {""map"": 3, ""element"": 1009}, {""map"": 3, ""element"": 1010}]}]}";

        [Fact]
        public void Le_tirage_est_propre_au_personnage_et_stable()
        {
            var b = Lire(Pieges).Of(19385)!;
            var a1 = b.DrawnFor(42);
            Assert.Equal(5, a1.Count);
            Assert.Equal(a1, b.DrawnFor(42));
            Assert.All(a1, c => Assert.InRange(c, 1001, 1010));
            // Sur vingt personnages, au moins deux tirages diffèrent.
            var tirages = Enumerable.Range(1, 20).Select(p => string.Join(",", b.DrawnFor(p).OrderBy(c => c))).Distinct().Count();
            Assert.True(tirages > 1);
        }

        [Fact]
        public void Un_tirage_trop_grand_est_refuse()
            => Assert.Contains("draw 3 pour 2", Probleme(@"{""bindings"": [{""objective"": 1, ""quest"": 2, ""kind"": ""click"", ""draw"": 3, ""why"": ""x"",
                ""elements"": [{""map"": 1, ""element"": 5}, {""map"": 1, ""element"": 6}]}]}"));

        // ── Equip ──

        [Fact]
        public void La_sorte_equip_se_lit()
        {
            var b = Lire(@"{""bindings"": [{""objective"": 19537, ""quest"": 2511, ""kind"": ""equip"", ""why"": ""x""}]}").Of(19537)!;
            Assert.Equal(QuestBindingKind.Equip, b.Kind);
            Assert.Equal(0, b.UseItemId);
            Assert.Null(b.Problem());
        }

        // ── Les lignes de données du vrai fichier (content/quests/objectives.json) ──

        [Fact]
        public void Les_lignes_du_lot10_sont_dans_le_vrai_fichier_et_sans_probleme()
        {
            string fichier = Astresang.Launcher.Paths.ContentFile(QuestBindingContent.AuthoredFile);
            if (!File.Exists(fichier)) return;
            var nos = new[] { 16292, 16293, 13450, 18968, 16172, 19385, 19386, 19387, 19537, 5387, 5388, 5389 };
            var dits = new List<string>();
            var livre = QuestBindingContent.Load(fichier, m => dits.Add(m));
            Assert.DoesNotContain(dits, m => nos.Any(o => m.Contains(o.ToString())));
            foreach (int o in nos) Assert.NotNull(livre.Of(o) ?? livre.Of(o, 0, 1));

            // Temple : chaque classe a son maître (Iop : Rish Claymore 38 ; Forgelance : 6837 ; Sacrieur : carte libre).
            Assert.Equal(38, livre.Of(16292, 0, 8)!.NpcId);
            Assert.Equal(6837, livre.Of(16292, 0, 20)!.NpcId);
            Assert.Equal(0, livre.Of(16292, 0, 11)!.MapId);
            Assert.Equal(434, livre.Of(16293, 0, 8)!.NpcId);
            for (int classe = 1; classe <= 18; classe++)
            {
                Assert.NotNull(livre.Of(16292, 0, classe));
                Assert.NotNull(livre.Of(16293, 0, classe));
                Assert.NotNull(livre.Of(13450, 0, classe));
            }
            Assert.Equal(176555010, livre.Of(13450, 0, 18)!.MapId);

            var autels = livre.Of(18968)!;
            Assert.Equal(4, autels.Groups.Count);
            Assert.Equal(4, autels.Needed);
            var cavaliers = livre.Of(16172)!;
            Assert.True(cavaliers.Ordered);
            Assert.Equal(new[] { 5317, 5446, 5352, 5411 }, cavaliers.Targets);
            var pieges = livre.Of(19385)!;
            Assert.Equal(5, pieges.Targets.Count);
            Assert.Equal(QuestBindingKind.Equip, livre.Of(19537)!.Kind);
            Assert.Equal(3, livre.Of(5389)!.Needed);
            Assert.True(livre.Of(5387)!.WaitsForQuest(888));
        }
    }

    /// <summary>
    /// Étape D1b-235c (lot 10) : les six décisions « code serveur » jouées sur une session, avec le vrai catalogue
    /// (chaque test s'arrête sans rien dire si le catalogue n'a pas la quête).
    /// </summary>
    [Collection("MapManager")]
    public sealed class LiaisonsLot10SessionTests
    {
        private static QuestStep? Etape(int quete, int objectif)
        {
            GestionQuetes.Load();
            return GestionQuetes.Book?.Of(quete)?.Steps.FirstOrDefault(s => s.Objectives.Any(o => o.Id == objectif));
        }

        /// <summary>Une session de test (camp neutre), la quête en cours à l'étape donnée ; rend le flux et l'avancée.</summary>
        private static async Task Jouer(int quete, QuestStep etape, IEnumerable<QuestBinding> liaisons,
            Func<NetworkStream, QuestRun, GameSession, Task> jeu, int classe = 8, long personnage = 0)
        {
            var avant = liaisons.Select(l => (l.ObjectiveId, GestionQuetes.Bindings.Of(l.ObjectiveId))).ToList();
            foreach (var l in liaisons) GestionQuetes.Bindings.Add(l);

            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            using var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            using var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            var flux = serveur.GetStream();
            var session = new GameSession(flux);
            session.State.Breed = classe;
            session.State.CharacterId = personnage;
            session.State.Quests = new QuestLog(GestionQuetes.Book!, () => 200, () => session.State.MapId);
            try
            {
                using var _ = SessionContext.Push(session);
                var run = session.State.Quests.Restore(quete, etape.Id, null, false);
                await jeu(flux, run, session);
            }
            finally
            {
                foreach (var (objectif, ancienne) in avant)
                {
                    GestionQuetes.Bindings.Remove(objectif);
                    if (ancienne != null) GestionQuetes.Bindings.Add(ancienne);
                }
            }
        }

        [Fact]
        public async Task Bibliotemple_une_priere_par_salle()
        {
            const int Quete = 2488, Priere = 18968;
            var etape = Etape(Quete, Priere);
            if (etape == null) return;
            var liaison = new QuestBinding
            {
                ObjectiveId = Priere, QuestId = Quete, Kind = QuestBindingKind.Click, Distinct = 4, Why = "test",
                Elements = new (long, int)[] { (1, 475745), (1, 475746), (2, 479595), (3, 480354), (4, 480539) },
                Groups = new IReadOnlyList<int>[] { new[] { 475745, 475746 }, new[] { 479595 }, new[] { 480354 }, new[] { 480539 } },
            };
            await Jouer(Quete, etape, new[] { liaison }, async (flux, run, _) =>
            {
                await GestionQuetes.OnInteractiveUsedAsync(flux, 1, 475745);
                await GestionQuetes.OnInteractiveUsedAsync(flux, 1, 475746);   // même salle : ne compte pas
                Assert.Single(run.Seen[Priere]);
                await GestionQuetes.OnInteractiveUsedAsync(flux, 2, 479595);
                await GestionQuetes.OnInteractiveUsedAsync(flux, 3, 480354);
                Assert.DoesNotContain(Priere, run.Done);
                await GestionQuetes.OnInteractiveUsedAsync(flux, 4, 480539);
                Assert.True(run.Finished || run.Done.Contains(Priere), "La 4e salle doit fermer la prière.");
            });
        }

        [Fact]
        public async Task Cavaliers_dans_l_ordre_et_avec_leur_replique()
        {
            const int Quete = 2138, Discorde = 16172;
            var etape = Etape(Quete, Discorde);
            if (etape == null) return;
            var liaison = new QuestBinding
            {
                ObjectiveId = Discorde, QuestId = Quete, Kind = QuestBindingKind.Talk, Distinct = 4, Ordered = true, Why = "test",
                Npcs = new (int, long)[] { (9101, 0), (9102, 0), (9103, 0), (9104, 0) },
                NpcReplies = new Dictionary<int, long> { [9104] = 777 },
            };
            await Jouer(Quete, etape, new[] { liaison }, async (flux, run, _) =>
            {
                await GestionQuetes.OnTalkingToAsync(flux, 9102);   // pas son tour
                Assert.False(run.Seen.ContainsKey(Discorde));
                await GestionQuetes.OnTalkingToAsync(flux, 9101);
                await GestionQuetes.OnTalkingToAsync(flux, 9103);   // pas son tour
                await GestionQuetes.OnTalkingToAsync(flux, 9102);
                await GestionQuetes.OnTalkingToAsync(flux, 9103);
                Assert.Equal(3, run.Seen[Discorde].Count);
                await GestionQuetes.OnTalkingToAsync(flux, 9104);   // attend sa réplique
                Assert.DoesNotContain(Discorde, run.Done);
                Assert.False(await GestionQuetes.OnReplyChosenAsync(flux, 9104, 778));
                Assert.True(await GestionQuetes.OnReplyChosenAsync(flux, 9104, 777));
                Assert.True(run.Finished || run.Done.Contains(Discorde));
            });
        }

        [Fact]
        public async Task Tutoriel_equiper_un_objet_ferme_l_objectif()
        {
            const int Quete = 2511, Equiper = 19537;
            var etape = Etape(Quete, Equiper);
            if (etape == null) return;
            var liaison = new QuestBinding { ObjectiveId = Equiper, QuestId = Quete, Kind = QuestBindingKind.Equip, Why = "test" };
            await Jouer(Quete, etape, new[] { liaison }, async (flux, run, _) =>
            {
                Assert.True(await GestionQuetes.OnItemEquippedAsync(flux, 2473));
                Assert.True(run.Finished || run.Done.Contains(Equiper));
            });
        }

        [Fact]
        public async Task Etoile_des_donjons_trois_fins_melangees()
        {
            const int Quete = 876;
            var etape = Etape(Quete, 5387);
            if (etape == null) return;
            QuestBinding Fin(int objectif, int n) => new QuestBinding
            {
                ObjectiveId = objectif, QuestId = Quete, Kind = QuestBindingKind.QuestDone, Distinct = n, Fresh = true, Why = "test",
                DoneQuests = new[] { 881, 887, 888 },
            };
            await Jouer(Quete, etape, new[] { Fin(5387, 1), Fin(5388, 2), Fin(5389, 3) }, async (flux, run, session) =>
            {
                // 881 déjà finie avant : rien (« fresh »).
                session.State.Quests!.Restore(881, 0, null, true);
                await GestionQuetes.QueteFinieFermeAsync(flux, 0);
                Assert.Empty(run.Done);

                await GestionQuetes.QueteFinieFermeAsync(flux, 881);
                Assert.Contains(5387, run.Done);
                Assert.DoesNotContain(5388, run.Done);
                await GestionQuetes.QueteFinieFermeAsync(flux, 887);   // une autre tranche compte aussi
                Assert.Contains(5388, run.Done);
                Assert.DoesNotContain(5389, run.Done);
                await GestionQuetes.QueteFinieFermeAsync(flux, 999);   // une autre quête : rien
                Assert.DoesNotContain(5389, run.Done);
                await GestionQuetes.QueteFinieFermeAsync(flux, 888);
                Assert.True(run.Finished || run.Done.Contains(5389));
            });
        }

        [Fact]
        public async Task Temple_de_sa_classe_seulement()
        {
            const int Quete = 2194, Maitre = 16292;
            var etape = Etape(Quete, Maitre);
            if (etape == null) return;
            var liaison = new QuestBinding
            {
                ObjectiveId = Maitre, QuestId = Quete, Why = "test",
                Classes = new Dictionary<int, QuestBinding>
                {
                    [8] = new QuestBinding { ObjectiveId = Maitre, QuestId = Quete, Breed = 8, Kind = QuestBindingKind.Talk, NpcId = 9208 },
                    [9] = new QuestBinding { ObjectiveId = Maitre, QuestId = Quete, Breed = 9, Kind = QuestBindingKind.Talk, NpcId = 9209 },
                },
            };
            await Jouer(Quete, etape, new[] { liaison }, async (flux, run, _) =>
            {
                await GestionQuetes.OnTalkingToAsync(flux, 9209);   // le maître des Crâ : pas pour un Iop
                Assert.DoesNotContain(Maitre, run.Done);
                await GestionQuetes.OnTalkingToAsync(flux, 9208);
                Assert.True(run.Finished || run.Done.Contains(Maitre));
            }, classe: 8);
        }

        [Fact]
        public async Task Pieges_seuls_ceux_tires_pour_le_personnage_comptent()
        {
            const int Quete = 2526, Pieges = 19385;
            var etape = Etape(Quete, Pieges);
            if (etape == null) return;
            var elements = Enumerable.Range(1001, 10).Select(e => (1L, e)).ToArray();
            var liaison = new QuestBinding
            {
                ObjectiveId = Pieges, QuestId = Quete, Kind = QuestBindingKind.Click, Distinct = 5, Draw = 5, Why = "test",
                Elements = elements,
            };
            const long Personnage = 4242;
            var tires = liaison.DrawnFor(Personnage);
            await Jouer(Quete, etape, new[] { liaison }, async (flux, run, _) =>
            {
                foreach (int autre in Enumerable.Range(1001, 10).Where(e => !tires.Contains(e)))
                    await GestionQuetes.OnInteractiveUsedAsync(flux, 1, autre);
                Assert.False(run.Seen.ContainsKey(Pieges));
                Assert.All(Enumerable.Range(1001, 10).Where(e => !tires.Contains(e)),
                    e => Assert.True(GestionQuetes.ElementCache(liaison, e)));
                foreach (int piege in tires)
                {
                    Assert.False(GestionQuetes.ElementCache(liaison, piege));
                    await GestionQuetes.OnInteractiveUsedAsync(flux, 1, piege);
                }
                Assert.True(run.Finished || run.Done.Contains(Pieges));
            }, personnage: Personnage);
        }
    }
}

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-160 : ce que ferme la fin de la règle « toute réponse sur la phrase d'une quête la donne ».
    /// Compte, sur les PNJ posés sans arbre écrit, les quêtes prenables par un dialogue avec la règle d'avant,
    /// avec les offres seules, et avec les offres plus le repli (QuetesDuRepli).
    /// </summary>
    public class PriseParDialogueTests
    {
        private readonly ITestOutputHelper _sortie;

        public PriseParDialogueTests(ITestOutputHelper sortie) => _sortie = sortie;

        private static string BaseDuMonde => Path.Combine(Paths.Root, "bases", "world.db");

        private static Quest Quete(int id, long phrase, params (int Npc, long Carte)[] donneurs)
            => new Quest
            {
                Id = id,
                Steps = new[] { new QuestStep { Id = 1, QuestId = id, DialogId = phrase } },
                Givers = donneurs.Select(d => new QuestGiver(d.Npc, d.Carte)).ToArray(),
            };

        [Fact]
        public void Une_phrase_qui_porte_une_offre_ne_tombe_pas_dans_le_repli()
        {
            var modele = new Npcs.Template { Id = 1230, DialogMessageId = 7597, DialogMessages = new long[] { 7597 } };
            var offerte = Quete(2484, 7597, (1230, 166855168));
            var autre = Quete(494, 7597, (999, 1));
            Assert.True(Astresang.Server.Managers.Quests.PhraseAUneOffre(new[] { offerte }, new[] { offerte, autre }, modele, null, 7597));
            // Sans offre du PNJ à cette phrase : le repli s'applique (la règle d'avant).
            Assert.False(Astresang.Server.Managers.Quests.PhraseAUneOffre(System.Array.Empty<Quest>(), new[] { autre }, modele, null, 7597));
            // Une quête sans donneur dont la première étape est l'ouverture du modèle est une offre (repli de Codex).
            var sansDonneur = Quete(77, 7597);
            Assert.True(Astresang.Server.Managers.Quests.PhraseAUneOffre(System.Array.Empty<Quest>(), new[] { sansDonneur }, modele, null, 7597));
        }

        [Fact]
        public void Le_repli_garde_les_quetes_prises_par_toute_reponse()
        {
            if (!File.Exists(BaseDuMonde) || !File.Exists(Paths.QuestsJson))
            {
                _sortie.WriteLine($"Données absentes ({BaseDuMonde}) : compte non fait.");
                return;
            }

            var connexion = new SqliteConnectionStringBuilder { DataSource = BaseDuMonde, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            var modeles = new Dictionary<int, Npcs.Template>();
            var cartes = new Dictionary<long, List<Npcs.Spawn>>();
            var nosCartes = new HashSet<long>();
            using (var c = new SqliteConnection(connexion))
            {
                c.Open();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "SELECT Id, Data FROM NpcTemplates;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) modeles[r.GetInt32(0)] = Npcs.DepuisDonnees(r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1));
                }
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "SELECT MapId, NpcId FROM NpcSpawns;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) Poser(cartes, r.GetInt64(0), r.GetInt32(1), nosCartes);
                }
            }
            var couches = NpcSpawnContent.Load(Paths.WorldNpcsJson,
                Paths.ContentFile(NpcSpawnContent.AuthoredFile), null, Paths.WorldNpcsDerivedJson);
            foreach (var s in couches.Values)
                if (!nosCartes.Contains(s.MapId)) Poser(cartes, s.MapId, s.NpcId, null);

            var arbres = new Dictionary<int, NpcDialogue>();
            foreach (var row in NpcDialogueContent.Load(Paths.ContentFile(NpcDialogueContent.AuthoredFile)).Rows)
            {
                var arbre = row.Value.Value;
                if (arbre.MapId == 0 || !arbres.ContainsKey(arbre.NpcId)) arbres[arbre.NpcId] = arbre;
            }
            IReadOnlyList<Npcs.Spawn> Sur(long m) => cartes.TryGetValue(m, out var l) ? l : new List<Npcs.Spawn>();
            Npcs.Template? De(int n) => modeles.TryGetValue(n, out var t) ? t : null;

            var cat = new QuestCatalogue();
            Assert.True(cat.Ready);
            var toutes = cat.All().ToList();
            var parPhrase = new Dictionary<long, List<Quest>>();
            foreach (var q in toutes)
                foreach (var st in q.Steps)
                {
                    if (st.DialogId <= 0) continue;
                    if (!parPhrase.TryGetValue(st.DialogId, out var l)) parPhrase[st.DialogId] = l = new List<Quest>();
                    if (!l.Contains(q)) l.Add(q);
                }
            IReadOnlyList<Quest> DeLaPhrase(long p) => parPhrase.TryGetValue(p, out var l) ? l : new List<Quest>();

            // Qui donne quoi, comme Quests.Build : les donneurs déclarés, puis les voisins qui ont la phrase.
            var donne = new Dictionary<(int, long), List<Quest>>();
            void Donne(int npc, long carte, Quest q)
            {
                if (!donne.TryGetValue((npc, carte), out var l)) donne[(npc, carte)] = l = new List<Quest>();
                if (!l.Contains(q)) l.Add(q);
            }
            foreach (var q in toutes)
            {
                foreach (var g in q.Givers.Where(g => g.NpcId != 0)) Donne(g.NpcId, g.MapId, q);
                foreach (var (npc, carte) in Astresang.Server.Managers.Quests.VoisinsQuiDisentLaPhrase(q, Sur, De)) Donne(npc, carte, q);
            }
            foreach (var (pnj, carte, quete) in Astresang.Server.Managers.Quests.DonneursDuRepli())
                Donne(pnj, carte, Assert.IsType<Quest>(cat.Of(quete)));

            var exclues = Astresang.Server.Managers.Quests.ExcluesDuRepli();
            var avant = new HashSet<int>();
            var offres = new HashSet<int>();
            var avecRepli = new HashSet<int>();
            var mauvaises = new HashSet<(int Npc, int Quete)>();
            var ou = new Dictionary<int, string>();
            foreach (var (carte, ici) in cartes)
            {
                foreach (int npc in ici.Select(s => s.NpcId).Distinct())
                {
                    var modele = De(npc);
                    if (modele == null || arbres.ContainsKey(npc)) continue;
                    var ses = (donne.TryGetValue((npc, carte), out var a) ? a : new List<Quest>())
                        .Concat(donne.TryGetValue((npc, 0), out var b) ? b : new List<Quest>()).Distinct().ToList();

                    var phrases = new HashSet<long> { modele.DialogMessageId };
                    foreach (var q in ses)
                    {
                        long p = Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q, modele, null);
                        if (p != 0) { phrases.Add(p); offres.Add(q.Id); avecRepli.Add(q.Id); }
                    }
                    foreach (var q in DeLaPhrase(modele.DialogMessageId))
                        if (q is { Givers.Count: 0, Steps.Count: > 0 } && q.Steps[0].DialogId == modele.DialogMessageId)
                        { offres.Add(q.Id); avecRepli.Add(q.Id); }

                    foreach (long p in phrases.Where(p => p > 0))
                    {
                        var deLaPhrase = DeLaPhrase(p);
                        foreach (var q in deLaPhrase)
                        {
                            avant.Add(q.Id);
                            if (!ou.ContainsKey(q.Id))
                                ou[q.Id] = $"{q.Id} : PNJ {npc} carte {carte} phrase {p} (1re étape {(q.Steps.Count > 0 && q.Steps[0].DialogId == p ? "oui" : "non")}), donneurs [{string.Join(" ", q.Givers.Select(g => $"{g.NpcId}@{g.MapId}"))}], " +
                                           $"offres ici [{string.Join(" ", ses.Where(o => Astresang.Server.Managers.Quests.PhraseQuiLaDonne(o, modele, null) == p).Select(o => o.Id))}]";
                        }
                        if (Astresang.Server.Managers.Quests.PhraseAUneOffre(ses, deLaPhrase, modele, null, p))
                        {
                            foreach (var q in deLaPhrase.Where(q => !ses.Contains(q)
                                                                     && !(q.Givers.Count == 0 && p == modele.DialogMessageId)))
                                mauvaises.Add((npc, q.Id));
                        }
                        else
                        {
                            foreach (var q in deLaPhrase.Where(q => !exclues.Contains(q.Id))) avecRepli.Add(q.Id);
                        }
                    }
                }
            }

            var perduesSansRepli = avant.Except(offres).OrderBy(i => i).ToList();
            var perduesAvecRepli = avant.Except(avecRepli).OrderBy(i => i).ToList();
            _sortie.WriteLine($"Quêtes prenables par un dialogue (PNJ posés sans arbre écrit) : règle d'avant {avant.Count}, " +
                              $"offres seules {offres.Count}, offres + repli {avecRepli.Count}.");
            _sortie.WriteLine($"Perdues sans repli : {perduesSansRepli.Count} ({string.Join(", ", perduesSansRepli.Take(40))}).");
            _sortie.WriteLine($"Perdues avec repli : {perduesAvecRepli.Count} ({string.Join(", ", perduesAvecRepli)}).");
            foreach (int q in perduesAvecRepli) _sortie.WriteLine("  " + ou[q]);
            _sortie.WriteLine($"Données par erreur sur une phrase d'offre (corrigées) : {mauvaises.Count} " +
                              $"({string.Join(", ", mauvaises.Take(20).Select(m => $"PNJ {m.Npc} : {m.Quete}"))}).");

            // Le cas à corriger : chez le PNJ 1230, la phrase 7597 porte l'offre 2484 et ne donne plus la 494.
            Assert.Contains((1230, 494), mauvaises);
            Assert.Contains(494, exclues);
            // Le repli ne perd que la quête donnée par erreur sur une phrase d'offre : la 494 (PNJ 1230). Les 272, 273 et
            // 274 (PNJ 6401, phrase 4446, offre de la 271), perdues depuis le groupe 22, ont leurs offres explicites
            // (quetes_donneurs_repli.json, D1b-196). Rien d'autre ne ferme.
            Assert.Equal(new[] { 494 }, perduesAvecRepli.OrderBy(q => q).ToArray());
            Assert.All(perduesAvecRepli, q => Assert.Contains(mauvaises, m => m.Quete == q));
            Assert.Equal(avant.Count - perduesAvecRepli.Count, avant.Intersect(avecRepli).Count());
        }

        private static void Poser(Dictionary<long, List<Npcs.Spawn>> cartes, long carte, int npc, HashSet<long>? nos)
        {
            if (!cartes.TryGetValue(carte, out var ici)) cartes[carte] = ici = new List<Npcs.Spawn>();
            ici.Add(new Npcs.Spawn { MapId = carte, NpcId = npc });
            nos?.Add(carte);
        }
    }
}

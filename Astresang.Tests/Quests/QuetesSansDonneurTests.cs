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
    /// Étape D1b-156 : les quêtes dont le donneur n'était posé nulle part (le client le place pourtant
    /// sur une carte), et celles dont la phrase est chez un autre PNJ de la carte du donneur.
    /// </summary>
    public class QuetesSansDonneurTests
    {
        private readonly ITestOutputHelper _sortie;

        public QuetesSansDonneurTests(ITestOutputHelper sortie) => _sortie = sortie;

        /// <summary>Mesuré le 23/11/2026 avant l'étape (après D1b-150) : quêtes données par un dialogue d'un donneur posé.</summary>
        private const int DonneesAvant = 680;

        private static string BaseDuMonde => Path.Combine(Paths.Root, "bases", "world.db");

        private static Quest Quete(int id, long phrase, params (int Npc, long Carte)[] donneurs)
            => new Quest
            {
                Id = id,
                Steps = new[] { new QuestStep { Id = 1, QuestId = id, DialogId = phrase } },
                Givers = donneurs.Select(d => new QuestGiver(d.Npc, d.Carte)).ToArray(),
            };

        private static Npcs.Template Modele(int id, params long[] phrases)
            => new Npcs.Template { Id = id, DialogMessages = phrases };

        [Fact]
        public void Un_voisin_de_la_carte_du_donneur_qui_a_la_phrase_la_donne()
        {
            var modeles = new Dictionary<int, Npcs.Template> { [1] = Modele(1, 10), [2] = Modele(2, 20), [3] = Modele(3, 20) };
            var cartes = new Dictionary<long, List<Npcs.Spawn>>
            {
                [100] = new() { new Npcs.Spawn { MapId = 100, NpcId = 1 }, new Npcs.Spawn { MapId = 100, NpcId = 2 } },
                [200] = new() { new Npcs.Spawn { MapId = 200, NpcId = 3 } },
            };
            IReadOnlyList<Npcs.Spawn> Sur(long m) => cartes.TryGetValue(m, out var l) ? l : new List<Npcs.Spawn>();
            Npcs.Template? De(int n) => modeles.TryGetValue(n, out var t) ? t : null;

            // Le donneur 1 (carte 100) n'a pas la phrase 20 ; son voisin 2 l'a, le 3 l'a aussi mais ailleurs.
            Assert.Equal(new List<(int, long)> { (2, 100) }, Astresang.Server.Managers.Quests.VoisinsQuiDisentLaPhrase(Quete(5, 20, (1, 100)), Sur, De));
            // Le donneur a la phrase : personne d'autre.
            Assert.Empty(Astresang.Server.Managers.Quests.VoisinsQuiDisentLaPhrase(Quete(5, 10, (1, 100)), Sur, De));
            // Donneur sans carte, ou quête sans phrase : rien.
            Assert.Empty(Astresang.Server.Managers.Quests.VoisinsQuiDisentLaPhrase(Quete(5, 20, (1, 0)), Sur, De));
            Assert.Empty(Astresang.Server.Managers.Quests.VoisinsQuiDisentLaPhrase(Quete(5, 0, (1, 100)), Sur, De));
        }

        /// <summary>
        /// DV.211 (étape D1b-235) : quetes.phrase_supposee, allumé au départ, ne vaut que pour une phrase de 1re étape
        /// qu'aucun PNJ du client ne dit. Une phrase dite par un autre PNJ n'est jamais supposée chez le donneur.
        /// </summary>
        /// <summary>
        /// Étape D1b-235 (lot 9) : 1938 « La colère des dieux », un donneur par temple ; seul le modèle 3712 (un des donneurs)
        /// dit la phrase 30109. Les autres donneurs déclarés la donnent ; un PNJ qui n'est pas donneur, jamais.
        /// </summary>
        [Fact]
        public void Une_phrase_dite_par_un_autre_donneur_declare_est_supposee_chez_chaque_donneur()
        {
            if (!Npcs.QuelquUnDit(30109)) { _sortie.WriteLine("Phrases des PNJ illisibles : test non fait."); return; }
            Assert.Contains(3712, Npcs.QuiDit(30109));
            var colere = Quete(1938, 30109, (41, 17048576), (3712, 177209344));
            Assert.True(Astresang.Server.Managers.Quests.PhraseDUnAutreDonneur(colere, 41, 30109));
            Assert.Equal(30109, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(colere, Modele(41, 10), null));
            // 41 n'est pas donneur : rien.
            var autre = Quete(5, 30109, (41, 17048576));
            Assert.False(Astresang.Server.Managers.Quests.PhraseDUnAutreDonneur(autre, 41, 30109));
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(autre, Modele(41, 10), null));
        }

        [Fact]
        public void Une_phrase_dite_par_un_autre_PNJ_n_est_jamais_supposee_chez_le_donneur()
        {
            // 24150 : phrase du modèle de PNJ 3315 (lue dans la base) ; le donneur 1 ne la dit pas.
            if (!Npcs.QuelquUnDit(24150)) { _sortie.WriteLine("Phrases des PNJ illisibles : test non fait."); return; }
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 24150, (1, 100)), Modele(1, 10), null));
        }

        [Fact]
        public void Lot13_une_quete_ecrite_dans_le_fichier_est_donnee_par_son_donneur_declare_seulement()
        {
            // D1b-235, lot 13 : 906, phrase 55946 dite seulement par 1578 ; écrite dans quetes_phrase_au_donneur.json.
            if (!Npcs.QuelquUnDit(55946)) { _sortie.WriteLine("Phrases des PNJ illisibles : test non fait."); return; }
            Assert.Contains(906, Astresang.Server.Managers.Quests.QuetesPhraseAuDonneur());
            Assert.DoesNotContain(1579, Npcs.QuiDit(55946));
            var q906 = Quete(906, 55946, (1579, 73400321));
            Assert.Equal(55946, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q906, Modele(1579, 10), null));
            // Un PNJ qui n'est pas donneur ne la donne pas ; une quête absente du fichier non plus (DV.211).
            Assert.False(Astresang.Server.Managers.Quests.PhraseAuDonneurEcrite(q906, 7));
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(5, 55946, (1579, 73400321)), Modele(1579, 10), null));
        }

        [Fact]
        public void Une_phrase_que_personne_ne_dit_est_supposee_chez_le_donneur()
        {
            // 3315 : phrase de l'étape 0 de la 144 « Chargez ! », dite par aucun PNJ ; Starky (6453) ne la dit pas.
            if (!Npcs.QuelquUnDit(24150)) { _sortie.WriteLine("Phrases des PNJ illisibles : test non fait."); return; }
            Assert.False(Npcs.QuelquUnDit(3315));
            Assert.Equal(3315, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(144, 3315, (6453, 217317382)), Modele(6453, 49092), null));
            // Jamais chez un PNJ qui n'est pas un donneur déclaré de la quête.
            Assert.Equal(0, Astresang.Server.Managers.Quests.PhraseQuiLaDonne(Quete(144, 3315, (6453, 217317382)), Modele(6454, 49092), null));
        }

        /// <summary>Le compte de la famille, sur les données du dépôt : quêtes qu'un dialogue d'un donneur posé peut donner.</summary>
        [Fact]
        public void Les_quetes_donnees_par_un_dialogue_d_un_donneur_pose_montent()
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

            // Les trois couches, comme Npcs.SembrarLosDelMundo (une carte qui a déjà nos PNJ ne reçoit rien).
            var couches = NpcSpawnContent.Load(Paths.WorldNpcsJson,
                Paths.ContentFile(NpcSpawnContent.AuthoredFile), null, Paths.WorldNpcsDerivedJson);
            foreach (var s in couches.Values)
            {
                if (!nosCartes.Contains(s.MapId)) Poser(cartes, s.MapId, s.NpcId, null);
            }

            var poses = new Dictionary<int, HashSet<long>>();
            foreach (var (carte, ici) in cartes)
            {
                foreach (var s in ici)
                {
                    if (!poses.TryGetValue(s.NpcId, out var ou)) poses[s.NpcId] = ou = new HashSet<long>();
                    ou.Add(carte);
                }
            }

            var magasin = NpcDialogueContent.Load(Paths.ContentFile(NpcDialogueContent.AuthoredFile));
            var arbres = new Dictionary<int, NpcDialogue>();
            // Comme le jeu (NpcDialogueContent.For) : l'arbre de la carte, sinon celui de toutes les cartes.
            // Un arbre écrit pour une autre carte (capitaine Jeanne Heuway à Madrestam, D1b-272) ne cache pas la phrase ailleurs.
            NpcDialogue? ArbreSur(int npc, long carte) => carte == 0
                ? (arbres.TryGetValue(npc, out var a) ? a : null)
                : NpcDialogueContent.For(magasin, npc, carte);
            foreach (var row in magasin.Rows)
            {
                var arbre = row.Value.Value;
                if (arbre.MapId == 0 || !arbres.ContainsKey(arbre.NpcId)) arbres[arbre.NpcId] = arbre;
            }

            IReadOnlyList<Npcs.Spawn> Sur(long m) => cartes.TryGetValue(m, out var l) ? l : new List<Npcs.Spawn>();
            Npcs.Template? De(int n) => modeles.TryGetValue(n, out var t) ? t : null;

            var cat = new QuestCatalogue();
            Assert.True(cat.Ready);
            int parArbre = 0, parPhrase = 0, parVoisin = 0;
            foreach (var q in cat.All())
            {
                bool arbre = false, phrase = false;
                foreach (var g in q.Givers)
                {
                    if (!poses.TryGetValue(g.NpcId, out var ou) || (g.MapId != 0 && !ou.Contains(g.MapId))) continue;
                    var ecrit = ArbreSur(g.NpcId, g.MapId);
                    if (ecrit != null && ecrit.Lines.Any(l => l.Choices.Any(ch => ch.StartsQuest == q.Id))) arbre = true;
                    else if (Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q, De(g.NpcId), ecrit) != 0) phrase = true;
                }
                bool voisin = !arbre && !phrase && Astresang.Server.Managers.Quests.VoisinsQuiDisentLaPhrase(q, Sur, De)
                    .Any(v => Astresang.Server.Managers.Quests.PhraseQuiLaDonne(q, De(v.NpcId), ArbreSur(v.NpcId, v.MapId)) != 0);
                if (arbre) parArbre++;
                else if (phrase) parPhrase++;
                else if (voisin) parVoisin++;
            }

            int total = parArbre + parPhrase + parVoisin;
            _sortie.WriteLine($"Données par un dialogue d'un PNJ posé : avant {DonneesAvant}, maintenant {total} " +
                              $"(arbre écrit {parArbre}, phrase du donneur {parPhrase}, voisin {parVoisin}).");
            Assert.True(parVoisin >= 3, $"voisin {parVoisin}");
            Assert.True(total >= DonneesAvant + 160, $"total {total}");
        }

        private static void Poser(Dictionary<long, List<Npcs.Spawn>> cartes, long carte, int npc, HashSet<long>? nos)
        {
            if (!cartes.TryGetValue(carte, out var ici)) cartes[carte] = ici = new List<Npcs.Spawn>();
            ici.Add(new Npcs.Spawn { MapId = carte, NpcId = npc });
            nos?.Add(carte);
        }
    }
}

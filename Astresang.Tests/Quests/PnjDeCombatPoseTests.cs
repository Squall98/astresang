using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Quests;
using Xunit;
using QuestsServeur = Astresang.Server.Managers.Quests;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-110 : le PNJ d'un combat de quête à vagues est posé sur sa carte même quand ses cases de
    /// marche sont loin du centre. Sur la carte 234751496 (Une petite démangeaison, 2529) les 52 cases de
    /// marche sont toutes en bas : les sept cases visées tombaient toutes sur 366, celle où .teleport pose le
    /// joueur, et le PNJ 7772 n'était jamais posé (vu par le bot, D1a-82, lot 3). Même chose pour le donneur
    /// 6709 de la quête 2195 sur la carte 221511680.
    /// </summary>
    [Collection("MapManager")]
    public sealed class PnjDeCombatPoseTests : IDisposable
    {
        private const long CarteDemangeaison = 234751496;
        private const int PnjDemangeaison = 7772;
        private const int QueteDemangeaison = 2529;
        private const int EtapeDemangeaison = 3210;

        private readonly Dictionary<long, List<int>?> _avant = new();

        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static string DossierQuetes => Path.Combine(Depot(), "datos", "meca-donjon", "quetes");

        /// <summary>Les vraies cases de marche des cartes (datos/map_walkable_cells.json), lues une fois.</summary>
        private static readonly Lazy<Dictionary<long, List<int>>> Marche = new(() =>
        {
            var cases = new Dictionary<long, List<int>>();
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Depot(), "datos", "map_walkable_cells.json")));
            foreach (var p in doc.RootElement.EnumerateObject())
                if (long.TryParse(p.Name, out long carte))
                    cases[carte] = p.Value.EnumerateArray().Select(e => e.GetInt32()).ToList();
            return cases;
        });

        private static readonly Lazy<List<Vagues.CombatDeQuete>> Combats = new(() => Vagues.ChargerQuetes(DossierQuetes));
        private static readonly Lazy<Dictionary<int, Vagues.PriseDeQuete>> Prises =
            new(() => Vagues.ChargerPrises(Path.Combine(DossierQuetes, Vagues.FichierPrise)));

        /// <summary>Pose les vraies cases de marche de cette carte dans MapManager (remises à la fin).</summary>
        private void Poser(long carte)
        {
            if (!_avant.ContainsKey(carte))
                _avant[carte] = MapManager.WalkableCells.TryGetValue(carte, out var deja) ? deja : null;
            if (Marche.Value.TryGetValue(carte, out var cases)) MapManager.WalkableCells[carte] = cases;
            else MapManager.WalkableCells.Remove(carte);
        }

        public void Dispose()
        {
            foreach (var (carte, cases) in _avant)
            {
                if (cases == null) MapManager.WalkableCells.Remove(carte);
                else MapManager.WalkableCells[carte] = cases;
            }
        }

        [Fact]
        public void Le_pnj_7772_a_une_case_libre_meme_quand_toutes_les_cases_visees_tombent_sur_le_joueur()
        {
            Poser(CarteDemangeaison);
            int joueur = MapManager.GetNearestWalkableCell(CarteDemangeaison, Astresang.Server.Handlers.TeleportHandler.MapCentre);
            Assert.Equal(366, joueur);   // là où .teleport pose le joueur

            // Le défaut : la case la plus proche de chaque case visée est celle du joueur.
            foreach (int visee in new[] { 280, 252, 308, 266, 294, 224, 336 })
                Assert.Equal(joueur, MapManager.GetNearestWalkableCell(CarteDemangeaison, visee));

            int cell = QuestsServeur.WaveNpcCell(CarteDemangeaison, new HashSet<int> { joueur });
            Assert.NotEqual(0, cell);
            Assert.NotEqual(joueur, cell);
            Assert.Contains(cell, Marche.Value[CarteDemangeaison]);
        }

        [Fact]
        public void La_case_libre_la_plus_proche_reste_la_plus_proche_tant_qu_elle_est_libre()
        {
            Poser(CarteDemangeaison);
            foreach (int visee in new[] { 0, 100, 280, 366, 440, 559 })
            {
                Assert.Equal(MapManager.GetNearestWalkableCell(CarteDemangeaison, visee),
                             MapManager.GetNearestFreeWalkableCell(CarteDemangeaison, visee, new HashSet<int>()));
            }
            // Toutes prises : rien.
            Assert.Equal(0, MapManager.GetNearestFreeWalkableCell(CarteDemangeaison, 280, new HashSet<int>(Marche.Value[CarteDemangeaison])));
        }

        /// <summary>
        /// La famille : chaque PNJ qu'un combat de quête à vagues fait poser (celui qui le lance et le donneur
        /// de la quête) trouve une case libre sur sa carte, le joueur arrivé par .teleport.
        /// </summary>
        [Fact]
        public void Toute_la_famille_trouve_une_case_libre_sur_sa_carte()
        {
            var aPoser = new List<(string Qui, long Carte)>();
            foreach (var c in Combats.Value.Where(c => c.Lancement == "pnj"))
            {
                Assert.True(c.Pnj != 0 && c.Carte != 0, $"{c.Cle} : PNJ {c.Pnj}, carte {c.Carte}");
                aPoser.Add(($"PNJ {c.Pnj} de {c.Cle}", c.Carte));
            }
            foreach (var p in Prises.Value.Values)
                foreach (var d in p.Donneurs)
                    aPoser.Add(($"donneur {d.Pnj} de la quête {p.Quete}", d.Carte));
            Assert.True(aPoser.Count > 80, $"{aPoser.Count} PNJ seulement");

            var sansCase = new List<string>();
            foreach (var (qui, carte) in aPoser)
            {
                Poser(carte);
                int joueur = MapManager.GetNearestWalkableCell(carte, Astresang.Server.Handlers.TeleportHandler.MapCentre);
                int cell = QuestsServeur.WaveNpcCell(carte, new HashSet<int> { joueur });
                if (cell == 0 || cell == joueur) sansCase.Add($"{qui} (carte {carte})");
            }
            Assert.Empty(sansCase);
        }

        /// <summary>
        /// Le combat de la quête 2529 : la quête à son étape, le joueur sur la carte, le PNJ 7772 est à poser ici
        /// et sa réponse lance le combat « Pupuces de la faille dimensionnelle », qui a un monstre pour démarrer.
        /// </summary>
        [Fact]
        public void Le_combat_de_la_quete_2529_se_lance_chez_le_pnj_7772()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var book = new QuestCatalogue();
            Assert.Equal(new[] { EtapeDemangeaison }, book.Of(QueteDemangeaison)!.Steps.Select(s => s.Id));

            var log = new QuestLog(book, () => 200, () => CarteDemangeaison);
            log.Restore(QueteDemangeaison, EtapeDemangeaison, null, false);

            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.Quests = log;
                session.State.MapId = CarteDemangeaison;

                Assert.Contains(QuestsServeur.WaveNpcsFor(CarteDemangeaison), n => n.Npc == PnjDemangeaison);

                var combat = QuestsServeur.WaveFightOfReply(PnjDemangeaison, CarteDemangeaison, 80424);
                Assert.NotNull(combat);
                Assert.Equal("2529/DEM-C1", combat!.Cle);
                Assert.NotNull(Vagues.Porteur(combat.LesVagues));
                Assert.Equal(3, combat.LesVagues.Liste.Count);

                // Pas sur une autre carte, ni une fois l'objectif fait.
                Assert.Null(QuestsServeur.WaveFightOfReply(PnjDemangeaison, CarteDemangeaison + 1, 80424));
                foreach (int o in combat.Objectifs) log.Tick(QueteDemangeaison, o);
                Assert.Null(QuestsServeur.WaveFightOfReply(PnjDemangeaison, CarteDemangeaison, 80424));
            }
        }
            /// <summary>
        /// VS4 : quand l'objectif du combat est « parler à ce PNJ », l'ouverture du dialogue le ferme avant que la
        /// réponse n'arrive. Le combat offert à l'ouverture (WaveFightReplies) doit rester lançable par sa réponse ;
        /// sans l'offre, l'objectif fait le retire toujours (test ci-dessus), et l'offre d'un personnage ne vaut
        /// pas pour un autre.
        /// </summary>
        [Fact]
        public void Le_combat_offert_reste_lancable_quand_parler_au_pnj_ferme_son_objectif()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            var book = new QuestCatalogue();
            // Un combat lancé par la réponse d'un PNJ, hors de l'arbre (offert par WaveFightReplies).
            var combat = Combats.Value.FirstOrDefault(c => c.Lancement == "pnj" && c.Reponse != 0 && !c.DansLArbre
                && c.Carte != 0 && c.Objectifs.Count > 0 && Vagues.Porteur(c.LesVagues) != null
                && book.Of(c.Quete)?.Steps.Any(s => s.Id == c.Etape) == true);
            Assert.NotNull(combat);

            var log = new QuestLog(book, () => 200, () => combat!.Carte);
            log.Restore(combat!.Quete, combat.Etape, null, false);

            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.Quests = log;
                session.State.MapId = combat.Carte;
                session.State.CharacterId = 930000401;   // à part : l'offre est notée par personnage

                // Le dialogue s'ouvre : la réponse du combat est offerte et le lance.
                Assert.Contains(combat.Reponse, QuestsServeur.WaveFightReplies(combat.Pnj));
                Assert.Equal(combat.Cle, QuestsServeur.WaveFightOfReply(combat.Pnj, combat.Carte, combat.Reponse)?.Cle);

                // Parler au PNJ ferme l'objectif du combat avant la réponse.
                foreach (int o in combat.Objectifs) log.Tick(combat.Quete, o);

                // La réponse lance quand même le combat offert.
                Assert.Equal(combat.Cle, QuestsServeur.WaveFightOfReply(combat.Pnj, combat.Carte, combat.Reponse)?.Cle);

                // Un autre personnage, même état, sans l'offre : rien.
                session.State.CharacterId = 930000402;
                Assert.Null(QuestsServeur.WaveFightOfReply(combat.Pnj, combat.Carte, combat.Reponse));
            }
        }

        /// <summary>
        /// VS6 : l'objectif du combat est « parler à ce PNJ » et toute la suite de l'étape est passée par le serveur
        /// (2529 : 19421 puis 19422-19426). Ouvrir le dialogue fermait 19421, la suite passait, l'étape finissait :
        /// la quête se rendait sans combat. Maintenant parler au PNJ 7772 laisse l'objectif ouvert, la réponse
        /// 80424 du modèle (DEM-C1 n'en cite aucune : toutes le lancent) lance le combat ; la victoire fermera l'objectif.
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task Parler_au_pnj_du_combat_ne_ferme_pas_son_objectif_ni_l_etape()
        {
            if (!File.Exists(Paths.QuestsJson)) return;
            QuestsServeur.Load();   // OnTalkingToAsync lit le catalogue du serveur
            var log = new QuestLog(QuestsServeur.Book!, () => 200, () => CarteDemangeaison);
            log.Restore(QueteDemangeaison, EtapeDemangeaison, null, false);
            log.Tick(QueteDemangeaison, 19420);   // passé par la prise

            var session = GameSession.SinSocket();
            using (SessionContext.Push(session))
            {
                session.State.Quests = log;
                session.State.MapId = CarteDemangeaison;
                session.State.CharacterId = 930000403;

                await QuestsServeur.OnTalkingToAsync(null!, PnjDemangeaison);

                var run = log.Run(QueteDemangeaison)!;
                Assert.False(run.Finished);
                Assert.Equal(EtapeDemangeaison, run.StepId);
                Assert.DoesNotContain(19421, run.Done);
                Assert.Equal("2529/DEM-C1", QuestsServeur.WaveFightOfReply(PnjDemangeaison, CarteDemangeaison, 80424)?.Cle);
            }

            // Les trois combats de la famille ; pas un autre PNJ, ni une autre carte.
            Assert.True(QuestsServeur.ObjectifDuCombatChezCePnj(2529, 19421, 7772, 234751496));
            Assert.True(QuestsServeur.ObjectifDuCombatChezCePnj(1585, 9315, 646, 145228291));
            Assert.True(QuestsServeur.ObjectifDuCombatChezCePnj(2487, 18934, 7159, 88085777));
            Assert.False(QuestsServeur.ObjectifDuCombatChezCePnj(2529, 19421, 7640, 234751496));
            Assert.False(QuestsServeur.ObjectifDuCombatChezCePnj(2529, 19421, 7772, 234751491));
        }
    }
}

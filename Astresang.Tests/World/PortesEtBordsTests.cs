using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Maps;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>Étape D1b-132 (lot J08) : bords de carte, passages du graphe du client, sortie d'Incarnam.</summary>
    public sealed class PortesEtBordsTests
    {
        private const long Ici = 144574466;

        private static Dictionary<long, long[]> Voisines(long droite, long gauche, long haut, long bas)
            => new() { [Ici] = new[] { droite, gauche, haut, bas } };

        // ─── le côté par lequel on sort ──────────────────────────────────────────

        [Theory]
        [InlineData(545, 40L, CoteDeCarte.Bas)]     // coin bas droite, le jeu demande la carte du bas
        [InlineData(545, 10L, CoteDeCarte.Droite)]  // même case, il demande celle de droite
        [InlineData(532, 40L, CoteDeCarte.Bas)]     // coin bas gauche
        [InlineData(532, 20L, CoteDeCarte.Gauche)]
        [InlineData(13, 30L, CoteDeCarte.Haut)]     // coin haut droite
        [InlineData(0, 20L, CoteDeCarte.Gauche)]
        public void Dans_un_coin_la_carte_demandee_dit_le_cote(int cell, long demande, CoteDeCarte attendu)
        {
            var cote = BordsDeCarte.CoteDemande(Ici, cell, demande, null, Voisines(10, 20, 30, 40));

            Assert.Equal(attendu, cote);
        }

        [Fact]
        public void Deux_cotes_qui_ont_la_meme_voisine_partent_du_cote_de_la_case()
        {
            var scroll = new MapScrollAction { MapId = Ici, RightMapId = 40, BottomMapId = 40 };

            Assert.Equal(CoteDeCarte.Bas, BordsDeCarte.CoteDemande(Ici, 534, 40, scroll, new Dictionary<long, long[]>()));
        }

        [Fact]
        public void Un_cote_que_la_case_ne_touche_pas_n_est_jamais_choisi()
        {
            Assert.Equal(CoteDeCarte.Aucun, BordsDeCarte.CoteDemande(Ici, 293, 40, null, Voisines(10, 20, 30, 40)));
            Assert.Equal(CoteDeCarte.Aucun, BordsDeCarte.CoteDemande(Ici, 280 + 5, 10, null, Voisines(10, 20, 30, 40)));
        }

        [Fact]
        public void L_exception_de_la_case_passe_avant_celle_du_cote()
        {
            using var doc = JsonDocument.Parse(
                "{\"exceptions\":[{\"map\":1,\"side\":\"left\",\"to\":7},{\"map\":1,\"side\":\"left\",\"to\":9,\"cells\":[504,518]}]}");
            var table = BordsDeCarte.LireExceptions(doc.RootElement);

            Assert.Equal(9, BordsDeCarte.Exception(1, CoteDeCarte.Gauche, 518, table));
            Assert.Equal(7, BordsDeCarte.Exception(1, CoteDeCarte.Gauche, 280, table));
            Assert.Equal(0, BordsDeCarte.Exception(1, CoteDeCarte.Droite, 293, table));
        }

        [Fact]
        public void Le_bord_du_marais_a_une_arrivee_de_repli_dans_le_graphe()
        {
            Assert.Equal(195301388L, BordsDeCarte.Exception(134659, CoteDeCarte.Droite, 125));
            Assert.Equal(0L, BordsDeCarte.Exception(134659, CoteDeCarte.Droite, 111));
        }

        private sealed class FaitsDuMarais(bool enCours, bool objectif, bool finie) : IQuestFacts
        {
            public int Level => 200;
            public long MapId => 134659;
            public bool Active(int quete) => enCours && quete == 2041;
            public bool Finished(int quete) => finie && quete == 2041;
            public bool ObjectiveDone(int id) => objectif && id == 14510;
        }

        [Theory]
        [InlineData(false, false, false, 195301388L)]
        [InlineData(true, false, false, 195301388L)]
        [InlineData(false, true, false, 195301388L)]
        [InlineData(true, true, false, 195301386L)]
        [InlineData(false, false, true, 195301386L)]
        public void Le_bord_du_marais_suit_la_progression_de_quete(
            bool enCours, bool objectif, bool finie, long carte)
        {
            Assert.Equal(carte, BordsDeCarte.Exception(134659, CoteDeCarte.Droite, 125,
                faits: new FaitsDuMarais(enCours, objectif, finie)));
        }

        [Theory]
        // Relecture D1b-185 (R2) : depuis une autre case du bord (111), le repli général donnait la variante 195301386
        // de la quête 2041 sans regarder sa condition. Le résolveur complet la garde fermée tant qu'elle n'est pas remplie.
        [InlineData(111, false, false, false, 195301388L)]   // progression absente
        [InlineData(111, true, false, false, 195301388L)]    // quête en cours, objectif 14510 pas fait
        [InlineData(111, true, true, false, 195301386L)]     // objectif fait
        [InlineData(111, false, false, true, 195301386L)]    // quête finie
        [InlineData(125, false, false, false, 195301388L)]
        [InlineData(125, false, false, true, 195301386L)]
        public void Le_bord_du_marais_ne_donne_la_variante_de_quete_qu_a_sa_condition(
            int cell, bool enCours, bool objectif, bool finie, long carte)
        {
            Assert.Equal(carte, BordsDeCarte.Resoudre(134659, CoteDeCarte.Droite, cell, () => 195301386L,
                faits: new FaitsDuMarais(enCours, objectif, finie)));
        }

        [Fact]
        public void Le_repli_general_garde_ses_autres_cartes()
        {
            // Une carte qui n'est pas une variante sous condition passe comme avant ; sans exception, rien ne change.
            Assert.Equal(195301388L, BordsDeCarte.Resoudre(134659, CoteDeCarte.Droite, 111, () => 195301388L,
                faits: new FaitsDuMarais(false, false, false)));
            Assert.Equal(42L, BordsDeCarte.Resoudre(1, CoteDeCarte.Droite, 111, () => 42L));
        }

        [Fact]
        public void Les_exceptions_livrees_se_lisent_et_ne_citent_que_des_cases_de_leur_bord()
        {
            string fichier = Paths.Resolve(BordsDeCarte.FichierExceptions);
            if (!File.Exists(fichier)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(fichier));
            var table = BordsDeCarte.LireExceptions(doc.RootElement);

            Assert.NotEmpty(table);
            foreach (var ((_, cote), lignes) in table)
                foreach (var ligne in lignes)
                    foreach (int cell in ligne.Cases ?? System.Array.Empty<int>())
                        Assert.Contains(cote, BordsDeCarte.CotesDe(cell));
        }

        [Fact]
        public void Case_d_en_face_bloquee_on_reste_du_cote_du_mur_ou_l_on_entre()
        {
            // 434 est visée et bloquée. 448 (colonne 0) est le bord d'entrée ; 435 n'y touche pas.
            var cases = new HashSet<int> { 448, 435 };
            Assert.False(MapGeometry.Distance(448, 435) <= 1);

            Assert.Equal(448, BordsDeCarte.Arrivee(cases, 434, CoteDeCarte.Gauche));
            Assert.Equal(434, BordsDeCarte.Arrivee(new HashSet<int> { 434, 448 }, 434, CoteDeCarte.Gauche));
        }

        [Fact]
        public void Sans_case_au_bord_on_prend_la_plus_proche_pour_l_oeil()
        {
            // 295 est deux demi-largeurs à droite de 294 ; 308 est juste en dessous à droite : plus près.
            Assert.Equal(308, BordsDeCarte.Arrivee(new HashSet<int> { 295, 308 }, 294, CoteDeCarte.Haut));
        }

        // ─── le catalogue du graphe du client ────────────────────────────────────

        [Theory]
        [InlineData(114, true)]
        [InlineData(184, true)]
        [InlineData(339, true)]
        [InlineData(469, false)]
        [InlineData(0, false)]
        public void Les_competences_d_un_passage(int competence, bool admise)
            => Assert.Equal(admise, TeleportManager.EstCompetenceDePassage(competence));

        [Fact]
        public void Un_passage_au_sol_hors_de_la_carte_est_laisse()
        {
            using var doc = JsonDocument.Parse(
                "{\"floors\":[{\"sourceMapId\":1,\"sourceCellId\":85,\"destinationMapId\":2,\"destinationCellId\":391}," +
                "{\"sourceMapId\":1,\"sourceCellId\":700,\"destinationMapId\":2,\"destinationCellId\":391}]}");

            var passage = Assert.Single(TeleportManager.LireLesPassagesAuSol(doc.RootElement));
            Assert.Equal(85, passage.SourceCellId);
            Assert.Equal(0, passage.ElementId);
        }

        [Fact]
        public void Le_catalogue_du_graphe_ne_mene_dans_aucune_salle_de_donjon()
        {
            string fichier = Paths.Resolve(TeleportManager.ClientGraphFile);
            string donjons = Paths.Resolve("dungeons.json");
            if (!File.Exists(fichier) || !File.Exists(donjons)) return;

            var salles = new HashSet<long>();
            using (var doc = JsonDocument.Parse(File.ReadAllText(donjons)))
                foreach (var donjon in doc.RootElement.EnumerateObject())
                    if (donjon.Value.ValueKind == JsonValueKind.Object && donjon.Value.TryGetProperty("rooms", out var liste))
                        foreach (var salle in liste.EnumerateArray()) salles.Add(salle.GetInt64());

            using var catalogue = JsonDocument.Parse(File.ReadAllText(fichier));
            var cases = new HashSet<(long, int)>();
            foreach (string nom in new[] { "routes", "floors" })
            {
                foreach (var ligne in catalogue.RootElement.GetProperty(nom).EnumerateArray())
                {
                    long de = ligne.GetProperty("sourceMapId").GetInt64();
                    Assert.DoesNotContain(de, salles);
                    Assert.DoesNotContain(ligne.GetProperty("destinationMapId").GetInt64(), salles);
                    Assert.True(MapGeometry.IsValid(ligne.GetProperty("destinationCellId").GetInt32()));
                    Assert.True(cases.Add((de, ligne.GetProperty("sourceCellId").GetInt32())), $"deux passages sur une case de {de}");
                    if (nom == "routes")
                        Assert.True(TeleportManager.EstCompetenceDePassage(ligne.GetProperty("skillId").GetInt32()));
                }
            }
        }

        [Fact]
        public void La_liste_des_zaaps_montre_le_zaap_enregistre()
        {
            Assert.Equal(191105026, Astresang.Server.Handlers.ZaapTravelHandler.ZaapEnregistre(191105026, 154010371, _ => true));
            Assert.Equal(154010371, Astresang.Server.Handlers.ZaapTravelHandler.ZaapEnregistre(0, 154010371, _ => true));
            Assert.Equal(154010371, Astresang.Server.Handlers.ZaapTravelHandler.ZaapEnregistre(123, 154010371, _ => false));
        }

        [Fact]
        public void Le_catalogue_du_graphe_ne_prend_aucun_etabli()
        {
            string fichier = Paths.Resolve(TeleportManager.ClientGraphFile);
            string etablis = Paths.Resolve(Workshops.UnplacedFile);
            if (!File.Exists(fichier) || !File.Exists(etablis)) return;

            var pris = new HashSet<string>();
            using (var doc = JsonDocument.Parse(File.ReadAllText(etablis)))
                foreach (var e in doc.RootElement.GetProperty("etablis").EnumerateObject()) pris.Add(e.Name);

            using var catalogue = JsonDocument.Parse(File.ReadAllText(fichier));
            foreach (var ligne in catalogue.RootElement.GetProperty("routes").EnumerateArray())
                Assert.DoesNotContain($"{ligne.GetProperty("sourceMapId").GetInt64()}:{ligne.GetProperty("elementId").GetInt32()}", pris);
        }

        // ─── la sortie d'Incarnam ────────────────────────────────────────────────

        private const long AireDeLEnvol = 153880835;
        private const long TempleDesDouze = 192416776;
        private const int PortailVersAstrub = 4398;

        [Fact]
        public void Le_portail_vers_astrub_est_pose_et_mene_au_temple_des_douze()
        {
            string poses = Paths.ContentFile(NpcSpawnContent.AuthoredFile);
            string dialogues = Path.Combine(Path.GetDirectoryName(poses)!, "dialogues.json");
            if (!File.Exists(poses) || !File.Exists(dialogues)) return;

            using (var doc = JsonDocument.Parse(File.ReadAllText(poses)))
            {
                Assert.Contains(doc.RootElement.GetProperty("spawns").EnumerateArray(),
                    s => s.GetProperty("map").GetInt64() == AireDeLEnvol && s.GetProperty("npc").GetInt32() == PortailVersAstrub
                         && !s.TryGetProperty("remove", out _));
            }

            using (var doc = JsonDocument.Parse(File.ReadAllText(dialogues)))
            {
                var portail = doc.RootElement.GetProperty("dialogues").EnumerateArray()
                                 .Single(d => d.GetProperty("npc").GetInt32() == PortailVersAstrub);
                // « teleport », la clé que lit NpcDialogueContent : « teleportsTo » est ignorée sans message.
                Assert.Contains(portail.GetProperty("lines").EnumerateArray().SelectMany(l => l.GetProperty("choices").EnumerateArray()),
                    c => c.TryGetProperty("teleport", out var vers) && vers.GetInt64() == TempleDesDouze);
            }
        }
    }
}

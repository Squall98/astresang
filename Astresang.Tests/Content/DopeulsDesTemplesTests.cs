using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Combat;
using Astresang.Server.Reglages;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.Content
{
    /// <summary>
    /// Étape D1b-302 : chez les 19 maîtres des Dopeuls, « Commencer l'entraînement » lance le combat contre le
    /// Dopeul du temple (le monstre de l'objectif « vaincre » de la quête du temple), au grade le plus proche
    /// du niveau du personnage.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class DopeulsDesTemplesTests
    {
        private static string Path => Paths.ContentFile(NpcDialogueContent.AuthoredFile);

        // PNJ maître des Dopeuls -> Dopeul (outils\dopeuls.json de D1b-302, lu dans les quêtes du client).
        private static readonly Dictionary<int, int> Attendus = new()
        {
            [436] = 161, [439] = 168, [441] = 163, [434] = 167, [438] = 165, [442] = 169, [443] = 455,
            [433] = 160, [672] = 2691, [440] = 162, [437] = 164, [435] = 166, [1414] = 3111, [1425] = 3132,
            [1594] = 3286, [2834] = 3976, [3053] = 4290, [3713] = 4777, [6836] = 7226,
        };

        [Fact]
        public void Chaque_maitre_lance_son_dopeul_par_ses_deux_reponses_d_entrainement()
        {
            if (!File.Exists(Path)) return;
            var store = NpcDialogueContent.Load(Path);
            var arbres = store.Rows.Select(r => r.Value.Value).ToList();
            foreach (var (pnj, dopeul) in Attendus)
            {
                var arbre = Assert.Single(arbres, a => a.NpcId == pnj);
                var combats = arbre.Lines.SelectMany(l => l.Choices).Where(c => c.Fights != 0).ToList();
                Assert.Equal(2, combats.Count);
                Assert.All(combats, c => Assert.Equal(dopeul, c.Fights));
                Assert.Contains(combats, c => c.StartsQuest != 0 && c.StartsQuest != 470);   // la quête du temple
                Assert.Contains(combats, c => c.Quest == 470);                                // la tournée
            }
        }

        [Fact]
        public void Le_grade_suit_le_niveau_du_personnage()
        {
            var dopeul = new MobSpawnManager.MonsterData();
            foreach (int niveau in new[] { 20, 40, 60, 80, 100, 120 })
                dopeul.Grades.Add(new MobSpawnManager.MonsterGrade { Level = niveau });
            Assert.Equal(0, NpcHandler.GradeDuDopeul(dopeul, 1));
            Assert.Equal(2, NpcHandler.GradeDuDopeul(dopeul, 61));
            Assert.Equal(5, NpcHandler.GradeDuDopeul(dopeul, 200));
            Assert.Equal(0, NpcHandler.GradeDuDopeul(null, 50));
        }

        // Décision du 1/12 : un combat par jour (heure française) et par personnage contre chaque Dopeul.
        [Fact]
        public void Un_seul_combat_par_jour_et_par_personnage_contre_chaque_dopeul()
        {
            string dossier = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dopeuls-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dossier);
            var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(reglages);
            try
            {
                Assert.True(ReglagesServeur.Booleen(ReglagesDopeuls.UnCombatParJour));   // allumé par défaut
                var jour = DopeulsDuJour.Creer($"Data Source={System.IO.Path.Combine(dossier, "monde.db").Replace('\\', '/')};Pooling=False");
                var midi = new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc);           // 12 h à Paris

                Assert.True(jour.Prendre(1, 161, midi));
                Assert.False(jour.Prendre(1, 161, midi.AddHours(10)));                       // 22 h : même jour
                Assert.True(jour.Prendre(1, 168, midi));                                     // un autre temple
                Assert.True(jour.Prendre(2, 161, midi));                                     // un autre personnage
                Assert.True(jour.Prendre(1, 161, midi.AddHours(12.5)));                      // 23 h 30 UTC = 0 h 30 à Paris

                Assert.True(reglages.Changer(ReglagesDopeuls.UnCombatParJour, "non", "test").Ok);
                Assert.True(jour.Prendre(1, 161, midi.AddHours(13)));                        // éteint : sans limite
            }
            finally
            {
                ReglagesServeur.Remplacer(null);
                try { Directory.Delete(dossier, true); } catch { }
            }
        }
    }
}

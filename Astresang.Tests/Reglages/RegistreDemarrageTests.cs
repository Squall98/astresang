using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Xunit;

namespace Astresang.Tests.Reglages
{
    /// <summary>Le registre de démarrage (D1a-11) : l'ordre, les interrupteurs, les erreurs.</summary>
    public class RegistreDemarrageTests
    {
        private static ModuleDemarrage M(string nom, List<string> trace, bool essentiel = false, params string[] apres)
            => new(nom, nom, () => trace.Add(nom)) { Essentiel = essentiel, Apres = apres };

        private static ServiceReglages Reglages(IEnumerable<ModuleDemarrage> modules)
            => new(modules.Where(m => !m.Essentiel)
                          .Select(m => Reglage.OuiNon(m.CleInterrupteur, "Modules", m.Nom, true) with { PriseEffet = PriseEffet.AuRedemarrage }),
                   null, Profil.Developpement);

        [Fact]
        public void Sans_dependance_l_ordre_est_celui_de_la_declaration()
        {
            var t = new List<string>();
            var modules = new[] { M("A", t), M("B", t), M("C", t) };
            Assert.Equal(new[] { "A", "B", "C" }, RegistreDemarrage.Ordonner(modules).Select(m => m.Nom));
        }

        [Fact]
        public void Un_module_demarre_apres_ce_qu_il_attend_meme_declare_avant()
        {
            var t = new List<string>();
            var modules = new[] { M("Quetes", t, false, "Pnj"), M("Base", t), M("Pnj", t, false, "Base") };
            Assert.Equal(new[] { "Base", "Pnj", "Quetes" }, RegistreDemarrage.Ordonner(modules).Select(m => m.Nom));
        }

        [Fact]
        public void Avant_permet_de_s_inserer_devant_un_module_existant()
        {
            var t = new List<string>();
            var nouveau = new ModuleDemarrage("Nouveau", "n", () => { }) { Avant = new[] { "B" } };
            var modules = new[] { M("A", t), M("B", t), nouveau };
            Assert.Equal(new[] { "A", "Nouveau", "B" }, RegistreDemarrage.Ordonner(modules).Select(m => m.Nom));
        }

        [Fact]
        public void Les_erreurs_de_declaration_sont_refusees()
        {
            var t = new List<string>();
            Assert.Throws<InvalidOperationException>(() => RegistreDemarrage.Ordonner(new[] { M("A", t), M("a", t) }));
            Assert.Throws<InvalidOperationException>(() => RegistreDemarrage.Ordonner(new[] { M("A", t, false, "Fantome") }));
            Assert.Throws<InvalidOperationException>(() => RegistreDemarrage.Ordonner(new[] { M("A", t, false, "B"), M("B", t, false, "A") }));
            Assert.Throws<InvalidOperationException>(() => RegistreDemarrage.Ordonner(new[] { M("Coupable", t), M("Vital", t, true, "Coupable") }));
        }

        [Fact]
        public void Un_module_coupe_ne_demarre_pas_ni_ceux_qui_l_attendent()
        {
            var t = new List<string>();
            var modules = new[] { M("Base", t, true), M("Songes", t, false, "Base"), M("BoutiqueSonges", t, false, "Songes"), M("Combat", t, true, "Base") };
            var catalogue = Reglages(modules).Catalogue.ToList();
            using var b = new BaseJetable();
            new ServiceReglages(catalogue, b.Magasin(), Profil.Developpement).Changer("module.songes.actif", "non", "test");
            var auRedemarrage = new ServiceReglages(catalogue, b.Magasin(), Profil.Developpement);
            var journal = new List<string>();

            var bilan = RegistreDemarrage.ToutDemarrer(modules, auRedemarrage, journal.Add);

            Assert.Equal(new[] { "Base", "Combat" }, t);
            Assert.False(bilan.Single(x => x.Nom == "Songes").Lance);
            Assert.Contains("Songes", bilan.Single(x => x.Nom == "BoutiqueSonges").Raison);
            Assert.Contains(journal, l => l.Contains("2 modules lancés sur 4"));
        }

        [Fact]
        public void Un_module_qui_plante_arrete_le_demarrage_en_le_nommant()
        {
            var modules = new[] { new ModuleDemarrage("Casse", "c", () => throw new InvalidOperationException("boum")) };
            var ex = Assert.Throws<InvalidOperationException>(() =>
                RegistreDemarrage.ToutDemarrer(modules, Reglages(modules), _ => { }));
            Assert.Contains("Casse", ex.Message);
            Assert.Contains("boum", ex.Message);
        }

        /// <summary>
        /// Le démarrage garde l'ordre historique des modules. Les ateliers et les ressources
        /// sont initialisés avant les téléporteurs pour réserver leurs interactifs.
        /// </summary>
        [Fact]
        public void Les_modules_de_toujours_suivent_l_ordre_du_demarrage()
        {
            string[] attendu =
            {
                "Database", "Dungeons", "Maps", "MobSpawn", "Experience", "Spells", "BreedStatCost", "Effects",
                "ItemSets", "EffectFields", "Jobs", "Skills", "Recipes", "Interactives", "HavenBagStore",
                "Wardrobe", "Titles", "Cosmetics", "EquipmentSkins", "Koliseo", "Dreams", "Merkasako", "Zaapis",
                "Bins", "Anomalies", "Houses", "Workshops", "Resources", "Teleports", "Forgemagic",
                "InfoMessages", "Challenges", "InteractiveRegistry", "Mounts", "UnknownPackets", "Vendors",
                "Npcs", "DungeonDoor", "NpcShops", "Quests", "Readables", "Achievements", "TokenShops",
                "FightHandlers", "WorldEntry", "RegressionGuard",
            };
            var modules = RegistreDemarrage.Decouvrir(typeof(RegistreDemarrage).Assembly);
            // Les modules ajoutés depuis (leur propre IFournitModules, ex. JournalCombats) passent
            // derrière : on ne regarde ici que l'ordre de ceux de toujours.
            Assert.Equal(attendu, RegistreDemarrage.Ordonner(modules).Select(m => m.Nom).Where(attendu.Contains));
        }

        [Fact]
        public void Chaque_module_qu_on_peut_couper_a_son_interrupteur_dans_le_catalogue()
        {
            var catalogue = ReglagesServeur.DeclaresDans(typeof(RegistreDemarrage).Assembly).Select(r => r.Cle).ToHashSet();
            var coupables = RegistreDemarrage.Decouvrir(typeof(RegistreDemarrage).Assembly).Where(m => !m.Essentiel).ToList();
            Assert.NotEmpty(coupables);
            Assert.All(coupables, m => Assert.Contains(m.CleInterrupteur, catalogue));
            Assert.Contains("module.koliseo.actif", catalogue);
        }
    }
}

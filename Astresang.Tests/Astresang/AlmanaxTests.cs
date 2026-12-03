using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Launcher;
using Astresang.Server.Ajouts.Almanax;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Quests;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// L'Almanax (étape D1b-36) : le jour du calendrier lu dans les données du client, la quête
    /// d'offrande du jour (critère « Ad »), une offrande par jour, le bonus du jour dans les taux.
    /// Aucun crochet statique n'est posé ici : tout se teste par les fonctions pures.
    /// </summary>
    public sealed class AlmanaxTests
    {
        private sealed class Faits : IQuestFacts
        {
            public int Level { get; init; } = 50;
            public long MapId => 0;
            public int? Jour { get; init; }
            public bool Finished(int questId) => false;
            public bool Active(int questId) => false;
            public bool ObjectiveDone(int objectiveId) => false;
            public int? AlmanaxDay => Jour;
        }

        private sealed class Monde : IMondeAlmanax
        {
            public Dictionary<long, int> SousZones { get; } = new();
            public Dictionary<int, int> Zones { get; } = new();
            public Dictionary<int, int> Races { get; } = new();
            public int SousZone(long carte) => SousZones.TryGetValue(carte, out int s) ? s : 0;
            public int Zone(int sousZone) => Zones.TryGetValue(sousZone, out int z) ? z : 0;
            public int Race(int monstre) => Races.TryGetValue(monstre, out int r) ? r : 0;
        }

        private static ServiceReglages Reglages()
            => new(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);

        private static JourAlmanax Jour(int id) => CalendrierAlmanax.ParIdentifiant(id)!;

        // ─── Le calendrier ──────────────────────────────────────────────────────────

        [Fact]
        public void Chaque_jour_de_l_annee_a_son_entree_et_sa_quete_meme_le_29_fevrier()
        {
            foreach (int annee in new[] { 2027, 2028 })
            {
                int fetes = 0;
                for (var d = new DateTime(annee, 1, 1); d.Year == annee; d = d.AddDays(1))
                {
                    var j = CalendrierAlmanax.Jour(d);
                    Assert.NotNull(j);
                    Assert.True(j!.Quete > 0, $"{d:dd/MM} : entrée {j.Id} sans quête");
                    // Un jour précis gagne toujours sur une saison ; une fête datée (catégorie 3,
                    // Pâques, Ganks Fivingue… écrites année par année jusqu'en 2031-2035) gagne sur lui.
                    Assert.True(j.Dates.Length == 1 || j.Categorie == 3, $"{d:dd/MM} : entrée {j.Id}");
                    if (j.Categorie == 3) fetes++;
                }
                Assert.InRange(fetes, 1, 10);
            }
        }

        [Fact]
        public void Le_jour_precis_gagne_sur_la_saison()
        {
            // Le 01/09 est à la fois le jour 1 et dans la saison d'été (entrée 2, 33 dates).
            Assert.Equal(1, CalendrierAlmanax.Jour(new DateTime(2027, 9, 1))!.Id);
            Assert.Equal(4, CalendrierAlmanax.Jour(new DateTime(2027, 9, 19))!.Id);
            Assert.Contains("*/07/*", Jour(2).Dates);
        }

        [Theory]
        [InlineData("01/09/*", 2027, 9, 1, 2)]
        [InlineData("01/09/*", 2027, 9, 2, 0)]
        [InlineData("*/07/*", 2027, 7, 14, 1)]
        [InlineData("*/07/*", 2027, 8, 14, 0)]
        [InlineData("08/10/2012", 2012, 10, 8, 3)]
        [InlineData("08/10/2012", 2027, 10, 8, 0)]
        [InlineData("n'importe quoi", 2027, 10, 8, 0)]
        public void La_precision_d_un_motif(string motif, int a, int m, int j, int attendu)
            => Assert.Equal(attendu, CalendrierAlmanax.Precision(motif, new DateTime(a, m, j)));

        [Fact]
        public void Une_annee_precise_gagne_sur_jour_et_mois()
        {
            var jours = new[]
            {
                new JourAlmanax(10, new[] { "08/10/*" }, 0, 0, 1, 0, 0, 0, Array.Empty<BonusAlmanax>()),
                new JourAlmanax(11, new[] { "08/10/2012", "14/10/2013" }, 0, 0, 2, 0, 0, 0, Array.Empty<BonusAlmanax>()),
            };
            Assert.Equal(11, CalendrierAlmanax.Jour(new DateTime(2012, 10, 8), jours)!.Id);
            Assert.Equal(10, CalendrierAlmanax.Jour(new DateTime(2014, 10, 8), jours)!.Id);
        }

        [Fact]
        public void Les_quetes_d_offrande_sont_celles_du_catalogue_chez_Theodoran_Ax()
        {
            var book = new QuestCatalogue();
            if (!book.Ready) return;
            foreach (var j in DonneesAlmanax.Jours)
            {
                var q = book.Of(j.Quete);
                Assert.NotNull(q);
                Assert.Contains("Ad=" + j.Id, q!.Criterion);
                Assert.Contains(q.Givers, g => g.NpcId == 1625 && g.MapId == 101450251);
                var (objet, nombre) = ServiceAlmanax.Offrande(q);
                Assert.True(objet > 0 && nombre > 0, $"quête {j.Quete} sans offrande");
                Assert.True(ServiceAlmanax.DonneeIci(q, 1625, 101450251));
                Assert.False(ServiceAlmanax.DonneeIci(q, 1625, 1));
            }
        }

        // ─── Le critère « Ad » ──────────────────────────────────────────────────────

        [Fact]
        public void Ad_vaut_seulement_le_jour_dit()
        {
            Assert.True(QuestCriterion.Judge("PL>19&Ad=1", new Faits { Jour = 1 }).Met);
            Assert.False(QuestCriterion.Judge("PL>19&Ad=1", new Faits { Jour = 2 }).Met);
            Assert.False(QuestCriterion.Judge("PL>19&Ad=1", new Faits { Jour = 1, Level = 10 }).Met);
            Assert.True(QuestCriterion.Judge("PL>19&(Ad=2|Ad=129|Ad=130|Ad=131)", new Faits { Jour = 130 }).Met);
            Assert.True(QuestCriterion.Judge("PL>19&Ad=1", new Faits { Jour = 1 }).FullyJudged);
        }

        [Fact]
        public void Sans_jour_connu_Ad_reste_laisse_passer_et_signale()
        {
            var v = QuestCriterion.Judge("PL>19&Ad=1", new Faits { Jour = null });
            Assert.True(v.Met);
            Assert.Contains("Ad=1", v.Skipped);
        }

        // ─── Une offrande par jour ──────────────────────────────────────────────────

        [Fact]
        public void Une_offrande_rendue_ne_se_reprend_que_le_lendemain()
        {
            string db = Path.Combine(Path.GetTempPath(), "almanax-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                var m = MagasinAlmanax.Creer($"Data Source={db}");
                var jour = new DateTime(2027, 9, 1);
                int quete = Jour(1).Quete;
                Assert.True(ServiceAlmanax.RepetitionPermise(quete, 7, jour, m));
                m.Noter(7, quete, jour);
                Assert.False(ServiceAlmanax.RepetitionPermise(quete, 7, jour, m));
                Assert.True(ServiceAlmanax.RepetitionPermise(quete, 8, jour, m));          // un autre personnage
                Assert.True(ServiceAlmanax.RepetitionPermise(quete, 7, jour.AddYears(1), m)); // l'an prochain
                Assert.True(ServiceAlmanax.RepetitionPermise(1, 7, jour, m));              // pas une offrande
                Assert.Equal("2027-09-01", m.Derniere(7, quete));
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { File.Delete(db); } catch (IOException) { }
            }
        }

        // ─── Le bonus du jour ───────────────────────────────────────────────────────

        private static ISet<int> Types(GainTaux g) => ServiceAlmanax.TypesDe(g, Reglages());

        [Fact]
        public void Bonus_d_XP_dans_une_sous_zone()
        {
            // Jour 1 : +100 % d'XP dans la Chambre des maléfices (sous-zone 1030).
            var monde = new Monde();
            monde.SousZones[555] = 1030;
            monde.SousZones[556] = 1;
            var ici = new ContexteTaux { Carte = 555, Monstre = 31 };
            Assert.Equal(100m, BonusDuJour.Pourcent(Jour(1), GainTaux.Xp, ici, monde, Types));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(1), GainTaux.Butin, ici, monde, Types));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(1), GainTaux.Xp, ici with { Carte = 556 }, monde, Types));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(1), GainTaux.Xp, new ContexteTaux(), monde, Types));
        }

        [Fact]
        public void Bonus_d_XP_et_de_butin_sur_une_race_ou_un_monstre()
        {
            // Jour 4 : +50 % d'XP et de butin sur les pirates (races 41, 86, 76, 287 et cinq monstres).
            var monde = new Monde();
            monde.Races[9001] = 41;
            monde.Races[9002] = 1;
            Assert.Equal(50m, BonusDuJour.Pourcent(Jour(4), GainTaux.Xp, new ContexteTaux { Monstre = 9001 }, monde, Types));
            Assert.Equal(50m, BonusDuJour.Pourcent(Jour(4), GainTaux.Butin, new ContexteTaux { Monstre = 9001 }, monde, Types));
            Assert.Equal(50m, BonusDuJour.Pourcent(Jour(4), GainTaux.Butin, new ContexteTaux { Monstre = 2538 }, monde, Types));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(4), GainTaux.Xp, new ContexteTaux { Monstre = 9002 }, monde, Types));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(4), GainTaux.Kamas, new ContexteTaux { Monstre = 9001 }, monde, Types));
        }

        [Fact]
        public void Bonus_d_XP_des_metiers_pour_un_metier()
        {
            // Jour 37 : +50 % d'XP pour les bûcherons (2), mineurs (24), alchimistes (26) et éleveurs (79).
            var monde = new Monde();
            Assert.Equal(50m, BonusDuJour.Pourcent(Jour(37), GainTaux.XpMetier, new ContexteTaux { Metier = 26 }, monde, Types));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(37), GainTaux.XpMetier, new ContexteTaux { Metier = 11 }, monde, Types));
        }

        [Fact]
        public void Un_bonus_d_un_autre_genre_ne_touche_aucun_gain()
        {
            // Jour 11 : « Minerai abondant » (type 7) : rien dans le registre.
            var monde = new Monde();
            foreach (var g in Enum.GetValues<GainTaux>())
                Assert.Equal(0m, BonusDuJour.Pourcent(Jour(11), g, new ContexteTaux { Monstre = 1, Carte = 1, Metier = 24 }, monde, Types));
        }

        [Fact]
        public void Le_bonus_passe_par_le_registre_des_taux()
        {
            var reglages = Reglages();
            var monde = new Monde();
            monde.SousZones[555] = 1030;
            var registre = new RegistreTaux();
            registre.Inscrire(new SourceTaux(BonusDuJour.Source, CoucheTaux.Personnel, (g, c) =>
                BonusDuJour.Pourcent(Jour(1), g, c, monde, x => ServiceAlmanax.TypesDe(x, reglages))));
            var calcul = registre.Calculer(GainTaux.Xp, new ContexteTaux { Carte = 555, Reglages = reglages });
            var perso = calcul.Couches.Single(c => c.Couche == CoucheTaux.Personnel);
            Assert.Contains(perso.Lignes, l => l.Source == BonusDuJour.Source && l.Valeur == 100m);
        }

        // ─── Challenges augmentés (étape D1b-135b, G052) ───────────────────────────

        private static ISet<int> TypesDefis() => BonusDuJour.LireTypes(Reglages().Valeur(ServiceAlmanax.CleTypesDefis));

        [Fact]
        public void Challenges_augmentes_sur_une_race_ajoutent_une_part_du_bonus_des_defis()
        {
            // Jour 14 : « bonus des challenges réussis augmentés de 125 % sur l'Équipage du Grolandais » (race 86).
            var monde = new Monde();
            monde.Races[9001] = 86;
            monde.Races[9002] = 1;
            var grolandais = new ContexteTaux { Monstre = 9001, DefisXp = 40, DefisButin = 20 };
            Assert.Equal(50m, BonusDuJour.DefisAugmentes(Jour(14), GainTaux.Xp, grolandais, monde, TypesDefis()));
            Assert.Equal(25m, BonusDuJour.DefisAugmentes(Jour(14), GainTaux.Butin, grolandais, monde, TypesDefis()));
            Assert.Equal(0m, BonusDuJour.DefisAugmentes(Jour(14), GainTaux.Kamas, grolandais, monde, TypesDefis()));
            Assert.Equal(0m, BonusDuJour.DefisAugmentes(Jour(14), GainTaux.Xp, grolandais with { Monstre = 9002 }, monde, TypesDefis()));
            // Sans défi réussi : rien.
            Assert.Equal(0m, BonusDuJour.DefisAugmentes(Jour(14), GainTaux.Xp, grolandais with { DefisXp = 0 }, monde, TypesDefis()));
            // Un jour sans ce bonus : rien ; et les challenges augmentés ne passent pas pour de l'XP.
            Assert.Equal(0m, BonusDuJour.DefisAugmentes(Jour(1), GainTaux.Xp, grolandais, monde, TypesDefis()));
            Assert.Equal(0m, BonusDuJour.Pourcent(Jour(14), GainTaux.Xp, grolandais, monde, Types));
        }

        [Fact]
        public void Challenges_augmentes_sans_condition_et_avec_les_metiers_le_meme_jour()
        {
            // Jour 2 : défis +75 % partout, et XP des métiers +25 % : les deux comptent, chacun à sa place.
            var monde = new Monde();
            var c = new ContexteTaux { DefisXp = 20, Metier = 24 };
            Assert.Equal(15m, BonusDuJour.DefisAugmentes(Jour(2), GainTaux.Xp, c, monde, TypesDefis()));
            Assert.Equal(25m, BonusDuJour.Pourcent(Jour(2), GainTaux.XpMetier, c, monde, Types));
        }

        [Fact]
        public void Challenges_augmentes_passent_par_la_couche_des_defis_hors_plafond()
        {
            var reglages = Reglages();
            var monde = new Monde();
            monde.Races[9001] = 86;
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(new SourceTaux(ServiceAlmanax.SourceDefis, CoucheTaux.Defis, (g, c) =>
                BonusDuJour.DefisAugmentes(Jour(14), g, c, monde, BonusDuJour.LireTypes(reglages.Valeur(ServiceAlmanax.CleTypesDefis)))));
            var c = new ContexteTaux { Monstre = 9001, DefisXp = 40, Niveau = 100, Reglages = reglages };
            var defis = registre.Calculer(GainTaux.Xp, c).Couches.Single(x => x.Couche == CoucheTaux.Defis);
            // 1 + (40 + 50) / 100 : le bonus des défis passe de +40 % à +90 %.
            Assert.Equal(1.9m, defis.Facteur);
            Assert.Contains(defis.Lignes, l => l.Source == ServiceAlmanax.SourceDefis && l.Valeur == 50m);
            Assert.False(registre.Calculer(GainTaux.Xp, c).Couches.Single(x => x.Couche == CoucheTaux.Personnel).Plafonnee);
        }

        [Fact]
        public void La_commande_dit_les_challenges_augmentes()
        {
            var lignes = ServiceAlmanax.Lignes("fr", Jour(14), new DateTime(2027, 9, 29), false,
                cle => "texte" + cle, objet => "objet" + objet, null, Reglages());
            string tout = string.Join(" | ", lignes);
            Assert.Contains(TextesAlmanax.Get("fr", "gain.defis", 125), tout);
            Assert.DoesNotContain(TextesAlmanax.Get("fr", "applique_rien"), tout);
        }

        [Fact]
        public void Les_types_regles_se_lisent()
        {
            Assert.Equal(new HashSet<int> { 1, 16 }, BonusDuJour.LireTypes("1, 16"));
            Assert.Empty(BonusDuJour.LireTypes("rien"));
        }

        // ─── Ce que dit .almanax ────────────────────────────────────────────────────

        [Fact]
        public void La_commande_dit_le_jour_le_bonus_applique_et_l_offrande()
        {
            var book = new QuestCatalogue();
            var lignes = ServiceAlmanax.Lignes("fr", Jour(4), new DateTime(2027, 9, 19), false,
                cle => "texte" + cle, objet => "objet" + objet, book.Ready ? book : null, Reglages());
            string tout = string.Join("\n", lignes);
            Assert.Contains("19/09/2027", tout);
            Assert.Contains("texte" + Jour(4).NomId, tout);
            Assert.Contains("XP +50 %", tout);
            Assert.Contains("butin +50 %", tout);
            if (book.Ready) Assert.Contains("objet", tout);
            Assert.Contains(TextesAlmanax.Get("fr", "a_faire"), tout);
            Assert.Equal(TextesAlmanax.Get("fr", "inconnu"),
                ServiceAlmanax.Lignes("fr", null, DateTime.Today, false, _ => "", _ => "", null, Reglages()).Single());
        }

        [Fact]
        public void Le_fichier_de_textes_a_toutes_les_cles_dans_les_trois_langues()
        {
            string chemin = Paths.Resolve(TextesAlmanax.Fichier);
            if (!File.Exists(chemin)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (string langue in new[] { "fr", "es", "en" })
                foreach (string cle in TextesAlmanax.Cles)
                    Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out _), $"{langue}.{cle} manque");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Etoiles;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Les étoiles des groupes de monstres (étape D1b-35) : +2 % par heure, 200 % au plus.</summary>
    public class EtoilesGroupesTests
    {
        private static readonly DateTime Maintenant = new(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);

        private static ServiceReglages Reglages(params (string Cle, string Valeur)[] changes)
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            // D1b-237 (DV.184) : les étoiles sont coupées au départ ; ces tests vérifient leur
            // fonctionnement, donc on les allume (un changement peut ensuite les éteindre).
            Assert.True(s.Changer(EtoilesGroupes.CleActif, "oui", "test").Ok);
            foreach (var (cle, valeur) in changes) Assert.True(s.Changer(cle, valeur, "test").Ok);
            return s;
        }

        [Fact]
        public void D1b237_les_etoiles_sont_coupees_au_depart()
        {
            // D1b-237 (DV.184) : comme Dofus 3, pas d'étoiles au départ ; réglable au panel.
            var depart = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.False(depart.Booleen(EtoilesGroupes.CleActif));
            Assert.Equal(0, EtoilesGroupes.BonusDe(Groupe(80), Maintenant, depart));
        }

        private static MobSpawnManager.MobGroup Groupe(double heures, int membres = 3)
            => new()
            {
                MobId = -1,
                CellId = 200,
                NeLe = Maintenant - TimeSpan.FromHours(heures),
                Members = Enumerable.Range(0, membres).Select(i => new MobSpawnManager.MobMember
                {
                    Monster = new MobSpawnManager.MonsterData { Id = 31 + i },
                    Level = 10,
                }).ToList(),
            };

        [Fact]
        public void Deux_pour_cent_par_heure_entiere()
        {
            var r = Reglages();
            Assert.Equal(0, EtoilesGroupes.BonusDe(Groupe(0.9), Maintenant, r));
            Assert.Equal(2, EtoilesGroupes.BonusDe(Groupe(1), Maintenant, r));
            Assert.Equal(20, EtoilesGroupes.BonusDe(Groupe(10.5), Maintenant, r));
            Assert.Equal(100, EtoilesGroupes.BonusDe(Groupe(50), Maintenant, r));
        }

        [Fact]
        public void Plafond_officiel_200_soit_10_etoiles_en_100_heures()
        {
            var r = Reglages();
            Assert.Equal(198, EtoilesGroupes.BonusDe(Groupe(99.9), Maintenant, r));
            Assert.Equal(200, EtoilesGroupes.BonusDe(Groupe(100), Maintenant, r));
            Assert.Equal(200, EtoilesGroupes.BonusDe(Groupe(1000), Maintenant, r));
            Assert.Equal(10, EtoilesGroupes.EtoilesDe(200));
            Assert.Equal(1, EtoilesGroupes.EtoilesDe(39));
            Assert.Equal("★★★" + string.Concat(Enumerable.Repeat(EtoilesGroupes.EtoileVide, 7)), EtoilesGroupes.Dessin(60, r));
        }

        [Fact]
        public void Reglable_dans_le_panel()
        {
            var r = Reglages((EtoilesGroupes.CleParHeure, "5"), (EtoilesGroupes.ClePlafond, "50"));
            Assert.Equal(25, EtoilesGroupes.BonusDe(Groupe(5), Maintenant, r));
            Assert.Equal(50, EtoilesGroupes.BonusDe(Groupe(40), Maintenant, r));

            var eteint = Reglages((EtoilesGroupes.CleActif, "non"));
            Assert.Equal(0, EtoilesGroupes.BonusDe(Groupe(80), Maintenant, eteint));
        }

        [Fact]
        public void Un_groupe_neuf_repart_de_zero()
        {
            // La réapparition fabrique un objet neuf : né maintenant, sans étoile.
            var neuf = new MobSpawnManager.MobGroup();
            Assert.True(DateTime.UtcNow - neuf.NeLe < TimeSpan.FromMinutes(1));
            Assert.Equal(0, EtoilesGroupes.BonusDe(neuf));
        }

        [Fact]
        public void Age_au_hasard_au_demarrage_entre_zero_et_le_plafond()
        {
            var r = Reglages();
            var groupes = Enumerable.Range(0, 200).Select(_ => Groupe(0)).ToList();
            EtoilesGroupes.VieillirAuDemarrage(groupes, new Random(7), Maintenant, r);
            Assert.All(groupes, g => Assert.InRange((Maintenant - g.NeLe).TotalHours, 0, 100));
            Assert.Contains(groupes, g => EtoilesGroupes.BonusDe(g, Maintenant, r) >= 100);
            Assert.Contains(groupes, g => EtoilesGroupes.BonusDe(g, Maintenant, r) < 100);

            var sans = Reglages((EtoilesGroupes.CleAgeDepart, "non"));
            var autres = new List<MobSpawnManager.MobGroup> { Groupe(0) };
            EtoilesGroupes.VieillirAuDemarrage(autres, new Random(7), Maintenant, sans);
            Assert.Equal(Maintenant, autres[0].NeLe);
        }

        [Fact]
        public void Seulement_contre_un_groupe_du_monde_hors_donjon()
        {
            var r = Reglages();
            var monde = new FightInstance(1, 100) { Reglas = FightRules.ContraMonstruos };
            Assert.True(EtoilesGroupes.Compte(monde, estUneSalle: false, r));
            Assert.False(EtoilesGroupes.Compte(monde, estUneSalle: true, r));
            Assert.True(EtoilesGroupes.Compte(monde, estUneSalle: true, Reglages((EtoilesGroupes.CleDonjons, "oui"))));

            var dojo = new FightInstance(2, 100) { Reglas = FightRules.Entrenamiento };
            Assert.False(EtoilesGroupes.Compte(dojo, estUneSalle: false, r));
        }

        [Fact]
        public void Le_bonus_fige_va_dans_la_couche_monstre_du_registre()
        {
            var r = Reglages();
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(EtoilesGroupes.Source());
            const long perso = 987_654_321;

            int bonus = EtoilesGroupes.Figer(new[] { perso }, Groupe(30), Maintenant, r);
            Assert.Equal(60, bonus);

            var contexte = new ContexteTaux { Niveau = 50, Personnage = perso, Reglages = r };
            var xp = registre.Calculer(GainTaux.Xp, contexte);
            var monstre = xp.Couches.Single(c => c.Couche == CoucheTaux.Monstre);
            Assert.Equal(1.6m, monstre.Facteur);
            Assert.Contains(monstre.Lignes, l => l.Source == EtoilesGroupes.NomSource && l.Valeur == 60m);
            Assert.Equal(1.6m, registre.Calculer(GainTaux.Butin, contexte).Couches.Single(c => c.Couche == CoucheTaux.Monstre).Facteur);
            // Ni les kamas ni l'XP des métiers.
            Assert.Equal(1m, registre.Calculer(GainTaux.Kamas, contexte).Couches.Single(c => c.Couche == CoucheTaux.Monstre).Facteur);

            // .taux le montre pendant le combat.
            var lignes = CommandesTaux.Lignes("", 50, perso, "fr", registre, r, Maintenant.ToLocalTime());
            Assert.Contains(lignes, l => l.Contains("monstre +60 %"));

            // Oublié au partage : plus rien après le combat.
            EtoilesGroupes.Oublier(perso);
            Assert.Equal(0, EtoilesGroupes.BonusEnCours(perso));
            Assert.Equal(1m, registre.Calculer(GainTaux.Xp, contexte).Couches.Single(c => c.Couche == CoucheTaux.Monstre).Facteur);
        }

        [Fact]
        public void Les_etoiles_s_additionnent_a_l_etat_du_monstre()
        {
            var r = Reglages();
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(EtoilesGroupes.Source());
            const long perso = 987_654_322;
            EtoilesGroupes.Figer(new[] { perso }, Groupe(100), Maintenant, r);
            var contexte = new ContexteTaux { Personnage = perso, Reglages = r, EtatMonstre = "eclipse" };
            // 200 (étoiles) + 25 (Éclipsé) = +225 %.
            Assert.Equal(3.25m, registre.Calculer(GainTaux.Xp, contexte).Couches.Single(c => c.Couche == CoucheTaux.Monstre).Facteur);
            EtoilesGroupes.Oublier(perso);
        }

        [Fact]
        public void Commande_etoiles_liste_les_groupes_de_la_carte()
        {
            var r = Reglages();
            var lignes = EtoilesGroupes.LignesCarte(new[] { Groupe(5), Groupe(100, membres: 2) }, "fr", false, Maintenant, r);
            Assert.Equal(3, lignes.Count);
            Assert.Contains("(2)", lignes[0]);
            Assert.Contains("★★★★★★★★★★", lignes[1]);   // le plus étoilé d'abord
            Assert.Contains("+200 %", lignes[1]);
            Assert.Contains("+10 %", lignes[2]);

            Assert.Single(EtoilesGroupes.LignesCarte(Array.Empty<MobSpawnManager.MobGroup>(), "fr", false, Maintenant, r));
            Assert.Contains("donjon", EtoilesGroupes.LignesCarte(new[] { Groupe(5) }, "fr", true, Maintenant, r)[0]);
        }

        [Fact]
        public void Textes_dans_les_trois_langues()
        {
            foreach (var langue in new[] { "fr", "es", "en" })
            {
                string t = TextesEtoiles.Get(langue, "combat", "★★☆", 2, 40);
                Assert.Contains("40", t);
                Assert.Contains("★★☆", t);
            }
        }
    }
}

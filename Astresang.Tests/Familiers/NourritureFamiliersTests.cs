using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>
    /// Étape D1b-63 (reprise de D1b-10) : la nourriture (effet 2820), le niveau écrit sans XP, les
    /// paliers d'un montilier et les phrases sorties du code.
    /// </summary>
    public sealed class NourritureFamiliersTests
    {
        private const int Chacha = 1728;        // familier : 70 puissance (7 + 0,63/niveau), 40 fuite
        private const int Montilier = 12541;    // montilier (type 121) : 7 + 0,63 puissance, 2 soins sur 80 niveaux
        private const long Croquette = 500;     // Croquette enrichie (20125) : + 500 XP

        private static List<Equipment.ItemEffect> Au(int gid, long xp)
            => ReglesFamiliers.Effets(gid, Array.Empty<Equipment.ItemEffect>(), xp);

        [Fact]
        public void Une_croquette_donne_500_XP_et_fait_passer_les_paliers()
        {
            var d = ServiceFamiliers.Nourrir(Chacha, Au(Chacha, 0), Croquette, new ReglesFamiliers())!.Value;
            Assert.Equal(500, d.Recu);
            Assert.Equal(0, d.NiveauAvant);
            Assert.Equal(38, d.NiveauApres);                       // 492 ≤ 500 < 547 (table du client)
            var effets = d.Effets.ToDictionary(e => e.Effect);
            Assert.Equal(7 + 23, effets[138].Value);               // 7 + ⌊0,63 × 38⌋
            Assert.Equal(38, effets[ReglesFamiliers.EffetNiveau].Value);
            Assert.Equal(500, effets[ReglesFamiliers.EffetXp].Value);

            // La croquette ne passe ni par la part ni par le ratio du combat.
            var lent = ServiceFamiliers.Nourrir(Chacha, Au(Chacha, 0), Croquette, new ReglesFamiliers { RatioPourcent = 10 })!.Value;
            Assert.Equal(500, lent.Recu);
        }

        [Fact]
        public void Une_croquette_ne_depasse_pas_le_niveau_100_et_un_familier_complet_la_refuse()
        {
            var presque = ServiceFamiliers.Nourrir(Chacha, Au(Chacha, ReglesFamiliers.XpMax - 120), Croquette, new ReglesFamiliers())!.Value;
            Assert.Equal(120, presque.Recu);
            Assert.Equal(100, presque.NiveauApres);
            Assert.Equal(70, presque.Effets.Single(e => e.Effect == 138).Value);
            Assert.Equal(40, presque.Effets.Single(e => e.Effect == 752).Value);

            Assert.Null(ServiceFamiliers.Nourrir(Chacha, Au(Chacha, ReglesFamiliers.XpMax), Croquette, new ReglesFamiliers()));
            // Ancien familier sans niveau : complet, il garde ses bonus et la croquette reste au joueur.
            var ancien = new List<Equipment.ItemEffect> { new(138, 70, 0, 0), new(752, 40, 0, 0) };
            Assert.Null(ServiceFamiliers.Nourrir(Chacha, ancien, Croquette, new ReglesFamiliers()));
            // Coupé par le réglage, ou objet sans XP.
            Assert.Null(ServiceFamiliers.Nourrir(Chacha, Au(Chacha, 0), Croquette, new ReglesFamiliers { Nourriture = false }));
            Assert.Null(ServiceFamiliers.Nourrir(Chacha, Au(Chacha, 0), 0, new ReglesFamiliers()));
        }

        [Fact]
        public void L_effet_2820_est_traite_et_sans_familier_porte_l_objet_reste_dans_le_sac()
        {
            // Course de UsageObjets.Decouvrir corrigée par D1b-68 : plus besoin d'attendre la fin du remplissage.
            EffetUsage? t = UsageObjets.Traitement(ReglesFamiliers.EffetNourriture);
            Assert.NotNull(t);
            Assert.Contains("familier", t!.Role);

            // Hors session : personne ne porte de familier ; l'objet n'est pas consommé.
            var etat = new EtatUsage(50, 0, new Dictionary<int, int>(), 100, _ => 0);
            var plan = UsageObjets.Planifier(new[] { new Equipment.ItemEffect(ReglesFamiliers.EffetNourriture, Croquette, 0, 0) },
                                             "", etat, enCombat: false);
            Assert.False(plan.Consomme);
            Assert.Equal(MessageJeu.PasLesConditions, plan.Refus);
            Assert.Empty(plan.Inconnus);

            // En combat : refusé comme tout objet.
            var combat = UsageObjets.Planifier(new[] { new Equipment.ItemEffect(ReglesFamiliers.EffetNourriture, Croquette, 0, 0) },
                                               "", etat, enCombat: true);
            Assert.Equal(MessageJeu.ImpossibleEnCombat, combat.Refus);
        }

        [Fact]
        public void Le_niveau_ecrit_sans_XP_part_du_debut_de_ce_niveau()
        {
            // Avant D1b-63 : XP absente = 0, le familier retombait au niveau 0 et perdait ses bonus.
            var effets = new List<Equipment.ItemEffect> { new(138, 29, 0, 0), new(ReglesFamiliers.EffetNiveau, 35, 0, 0) };
            var (niveau, xp, marque) = ReglesFamiliers.Lire(effets);
            Assert.Equal(35, niveau);
            Assert.Equal(DonneesFamiliers.XpParNiveau[35], xp);
            Assert.True(marque);

            var d = ServiceFamiliers.Calculer(Chacha, effets, 1000, 1000, 1, new ReglesFamiliers { Actif = true })!.Value;   // 10 XP
            Assert.Equal(35, d.NiveauAvant);
            Assert.True(d.NiveauApres >= 35);
            Assert.True(d.Effets.Single(e => e.Effect == 138).Value >= 29);

            // Un niveau hors table est borné.
            Assert.Equal(100, ReglesFamiliers.Lire(new[] { new Equipment.ItemEffect(ReglesFamiliers.EffetNiveau, 400, 0, 0) }).Niveau);
        }

        [Fact]
        public void Un_montilier_suit_ses_paliers_comme_un_familier()
        {
            Assert.True(ReglesFamiliers.EstEvolutif(Montilier, 121));
            var d = ServiceFamiliers.Nourrir(Montilier, Au(Montilier, 0), DonneesFamiliers.XpParNiveau[80], new ReglesFamiliers())!.Value;
            Assert.Equal(80, d.NiveauApres);
            var effets = d.Effets.ToDictionary(e => e.Effect);
            Assert.Equal(7 + 50, effets[138].Value);              // 7 + ⌊0,63 × 80⌋
            Assert.Equal(2, effets[182].Value);                   // 80 × 0,025 : palier atteint au niveau 80
            var fin = ServiceFamiliers.Nourrir(Montilier, d.Effets, ReglesFamiliers.XpMax, new ReglesFamiliers())!.Value;
            Assert.Equal(100, fin.NiveauApres);
            Assert.Equal(70, fin.Effets.Single(e => e.Effect == 138).Value);
            Assert.Equal(2, fin.Effets.Single(e => e.Effect == 182).Value);
        }

        [Fact]
        public void Les_phrases_viennent_du_fichier_et_ont_un_repli()
        {
            string livre = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "datos", TextesFamiliers.Fichier);
            Assert.True(File.Exists(livre), livre);
            using var doc = JsonDocument.Parse(File.ReadAllText(livre));
            foreach (string langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (string cle in TextesFamiliers.Cles)
                    Assert.True(phrases.TryGetProperty(cle, out _), $"{langue}.{cle} manque");
            }

            var don = new ServiceFamiliers.Don(500, 500, 0, 38, 500, new List<Equipment.ItemEffect>());
            Assert.Equal("Votre familier gagne 500 XP et passe au niveau 38 !", ServiceFamiliers.TexteGain("fr", don));
            Assert.Equal("Your pet gains 500 XP and reaches level 38!", ServiceFamiliers.TexteGain("en", don));
            Assert.StartsWith("Votre familier", ServiceFamiliers.TexteGain("de", don));      // langue inconnue : français
            Assert.Equal("cle.inconnue", TextesFamiliers.Get("fr", "cle.inconnue"));
        }
    }
}

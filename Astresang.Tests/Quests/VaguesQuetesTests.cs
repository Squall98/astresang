using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Les combats à vagues des quêtes (étape D1a-35) : les 43 fiches de
    /// <c>datos/meca-donjon/quetes</c> lues par le moteur de vagues, avec leurs compléments.
    /// Monter chaque combat avec le vrai moteur, c'est le banc : <c>Astresang Rejeu --autotest-quetes</c>.
    /// </summary>
    public class VaguesQuetesTests
    {
        private static string Depot()
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Astresang.sln"))) d = Path.GetDirectoryName(d);
            return d ?? throw new InvalidOperationException("Astresang.sln introuvable");
        }

        private static readonly Lazy<List<Vagues.CombatDeQuete>> Lus =
            new(() => Vagues.ChargerQuetes(Path.Combine(Depot(), "datos", "meca-donjon", "quetes")));

        private static Vagues.CombatDeQuete Combat(int quete, string id) => Lus.Value.Single(c => c.Quete == quete && c.Id == id);

        [Fact]
        public void Les_43_quetes_et_leurs_47_combats_sont_lus()
        {
            Assert.Equal(47, Lus.Value.Count);
            Assert.Equal(43, Lus.Value.Select(c => c.Quete).Distinct().Count());
            foreach (var c in Lus.Value)
            {
                Assert.True(c.Etape > 0, c.Id);
                Assert.NotEmpty(c.Objectifs);
                Assert.NotEmpty(c.LesVagues.Liste);
                Assert.Same(c, c.LesVagues.Quete);
            }
        }

        [Fact]
        public void Chaque_vague_de_chaque_combat_a_des_monstres_de_1_a_8_joueurs()
        {
            foreach (var c in Lus.Value)
                foreach (var v in c.LesVagues.Liste)
                    foreach (int joueurs in new[] { 1, 4, 8 })
                        Assert.True(Vagues.Tirer(c.LesVagues, v.Numero, joueurs, new Random(1)).Count > 0,
                                    $"{c.Quete} {c.Id} vague {v.Numero} à {joueurs}");
        }

        [Fact]
        public void La_composition_du_guide_est_reprise_telle_quelle()
        {
            // Avis de tempête, vague 1 : 2 Ouroboulos, 2 Scordion, 2 Robionicle, 1 Mansordide, 1 Morsquale.
            var avis = Combat(2119, "AVT-C1");
            Assert.Equal(new[] { 6042, 6042, 6041, 6041, 6040, 6040, 6039, 6038 },
                         Vagues.Tirer(avis.LesVagues, 1, 1, new Random(1)).Select(m => m.Monstruo));
            Assert.Equal(new[] { 1, 4, 7 }, avis.LesVagues.Liste.Select(w => w.Ronde));
            Assert.Equal(5352, avis.Pnj);
            Assert.Equal(51459, avis.Reponse);
            Assert.Equal(new[] { 15931 }, avis.Objectifs);
        }

        [Fact]
        public void Une_vague_partielle_se_complete_et_une_taille_par_vague_est_suivie()
        {
            // L'aube des morts-vivants, vague 1 : l'Individu Encapuchonné, nommé, puis le reste.
            var aube = Combat(1891, "AUB-C1");
            var v1 = Vagues.Tirer(aube.LesVagues, 1, 1, new Random(1));
            Assert.Equal(5018, v1[0].Monstruo);
            Assert.True(v1.Count > 1);

            // Cauchemars prémonitoires : « 3 puis 2 puis 2 monstres ».
            var cap = Combat(2097, "CAP-C1");
            Assert.Equal(new[] { 3, 2, 2 }, cap.LesVagues.Liste.Select(w => Vagues.Tirer(cap.LesVagues, w.Numero, 1, new Random(1)).Count));
        }

        [Fact]
        public void Sans_tours_le_pas_de_la_fiche_sert_de_calendrier()
        {
            // Au-delà de la Côte : « tous les 3 tours », sans tours écrits.
            var cote = Combat(1943, "COT-C1");
            Assert.Equal(new[] { 1, 4, 7 }, cote.LesVagues.Liste.Select(w => w.Ronde));
        }

        [Fact]
        public void Les_complements_donnent_carte_pnj_et_monstres_qui_manquent()
        {
            var sos = Combat(2414, "SOS-C1");
            Assert.NotEqual(0, sos.Carte);
            Assert.Equal(61025, sos.Reponse);
            Assert.Equal(2727, Combat(1590, "DTP-C1").Pnj);
            Assert.NotEmpty(Combat(1585, "FIL-C1").LesVagues.Liste[0].Pool);
            Assert.True(sos.FermeLObjectif);

            // Le combat aléatoire des Cauchemars, sans vagues décrites : une seule.
            Assert.Single(Combat(2097, "CAP-C2").LesVagues.Liste);
        }

        [Fact]
        public void Les_quarante_sept_combats_se_lancent_sur_une_carte_connue()
        {
            var parPnj = Lus.Value.Where(c => c.Lancement == "pnj" && c.Pnj != 0 && c.Carte != 0).ToList();
            Assert.Equal(45, parPnj.Count);
            // Les deux autres : un coffre et une agression, sur la carte de leur fiche.
            Assert.Equal(new[] { "1572/ENR-C1", "2151/SBC-C1" },
                         Lus.Value.Except(parPnj).Select(c => $"{c.Quete}/{c.Id}").OrderBy(s => s));
            Assert.All(Lus.Value, c => Assert.NotEqual(0, c.Carte));
        }

        [Fact]
        public void Les_allies_des_fiches_se_lisent_avec_leur_vague()
        {
            var cote = Combat(1943, "COT-C1").LesVagues.Allies;
            Assert.Equal(new[] { new Vagues.Allie(5150, 2, 3) }, cote);
            Assert.Equal(new[] { 7698, 7699, 7699 }, Combat(2489, "FLO-C1").LesVagues.Allies.Select(a => a.Monstre));
            Assert.All(Combat(2489, "FLO-C1").LesVagues.Allies, a => Assert.Equal(1, a.Vague));
            // « 3 Kanigs » sans leurs noms : les complements les donnent.
            Assert.Equal(new[] { 6067, 6068, 6069 }, Combat(2121, "SDG-C1").LesVagues.Allies.Select(a => a.Monstre));
            Assert.Empty(Combat(2414, "SOS-C1").LesVagues.Allies);
        }

        [Fact]
        public void Les_regles_de_fin_viennent_des_complements()
        {
            var simple = Combat(2487, "CUL-C1").LesVagues;
            Assert.Contains(7392, simple.MortDefaite);
            Assert.Equal(12, simple.VictoireRonde);
            Assert.Equal(new[] { 1, 3, 5, 8 }, simple.Liste.Select(v => v.Ronde));
            Assert.Equal(11, Combat(2158, "EMP-C1").LesVagues.VictoireRonde);
            Assert.Contains(5018, Combat(1891, "AUB-C1").LesVagues.NeComptentPas);
            Assert.Contains(5049, Combat(1892, "CMV-C1").LesVagues.NeComptentPas);
            Assert.Empty(Combat(2414, "SOS-C1").LesVagues.NeComptentPas);
        }

        [Fact]
        public void Les_pv_d_avis_de_tempete_suivent_le_nombre_de_joueurs()
        {
            var tempete = Combat(2119, "AVT-C1").LesVagues;
            Assert.Equal(1, Vagues.FacteurDePv(tempete, 1));
            Assert.Equal(7000.0 / 1500, Vagues.FacteurDePv(tempete, 4), 3);
            Assert.Equal(1, Vagues.FacteurDePv(Combat(2414, "SOS-C1").LesVagues, 4));
        }

        [Fact]
        public void Aucune_victoire_ne_laisse_son_objectif_ouvert_pour_toujours()
        {
            Assert.All(Lus.Value, c => Assert.True(c.FermeLObjectif, c.Cle));
        }

        [Fact]
        public void Une_fiche_d_un_autre_format_ne_donne_rien()
        {
            Assert.Empty(Vagues.LireFicheQuete(JsonNode.Parse("{\"format\":\"meca-donjon/0.1\",\"combats\":[]}")!));
        }

        [Fact]
        public void Les_vagues_d_un_combat_de_quete_arrivent_comme_celles_d_un_donjon()
        {
            var avis = Combat(2119, "AVT-C1");
            var e = Vagues.Commencer(990352, avis.LesVagues, 1);
            try
            {
                Assert.Equal(0, Vagues.QuiArrive(e, 3, videe: false));
                Assert.Equal(2, Vagues.QuiArrive(e, 4, videe: false));
                Assert.Equal(2, Vagues.QuiArrive(e, 2, videe: true));
            }
            finally
            {
                Vagues.Oublier(990352);
            }
        }

        [Fact]
        public void Les_vagues_prevues_ne_se_prennent_qu_une_fois()
        {
            var avis = Combat(2119, "AVT-C1");
            Vagues.Prevoir(77001, avis.LesVagues);
            Assert.Same(avis.LesVagues, Vagues.PrendreLePrevu(77001));
            Assert.Null(Vagues.PrendreLePrevu(77001));
            Assert.Equal((6042, 0), Vagues.Porteur(avis.LesVagues));
        }
    }
}

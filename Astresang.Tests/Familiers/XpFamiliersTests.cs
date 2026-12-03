using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Ajouts.XpGuilde;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>Étape D1b-10 : les calculs de l'XP des familiers (données du client 3.6.10.11).</summary>
    public sealed class ReglesFamiliersTests
    {
        private const int Bouftou = 1728;   // familier : 70 puissance, 40 fuite au niveau 100
        private static Equipment.ItemEffect E(int effet, long valeur) => new(effet, valeur, 0, 0);

        [Fact]
        public void La_table_du_client_va_du_niveau_0_au_niveau_100()
        {
            Assert.Equal(100, ReglesFamiliers.NiveauMax);
            Assert.Equal(179_592, ReglesFamiliers.XpMax);
            Assert.Equal(0, ReglesFamiliers.NiveauPour(0));
            Assert.Equal(1, ReglesFamiliers.NiveauPour(1));
            Assert.Equal(29, ReglesFamiliers.NiveauPour(183));
            Assert.Equal(28, ReglesFamiliers.NiveauPour(182));
            Assert.Equal(100, ReglesFamiliers.NiveauPour(long.MaxValue / 2));
            Assert.True(ReglesFamiliers.EstEvolutif(Bouftou, 18));
            Assert.False(ReglesFamiliers.EstEvolutif(Bouftou, 16));   // pas un familier
        }

        [Fact]
        public void Les_bonus_suivent_la_progression_par_niveau()
        {
            var p = DonneesFamiliers.ProgressionsDe(Bouftou).ToDictionary(x => x.Effet, x => x.Tranches);
            Assert.Equal(7, ReglesFamiliers.Valeur(p[138], 0));      // D1b-80 : le bonus de départ dès le niveau 0 (Dofus 3)
            Assert.Equal(0, ReglesFamiliers.Valeur(p[138], 0, bonusNiveau0: false));   // ancienne règle (réglage)
            Assert.Equal(7, ReglesFamiliers.Valeur(p[138], 1));
            Assert.Equal(38, ReglesFamiliers.Valeur(p[138], 50));    // 7 + 0,63 × 50
            Assert.Equal(70, ReglesFamiliers.Valeur(p[138], 100));   // le maximum du modèle
            Assert.Equal(40, ReglesFamiliers.Valeur(p[752], 100));
            // Une seule tranche de 80 niveaux à 0,025 : 2 au niveau 80, et plus rien ensuite.
            var une = new[] { 80.0, 0.025 };
            Assert.Equal(1, ReglesFamiliers.Valeur(une, 40));
            Assert.Equal(2, ReglesFamiliers.Valeur(une, 80));
            Assert.Equal(2, ReglesFamiliers.Valeur(une, 100));
        }

        [Fact]
        public void Un_ancien_familier_sans_niveau_est_complet_et_ne_prend_rien()
        {
            var ancien = new List<Equipment.ItemEffect> { E(138, 70), E(752, 40) };
            Assert.Equal((100, 179_592L, false), ReglesFamiliers.Lire(ancien));
            Assert.Null(ServiceFamiliers.Calculer(Bouftou, ancien, 1000, 1000, 30, new ReglesFamiliers { Actif = true }));
        }

        [Fact]
        public void Trente_pourcent_du_gain_font_monter_le_familier_et_recalculent_ses_bonus()
        {
            var neuf = ReglesFamiliers.Effets(Bouftou, new[] { new Equipment.ItemEffect(985, 0, 0, 0, "Quelqu'un") }, 0);
            Assert.Equal((0, 0L, true), ReglesFamiliers.Lire(neuf));
            Assert.Equal(7, neuf.Single(e => e.Effect == 138).Value); // niveau 0 : le bonus de départ (D1b-80)

            var d = ServiceFamiliers.Calculer(Bouftou, neuf, 1000, 1000, 30, new ReglesFamiliers { Actif = true })!.Value;
            Assert.Equal(300, d.Donnee);
            Assert.Equal(300, d.Recu);
            Assert.Equal(0, d.NiveauAvant);
            Assert.Equal(ReglesFamiliers.NiveauPour(300), d.NiveauApres);
            Assert.Equal(33, d.NiveauApres);                          // 286 ≤ 300 < 319
            var effets = d.Effets.ToDictionary(e => e.Effect);
            Assert.Equal(7 + (long)Math.Floor(0.63 * 33 + 1e-6), effets[138].Value);
            Assert.Equal(33, effets[ReglesFamiliers.EffetNiveau].Value);
            Assert.Equal(300, effets[ReglesFamiliers.EffetXp].Value);
            Assert.Equal("Quelqu'un", effets[985].Text);              // le reste de l'objet est gardé

            // Le ratio réglable : le familier reçoit un dixième de ce qui est donné.
            var dixieme = ServiceFamiliers.Calculer(Bouftou, neuf, 1000, 1000, 30, new ReglesFamiliers { Actif = true, RatioPourcent = 10 })!.Value;
            Assert.Equal(300, dixieme.Donnee);
            Assert.Equal(30, dixieme.Recu);

            // Au plus 90 %, et rien quand c'est coupé.
            Assert.Equal(900, ServiceFamiliers.Calculer(Bouftou, neuf, 1000, 1000, 100, new ReglesFamiliers { Actif = true })!.Value.Donnee);
            Assert.Null(ServiceFamiliers.Calculer(Bouftou, neuf, 1000, 1000, 30, new ReglesFamiliers { Actif = false }));
        }

        [Fact]
        public void D1b237_l_xp_des_familiers_est_coupee_au_depart()
        {
            // D1b-237 (DV.184) : comme Dofus 3, rien n'est pris au départ ; « familiers_xp.actif » se rallume au panel.
            Assert.False(new ReglesFamiliers().Actif);
            var neuf = ReglesFamiliers.Effets(Bouftou, Array.Empty<Equipment.ItemEffect>(), 0);
            Assert.Null(ServiceFamiliers.Calculer(Bouftou, neuf, 1000, 1000, 30, new ReglesFamiliers()));
        }

        [Fact]
        public void Pres_du_niveau_100_on_ne_prend_que_ce_qui_manque()
        {
            var presque = ReglesFamiliers.Effets(Bouftou, Array.Empty<Equipment.ItemEffect>(), ReglesFamiliers.XpMax - 50);
            var d = ServiceFamiliers.Calculer(Bouftou, presque, 10_000, 10_000, 30, new ReglesFamiliers { Actif = true })!.Value;
            Assert.Equal(50, d.Donnee);                 // pas 3 000 : le reste reste au joueur
            Assert.Equal(50, d.Recu);
            Assert.Equal(100, d.NiveauApres);
            Assert.Equal(70, d.Effets.Single(e => e.Effect == 138).Value);
        }

        [Fact]
        public void L_objet_change_part_dans_le_champ_1_de_iuj_a_sa_place()   // D1b-134 : vu avec le jeu (iua champ 2 : aucun effet)
        {
            var objet = new Equipment.Item { Uid = 77, Template = Bouftou, Position = Mounts.Slot, Quantity = 1 };
            objet.Effects.AddRange(ReglesFamiliers.Effets(Bouftou, Array.Empty<Equipment.ItemEffect>(), 300));
            var racine = ProtoMessage.Parse(ServiceFamiliers.ObjetModifie(objet)).Fields;
            Assert.Equal(new[] { 1 }, racine.Select(f => f.FieldNumber));
            var lec = ProtoMessage.Parse(racine[0].BytesValue).Fields;
            Assert.Equal(Mounts.Slot, (int)lec.Single(f => f.FieldNumber == 1).VarIntValue);
            var corps = ProtoMessage.Parse(lec.Single(f => f.FieldNumber == 5).BytesValue).Fields;
            Assert.Equal(Bouftou, (int)corps.First(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal(77, (long)corps.Single(f => f.FieldNumber == 4).VarIntValue);
        }
    }

    /// <summary>
    /// Étape D1b-10 : la part du familier et celle de la guilde se prennent sur le même gain, celui
    /// du registre des taux, chacune une fois, quel que soit l'ordre.
    /// </summary>
    [Collection("guild raids")]
    public sealed class PartsFamilierEtGuildeTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "xp-familier-" + Guid.NewGuid().ToString("N"));
        private const long Alice = 101;

        public PartsFamilierEtGuildeTests()
        {
            Directory.CreateDirectory(_dossier);
            string cs = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            GuildStore.ConnectionStringOverride = cs;
            MagasinFamiliers.ConnexionPourTests = cs;
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            MagasinFamiliers.ConnexionPourTests = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private static long PartFamilier(Reparto r)
        {
            var neuf = ReglesFamiliers.Effets(1728, Array.Empty<Equipment.ItemEffect>(), 0);
            var d = ServiceFamiliers.Calculer(1728, neuf, PartsXp.Base(r), r.Experiencia, MagasinFamiliers.Pourcent(Alice), new ReglesFamiliers { Actif = true })!.Value;
            r.Experiencia -= d.Donnee;
            return d.Donnee;
        }

        [Fact]
        public void Guilde_et_familier_se_partagent_le_meme_gain_sans_double_compte()
        {
            GuildStore.Create(Alice, "Les Essais", 1, 1, 0, 0);
            MagasinXpGuilde.FixerPourcent(Alice, 10);
            MagasinFamiliers.FixerPourcent(Alice, 30);
            Assert.Equal(30, MagasinFamiliers.Pourcent(Alice));

            // La guilde d'abord, puis le familier.
            var a = new Reparto(null, Alice, true, 1000, 0);
            ServiceXpGuilde.SurPartage(a);
            long familierA = PartFamilier(a);
            Assert.Equal(300, familierA);              // 30 % de 1 000, pas de 900
            Assert.Equal(600, a.Experiencia);

            // Le familier d'abord, puis la guilde : même résultat.
            var b = new Reparto(null, Alice, true, 1000, 0);
            long familierB = PartFamilier(b);
            ServiceXpGuilde.SurPartage(b);
            Assert.Equal(300, familierB);
            Assert.Equal(600, b.Experiencia);           // 10 % de 1 000 pour la guilde, pas de 700
        }

        [Fact]
        public void Les_parts_ne_prennent_jamais_plus_que_le_gain()
        {
            GuildStore.Create(Alice, "Les Essais", 1, 1, 0, 0);
            MagasinXpGuilde.FixerPourcent(Alice, 90);
            MagasinFamiliers.FixerPourcent(Alice, 90);
            var r = new Reparto(null, Alice, true, 1000, 0);
            ServiceXpGuilde.SurPartage(r);
            Assert.Equal(100, r.Experiencia);
            Assert.Equal(100, PartFamilier(r));         // le familier ne reçoit que ce qui reste
            Assert.Equal(0, r.Experiencia);
        }
    }
}

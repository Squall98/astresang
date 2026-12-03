using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Montures
{
    /// <summary>Étape D1b-291 : les montures de l'élevage (données du client 3.6.10.11, table Rides, 949, XP).</summary>
    [Collection("Montures")]
    public sealed class MonturesTests : IDisposable
    {
        private const int DragodindeAmande = 33001;        // 1 700 initiative, 400 vitalité au niveau 200
        private const int CertificatAmande = 7807;         // « Dragodinde amande sauvage » (type 97)
        private const int Perso = 4242;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "montures-" + Guid.NewGuid().ToString("N"));

        public MonturesTests()
        {
            DonneesMontures.Forcees = DonneesMontures.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesMontures.Fichier)));
            TextesMontures.CheminForce = Path.Combine(Racine(), "datos", TextesMontures.Fichier);
        }

        public void Dispose()
        {
            DonneesMontures.Forcees = null;
            TextesMontures.CheminForce = null;
            MagasinMontures.ConnexionPourTests = null;
            MagasinMontures.OublierCache();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        private static Equipment.ItemEffect E(int effet, long valeur) => new(effet, valeur, 0, 0);
        private static long V(IEnumerable<Equipment.ItemEffect> l, int effet) => l.Where(e => e.Effect == effet).Select(e => e.Value).FirstOrDefault();

        [Fact]
        public void Les_donnees_du_client_sont_lues()
        {
            var d = DonneesMontures.Forcees!;
            Assert.Equal(308, d.Modeles.Count);
            Assert.Equal(266, d.Certificats.Count);
            Assert.Equal(200, d.NiveauMax);
            Assert.Equal(3, d.Jauges.Count);
            Assert.Equal(DragodindeAmande, d.ModeleDeLObjet(CertificatAmande)!.Objet);
            Assert.Equal(DragodindeAmande, d.ModeleDeLObjet(DragodindeAmande)!.Objet);
            Assert.Null(d.ModeleDeLObjet(7806));   // « Certificat de monture » générique : aucune monture
        }

        [Fact]
        public void La_table_va_du_niveau_1_au_niveau_200()
        {
            Assert.Equal(200, ReglesMontures.NiveauMax);
            Assert.Equal(0, ReglesMontures.XpPour(1));
            Assert.Equal(1, ReglesMontures.NiveauPour(0));
            Assert.Equal(2, ReglesMontures.NiveauPour(1));
            Assert.Equal(200, ReglesMontures.NiveauPour(long.MaxValue / 2));
            Assert.Equal(ReglesMontures.XpMax, ReglesMontures.XpPour(200));
        }

        [Fact]
        public void Les_bonus_suivent_le_niveau_jusqu_au_maximum_de_l_objet()
        {
            var n1 = ReglesMontures.Bonus(DragodindeAmande, 1);
            Assert.Equal(15, V(n1, 174));
            Assert.Equal(3, V(n1, 125));
            var n100 = ReglesMontures.Bonus(DragodindeAmande, 100);
            Assert.Equal(1500, V(n100, 174));
            Assert.Equal(300, V(n100, 125));
            var n200 = ReglesMontures.Bonus(DragodindeAmande, 200);
            Assert.Equal(1700, V(n200, 174));   // = le 174 écrit sur l'objet du client
            Assert.Equal(400, V(n200, 125));
        }

        [Fact]
        public void Une_monture_neuve_part_du_niveau_1_et_garde_ses_marques()
        {
            var modele = new List<Equipment.ItemEffect> { E(3829, 1), E(3830, 0), E(3833, 0), E(174, 1700), E(125, 400) };
            var neuf = new ReglesMontures().EffetsNeuf(DragodindeAmande, modele)!;
            Assert.Equal(15, V(neuf, 174));
            Assert.Equal(3, V(neuf, 125));
            Assert.Equal(1, V(neuf, ReglesFamiliers.EffetNiveau));
            Assert.Contains(neuf, e => e.Effect == 3830);
            Assert.Contains(neuf, e => e.Effect == 3829);
            Assert.Null(new ReglesMontures().EffetsNeuf(DragodindeAmande, neuf));   // déjà marquée : jamais réécrite
        }

        [Fact]
        public void Une_ancienne_monture_sans_niveau_est_complete_et_ne_prend_rien()
        {
            var ancienne = new List<Equipment.ItemEffect> { E(174, 1700), E(125, 400) };
            Assert.Equal((200, ReglesMontures.XpMax, false), ReglesMontures.Lire(ancienne));
            Assert.Null(new ReglesMontures().Calculer(DragodindeAmande, ancienne, 1000, 1000, 30));
        }

        [Fact]
        public void La_part_de_combat_fait_monter_la_monture()
        {
            // Coupée au départ depuis D1b-293 (XP à l'enclos, comme l'officiel 3.5) : le réglage la rallume.
            Assert.False(new ReglesMontures().XpCombat);
            var r = new ReglesMontures { XpCombat = true };
            var neuf = r.EffetsNeuf(DragodindeAmande, new List<Equipment.ItemEffect> { E(174, 1700), E(125, 400) })!;
            var d = r.Calculer(DragodindeAmande, neuf, 1000, 1000, 30)!.Value;
            Assert.Equal(300, d.Donnee);
            Assert.Equal(300, d.Recu);
            Assert.Equal(1, d.NiveauAvant);
            Assert.Equal(ReglesMontures.NiveauPour(300), d.NiveauApres);
            Assert.True(d.NiveauApres > 1);
            Assert.Equal(300, V(d.Effets, ReglesFamiliers.EffetXp));
            Assert.Equal(15L * d.NiveauApres, V(d.Effets, 174));
            // au-delà de 90 % : borné ; coupé : rien
            Assert.Equal(900, r.Calculer(DragodindeAmande, neuf, 1000, 1000, 150)!.Value.Donnee);
            Assert.Null((r with { XpCombat = false }).Calculer(DragodindeAmande, neuf, 1000, 1000, 30));
        }

        [Fact]
        public void Un_certificat_devient_une_monture_senile_de_l_etable()
        {
            var m = ServiceMontures.DepuisObjet(Perso, CertificatAmande, 97, Array.Empty<Equipment.ItemEffect>(), new ReglesMontures(), null, () => 1)!;
            Assert.Equal(DragodindeAmande, m.Objet);
            Assert.Equal(1, m.Niveau);
            Assert.True(m.Senile);
            Assert.Equal(1, m.Sexe);
            Assert.Equal(LieuMonture.Etable, m.Lieu);
            Assert.Equal("certificat:7807", m.Origine);
            Assert.Null(ServiceMontures.DepuisObjet(Perso, 7806, 97, Array.Empty<Equipment.ItemEffect>(), new ReglesMontures(), null, () => 0));

            // retirée : l'objet 33001 au niveau 1, marqué sénile (3836), bonus du niveau 1
            var objet = ServiceMontures.VersObjet(m, "[[3829, 1, 1, 0], [3830, 0, 0, 0], [174, 1700, 0, 0], [125, 400, 0, 0]]");
            Assert.Equal(15, V(objet, 174));
            Assert.Contains(objet, e => e.Effect == ReglesMontures.EffetSenile);
            Assert.Contains(objet, e => e.Effect == 3830);
            Assert.Equal(1, V(objet, ReglesFamiliers.EffetNiveau));
        }

        [Fact]
        public void Une_monture_va_a_l_etable_et_revient_avec_son_niveau_et_ses_capacites()
        {
            var effets = ReglesMontures.Effets(DragodindeAmande, new List<Equipment.ItemEffect> { E(3825, 0), E(3830, 0), E(3833, 1234) },
                                               ReglesMontures.XpPour(57));
            var m = ServiceMontures.DepuisObjet(Perso, DragodindeAmande, 331, effets, new ReglesMontures(), null, () => 0)!;
            Assert.Equal(57, m.Niveau);
            Assert.True(m.Fertile);
            Assert.False(m.Senile);
            Assert.Equal(new[] { 3825 }, m.Capacites);
            var retour = ServiceMontures.VersObjet(m, null);
            Assert.Equal(57, V(retour, ReglesFamiliers.EffetNiveau));
            Assert.Equal(1234, V(retour, 3833));
            Assert.Equal(15L * 57, V(retour, 174));
        }

        [Fact]
        public void La_table_Rides_garde_la_monture_et_l_etat_a_pied()
        {
            Directory.CreateDirectory(_dossier);
            MagasinMontures.ConnexionPourTests = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            MagasinMontures.OublierCache();

            long id = MagasinMontures.Ajouter(new Monture { Personnage = Perso, Modele = 3, Objet = 33020, Niveau = 12, Xp = 22, Sexe = 1,
                                                            Capacites = new[] { 3823, 3828 }, Senile = true, Origine = "test" });
            var lue = MagasinMontures.Lire(id)!;
            Assert.Equal((33020, 12, 22L, 1, true), (lue.Objet, lue.Niveau, lue.Xp, lue.Sexe, lue.Senile));
            Assert.Equal(new[] { 3823, 3828 }, lue.Capacites);
            Assert.Single(MagasinMontures.DeLEtable(Perso));

            MagasinMontures.Ecrire(lue with { Lieu = LieuMonture.Objet, ObjetUid = 99 });
            Assert.Empty(MagasinMontures.DeLEtable(Perso));
            Assert.Equal(id, MagasinMontures.DeLObjet(99)!.Id);

            Assert.False(MagasinMontures.APied(Perso));
            MagasinMontures.FixerAPied(Perso, true);
            MagasinMontures.OublierCache();
            Assert.True(MagasinMontures.APied(Perso));
            MagasinMontures.FixerPourcent(Perso, 40);
            Assert.Equal(40, MagasinMontures.Pourcent(Perso));
        }

        [Fact]
        public void L_effet_949_a_0_fait_monter_ou_descendre_et_l_objet_reste()
        {
            var r = new ReglesMontures();
            var sifflet = new Equipment.ItemEffect(949, 0, 0, 0);
            var potion = new Equipment.ItemEffect(949, 1, 0, 0);
            Assert.Equal(new Prevision(1, Garde: true), MonterDescendre.Prevoir(sifflet, r, () => true));
            Assert.Equal(MessageJeu.PasLesConditions, MonterDescendre.Prevoir(sifflet, r, () => false).SiRien);
            Assert.Equal(0, MonterDescendre.Prevoir(potion, r, () => true).Montant);
            Assert.Equal(0, MonterDescendre.Prevoir(sifflet, r with { Monter949 = false }, () => true).Montant);
            Assert.NotNull(UsageObjets.Traitement(949));
        }

        [Fact]
        public void Les_textes_existent_dans_les_trois_langues()
        {
            var t = TextesMontures.Tout();
            Assert.True(t.ContainsKey("fr") && t.ContainsKey("es") && t.ContainsKey("en"));
            foreach (var l in new[] { "es", "en" })
                Assert.Empty(t["fr"].Keys.Except(t[l].Keys));
            Assert.Equal("Votre monture gagne 300 XP (niveau 5).", TextesMontures.Get("fr", "gain", 300, 5));
        }
    }
}

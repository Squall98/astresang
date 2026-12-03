using System;
using System.IO;
using System.Linq;
using System.Text;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Montures
{
    /// <summary>Étape D1b-292 : l'étable (messages Ride du client : ouvrir, lister, déplacer, renommer).</summary>
    [Collection("Montures")]
    public sealed class EtableTests : IDisposable
    {
        private const int Perso = 4243;
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "etable-" + Guid.NewGuid().ToString("N"));

        public EtableTests()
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

        private void Base()
        {
            Directory.CreateDirectory(_dossier);
            MagasinMontures.ConnexionPourTests = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            MagasinMontures.OublierCache();
        }

        private static long Var(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == champ && f.WireType == 0).Select(f => f.VarIntValue).FirstOrDefault();

        private static byte[]? Sous(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == champ && f.WireType == 2).Select(f => f.BytesValue).FirstOrDefault();

        [Fact]
        public void Les_cinq_messages_de_l_etable_ont_une_route()
        {
            var codes = new RideHandler().Messages().Select(r => r.Type).ToList();
            Assert.Equal(new[] { "hqx", "hse", "hsn", "huh", "hut" }, codes);
            Assert.All(new RideHandler().Messages(), r => Assert.Null(r.Prend));
        }

        [Fact]
        public void Les_lieux_et_les_identifiants_du_client_se_lisent()
        {
            // Relevé avec le vrai jeu : hqh 1 = étable, 0 = enclos.
            Assert.Equal(LieuMonture.Etable, RideHandler.LieuDe(1));
            Assert.Equal(LieuMonture.Enclos, RideHandler.LieuDe(0));
            Assert.Equal(12, RideHandler.NumeroDe("12"));
            Assert.Equal(990001, RideHandler.NumeroDe("n990001"));
            Assert.Equal(0, RideHandler.NumeroDe("abc"));
            Assert.Equal(0, RideHandler.NumeroDe(null));
            Assert.Equal("7", RideHandler.IdDe(new Monture { Id = 7 }));
        }

        [Fact]
        public void Une_monture_part_au_client_avec_son_modele_son_niveau_et_son_nom()
        {
            var m = new Monture
            {
                Id = 5, Personnage = Perso, Modele = 20, Objet = 33001, Nom = "Tornade", Sexe = 0, Niveau = 57,
                Xp = ReglesMontures.XpPour(57), Capacites = new[] { 3823, 3825 }, Senile = true, Fertile = true, Endurance = 300,
            };
            byte[] hqu = RideHandler.Ride(m).Build();
            Assert.Equal(20, Var(hqu, 12));
            Assert.Equal(57, Var(hqu, 3));
            Assert.Equal(ReglesMontures.XpPour(57), Var(hqu, 1));
            Assert.Equal(1, Var(hqu, 4));      // mâle
            Assert.Equal(1, Var(hqu, 10));     // sénile
            Assert.Equal(1, Var(hqu, 7));      // fertile
            Assert.Equal("Tornade", Encoding.UTF8.GetString(Sous(hqu, 5)!));
            Assert.Equal(new long[] { 0, 2 }, Astresang.Server.Ajouts.Banque.Champs.Liste(hqu, 8).ToArray());
            var jauges = ProtoMessage.Parse(hqu).Fields.Where(f => f.FieldNumber == 6).ToList();
            Assert.Equal(3, jauges.Count);
            Assert.Equal(300, Var(jauges[2].BytesValue, 1));   // endurance : type 2 (relevé en jeu, D1b-293)
            Assert.Equal(2, Var(jauges[2].BytesValue, 3));
            Assert.Equal(-1234, Var(RideHandler.Ride(m with { Serenite = -1234 }).Build(), 11));   // sérénité en f11

            // La liste de l'étable : f1 map id texte → Ride.
            byte[] hux = RideHandler.ListeEtable(new[] { m }).Build();
            byte[] entree = Sous(hux, 1)!;
            Assert.Equal("5", Encoding.UTF8.GetString(Sous(entree, 1)!));
            Assert.Equal(20, Var(Sous(entree, 2)!, 12));
        }

        [Theory]
        [InlineData("Tornade", "Tornade")]
        [InlineData("  Belle   de nuit ", "Belle de nuit")]
        [InlineData("L'Éclair-Bleu", "L'Éclair-Bleu")]
        [InlineData("", "")]
        [InlineData("A", null)]
        [InlineData("Turbo3000", null)]
        [InlineData("<b>", null)]
        [InlineData("--", null)]
        [InlineData("Unnomvraimenttroplongpourunemonture", null)]
        public void Un_nom_de_monture_est_controle(string nom, string? attendu)
            => Assert.Equal(attendu, ServiceMontures.NomPropre(nom));

        [Fact]
        public void Une_monture_va_de_l_etable_a_l_enclos_et_revient()
        {
            Base();
            long id = MagasinMontures.Ajouter(new Monture { Personnage = Perso, Modele = 20, Objet = 33001, Niveau = 3, Lieu = LieuMonture.Etable });
            Assert.Single(MagasinMontures.DeLEtable(Perso));

            var aller = ServiceMontures.Deplacer(Perso, "fr", id, LieuMonture.Etable, LieuMonture.Enclos);
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, aller.Refus);
            Assert.Equal(LieuMonture.Enclos, MagasinMontures.Lire(id)!.Lieu);
            Assert.Empty(MagasinMontures.DeLEtable(Perso));

            // Pas à l'étable : refusé ; pas à lui : refusé.
            Assert.Equal(ServiceMontures.RefusEtable.Inconnue, ServiceMontures.Deplacer(Perso, "fr", id, LieuMonture.Etable, LieuMonture.Enclos).Refus);
            Assert.Equal(ServiceMontures.RefusEtable.Inconnue, ServiceMontures.Deplacer(Perso + 1, "fr", id, LieuMonture.Enclos, LieuMonture.Etable).Refus);

            var retour = ServiceMontures.Deplacer(Perso, "fr", id, LieuMonture.Enclos, LieuMonture.Etable);
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, retour.Refus);
            Assert.Equal(LieuMonture.Etable, MagasinMontures.Lire(id)!.Lieu);
            Assert.Contains("étable", retour.Message);

            // Comme le message du client (huh) : origine lue en base, destination donnée.
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Deplacer(Perso, "fr", id, null, LieuMonture.Enclos).Refus);
            Assert.Equal(LieuMonture.Enclos, MagasinMontures.Lire(id)!.Lieu);
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Deplacer(Perso, "fr", id, null, null).Refus);
            Assert.Equal(LieuMonture.Etable, MagasinMontures.Lire(id)!.Lieu);
        }

        [Fact]
        public void Une_monture_de_l_etable_se_renomme()
        {
            Base();
            long id = MagasinMontures.Ajouter(new Monture { Personnage = Perso, Modele = 20, Objet = 33001, Lieu = LieuMonture.Etable });

            var r = ServiceMontures.Renommer(Perso, "fr", id, "Tornade");
            Assert.Equal(ServiceMontures.RefusEtable.Aucun, r.Refus);
            Assert.Equal("Tornade", MagasinMontures.Lire(id)!.Nom);
            Assert.Contains("Tornade", r.Message);

            Assert.Equal(ServiceMontures.RefusEtable.NomInvalide, ServiceMontures.Renommer(Perso, "fr", id, "X").Refus);
            Assert.Equal("Tornade", MagasinMontures.Lire(id)!.Nom);
            Assert.Equal(ServiceMontures.RefusEtable.Inconnue, ServiceMontures.Renommer(Perso + 1, "fr", id, "Volée").Refus);

            Assert.Equal(ServiceMontures.RefusEtable.Aucun, ServiceMontures.Renommer(Perso, "fr", id, "").Refus);
            Assert.Null(MagasinMontures.Lire(id)!.Nom);
        }

        [Fact]
        public void Les_textes_de_l_etable_existent_dans_les_trois_langues()
        {
            foreach (string l in new[] { "fr", "es", "en" })
                foreach (string cle in new[] { "deplacee", "lieu.etable", "lieu.enclos", "lieu.objet", "renommee", "nom.invalide" })
                    Assert.NotEqual(cle, TextesMontures.Get(l, cle));
        }
    }
}

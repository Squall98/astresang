using System;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Ajouts.Succes;
using Xunit;

namespace Astresang.Tests.Montures
{
    /// <summary>
    /// Étape D1b-313 : la capture des montures sauvages (succès 95, 1488, 9015) et les recrues des Justiciers (1030),
    /// sur les fichiers de <c>datos</c>.
    /// </summary>
    public class CaptureMonturesTests
    {
        private const int Universel = 32521, FiletDragodinde = 32522, MultiDragodinde = 32525;

        private static readonly Func<double> Toujours = () => 0;

        private static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return d!.FullName;
        }

        private static CaptureMontures Regles()
            => CaptureMontures.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", CaptureMontures.Fichier)));

        [Fact]
        public void Les_douze_sauvages_donnent_les_montures_des_succes()
        {
            var r = Regles();
            Assert.Equal(12, r.Sauvages.Count);
            // Les 12 objectifs HD des succès 95, 1488 et 9015.
            int[] attendues = { 33001, 33011, 33063, 33080, 33088, 33101, 33096, 33072, 33166, 33176, 33202, 33199 };
            Assert.Equal(attendues.OrderBy(x => x), r.Sauvages.Values.Select(s => s.Objet).OrderBy(x => x));
            Assert.Equal(10, r.Filets.Count);
            // Chaque monture a sa monture dans l'élevage (datos/montures.json).
            var elevage = DonneesMontures.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesMontures.Fichier)));
            Assert.All(attendues, o => Assert.NotNull(elevage.ModeleDeLObjet(o)));
        }

        [Fact]
        public void Sans_filet_ou_sans_sauvage_rien()
        {
            var r = Regles();
            Assert.Null(r.Capturer(new[] { 171 }, new[] { 289 }, Toujours));          // pas de filet
            Assert.Null(r.Capturer(new[] { 31 }, new[] { Universel }, Toujours));      // pas de monture sauvage
            Assert.Null(r.Capturer(new[] { 4434 }, new[] { FiletDragodinde }, Toujours)); // filet d'une autre espèce
        }

        [Fact]
        public void Un_filet_prend_une_monture_un_multiplicateur_toutes_celles_de_son_espece()
        {
            var r = Regles();
            var simple = r.Capturer(new[] { 200, 171, 4434 }, new[] { Universel }, Toujours);
            Assert.NotNull(simple);
            Assert.Equal(Universel, simple!.Filet);
            Assert.Equal(new[] { 33063 }, simple.Montures.Select(m => m.Objet));

            var multi = r.Capturer(new[] { 200, 171, 4434 }, new[] { Universel, MultiDragodinde }, Toujours);
            Assert.Equal(MultiDragodinde, multi!.Filet);
            Assert.Equal(new[] { 33063, 33001 }, multi.Montures.Select(m => m.Objet));
        }

        [Fact]
        public void La_chance_et_l_interrupteur_comptent()
        {
            var r = new CaptureMontures { ChancePourcent = 30 };
            foreach (var (k, v) in Regles().Sauvages) r.Sauvages[k] = v;
            foreach (var (k, v) in Regles().Filets) r.Filets[k] = v;
            Assert.NotNull(r.Capturer(new[] { 171 }, new[] { Universel }, () => 29.9));
            Assert.Null(r.Capturer(new[] { 171 }, new[] { Universel }, () => 30));

            var coupee = new CaptureMontures { Active = false };
            foreach (var (k, v) in Regles().Sauvages) coupee.Sauvages[k] = v;
            foreach (var (k, v) in Regles().Filets) coupee.Filets[k] = v;
            Assert.Null(coupee.Capturer(new[] { 171 }, new[] { Universel }, Toujours));
        }

        [Fact]
        public void Une_formation_finie_entraine_la_recrue_suivante()
        {
            var r = RecruesJusticiers.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", RecruesJusticiers.Fichier)));
            Assert.Equal(10, r.Quetes.Count);
            Assert.Equal(new[] { 3593, 3594, 3595, 3596, 3597, 3598 }, r.Recrues);
            Assert.Equal(3593, r.Entrainee(1446, _ => false));
            Assert.Equal(3595, r.Entrainee(1455, m => m < 3595));
            Assert.Null(r.Entrainee(1445, _ => false));                                  // pas une formation
            Assert.Null(r.Entrainee(1450, _ => true));                                   // toutes entraînées
        }
    }
}

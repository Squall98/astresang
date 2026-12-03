using System;
using System.IO;
using System.Linq;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Montures;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Montures
{
    /// <summary>Étape D1b-294 : reproduction (simulation, naissance, capacités transmises, fertilité, parents, compteurs).</summary>
    [Collection("Montures")]
    public sealed class ReproductionTests : IDisposable
    {
        private const int Perso = 4294;
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "reproduction-" + Guid.NewGuid().ToString("N"));

        // Client 3.6.10.11 : 33 (génération 2, poids 20) × 46 (génération 2, poids 20) → 3 (génération 3, poids 90) ; tous de l'espèce 1.
        private const int Pere = 33, Mere = 46, Croise = 3;

        public ReproductionTests()
        {
            DonneesMontures.Forcees = DonneesMontures.Lire(File.ReadAllText(Path.Combine(Racine(), "datos", DonneesMontures.Fichier)));
            TextesMontures.CheminForce = Path.Combine(Racine(), "datos", TextesMontures.Fichier);
            ServiceReproduction.Hasard = new Random(294);
            Directory.CreateDirectory(_dossier);
            MagasinMontures.ConnexionPourTests = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            MagasinMontures.OublierCache();
        }

        public void Dispose()
        {
            DonneesMontures.Forcees = null;
            TextesMontures.CheminForce = null;
            ServiceReproduction.Hasard = Random.Shared;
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

        private static DonneesMontures D => DonneesMontures.Actuelles!;

        private static Monture Feconde(int modele, int sexe, params int[] capacites) => new()
        {
            Personnage = Perso, Modele = modele, Objet = D.Modeles[modele].Objet, Sexe = sexe, Niveau = 100,
            Amour = 20000, Maturite = 20000, Endurance = 20000, Fertile = true, Capacites = capacites, Lieu = LieuMonture.Etable,
        };

        private static long Poser(Monture m) => MagasinMontures.Ajouter(m);

        [Fact]
        public void Un_male_et_une_femelle_feconds_donnent_un_petit_avec_ses_parents()
        {
            long p = Poser(Feconde(Pere, 0));
            long m = Poser(Feconde(Mere, 1) with { Lieu = LieuMonture.Enclos, Enclos = 1 });

            var r = ServiceReproduction.Accoupler(Perso, "fr", m, p);

            Assert.True(r.Reussi, r.Message);
            var petit = Assert.Single(r.Petits);
            var lu = MagasinMontures.Lire(petit.Id)!;
            Assert.Equal(p, lu.Pere);
            Assert.Equal(m, lu.Mere);
            Assert.Equal(Pere, lu.PereModele);
            Assert.Equal(Mere, lu.MereModele);
            Assert.Equal(Origines.Naissance, lu.Origine);
            Assert.Equal(LieuMonture.Etable, lu.Lieu);
            Assert.Equal(1, lu.Niveau);
            Assert.False(lu.Fertile);
            Assert.Contains(lu.Modele, new[] { Pere, Mere, Croise });
            Assert.Equal(D.Modeles[lu.Modele].Objet, lu.Objet);
            Assert.StartsWith("Naissance", r.Message);
        }

        [Fact]
        public void Les_parents_perdent_leur_fecondite_et_comptent_une_reproduction()
        {
            long p = Poser(Feconde(Pere, 0));
            long m = Poser(Feconde(Mere, 1));
            Assert.True(ServiceReproduction.Accoupler(Perso, "fr", p, m).Reussi);

            foreach (var id in new[] { p, m })
            {
                var x = MagasinMontures.Lire(id)!;
                Assert.False(x.Fertile);
                Assert.Equal(1, x.Reproductions);
                Assert.Equal(0, x.Amour);
                Assert.Equal(0, x.Endurance);
                Assert.Equal(0, x.Maturite);
                Assert.False(x.Senile);
            }
            // Plus féconds : un 2e accouplement est refusé.
            Assert.Equal(RefusAccouplement.PasFeconde, ServiceReproduction.Accoupler(Perso, "fr", p, m).Refus);
        }

        [Fact]
        public void Les_compteurs_de_naissances_montent_et_ne_baissent_pas()
        {
            Assert.Equal(0, CompteursMontures.Lire(Perso, CompteursMontures.Naissances));
            Assert.True(ServiceReproduction.Accoupler(Perso, "fr", Poser(Feconde(Pere, 0)), Poser(Feconde(Mere, 1))).Reussi);
            Assert.True(ServiceReproduction.Accoupler(Perso, "fr", Poser(Feconde(Pere, 0, 3824)), Poser(Feconde(Mere, 1))).Reussi);

            Assert.Equal(2, CompteursMontures.Lire(Perso, CompteursMontures.Accouplements));
            Assert.Equal(3, CompteursMontures.Lire(Perso, CompteursMontures.Naissances));
            var tous = CompteursMontures.Tous(Perso);
            Assert.Equal(3, tous.Where(k => k.Key.StartsWith("naissances.g")).Sum(k => k.Value));
            Assert.InRange(CompteursMontures.GenerationMax(Perso), 2, 3);
        }

        [Fact]
        public void Reproductrice_donne_deux_petits()
        {
            var r = ServiceReproduction.Accoupler(Perso, "fr", Poser(Feconde(Pere, 0)), Poser(Feconde(Mere, 1, 3824)));
            Assert.True(r.Reussi);
            Assert.Equal(2, r.Petits.Count);
            Assert.All(r.Petits, x => Assert.NotNull(MagasinMontures.Lire(x.Id)));
        }

        [Theory]
        [InlineData(0, 0, true, true, false, RefusAccouplement.MemeSexe)]
        [InlineData(0, 1, false, true, false, RefusAccouplement.PasFeconde)]
        [InlineData(0, 1, true, true, true, RefusAccouplement.Senile)]
        public void Les_conditions_du_client_sont_verifiees(int s1, int s2, bool f1, bool f2, bool senile, RefusAccouplement attendu)
        {
            long a = Poser(Feconde(Pere, s1) with { Fertile = f1 });
            long b = Poser(Feconde(Mere, s2) with { Fertile = f2, Senile = senile });
            var r = ServiceReproduction.Accoupler(Perso, "fr", a, b);
            Assert.Equal(attendu, r.Refus);
            Assert.False(string.IsNullOrWhiteSpace(r.Message));
            Assert.Equal(0, CompteursMontures.Lire(Perso, CompteursMontures.Naissances));
        }

        [Fact]
        public void Autre_famille_autre_personnage_ou_dans_le_sac_sont_refuses()
        {
            int autreEspece = D.Modeles.Values.First(m => m.Espece != D.Modeles[Pere].Espece).Id;
            Assert.Equal(RefusAccouplement.AutreFamille,
                ServiceReproduction.Accoupler(Perso, "fr", Poser(Feconde(Pere, 0)), Poser(Feconde(autreEspece, 1))).Refus);
            Assert.Equal(RefusAccouplement.PasAuPersonnage,
                ServiceReproduction.Accoupler(Perso, "fr", Poser(Feconde(Pere, 0)), Poser(Feconde(Mere, 1) with { Personnage = Perso + 1 })).Refus);
            Assert.Equal(RefusAccouplement.HorsElevage,
                ServiceReproduction.Accoupler(Perso, "fr", Poser(Feconde(Pere, 0)), Poser(Feconde(Mere, 1) with { Lieu = LieuMonture.Objet })).Refus);
            Assert.Equal(RefusAccouplement.Inconnue, ServiceReproduction.Accoupler(Perso, "fr", 999999, 999998).Refus);
            long x = Poser(Feconde(Pere, 0));
            Assert.Equal(RefusAccouplement.MemeMonture, ServiceReproduction.Accoupler(Perso, "fr", x, x).Refus);
        }

        [Fact]
        public void Les_possibles_sont_les_parents_et_leurs_croisements_au_poids()
        {
            var regles = new ReglesReproduction();
            var l = regles.Possibles(Feconde(Pere, 0), Feconde(Mere, 1), D);
            Assert.Equal(new[] { Pere, Mere, Croise }, l.Select(p => p.Modele.Id).ToArray());
            Assert.Equal(1.0, l.Sum(p => p.Chance), 6);
            Assert.Equal(90.0 / 130, l.Single(p => p.Modele.Id == Croise).Chance, 6);

            // Génération visée 3 (le croisement) : 50 %.
            var v = regles.Possibles(Feconde(Pere, 0), Feconde(Mere, 1), D, new Cible(Generation: 3));
            Assert.Equal(0.5, v.Single(p => p.Modele.Id == Croise).Chance, 6);
            Assert.Equal(1.0, v.Sum(p => p.Chance), 6);
            Assert.Equal(Croise, ReglesReproduction.Tirer(v, 0.1).Id);
        }

        [Fact]
        public void Une_capacite_des_parents_passe_au_petit_et_senile_au_maximum()
        {
            var regles = new ReglesReproduction { CapacitePourcent = 100, ReproductionsMax = 2 };
            var pere = Feconde(Pere, 0, 3825) with { Id = 1 };
            var mere = Feconde(Mere, 1, 3827) with { Id = 2, Reproductions = 1 };
            var petit = regles.Petit(pere, mere, D.Modeles[Croise], new Random(1));
            Assert.Single(petit.Capacites);
            Assert.Contains(petit.Capacites[0], new[] { 3825, 3827 });
            Assert.Empty(new ReglesReproduction { CapacitePourcent = 0 }.Petit(pere, mere, D.Modeles[Croise], new Random(1)).Capacites);

            Assert.True(regles.Apres(mere).Senile);
            Assert.False(regles.Apres(pere).Senile);
            Assert.Equal(20000, new ReglesReproduction { JaugesAZero = false }.Apres(pere).Amour);
        }

        [Fact]
        public void La_simulation_n_ecrit_rien()
        {
            long p = Poser(Feconde(Pere, 0));
            long m = Poser(Feconde(Mere, 1));
            var r = ServiceReproduction.Simuler(Perso, "fr", p, m, Cible.Lire("g3"));
            Assert.True(r.Reussi);
            Assert.Equal(3, r.Possibles.Count);
            Assert.True(MagasinMontures.Lire(p)!.Fertile);
            Assert.Equal(0, CompteursMontures.Lire(Perso, CompteursMontures.Accouplements));
        }

        [Fact]
        public void Les_messages_htu_et_hsa_sont_lus_et_les_reponses_construites()
        {
            Assert.Equal(new[] { "hsa", "htu" }, new ReproductionHandler().Messages().Select(x => x.Type).ToArray());
            byte[] htu = Pb.New().Str(1, "12").Var(2, 3).Str(4, "15").Build();
            Assert.Equal((12L, 15L), ReproductionHandler.Ids(htu));
            Assert.Equal(3, ReproductionHandler.Entier(htu, 2));
            Assert.Null(ReproductionHandler.Entier(htu, 7));

            Assert.Equal(new Cible(Modele: 33), Cible.Lire("m33"));
            Assert.Equal(new Cible(Generation: 4), Cible.Lire("g4"));
            Assert.Null(Cible.Lire("x"));

            long p = Poser(Feconde(Pere, 0));
            long m = Poser(Feconde(Mere, 1));
            var ok = ProtoMessage.Parse(ReproductionHandler.Apercu(ServiceReproduction.Simuler(Perso, "fr", p, m)).Build());
            var hrq = ProtoMessage.Parse(ok.Fields.Single(f => f.FieldNumber == 1).BytesValue);
            Assert.Equal(3, hrq.Fields.Count(f => f.FieldNumber == 2));

            var r = ServiceReproduction.Accoupler(Perso, "fr", p, m);
            var hsu = ProtoMessage.Parse(ReproductionHandler.Resultat(r, 1234).Build());
            var hss = ProtoMessage.Parse(hsu.Fields.Single(f => f.FieldNumber == 3).BytesValue);
            Assert.Equal(1, hss.Fields.Single(f => f.FieldNumber == 1).VarIntValue);
            Assert.Single(hss.Fields, f => f.FieldNumber == 2);
            Assert.Equal(2, hss.Fields.Count(f => f.FieldNumber == 5));
            var refus = ProtoMessage.Parse(ReproductionHandler.Resultat(new ResultatAccouplement(RefusAccouplement.MemeSexe, ""), 0).Build());
            Assert.Equal(ReproductionHandler.Erreur, refus.Fields.Single(f => f.FieldNumber == 1).VarIntValue);
            var hrz = ProtoMessage.Parse(ReproductionHandler.Apercu(ServiceReproduction.Simuler(Perso, "fr", p, m)).Build());
            Assert.Equal(ReproductionHandler.Erreur, hrz.Fields.Single(f => f.FieldNumber == 3).VarIntValue);
        }
    }
}

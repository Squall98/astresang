using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Astresang.Server.Ajouts.Prereglages;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-133 : la fiche d'un ensemble au format lu dans le client 3.6.10.11 (caractéristiques en f3,
    /// équipement en f5, sorts en f7, tenue en f9) et ses gestes (objet, points, sorts, tenue).
    /// </summary>
    [Collection("Prereglages")]
    public sealed class PrereglagesFicheTests : IDisposable
    {
        private const long Perso = 990_133_001;

        public PrereglagesFicheTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            FichePrereglage.OublierTout(Perso);
            using var c = MagasinPrereglages.Ouvrir();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM prereglages WHERE Personnage = $p;";
            cmd.Parameters.AddWithValue("$p", Perso);
            cmd.ExecuteNonQuery();
        }

        private static List<ProtoField> Champs(byte[] b) => ProtoMessage.Parse(b).Fields.ToList();

        private static long Nombre(IEnumerable<ProtoField> champs, int n)
            => champs.FirstOrDefault(f => f.FieldNumber == n && f.WireType == 0)?.VarIntValue ?? 0;

        private static Dictionary<int, List<ProtoField>> Lignes(byte[] lhk)
            => Champs(lhk).ToDictionary(e => (int)Nombre(Champs(e.BytesValue), 1),
                                        e => Champs(Champs(e.BytesValue).Single(f => f.FieldNumber == 2).BytesValue));

        private static Prereglage Ensemble(params ObjetPrereglage[] objets)
            => new("uuid-133", Perso, "Terre", 1, objets, new DateTime(2026, 11, 22, 0, 0, 0, DateTimeKind.Utc), 0);

        private static Dictionary<int, int> Points(int force = 0, int vitalite = 0, int sagesse = 0, int chance = 0, int agilite = 0, int intelligence = 0)
            => new() { { 10, force }, { 11, vitalite }, { 12, sagesse }, { 13, chance }, { 14, agilite }, { 15, intelligence } };

        private static EtatDuPersonnage Etat() => new()
        {
            Classe = 8,
            Niveau = 100,
            Capital = 495,
            Bases = new Dictionary<int, long> { { 0, 550 }, { 1, 7 }, { 3, 12 }, { 27, 999 }, { 40, 999 }, { 44, 999 }, { 48, 999 }, { 78, 999 } },
            Points = Points(vitalite: 30),
            Parchemins = new Dictionary<int, int> { { 10, 100 }, { 12, 40 } },
            ProspectionSansChance = 100,
            PodsSansForce = 1000,
            PodsParForce = 5,
        };

        // ─── ihr ────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Les_caracteristiques_partent_en_f3_avec_les_vraies_valeurs_de_l_ensemble()
        {
            var p = Ensemble() with { Points = Points(force: 200, sagesse: 20, chance: 50, agilite: 33) };
            var l = Lignes(ContenuPrereglage.Caracteristiques(p, Etat()));

            Assert.Equal(200, Nombre(l[10], 2));                 // points placés
            Assert.Equal(100, Nombre(l[10], 1));                 // parchemins : le bonus
            Assert.Equal(0, Nombre(l[10], 4));
            Assert.Equal(495, Nombre(l[3], 4));                  // capital entier : le jeu retranche le prix
            Assert.Equal(7, Nombre(l[1], 4));
            Assert.Equal(550, Nombre(l[0], 4));
            Assert.Equal((20 + 40) / 10, Nombre(l[27], 4));      // esquive PA, des points de l'ensemble
            Assert.Equal(33 / 10, Nombre(l[78], 4));
            Assert.Equal(1000 + 5 * 300, Nombre(l[40], 4));
            Assert.Equal(200 + 100 + 50 + 33, Nombre(l[44], 4));
            Assert.Equal(100 + 50 / 10, Nombre(l[48], 4));
            Assert.All(l.Values, champs => Assert.DoesNotContain(champs, f => f.FieldNumber == 5));   // aucun plafond
        }

        [Fact]
        public void Un_ensemble_sans_points_montre_ceux_du_personnage()
        {
            var l = Lignes(ContenuPrereglage.Caracteristiques(Ensemble(), Etat()));
            Assert.Equal(30, Nombre(l[11], 2));
            Assert.Equal(0, Nombre(l[10], 2));
        }

        [Fact]
        public void Un_moins_pods_dans_l_ensemble_baisse_ses_pods_sans_passer_sous_zero()
        {
            static EtatDuPersonnage Avec(long retire)
            {
                var objet = new Equipment.Item { Uid = 42, Template = 2367, Position = 3 };
                objet.Effects.Add(new Equipment.ItemEffect(159, retire, 0, 0));
                return new EtatDuPersonnage
                {
                    Bases = new Dictionary<int, long> { { 40, 0 } },
                    PodsSansForce = 1000,
                    PodsParForce = 5,
                    ObjetParUid = uid => uid == 42 ? objet : null,
                };
            }
            var p = Ensemble(new ObjetPrereglage(3, 42, 2367)) with { Points = Points() };
            Assert.Equal(700, Nombre(Lignes(ContenuPrereglage.Caracteristiques(p, Avec(300)))[40], 4));
            Assert.Equal(0, Nombre(Lignes(ContenuPrereglage.Caracteristiques(p, Avec(20_000)))[40], 4));
        }

        [Fact]
        public void L_equipement_part_en_f5_et_jamais_comme_caracteristique()
        {
            var p = Ensemble(new ObjetPrereglage(0, 1_000_000_040, 2478), new ObjetPrereglage(6, 1_000_000_041, 2474));
            var champs = Champs(ServicePrereglages.Corps(p, null, Etat()));

            var cases = champs.Where(f => f.FieldNumber == 5).ToDictionary(
                e => Nombre(Champs(e.BytesValue), 1),
                e => Champs(Champs(e.BytesValue).Single(f => f.FieldNumber == 2).BytesValue));
            Assert.Equal(new long[] { 0, 6 }, cases.Keys.OrderBy(k => k));   // l'amulette est l'emplacement 0
            Assert.Equal((2478, 1_000_000_040), (Nombre(cases[0], 1), Nombre(cases[0], 2)));

            var caracs = Lignes(champs.Single(f => f.FieldNumber == 3).BytesValue);
            Assert.DoesNotContain(6, caracs.Keys);                            // l'emplacement 6 n'est pas une carac
            Assert.DoesNotContain(caracs.Values, c => c.Any(f => f.VarIntValue == 1_000_000_041));
        }

        [Fact]
        public void Les_effets_d_un_objet_l_accompagnent_en_f3()
        {
            var effets = new[] { new Equipment.ItemEffect(125, 80, 0, 0) };
            var llm = Champs(ContenuPrereglage.Objet(new ObjetPrereglage(3, 42, 2476), effets).Build());
            var lng = Champs(llm.Single(f => f.FieldNumber == 3).BytesValue);
            Assert.Equal(125, Nombre(lng, 11));
        }

        [Fact]
        public void Les_sorts_partent_en_f7_et_la_tenue_en_f9()
        {
            var p = Ensemble() with
            {
                Sorts = new Dictionary<int, IReadOnlyList<int>> { { 13000, new[] { 1, 14 } }, { 13001, Array.Empty<int>() } },
                Tenue = "tenue-a",
            };
            var champs = Champs(ServicePrereglages.Corps(p, null));
            Assert.Equal("tenue-a", Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 9).BytesValue));

            // La même forme que le jeu envoie dans igy : relue telle quelle.
            byte[] igy = Pb.New().Bytes(2, champs.Single(f => f.FieldNumber == 7).BytesValue).Str(3, p.Uuid).Build();
            var relus = ContenuPrereglage.SortsDemandes(igy)!;
            Assert.Equal(new[] { 1, 14 }, relus[13000]);
            Assert.Empty(relus[13001]);
        }

        [Fact]
        public void La_fiche_du_kub_donne_les_bases_sans_l_equipement()
        {
            byte[] kub = Pb.New().Msg(2, Pb.New()
                .Msg(11, Pb.New().Msg(4, Pb.New().Var(2, 550).Var(7, 900)))                      // PV : sans id
                .Msg(11, Pb.New().Var(1, 1).Msg(5, Pb.New().Var(1, 7).Var(5, 2)))
                .Msg(11, Pb.New().Var(1, 3).Msg(2, Pb.New().Var(2, 12)))).Build();
            var bases = EtatDuPersonnage.BasesDeLaFiche(kub);
            Assert.Equal((550, 7, 12), (bases[0], bases[1], bases[3]));
        }

        // ─── Ce que le jeu envoie ───────────────────────────────────────────────────────

        [Fact]
        public void Les_points_se_lisent_et_refusent_l_inconnu()
        {
            byte[] iha = Pb.New().Str(1, "u").Msg(2, Pb.New().Var(1, 10).Var(2, 150)).Msg(2, Pb.New().Var(1, 11)).Build();
            var points = ContenuPrereglage.PointsDemandes(iha)!;
            Assert.Equal((150, 0, 0), (points[10], points[11], points[15]));
            Assert.Null(ContenuPrereglage.PointsDemandes(Pb.New().Msg(2, Pb.New().Var(1, 1).Var(2, 6)).Build()));      // des PA
            Assert.Null(ContenuPrereglage.PointsDemandes(Pb.New().Msg(2, Pb.New().Var(1, 10).Var(2, -5)).Build()));
            Assert.Null(ContenuPrereglage.PointsDemandes(Pb.New().Msg(2, Pb.New().Var(1, 10).Var(2, 2_000_000)).Build()));
        }

        [Fact]
        public void Les_points_coutent_le_bareme_et_jamais_plus_que_le_capital()
        {
            static int Prix(int classe, string carac, int valeur) => carac == "wisdom" ? 3 : carac == "strength" && valeur >= 100 ? 2 : 1;
            Assert.Equal(100 + 50 * 2 + 10 * 3, ContenuPrereglage.Cout(Points(force: 150, sagesse: 10), 8, Prix, 495));
            Assert.True(ContenuPrereglage.Cout(Points(vitalite: 496), 8, Prix, 495) > 495);
            Assert.Equal(-1, ContenuPrereglage.Cout(Points(force: 1), 8, (_, _, _) => 0, 495));
            Assert.Equal(-1, ContenuPrereglage.Cout(new Dictionary<int, int> { { 1, 6 } }, 8, Prix, 495));
        }

        [Fact]
        public void Les_sorts_hors_bornes_sont_refuses()
        {
            byte[] Igy(long sort, long c) => Pb.New()
                .Msg(2, Pb.New().Msg(2, Pb.New().Var(1, sort).Msg(2, Pb.New().Packed(1, new[] { c }))))
                .Str(3, "u").Build();
            Assert.Equal(new[] { 143 }, ContenuPrereglage.SortsDemandes(Igy(13000, 143))![13000]);
            Assert.Null(ContenuPrereglage.SortsDemandes(Igy(13000, 144)));
            Assert.Null(ContenuPrereglage.SortsDemandes(Igy(-3, 2)));
            Assert.Null(ContenuPrereglage.SortsDemandes(Pb.New().Str(3, "u").Build()));
        }

        [Fact]
        public void Le_corps_a_corps_joint_par_le_vrai_jeu_ne_fait_pas_refuser_les_sorts()
        {
            // Relevé en jeu le 22/11 : igy finit par { sort 0, aucune case }.
            byte[] igy = Pb.New().Msg(2, Pb.New()
                    .Msg(2, Pb.New().Var(1, 12723).Msg(2, Pb.New().Packed(1, new long[] { 17 })))
                    .Msg(2, Pb.New().EmptyMsg(2)))
                .Str(3, "u").Build();
            var sorts = ContenuPrereglage.SortsDemandes(igy)!;
            Assert.Equal(new[] { 12723 }, sorts.Keys);
            Assert.Equal(new[] { 17 }, sorts[12723]);
        }

        [Fact]
        public void Poser_et_retirer_un_objet_se_lisent_comme_le_jeu_les_construit()
        {
            Assert.Equal((5, 99L), ContenuPrereglage.GesteDEquipement(Pb.New().Str(1, "u").Msg(3, Pb.New().Var(1, 5).Var(2, 99)).Build()));
            Assert.Equal((5, 0L), ContenuPrereglage.GesteDEquipement(Pb.New().Str(1, "u").Msg(2, Pb.New().Var(2, 5)).Build()));
            Assert.Equal((0, 0L), ContenuPrereglage.GesteDEquipement(Pb.New().Str(1, "u").EmptyMsg(2).Build()));   // amulette
            Assert.Null(ContenuPrereglage.GesteDEquipement(Pb.New().Str(1, "u").Msg(3, Pb.New().Var(1, Equipment.Bag).Var(2, 99)).Build()));
            Assert.Null(ContenuPrereglage.GesteDEquipement(Pb.New().Str(1, "u").Msg(3, Pb.New().Var(1, 5)).Build()));
        }

        [Fact]
        public void Un_objet_n_a_qu_un_emplacement_et_un_emplacement_qu_un_objet()
        {
            var avant = new[] { new ObjetPrereglage(2, 10, 100), new ObjetPrereglage(4, 11, 101) };
            Assert.Equal(new[] { new ObjetPrereglage(4, 10, 100) }, ContenuPrereglage.ApresLeGeste(avant, 4, 10, 100));
            Assert.Equal(new[] { new ObjetPrereglage(4, 11, 101) }, ContenuPrereglage.ApresLeGeste(avant, 2, 0, 0));
        }

        [Fact]
        public void Dupliquer_se_lit_dans_l_origine_de_la_creation()
        {
            byte[] dupliquer = Pb.New().Msg(1, Pb.New().Msg(1, Pb.New().Str(1, "uuid-source"))).Str(4, "Copie").Build();
            byte[] nouveau = Pb.New().Msg(1, Pb.New().EmptyMsg(2)).Var(2, 101).Str(4, "Ensemble (0)").Build();   // relevé en jeu
            Assert.Equal("uuid-source", ContenuPrereglage.UuidADupliquer(dupliquer));
            Assert.Equal("", ContenuPrereglage.UuidADupliquer(nouveau));
        }

        // ─── Brouillon et base ──────────────────────────────────────────────────────────

        [Fact]
        public void Le_brouillon_attend_sauvegarder_et_annuler_l_oublie()
        {
            MagasinPrereglages.Creer(Perso, "uuid-133", "Terre", 1, new[] { new ObjetPrereglage(3, 10, 2476) }, Points(force: 10));

            var travail = FichePrereglage.EnTravail(Perso, "uuid-133")!;
            FichePrereglage.Noter(travail with { Points = Points(force: 90) });
            Assert.Equal(90, FichePrereglage.EnTravail(Perso, "uuid-133")!.Points![10]);
            Assert.Equal(10, MagasinPrereglages.Un(Perso, "uuid-133")!.Points![10]);   // rien d'écrit

            FichePrereglage.Oublier(Perso, "uuid-133");                                // Annuler
            Assert.Equal(10, FichePrereglage.EnTravail(Perso, "uuid-133")!.Points![10]);

            FichePrereglage.Noter(travail with { Points = Points(force: 120), Tenue = "tenue-b" });
            MagasinPrereglages.Renommer(Perso, "uuid-133", "Terre 2");                 // gardé à chaque geste
            Assert.True(FichePrereglage.Garder(Perso, "uuid-133"));                    // Sauvegarder
            var garde = MagasinPrereglages.Un(Perso, "uuid-133")!;
            Assert.Equal((120, "tenue-b", "Terre 2"), (garde.Points![10], garde.Tenue, garde.Nom));
            Assert.False(FichePrereglage.AUnBrouillon(Perso, "uuid-133"));
            Assert.Null(FichePrereglage.EnTravail(Perso + 1, "uuid-133"));             // pas le sien
        }

        [Fact]
        public void Points_sorts_et_tenue_se_gardent_et_un_ancien_ensemble_n_en_a_pas()
        {
            var sorts = new Dictionary<int, IReadOnlyList<int>> { { 13000, new[] { 1, 14 } }, { 13001, Array.Empty<int>() } };
            MagasinPrereglages.Creer(Perso, "uuid-plein", "Plein", 0, Array.Empty<ObjetPrereglage>(), Points(sagesse: 12), sorts, "t");
            MagasinPrereglages.Creer(Perso, "uuid-vieux", "Vieux", 0, Array.Empty<ObjetPrereglage>());

            var plein = MagasinPrereglages.Un(Perso, "uuid-plein")!;
            Assert.Equal(12, plein.Points![12]);
            Assert.Equal(new[] { 1, 14 }, plein.Sorts![13000]);
            Assert.Empty(plein.Sorts![13001]);
            Assert.Equal("t", plein.Tenue);

            var vieux = MagasinPrereglages.Un(Perso, "uuid-vieux")!;
            Assert.Null(vieux.Points);
            Assert.Null(vieux.Sorts);
            Assert.Equal("", vieux.Tenue);
        }

        // ─── Les réponses ───────────────────────────────────────────────────────────────

        [Fact]
        public void Les_reponses_ont_les_champs_lus_par_le_jeu()
        {
            var p = Ensemble() with { Points = Points(force: 5) };

            var iic = Champs(FichePrereglage.ObjetPose(p, null, null));
            Assert.Equal(1, Nombre(iic, 4));
            var iia = Champs(iic.Single(f => f.FieldNumber == 2).BytesValue);
            Assert.Contains(iia, f => f.FieldNumber == 2);
            var igs = Champs(iia.Single(f => f.FieldNumber == 3).BytesValue);      // sans aspects, le jeu plante
            Assert.Equal(new[] { 1, 3 }, igs.Select(f => f.FieldNumber).OrderBy(n => n));
            Assert.Empty(FichePrereglage.ObjetPose(null, null, null));

            var ijd = Champs(FichePrereglage.PointsPlaces(p, null));
            Assert.Equal(1, Nombre(ijd, 3));
            Assert.Contains(10, Lignes(ijd.Single(f => f.FieldNumber == 1).BytesValue).Keys);
            Assert.Empty(FichePrereglage.PointsPlaces(null, null));

            Assert.Equal(1, Nombre(Champs(FichePrereglage.SortsChoisis(true)), 1));
            Assert.Empty(FichePrereglage.SortsChoisis(false));

            var ihu = Champs(FichePrereglage.TenueLiee(true, null));
            Assert.Equal(1, Nombre(ihu, 1));
            Assert.Contains(ihu, f => f.FieldNumber == 2);
            Assert.Empty(FichePrereglage.TenueLiee(false, null));
        }

        // ─── « Équiper » : les sorts ────────────────────────────────────────────────────

        [Fact]
        public void Equiper_ne_prend_que_les_sorts_du_personnage()
        {
            (int Id, int Base, int Variante)? Paire(int sort) => sort switch
            {
                100 or 101 => (1, 100, 101),
                200 or 201 => (2, 200, 201),
                900 or 901 => (9, 900, 901),     // une autre classe
                _ => null,
            };
            var connus = new[] { (1, 100), (2, 200), (-777, 777) };
            var voulus = new Dictionary<int, IReadOnlyList<int>>
            {
                { 101, new[] { 1 } },            // la variante de la paire 1
                { 200, new[] { 2 } },            // déjà le sien
                { 777, new[] { 3 } },            // appris d'un PNJ
                { 900, new[] { 4 } },            // pas à lui
                { 555, new[] { 5 } },            // sort retiré du jeu
            };
            var (variantes, barre) = FichePrereglage.SortsPermis(voulus, connus, Paire, _ => true);
            Assert.Equal(new[] { 101 }, variantes);
            Assert.Equal(new[] { (1, 101), (2, 200), (3, 777) }, barre);

            // Variante au-dessus du niveau : on garde le sort de base, sans le placer à sa place.
            var (aucune, sansElle) = FichePrereglage.SortsPermis(voulus, connus, Paire, sort => sort != 101);
            Assert.Empty(aucune);
            Assert.Equal(new[] { (2, 200), (3, 777) }, sansElle);
        }
    }
}

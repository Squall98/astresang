using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>Le parcours des donjons à mécanique (étape D1a-38), tel que le lit le serveur.</summary>
    /// <remarks>
    /// Plus de Parcours.Relire() ici (D1b-270w) : relire vide les listes statiques sur place pendant que d'autres
    /// classes les parcourent (« Collection was modified » dans ArriveesDesSoleilsJumeauxTests). Le fichier ne
    /// change pas pendant les tests ; la première lecture suffit.
    /// </remarks>
    public class ParcoursTests
    {
        [Fact]
        public void Le_fichier_se_lit()
        {
            Assert.True(Parcours.Fiches.Count >= 9);
            Assert.NotEmpty(Parcours.Passages);
            Assert.NotEmpty(Parcours.Leviers);
        }

        [Fact]
        public void Chaque_couloir_mene_au_combat_suivant()
        {
            var aretes = new Dictionary<long, List<long>>();
            foreach (var p in Parcours.Passages.Where(p => !p.Ferme))
            {
                if (!aretes.TryGetValue(p.Carte, out var l)) aretes[p.Carte] = l = new List<long>();
                l.Add(p.Vers);
            }
            foreach (var l in Parcours.Leviers.Where(l => l.Genre == Parcours.GenreDeLevier.Dalles))
            {
                if (!aretes.TryGetValue(l.Carte, out var v)) aretes[l.Carte] = v = new List<long>();
                v.Add(l.Vers);
            }

            bool Atteint(long depart, long cible)
            {
                var vus = new HashSet<long> { depart };
                var file = new Queue<long>(new[] { depart });
                while (file.Count > 0)
                {
                    long ici = file.Dequeue();
                    if (ici == cible) return true;
                    if (!aretes.TryGetValue(ici, out var suivants)) continue;
                    foreach (long s in suivants) if (vus.Add(s)) file.Enqueue(s);
                }
                return false;
            }

            foreach (var (id, fiche) in Parcours.Fiches)
            {
                if (fiche.Arrivee != 0) Assert.True(Atteint(fiche.Arrivee, fiche.Combats[0]), $"donjon {id} : arrivée");
                foreach (var (salle, couloir) in fiche.Apres)
                {
                    int rang = fiche.Combats.IndexOf(salle);
                    Assert.True(rang >= 0 && rang + 1 < fiche.Combats.Count, $"donjon {id} : {salle} n'a pas de combat après lui");
                    Assert.True(Atteint(couloir, fiche.Combats[rang + 1]), $"donjon {id} : couloir {couloir}");
                }
            }
        }

        [Fact]
        public void Un_couloir_n_est_jamais_une_salle_de_combat()
        {
            foreach (var fiche in Parcours.Fiches.Values)
                foreach (long combat in fiche.Combats)
                    Assert.DoesNotContain(combat, Parcours.CartesSansCombat);
        }

        [Fact]
        public void Le_dernier_combat_n_a_pas_de_couloir()
        {
            foreach (var fiche in Parcours.Fiches.Values.Where(f => f.Combats.Count > 0))
                Assert.False(fiche.Apres.ContainsKey(fiche.Combats[^1]));
        }

        [Fact]
        public void Le_boss_de_Nowel_est_remis_a_sa_place()
        {
            Assert.Equal(new[] { 872 }, Parcours.Fiches[37].Boss);
            Assert.Equal(new[] { 1194 }, Parcours.Fiches[38].Boss);
        }

        [Fact]
        public void Seul_le_levier_des_dalles_s_ouvre()
        {
            Assert.True(Parcours.DallesTenues(new[] { 199, 333 }, new int[0]));
        }

        [Fact]
        public void A_plusieurs_il_faut_tenir_les_dalles()
        {
            Assert.False(Parcours.DallesTenues(new[] { 199, 333 }, new[] { 10 }));
            Assert.True(Parcours.DallesTenues(new[] { 199, 333 }, new[] { 199 }));
            Assert.False(Parcours.DallesTenues(new[] { 199, 333 }, new[] { 199, 10 }));
            Assert.True(Parcours.DallesTenues(new[] { 199, 333 }, new[] { 199, 333 }));
        }

        [Fact]
        public void La_suite_de_leviers_se_tire_dans_l_ordre()
        {
            var suite = Parcours.Leviers.Where(l => l.Genre == Parcours.GenreDeLevier.Suite).OrderBy(l => l.Rang).ToList();
            Assert.Equal(5, suite.Count);
            const long moi = 987654321;
            Assert.True(Parcours.EstFerme(moi, suite[0].Carte, suite[0].Ouvre));

            // Le dernier d'abord : rien ne s'ouvre, et la suite repart de zéro.
            Assert.False(Parcours.TirerDansLaSuite(moi, suite[4]));
            for (int i = 0; i < 4; i++) Assert.False(Parcours.TirerDansLaSuite(moi, suite[i]));
            Assert.True(Parcours.EstFerme(moi, suite[0].Carte, suite[0].Ouvre));
            Assert.True(Parcours.TirerDansLaSuite(moi, suite[4]));
            Assert.False(Parcours.EstFerme(moi, suite[0].Carte, suite[0].Ouvre));

            // Pour un autre personnage, le passage reste fermé.
            Assert.True(Parcours.EstFerme(moi + 1, suite[0].Carte, suite[0].Ouvre));
        }

        [Fact]
        public void Le_Denouement_vise_Dramak()
        {
            Assert.Equal(3482, Parcours.AllieDuSort(30669));
            Assert.Equal(0, Parcours.AllieDuSort(3854));
        }

        [Fact]
        public void Kimbo_vise_son_Disciple()
        {
            // Étape D1b-236 : les sorts 1075 et 1076 de Kimbo (masque i,F1088) posent l'état du Disciple 1088, qui
            // pose alors le damier de glyphes ; Kimbo les lançait sur d'autres monstres (combat 2117).
            Assert.Equal(1088, Parcours.AllieDuSort(1075));
            Assert.Equal(1088, Parcours.AllieDuSort(1076));
        }

        [Fact]
        public void Le_Pantin_passe_au_joueur_par_son_etat()
        {
            Assert.Equal(2130, Parcours.EtatDeControle(3483));
            Assert.Equal(0, Parcours.EtatDeControle(3482));
        }

        [Fact]
        public void Le_lot_2_a_ses_salles_et_ses_passages()
        {
            foreach (int id in new[] { 126, 139, 22, 31, 104, 141, 73, 84, 99, 103, 106, 107 })
                Assert.True(Parcours.Fiches[id].Combats.Count >= 3, $"donjon {id}");
            // Le Belvédère commence par sa première salle, l'Aquadôme par la salle de la bulle.
            Assert.Equal(184690945, Parcours.Fiches[107].Combats[0]);
            Assert.Equal(119277057, Parcours.Fiches[73].Combats[0]);
            Assert.Contains(Parcours.Leviers, l => l.Carte == 182324225 && l.Vers == 182323201);
            Assert.Contains(Parcours.Leviers, l => l.Genre == Parcours.GenreDeLevier.Porte && l.Donjon == 31);
        }

        [Fact]
        public void Les_etats_tenus_du_kralamoure()
        {
            Assert.True(Parcours.EtatTenu(423, 36));
            Assert.False(Parcours.EtatTenu(423, 56));
            Assert.False(Parcours.EtatTenu(424, 36));
            Assert.False(Parcours.EtatTenu(423, 0));
        }

        /// <summary>
        /// D1b-186 : le Kimbo (1045) prend Pair (29) ou Impair (30) quand on le frappe (1071, durée 1, pendant le
        /// tour du joueur) ; ses sorts 1075/1076 (HS=30 / HS=29) les passent à ses disciples, qui posent les
        /// glyphes. L'état tombait au début de son tour : aucun glyphe, le Kimbo restait à 400 % de résistance.
        /// </summary>
        [Fact]
        public void Les_etats_tenus_du_kimbo()
        {
            Assert.True(Parcours.EtatTenu(1045, 29));
            Assert.True(Parcours.EtatTenu(1045, 30));
            Assert.False(Parcours.EtatTenu(1088, 29));
        }

        [Fact]
        public void Une_resistance_posee_par_un_sort_compte_dans_les_coups()
        {
            var cible = new Astresang.World.Fights.Fighter { AirResPct = 105, EarthResPct = 120 };
            Assert.Equal(105, Astresang.Server.Handlers.FightHandler.ResistanceDeLaCible(cible, Astresang.World.Fights.ElementType.Air, 1));
            cible.Buffs.Poner(new Astresang.World.Fights.Buff { EffectId = 1077, Caracteristica = 101, Cuanto = -20, CaducaEnRonda = 5, Quien = 1 }, () => 1);
            Assert.Equal(85, Astresang.Server.Handlers.FightHandler.ResistanceDeLaCible(cible, Astresang.World.Fights.ElementType.Air, 1));
            cible.Buffs.Poner(new Astresang.World.Fights.Buff { EffectId = 215, Caracteristica = 33, Cuanto = -10, CaducaEnRonda = 5, Quien = 1 }, () => 2);
            Assert.Equal(90, Astresang.Server.Handlers.FightHandler.ResistanceDeLaCible(cible, Astresang.World.Fights.ElementType.Earth, 1));
        }

        [Fact]
        public void Une_ligne_retardee_vit_jusqua_son_delai()
        {
            var retardee = new SpellEffect { EffectId = 792, Duration = 0, Delay = 2, Triggers = "TE" };
            Assert.Equal(4, EffectEngine.CaducidadDeLaFila(retardee, 1, false));
            var simple = new SpellEffect { EffectId = 792, Duration = 0, Delay = 0, Triggers = "TE" };
            Assert.Equal(2, EffectEngine.CaducidadDeLaFila(simple, 1, false));
        }

        [Fact]
        public void Une_ligne_de_seuil_attend_son_seuil()
        {
            var seuil = new SpellEffect { EffectId = 792, Duration = 0, Triggers = "TR25124" };
            Assert.Equal(-1, EffectEngine.CaducidadDeLaFila(seuil, 3, false));
        }

        [Fact]
        public void Le_lot_3_a_ses_salles_et_le_combat_des_quatre_cavaliers()
        {
            foreach (int id in new[] { 109, 114, 117, 118, 119, 120, 135, 136, 140 })
                Assert.Equal(5, Parcours.Fiches[id].Combats.Count);
            // L'Eliocalypse : quatre scènes sans combat, puis les quatre cavaliers ensemble.
            Assert.Equal(new long[] { 204476416 }, Parcours.Fiches[121].Combats);
            Assert.Equal(new[] { 6026, 5955, 5990, 6014 }, Parcours.GroupeDe(121, 204476416));
            Assert.Contains(204472320L, Parcours.CartesSansCombat);
            Assert.Equal(187957506, Parcours.Fiches[109].Combats[0]);
        }

        [Fact]
        public void Kabahal_pose_ses_runes_et_ses_bras_arrivent()
        {
            var combat = new Astresang.World.Fights.FightInstance(1, 1);
            var kabahal = new Astresang.World.Fights.Fighter
            {
                Id = -1, TeamId = 1, CellId = 327, MaxHP = 20000, CurrentHP = 20000, Level = 220,
                IsMonster = true, MonsterId = 6654, MaxAP = 20, CurrentAP = 20,
            };
            var joueur = new Astresang.World.Fights.Fighter
            {
                Id = 10, TeamId = 0, CellId = 103, MaxHP = 5000, CurrentHP = 5000, Level = 200, MaxAP = 12, CurrentAP = 12,
            };
            combat.AddMonster(kabahal);
            combat.AddPlayer(joueur);
            EffectEngine.Resolver(combat, kabahal, 19797, 1, kabahal, EffectEngine.AlLanzar, combat.RoundNumber, celdaApuntada: kabahal.CellId);
            Assert.True(kabahal.Buffs.TieneEstado(2356));

            // « Un Bras initial aléatoire parmi cinq positions fixes » : une rune, sur l'une des cinq,
            // activée aussitôt (2023) ; le combat la lance alors même sans personne dessus.
            var sorties = EffectEngine.Resolver(combat, kabahal, 19802, 1, kabahal, EffectEngine.AlLanzar, combat.RoundNumber, celdaApuntada: kabahal.CellId);
            var rune = Assert.Single(combat.Glifos, g => g.Tipo == 2022);
            Assert.Contains(rune.Centro, new[] { 348, 456, 409, 282, 174 });
            Assert.Equal(19805, rune.Hechizo);
            Assert.Contains(sorties, o => o.ActivaSuelo == EffectEngine.ActivaLasRunas);
        }

        /// <summary>
        /// Belladone quitte son îlot par un 4 visé sur la case du personnage le plus proche : elle
        /// arrive à son contact (étape D1a-40). Avant, la case prise annulait le saut.
        /// </summary>
        [Fact]
        public void Un_monstre_qui_se_teleporte_sur_quelqu_un_arrive_a_son_contact()
        {
            var combat = new Astresang.World.Fights.FightInstance(1, 1);
            var belladone = new Astresang.World.Fights.Fighter
            {
                Id = -1, TeamId = 1, CellId = 165, MaxHP = 30000, CurrentHP = 30000, Level = 220,
                IsMonster = true, MonsterId = 7210, MaxAP = 25, CurrentAP = 25,
            };
            var joueur = new Astresang.World.Fights.Fighter
            {
                Id = 10, TeamId = 0, CellId = 300, MaxHP = 5000, CurrentHP = 5000, Level = 200, MaxAP = 12, CurrentAP = 12,
            };
            combat.AddMonster(belladone);
            combat.AddPlayer(joueur);

            EffectEngine.Resolver(combat, belladone, 23793, 2, joueur, EffectEngine.AlLanzar, combat.RoundNumber,
                                  celdaApuntada: joueur.CellId);

            Assert.Equal(300, joueur.CellId);
            Assert.Contains(belladone.CellId, Astresang.World.Maps.MapGeometry.GetNeighbors(300));
        }
    }
}

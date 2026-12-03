using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.World.Quests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Quests
{
    /// <summary>
    /// Étape D1b-90 : un objectif dont la carte n'est pas dans le monde (étape 2249, PNJ 2895 en
    /// 153093380, carte que le client figé ne place pas) ne demande plus d'être sur cette carte.
    /// Aucune carte n'est devinée : le PNJ se parle là où il est posé.
    /// </summary>
    public class CarteAbsenteObjectifTests
    {
        private const long AncienneSalle = 153093380;
        private const long SalleDesMetiers = 241440769;

        private static bool Vaut(long carte, long ici, Func<long, bool> monde)
            => Astresang.Server.Managers.Quests.CarteDeLObjectifVaut(carte, ici, monde);

        [Fact]
        public void Une_carte_du_monde_reste_exigee_une_carte_absente_ne_contraint_plus()
        {
            Func<long, bool> monde = c => c != AncienneSalle;

            Assert.True(Vaut(0, SalleDesMetiers, monde));                  // pas de carte : partout
            Assert.True(Vaut(SalleDesMetiers, SalleDesMetiers, monde));    // la bonne carte
            Assert.False(Vaut(SalleDesMetiers, 154010371, monde));         // une carte du monde, ailleurs : non
            Assert.True(Vaut(AncienneSalle, SalleDesMetiers, monde));      // carte absente du monde : plus de contrainte
        }

        [Fact]
        public void Monde_non_charge_la_carte_est_exigee_comme_avant()
        {
            Assert.False(Vaut(AncienneSalle, SalleDesMetiers, _ => true));
        }

        [Fact]
        public void Etape_2249_les_objectifs_du_pnj_2895_visent_une_carte_absente_et_le_pnj_est_en_salle_des_metiers()
        {
            if (!File.Exists(Paths.QuestsJson) || !File.Exists(Paths.WorldDb)) return;

            var monde = new HashSet<long>();
            using (var cx = new SqliteConnection($"Data Source={Paths.WorldDb};Mode=ReadOnly"))
            {
                cx.Open();
                using var q = cx.CreateCommand();
                q.CommandText = "SELECT MapId FROM MapPositions;";
                using var r = q.ExecuteReader();
                while (r.Read()) monde.Add(r.GetInt64(0));
            }
            if (monde.Count == 0) return;

            var book = new QuestCatalogue();
            var etape = book.Step(2249)!;
            var duPnj = etape.Objectives.Where(o => o.NpcId == 2895).ToList();
            Assert.Equal(new[] { 9656, 10015 }, duPnj.Select(o => o.Id).OrderBy(i => i).ToArray());
            Assert.All(duPnj, o => Assert.Equal(AncienneSalle, o.MapId));
            Assert.DoesNotContain(AncienneSalle, monde);
            Assert.Contains(SalleDesMetiers, monde);

            // La preuve de la carte où il est : la quête 1630 le fait donneur en salle des métiers.
            Assert.Contains(book.Of(1630)!.Givers, g => g.NpcId == 2895 && g.MapId == SalleDesMetiers);

            // Avant D1b-90, parler à 2895 en salle des métiers ne fermait jamais 9656 ni 10015.
            Assert.All(duPnj, o => Assert.True(Vaut(o.MapId, SalleDesMetiers, monde.Contains)));
        }
    }
}

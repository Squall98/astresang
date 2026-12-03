using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Étape D1b-96, deux défauts trouvés par la recette D1b-28 :
    /// 1) les monstres arrivés par une vague partaient avec leur numéro comme aspect ; le client le lit
    ///    comme des os (« bone_8046 introuvable », Breuil du Vénérable, vague 2) ;
    /// 2) chez Chadalid, « Solo » n'était jamais imposé : la salle du boss était cherchée sur la carte
    ///    tactique du combat, pas sur la carte de rôle.
    /// </summary>
    [Collection("Défis")]
    public sealed class AspectEtSalleDuBossTests
    {
        private const int VeillardDuBreuil = 8046;   // le monstre de la vague 2 du Breuil (aspect à variantes)
        private const int Chadalid = 4051;
        private const long SalleDeChadalid = 152834048;
        private const long CarteTactiqueDeChadalid = 152834052;   // celle du combat de la recette
        private const int Solo = 1921;

        // ─── 1. L'aspect des monstres qui arrivent en cours de combat ─────────────────

        [Theory]
        [InlineData("{9351$1;0;0;WE=228|WE=252},{9370$2;0;0;WE=229|WE=254},{9369$3;0;0;WE=230|WE=255},{9351$4;0;0;}", 9351)]
        [InlineData("{9481|||120$1;0;0;},{9480|||120$2;0;0;WE=229|WE=254}", 9481)]
        [InlineData("{4907|||130}", 4907)]
        [InlineData("{8152}", 8152)]
        [InlineData("", 1)]
        [InlineData(null, 1)]
        [InlineData("{}", 1)]
        public void Les_os_se_lisent_comme_sur_la_carte(string? aspect, int os)
        {
            Assert.Equal(os, FightHandler.HuesoDelAspecto(aspect));
        }

        [Fact]
        public void Le_monstre_de_la_vague_2_du_Breuil_arrive_avec_ses_os_et_non_son_numero()
        {
            MobSpawnManager.EnsureMonsterData();
            var groupe = MobSpawnManager.ComposeOffMap(new[] { (VeillardDuBreuil, 1) })!;
            var monstre = FightHandler.BuildMonsterFighter(groupe.Members[0], -1, 300);

            Assert.Equal(9351, monstre.LookBoneId);
            Assert.Equal(9351, FightHandler.AspectoDeLlegada(monstre));
            Assert.NotEqual(VeillardDuBreuil, FightHandler.AspectoDeLlegada(monstre));
        }

        [Fact]
        public void Tous_les_monstres_des_vagues_arrivent_avec_les_os_de_leur_aspect()
        {
            MobSpawnManager.EnsureMonsterData();
            string dossier = System.IO.Path.Combine(Depot(), "datos", "meca-donjon");
            var monstres = Vagues.Charger(dossier).Values.Distinct()
                .SelectMany(d => d.Liste.SelectMany(v => v.Pool.Concat(v.Base).Concat(v.Plus))
                                       .Concat(d.Allies.Select(a => a.Monstre)))
                .Distinct().ToList();
            Assert.Contains(VeillardDuBreuil, monstres);

            var faux = new List<string>();
            foreach (int id in monstres)
            {
                var groupe = MobSpawnManager.ComposeOffMap(new[] { (id, 1) });
                if (groupe == null || groupe.Members.Count == 0) continue;
                var membre = groupe.Members[0];
                if (string.IsNullOrEmpty(membre.Monster?.Look)) continue;
                var monstre = FightHandler.BuildMonsterFighter(membre, -1, 300);
                int attendu = FightHandler.HuesoDelAspecto(membre.Monster.Look);
                if (attendu <= 1 || FightHandler.AspectoDeLlegada(monstre) != attendu)
                    faux.Add($"{id} : {membre.Monster.Look} -> {FightHandler.AspectoDeLlegada(monstre)}");
            }
            Assert.True(faux.Count == 0, string.Join("\n", faux));
        }

        // ─── 2. Les défis imposés dans la salle du boss ───────────────────────────────

        [Fact]
        public void La_salle_du_boss_est_celle_de_la_carte_de_role_et_non_la_carte_tactique()
        {
            if (!DungeonManager.IsLoaded) DungeonManager.Initialize();
            Assert.True(DungeonHandler.IsBossRoom(SalleDeChadalid));
            Assert.False(DungeonHandler.IsBossRoom(CarteTactiqueDeChadalid));

            // Comme au lancement : la carte de rôle, et l'arène tactique à part.
            var fight = new FightInstance(1, SalleDeChadalid, CarteTactiqueDeChadalid);
            Assert.Equal(CarteTactiqueDeChadalid, fight.MapId);
            // La session est passée sur la carte tactique : c'est elle qu'on lisait avant.
            Assert.True(ChallengeHandler.EnLaSalaDelJefe(fight, CarteTactiqueDeChadalid));

            var ailleurs = new FightInstance(2, 1) { RoleplayMapId = 152829952 };   // 1re salle de la crypte
            Assert.False(ChallengeHandler.EnLaSalaDelJefe(ailleurs, CarteTactiqueDeChadalid));

            // Sans carte de rôle connue, celle de la session.
            Assert.True(ChallengeHandler.EnLaSalaDelJefe(new FightInstance(3, 1) { RoleplayMapId = 0 }, SalleDeChadalid));
        }

        [Fact]
        public void Seul_dans_la_salle_de_Chadalid_Solo_est_impose()
        {
            if (!DungeonManager.IsLoaded) DungeonManager.Initialize();
            Challenges.Initialize();
            var fight = new FightInstance(1, 1) { RoleplayMapId = SalleDeChadalid };
            fight.AddPlayer(new Fighter { Id = 10, TeamId = 0, CellId = 300, MaxHP = 100, CurrentHP = 100 });
            fight.AddOpponent(new Fighter { Id = -1, TeamId = 1, CellId = 200, MaxHP = 100, CurrentHP = 100,
                                            IsMonster = true, MonsterId = Chadalid });

            Assert.True(ChallengeHandler.EnLaSalaDelJefe(fight, CarteTactiqueDeChadalid));
            Assert.Contains(ChallengeHandler.LosQueSeImponen(fight, _ => new HashSet<int>()), r => r.Id == Solo);
        }

        private static string Depot()
        {
            string? d = System.AppContext.BaseDirectory;
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d, "Astresang.sln")))
                d = System.IO.Path.GetDirectoryName(d);
            return d ?? throw new System.InvalidOperationException("Astresang.sln introuvable");
        }
    }
}

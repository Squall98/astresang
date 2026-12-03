using System;
using System.Collections.Generic;
using System.IO;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.World
{
    /// <summary>
    /// Les clefs et la défaite à plusieurs (étape D1b-08, cahier 6.4, S4.10, S4.13, MA.16, MA.17) :
    /// la porte qui fait venir le groupe, chacun sa salle atteinte, un tirage de clef par joueur.
    /// </summary>
    public class ClefsEnGroupeTests : IDisposable
    {
        private readonly string _fichier = Path.Combine(Path.GetTempPath(), $"groupe-{Guid.NewGuid():N}.db");
        private string Base => $"Data Source={_fichier};Pooling=False";

        public void Dispose()
        {
            try { File.Delete(_fichier); } catch (IOException) { }
        }

        private static readonly DateTime Maintenant = new(2026, 11, 8, 6, 0, 0);
        private static readonly TimeSpan Cinq = TimeSpan.FromMinutes(5);
        private const long Entree = 120063489;

        private static DungeonHandler.Membre Libre(long id, long carte = 1, int niveau = 50, DateTime? appel = null)
            => new(id, true, true, carte, false, niveau, appel);

        private static DungeonManager.Dungeon Donjon()
        {
            var d = new DungeonManager.Dungeon { Id = 1, EntranceMapId = Entree };
            d.Rooms.AddRange(new long[] { 101, 102, 103, 104, 105 });
            return d;
        }

        // ── Faire venir le groupe ────────────────────────────────────────────────

        [Fact]
        public void Les_membres_libres_sont_appeles_et_pas_celui_qui_parle()
        {
            var qui = DungeonHandler.QuiAppeler(1, Entree, new[] { Libre(1), Libre(2), Libre(3) }, 0, Maintenant, Cinq);
            Assert.Equal(new long[] { 2, 3 }, qui);
        }

        [Fact]
        public void Un_membre_en_combat_deconnecte_ou_hors_jeu_ne_vient_pas()
        {
            var membres = new[]
            {
                new DungeonHandler.Membre(2, true, true, 1, true, 50, null),   // en combat
                new DungeonHandler.Membre(3, false, false, 0, false, 0, null), // déconnecté
                new DungeonHandler.Membre(4, true, false, 1, false, 50, null), // choisit son personnage
                Libre(5),
            };
            Assert.Equal(new long[] { 5 }, DungeonHandler.QuiAppeler(1, Entree, membres, 0, Maintenant, Cinq));
        }

        [Fact]
        public void Celui_qui_est_deja_devant_la_porte_n_est_pas_appele()
            => Assert.Empty(DungeonHandler.QuiAppeler(1, Entree, new[] { Libre(2, Entree) }, 0, Maintenant, Cinq));

        [Fact]
        public void Le_niveau_du_donjon_compte_pour_chacun()
        {
            var qui = DungeonHandler.QuiAppeler(1, Entree, new[] { Libre(2, niveau: 19), Libre(3, niveau: 20) },
                                                20, Maintenant, Cinq);
            Assert.Equal(new long[] { 3 }, qui);
        }

        [Fact]
        public void Un_membre_appele_il_y_a_moins_de_5_minutes_attend()
        {
            var membres = new[]
            {
                Libre(2, appel: Maintenant.AddMinutes(-4)),
                Libre(3, appel: Maintenant.AddMinutes(-5)),
            };
            Assert.Equal(new long[] { 3 }, DungeonHandler.QuiAppeler(1, Entree, membres, 0, Maintenant, Cinq));
        }

        [Fact]
        public void Les_reglages_de_l_appel_existent_avec_leurs_valeurs_officielles()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null,
                                        Profil.Developpement);
            Assert.True(s.Booleen("donjon.appel_groupe"));
            Assert.Equal(5, s.Entier("donjon.appel_groupe_minutes"));
        }

        [Fact]
        public void Les_textes_disent_qui_appelle_et_combien_viennent()
        {
            Assert.Contains("Essai", DungeonHandler.ArriveeDuGroupe("Essai"));
            Assert.StartsWith("Personne", DungeonHandler.AppelFait(0));
            Assert.Equal("1 membre de ton groupe arrive devant l'entrée.", DungeonHandler.AppelFait(1));
            Assert.Equal("2 membres de ton groupe arrivent devant l'entrée.", DungeonHandler.AppelFait(2));
        }

        // ── La réplique du gardien ───────────────────────────────────────────────

        [Fact]
        public void Le_gardien_reconnait_la_replique_teletransportar()
        {
            // Mawy Ingals : 6615 trousseau, 2802 clef, 8870 reprise, 11162 groupe, 20907 « No. ».
            var replies = new long[] { 6615, 2802, 8870, 11162, 20907 };
            var texts = new long[] { 10, 20, 30, 40, 50 };
            var o = DungeonDoor.Pick(replies, texts, new HashSet<long> { 10 }, new HashSet<long> { 20 },
                                     new HashSet<long> { 30 }, null, null, new HashSet<long> { 40 });
            Assert.NotNull(o);
            Assert.Equal(11162, o!.Group);
            Assert.Equal(8870, o.Resume);
        }

        [Fact]
        public void Un_pnj_qui_n_a_que_la_replique_de_groupe_n_est_pas_un_gardien()
        {
            var o = DungeonDoor.Pick(new long[] { 11162 }, new long[] { 40 }, new HashSet<long>(), new HashSet<long>(),
                                     null, null, null, new HashSet<long> { 40 });
            Assert.Null(o);
        }

        // ── Défaite à plusieurs : chacun sa salle ────────────────────────────────

        [Fact]
        public void Apres_une_defaite_a_trois_chacun_reprend_a_sa_propre_salle()
        {
            var d = Donjon();
            // Trois joueurs, arrivés en salles différentes (l'un a rejoint plus tard).
            SalleAtteinte.Noter(Base, 11, d.Id, 104, Maintenant);
            SalleAtteinte.Noter(Base, 12, d.Id, 104, Maintenant);
            SalleAtteinte.Noter(Base, 13, d.Id, 102, Maintenant);

            // La défaite ne touche pas aux points : chacun le sien, sans nouvelle clef.
            Assert.Equal(104, SalleAtteinte.Lire(Base, 11, d, Maintenant.AddHours(2), 0));
            Assert.Equal(104, SalleAtteinte.Lire(Base, 12, d, Maintenant.AddHours(2), 0));
            Assert.Equal(102, SalleAtteinte.Lire(Base, 13, d, Maintenant.AddHours(2), 0));
        }

        [Fact]
        public void Le_boss_mort_efface_le_point_de_chaque_gagnant_et_seulement_le_sien()
        {
            var d = Donjon();
            SalleAtteinte.Noter(Base, 11, d.Id, 105, Maintenant);
            SalleAtteinte.Noter(Base, 12, d.Id, 105, Maintenant);
            SalleAtteinte.Noter(Base, 13, d.Id, 103, Maintenant); // pas dans ce combat

            SalleAtteinte.Effacer(Base, 11, d.Id);
            SalleAtteinte.Effacer(Base, 12, d.Id);

            Assert.Equal(0, SalleAtteinte.Lire(Base, 11, d, Maintenant, 0));
            Assert.Equal(0, SalleAtteinte.Lire(Base, 12, d, Maintenant, 0));
            Assert.Equal(103, SalleAtteinte.Lire(Base, 13, d, Maintenant, 0));
        }

        [Fact]
        public void Un_groupe_qui_change_ne_change_pas_les_points()
        {
            // Le joueur 13 quitte le groupe et en rejoint un autre : son point reste le sien.
            var d = Donjon();
            SalleAtteinte.Noter(Base, 13, d.Id, 103, Maintenant);
            SalleAtteinte.Noter(Base, 21, d.Id, 101, Maintenant);
            Assert.Equal(103, SalleAtteinte.Lire(Base, 13, d, Maintenant, 0));
            Assert.Equal(101, SalleAtteinte.Lire(Base, 21, d, Maintenant, 0));
        }

        [Fact]
        public void La_garde_reglable_vaut_pour_chacun()
        {
            var d = Donjon();
            SalleAtteinte.Noter(Base, 11, d.Id, 103, Maintenant);
            SalleAtteinte.Noter(Base, 12, d.Id, 103, Maintenant.AddMinutes(30));
            // Garde d'une heure (la règle de secours de MA.16) : 1 h 10 après, seul le second garde sa salle.
            Assert.Equal(0, SalleAtteinte.Lire(Base, 11, d, Maintenant.AddMinutes(70), 1));
            Assert.Equal(103, SalleAtteinte.Lire(Base, 12, d, Maintenant.AddMinutes(70), 1));
        }

        // ── Les clefs sur les monstres : un tirage par joueur (MA.17) ────────────

        [Fact]
        public void A_trois_chaque_joueur_a_la_meme_chance_qu_en_solo()
        {
            // Le tirage se fait une fois pour chaque joueur du combat (FightRewards), avec la même
            // formule : à 3 contre 4 monstres, chacun a 4 %, comme seul contre 4.
            double seul = ClefsDesMonstres.Chance(4, 20, 5, 50);
            var tirages = new[] { 1.0, 3.99, 4.0 }; // trois joueurs, trois jets
            int clefs = 0;
            foreach (var t in tirages) if (ClefsDesMonstres.Tirer(new[] { 8143 }, seul, t, 0) != 0) clefs++;
            Assert.Equal(4.0, seul, 6);
            Assert.Equal(2, clefs);
        }
    }
}

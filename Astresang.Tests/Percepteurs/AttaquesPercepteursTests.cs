using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Ajouts.Horaires;
using Astresang.Server.Ajouts.Percepteurs;
using Astresang.Server.Handlers;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Percepteurs
{
    /// <summary>Étape D1b-19 : percepteurs, attaques et défense, et les horaires réutilisables.</summary>
    [Collection("Percepteurs")]
    public sealed class AttaquesPercepteursTests
    {
        private static readonly ReglesCombatPercepteur Officiel = new();

        /// <summary>Une heure française, rendue en UTC.</summary>
        private static DateTime Paris(int annee, int mois, int jour, int heure, int minute = 0)
            => TimeZoneInfo.ConvertTimeToUtc(new DateTime(annee, mois, jour, heure, minute, 0, DateTimeKind.Unspecified), Horaires.Paris);

        // 06/11/2026 est un vendredi.

        // ─── Les horaires ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void Toujours_est_toujours_ouvert()
        {
            Assert.True(Horaires.EstOuvert(PlanHoraire.Toujours, Paris(2026, 11, 6, 4)));
            Assert.Null(Horaires.Prochaine(PlanHoraire.Toujours, DateTime.UtcNow));
        }

        [Fact]
        public void Les_tranches_fixes_de_la_decision()
        {
            var erreurs = new List<string>();
            var tranches = Horaires.LireTranches("ven 18-22 ; sam 9-10, 14h-15h, 20:00-24", erreurs);
            Assert.Empty(erreurs);
            Assert.Equal(4, tranches.Count);
            var plan = new PlanHoraire { Mode = ModeHoraire.Fixe, Tranches = tranches };

            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 6, 18)));
            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 6, 21, 59)));
            Assert.False(Horaires.EstOuvert(plan, Paris(2026, 11, 6, 22)));
            Assert.False(Horaires.EstOuvert(plan, Paris(2026, 11, 7, 12)));
            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 7, 14, 30)));
            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 7, 23, 59)));
            Assert.False(Horaires.EstOuvert(plan, Paris(2026, 11, 8, 0, 1)));

            // Jeudi midi : la prochaine ouverture est vendredi 18 h.
            var prochaine = Horaires.Prochaine(plan, Paris(2026, 11, 5, 12));
            Assert.NotNull(prochaine);
            Assert.Equal(new DateTime(2026, 11, 6, 18, 0, 0), prochaine!.Debut);
            Assert.Contains("18 h", Horaires.Texte(prochaine, "fr"));
        }

        [Fact]
        public void Une_tranche_passe_minuit_et_les_jours_se_groupent()
        {
            var plan = new PlanHoraire { Mode = ModeHoraire.Fixe, Tranches = Horaires.LireTranches("tous 22-02") };
            Assert.Equal(7, plan.Tranches.Count);
            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 7, 1, 30)));
            Assert.False(Horaires.EstOuvert(plan, Paris(2026, 11, 7, 2, 30)));

            Assert.Equal(5, Horaires.LireTranches("lun-ven 18h30-22").Count);
            Assert.Equal(2, Horaires.LireTranches("sam-dim 10-12").Count);
            var erreurs = new List<string>();
            Assert.Empty(Horaires.LireTranches("blabla 18-22 ; ven 25-26", erreurs));
            Assert.Equal(2, erreurs.Count);
        }

        [Fact]
        public void Automatique_chaque_jour_a_l_heure_de_la_pose()
        {
            var plan = new PlanHoraire { Mode = ModeHoraire.Automatique, DureeMin = 120 };
            var pose = Paris(2026, 11, 1, 15, 30);
            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 6, 16), 1, pose));
            Assert.True(Horaires.EstOuvert(plan, Paris(2026, 11, 9, 17, 29), 1, pose));
            Assert.False(Horaires.EstOuvert(plan, Paris(2026, 11, 6, 17, 31), 1, pose));
            Assert.False(Horaires.EstOuvert(plan, Paris(2026, 11, 6, 15), 1, pose));
        }

        [Fact]
        public void Aleatoire_les_memes_tranches_toute_la_semaine()
        {
            var plan = new PlanHoraire { Mode = ModeHoraire.Aleatoire, NombreAleatoire = 5, DureeMin = 90, DeHeure = 12, AHeure = 23 };
            var lundi = Horaires.DeLaSemaine(plan, new DateTime(2026, 11, 2), 42);
            var dimanche = Horaires.DeLaSemaine(plan, new DateTime(2026, 11, 8), 42);
            Assert.Equal(5, lundi.Count);
            Assert.Equal(lundi, dimanche);
            foreach (var c in lundi)
            {
                Assert.Equal(TimeSpan.FromMinutes(90), c.Fin - c.Debut);
                Assert.True(c.Debut.Hour >= 12 && c.Fin <= c.Debut.Date.AddHours(23));
            }
            Assert.NotEqual(lundi, Horaires.DeLaSemaine(plan, new DateTime(2026, 11, 9), 42));   // une autre semaine
            Assert.NotEqual(lundi, Horaires.DeLaSemaine(plan, new DateTime(2026, 11, 2), 43));   // une autre chose

            var une = lundi[0];
            var utc = TimeZoneInfo.ConvertTimeToUtc(une.Debut.AddMinutes(10), Horaires.Paris);
            Assert.True(Horaires.EstOuvert(plan, utc, 42));
            Assert.Equal(une, Horaires.TrancheEnCours(plan, utc, 42));
        }

        [Fact]
        public void Les_modes_se_lisent_en_mots()
        {
            Assert.Equal(ModeHoraire.Fixe, Horaires.LireMode("fixe", ModeHoraire.Toujours));
            Assert.Equal(ModeHoraire.Aleatoire, Horaires.LireMode("aléatoire", ModeHoraire.Toujours));
            Assert.Equal(ModeHoraire.Automatique, Horaires.LireMode("auto", ModeHoraire.Toujours));
            Assert.Equal(ModeHoraire.Toujours, Horaires.LireMode("n'importe quoi", ModeHoraire.Toujours));
            var reglages = Horaires.Declarer("essai.horaires", "Essai", "on essaie", PlanHoraire.Toujours).ToList();
            Assert.Equal(6, reglages.Count);
        }

        // ─── Les règles d'une attaque ───────────────────────────────────────────────────────────

        private static DemandeAttaque Bonne() => new()
        {
            PercepteurSurLaCarte = true, GuildeAttaquant = 3, GuildePercepteur = 7, Niveau = 60,
        };

        [Theory]
        [InlineData(MotifRefusAttaque.PasDePercepteur)]
        [InlineData(MotifRefusAttaque.SaGuilde)]
        [InlineData(MotifRefusAttaque.NiveauTropBas)]
        [InlineData(MotifRefusAttaque.EnCombat)]
        [InlineData(MotifRefusAttaque.DejaAttaque)]
        [InlineData(MotifRefusAttaque.Protege)]
        [InlineData(MotifRefusAttaque.HorsHoraires)]
        public void Chaque_regle_d_attaque_refuse(MotifRefusAttaque attendu)
        {
            var d = attendu switch
            {
                MotifRefusAttaque.PasDePercepteur => Bonne() with { PercepteurSurLaCarte = false },
                MotifRefusAttaque.SaGuilde => Bonne() with { GuildeAttaquant = 7 },
                MotifRefusAttaque.NiveauTropBas => Bonne() with { Niveau = 49 },
                MotifRefusAttaque.EnCombat => Bonne() with { EnCombat = true },
                MotifRefusAttaque.DejaAttaque => Bonne() with { DejaAttaque = true },
                MotifRefusAttaque.Protege => Bonne() with { Protege = true },
                _ => Bonne() with { DansLesHoraires = false },
            };
            Assert.Equal(attendu, RegleAttaque.Verifier(d, Officiel));
            Assert.False(string.IsNullOrEmpty(RegleAttaque.Texte(attendu, "fr", Officiel, null)));
        }

        [Fact]
        public void Sans_guilde_on_attaque_et_le_reglage_coupe_tout()
        {
            Assert.Equal(MotifRefusAttaque.Aucun, RegleAttaque.Verifier(Bonne(), Officiel));
            Assert.Equal(MotifRefusAttaque.Aucun, RegleAttaque.Verifier(Bonne() with { GuildeAttaquant = 0 }, Officiel));
            Assert.Equal(MotifRefusAttaque.Inactif, RegleAttaque.Verifier(Bonne(), Officiel with { AttaquesActives = false }));
            Assert.Equal(MotifRefusAttaque.Aucun, RegleAttaque.Verifier(Bonne() with { Niveau = 10 }, Officiel with { NiveauMinAttaque = 1 }));
        }

        // ─── Le percepteur en combat ────────────────────────────────────────────────────────────

        [Fact]
        public void Le_percepteur_est_ramene_a_son_niveau()
        {
            var f = new Fighter { Level = 200, MaxHP = 3000, CurrentHP = 3000, MaxAP = 10, MaxMP = 7, Strength = 600, Agility = 600, Initiative = 2000 };
            f.Otras[27] = 64;
            AttaquesPercepteurs.Adapter(f, 40, Officiel);
            Assert.Equal(40, f.Level);
            Assert.Equal(2000, f.MaxHP);
            Assert.Equal(2000, f.CurrentHP);
            Assert.Equal(6, f.MaxAP);
            Assert.Equal(5, f.MaxMP);
            Assert.Equal(120, f.Strength);
            Assert.Equal(12, f.Otras[27]);
            Assert.Equal(0, f.XpReward);

            var fort = new Fighter { Strength = 600 };
            AttaquesPercepteurs.Adapter(fort, 200, Officiel with { PuissancePourcent = 200, VieParNiveau = 100 });
            Assert.Equal(40000, fort.MaxHP);
            Assert.Equal(1200, fort.Strength);
        }

        [Fact]
        public void Le_butin_se_partage_sans_rien_perdre()
        {
            var objets = new Dictionary<int, int> { [289] = 7, [400] = 1, [16511] = 30 };
            var parts = AttaquesPercepteurs.Partager(objets, 101, new long[] { 1, 2, 3 }, new Random(5));
            Assert.Equal(3, parts.Count);
            foreach (var kv in objets)
                Assert.Equal(kv.Value, parts.Values.Sum(p => p.Objets.TryGetValue(kv.Key, out int q) ? q : 0));
            Assert.Equal(101, parts.Values.Sum(p => p.Kamas));
            Assert.All(parts.Values, p => Assert.InRange(p.Kamas, 33, 35));
            Assert.Empty(AttaquesPercepteurs.Partager(objets, 10, Array.Empty<long>(), new Random(1)));
            var seul = AttaquesPercepteurs.Partager(objets, 10, new long[] { 9 }, new Random(1));
            Assert.Equal(objets, seul[9].Objets);
        }

        // ─── La fin d'un combat de percepteur, avec une vraie base ──────────────────────────────

        private static FightInstance Combat(long id, long[] attaquants, long[] defenseurs)
        {
            var f = new FightInstance(id, 1000) { Reglas = FightRules.Percepteur };
            f.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = AttaquesPercepteurs.MonstrePercepteur, MaxHP = 10, CurrentHP = 10 });
            foreach (long a in attaquants) f.AddPlayer(new Fighter { Id = a, MaxHP = 10, CurrentHP = 10 });
            foreach (long d in defenseurs) f.AddOpponent(new Fighter { Id = d, MaxHP = 10, CurrentHP = 10 });
            return f;
        }

        [Fact]
        public void Vaincu_il_disparait_et_ses_attaquants_se_partagent_tout_puis_defendu_il_reste()
        {
            string chemin = Path.Combine(Path.GetTempPath(), $"percepteurs-attaques-{Guid.NewGuid():N}.db");
            var avant = MagasinPercepteurs.Chaine;
            try
            {
                string chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
                MagasinPercepteurs.Chaine = () => chaine;
                MagasinPercepteurs.Oublier();
                AttaquesPercepteurs.Oublier();

                // Défendu : il reste, avec tout, et ses attaquants sont protégés contre lui.
                var p = MagasinPercepteurs.Poser(new Percepteur(0, 7, 1000, 450, 300, 1, 5, 6, 42, 123, 0, 0));
                MagasinPercepteurs.Ajouter(p.Id, new Dictionary<int, int> { [289] = 5, [400] = 2 }, 90, 0);
                var defaite = Combat(501, new long[] { 11, 12 }, new long[] { 21 });
                AttaquesPercepteurs.Inscrire(501, p.Id, new long[] { 11, 12 }, new long[] { 21 });
                Assert.True(AttaquesPercepteurs.EnAttaque(p.Id));
                Assert.Equal(AttaquesPercepteurs.EtatCombat, AttaquesPercepteurs.EtatDe(p.Id));
                AttaquesPercepteurs.SurFinDeCombat(defaite, azulGana: false);
                Assert.False(AttaquesPercepteurs.EnAttaque(p.Id));
                Assert.Equal(0, AttaquesPercepteurs.EtatDe(p.Id));
                Assert.NotNull(MagasinPercepteurs.ParId(p.Id));
                Assert.Equal(7, MagasinPercepteurs.Objets(p.Id).Values.Sum());
                Assert.True(AttaquesPercepteurs.Protege(11, p.Id, DateTime.UtcNow));
                Assert.True(AttaquesPercepteurs.Protege(12, p.Id, DateTime.UtcNow.AddMinutes(59)));
                Assert.False(AttaquesPercepteurs.Protege(12, p.Id, DateTime.UtcNow.AddMinutes(1), minutes: 0));   // réglage remis à 0 : plus protégé
                Assert.False(AttaquesPercepteurs.Protege(12, p.Id, DateTime.UtcNow.AddMinutes(61)));
                Assert.False(AttaquesPercepteurs.Protege(21, p.Id, DateTime.UtcNow));
                var rien = new Reparto(defaite, 11, false, 0, 0);
                AttaquesPercepteurs.SurPartage(rien);
                Assert.Empty(rien.Objetos);

                // Vaincu par d'autres : il disparaît, et chacun reçoit sa part par le partage du combat.
                var victoire = Combat(502, new long[] { 31, 32 }, new long[] { 21 });
                AttaquesPercepteurs.Inscrire(502, p.Id, new long[] { 31, 32 }, new long[] { 21 });
                AttaquesPercepteurs.SurFinDeCombat(victoire, azulGana: true);
                Assert.Null(MagasinPercepteurs.ParId(p.Id));
                var r31 = new Reparto(victoire, 31, true, 0, 0);
                var r32 = new Reparto(victoire, 32, true, 0, 0);
                var r21 = new Reparto(victoire, 21, false, 0, 0);
                AttaquesPercepteurs.SurPartage(r31);
                AttaquesPercepteurs.SurPartage(r32);
                AttaquesPercepteurs.SurPartage(r21);
                Assert.Equal(90, r31.Kamas + r32.Kamas);
                Assert.Equal(5, (r31.Objetos.GetValueOrDefault(289)) + (r32.Objetos.GetValueOrDefault(289)));
                Assert.Equal(2, (r31.Objetos.GetValueOrDefault(400)) + (r32.Objetos.GetValueOrDefault(400)));
                Assert.Empty(r21.Objetos);
                Assert.Equal(0, r21.Kamas);

                // Une seule fois : le partage d'un combat ne se reprend pas.
                var encore = new Reparto(victoire, 31, true, 0, 0);
                AttaquesPercepteurs.SurPartage(encore);
                Assert.Empty(encore.Objetos);
            }
            finally
            {
                AttaquesPercepteurs.Oublier();
                MagasinPercepteurs.Chaine = avant;
                MagasinPercepteurs.Oublier();
                SqliteConnection.ClearAllPools();
                try { File.Delete(chemin); } catch { }
            }
        }

        [Fact]
        public void L_acteur_dit_qu_il_est_attaque()
        {
            AttaquesPercepteurs.Oublier();
            try
            {
                var p = new Percepteur(77, 7, 1000, 450, 300, 3, 5, 6, 42, 123, 0, 0);
                AttaquesPercepteurs.Inscrire(503, 77, new long[] { 1 }, Array.Empty<long>());
                var acteur = Astresang.Server.Network.ProtoMessage.Parse(ProtocolePercepteurs.Acteur(p, null).Build());
                var info = Astresang.Server.Network.ProtoMessage.Parse(acteur.Fields.First(x => x.FieldNumber == 2).BytesValue);
                var genre = Astresang.Server.Network.ProtoMessage.Parse(info.Fields.First(x => x.FieldNumber == 1).BytesValue);
                var bloc = Astresang.Server.Network.ProtoMessage.Parse(genre.Fields.First(x => x.FieldNumber == 6).BytesValue);
                Assert.Equal(AttaquesPercepteurs.EtatCombat, bloc.Fields.First(x => x.FieldNumber == 2).VarIntValue);
            }
            finally { AttaquesPercepteurs.Oublier(); }
        }
    }
}

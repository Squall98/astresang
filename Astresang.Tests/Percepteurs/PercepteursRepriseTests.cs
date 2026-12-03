using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.Percepteurs;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Percepteurs
{
    /// <summary>
    /// Étape D1b-74 (reprise de D1b-18 et D1b-19) : pilote du percepteur, défense pendant le
    /// placement, protections gardées en base, niveau selon la guilde, textes sortis du code, XP du
    /// percepteur versée à la guilde.
    /// </summary>
    [Collection("Percepteurs")]
    public sealed class PercepteursRepriseTests
    {
        private static FightInstance Combat(long id, long[] attaquants, long[] defenseurs)
        {
            var f = new FightInstance(id, 1000) { Reglas = FightRules.Percepteur };
            f.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = AttaquesPercepteurs.MonstrePercepteur, MaxHP = 10, CurrentHP = 10 });
            foreach (long a in attaquants) f.AddPlayer(new Fighter { Id = a, MaxHP = 10, CurrentHP = 10 });
            foreach (long d in defenseurs) f.AddOpponent(new Fighter { Id = d, MaxHP = 10, CurrentHP = 10 });
            return f;
        }

        // ─── Le pilote ──────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_premier_defenseur_jouable_pilote_sinon_l_ordinateur()
        {
            Assert.Equal(21, AttaquesPercepteurs.ChoisirPilote(new long[] { 21, 22 }, _ => true));
            // Le premier est mort ou parti : le suivant prend la main.
            Assert.Equal(22, AttaquesPercepteurs.ChoisirPilote(new long[] { 21, 22 }, x => x != 21));
            // Personne : 0, l'IA joue le percepteur.
            Assert.Equal(0, AttaquesPercepteurs.ChoisirPilote(new long[] { 21, 22 }, _ => false));
            Assert.Equal(0, AttaquesPercepteurs.ChoisirPilote(Array.Empty<long>(), _ => true));
        }

        [Fact]
        public void Seul_le_percepteur_d_un_combat_de_percepteur_a_un_pilote()
        {
            AttaquesPercepteurs.Oublier();
            try
            {
                var combat = Combat(601, new long[] { 11 }, new long[] { 21 });
                var percepteur = combat.Rojo[0];
                // Pas inscrit comme combat de percepteur : personne.
                Assert.Equal(0, AttaquesPercepteurs.PiloteDe(combat, percepteur));
                AttaquesPercepteurs.Inscrire(601, 77, new long[] { 11 }, new long[] { 21 });
                // Un autre monstre, un joueur, une invocation : jamais.
                Assert.Equal(0, AttaquesPercepteurs.PiloteDe(combat, new Fighter { Id = -5, IsMonster = true, MonsterId = 31 }));
                Assert.Equal(0, AttaquesPercepteurs.PiloteDe(combat, combat.Azul[0]));
                Assert.Equal(0, AttaquesPercepteurs.PiloteDe(combat, new Fighter { Id = -6, IsMonster = true, MonsterId = AttaquesPercepteurs.MonstrePercepteur, Invocador = -1 }));
                // Le défenseur 21 n'est pas connecté (aucune session dans le test) : l'IA garde la main.
                Assert.Equal(0, AttaquesPercepteurs.PiloteDe(combat, percepteur));
            }
            finally { AttaquesPercepteurs.Oublier(); }
        }

        [Fact]
        public void Le_pilote_peut_jouer_le_monstre_et_personne_d_autre()
        {
            var avant = FightHandler.PiloteDeMonstre;
            try
            {
                var combat = Combat(602, new long[] { 11 }, new long[] { 21 });
                var percepteur = combat.Rojo[0];
                FightHandler.PiloteDeMonstre = (f, m) => f.FightId == 602 && m.Id == percepteur.Id ? 21 : 0;
                Assert.True(FightHandler.EsPilotePar(combat, percepteur, 21));
                Assert.False(FightHandler.EsPilotePar(combat, percepteur, 11));
                Assert.False(FightHandler.EsPilotePar(combat, percepteur, 0));
                // Un joueur ne se pilote pas par là (il se joue lui-même).
                Assert.False(FightHandler.EsPilotePar(combat, combat.Azul[0], 21));
                // Une accroche qui plante ne donne la main à personne.
                FightHandler.PiloteDeMonstre = (_, _) => throw new InvalidOperationException();
                Assert.False(FightHandler.EsPilotePar(combat, percepteur, 21));
            }
            finally { FightHandler.PiloteDeMonstre = avant; }
        }

        [Fact]
        public void Le_pilote_recoit_les_sorts_du_percepteur_a_leur_grade()
        {
            var m = new Fighter { Id = -1, IsMonster = true, MonsterId = AttaquesPercepteurs.MonstrePercepteur };
            m.SpellIds.AddRange(new[] { 25224, 25225, 25224 });
            m.SpellGrades[25224] = 3;
            var sorts = FightHandler.SortsDuPilote(m);
            Assert.Equal(new[] { (25224, 3), (25225, 1) }, sorts.ToArray());
        }

        // ─── La défense pendant le placement ────────────────────────────────────────────────────

        [Fact]
        public void Un_defenseur_qui_arrive_en_placement_prend_une_case_rouge_libre()
        {
            var combat = new FightInstance(603, 1000) { Reglas = FightRules.Percepteur };
            combat.RedPlacementCells.AddRange(new[] { 100, 101, 102 });
            combat.BluePlacementCells.AddRange(new[] { 200, 201 });
            combat.AddMonster(new Fighter { Id = -1, IsMonster = true, MonsterId = AttaquesPercepteurs.MonstrePercepteur });
            var premier = new Fighter { Id = 21 };
            combat.AddOpponent(premier);
            Assert.Equal(101, premier.CellId);
            // Le premier défenseur se replace sur la 102 : la case « du compte » du suivant (102) est prise.
            premier.CellId = 102;
            var second = new Fighter { Id = 22 };
            FightHandler.PonerEnSuCampo(combat, second, azul: false);
            Assert.Equal(1, second.TeamId);
            Assert.Contains(second, combat.Rojo);
            Assert.Equal(101, second.CellId);
            Assert.Equal(3, combat.Rojo.Select(f => f.CellId).Distinct().Count());
        }

        [Fact]
        public void Les_refus_de_defense()
        {
            AttaquesPercepteurs.Oublier();
            try
            {
                AttaquesPercepteurs.Inscrire(604, 78, new long[] { 11 }, new long[] { 21 });
                var a = AttaquesPercepteurs.AttaqueDe(78)!;
                Assert.Equal(MotifDefense.DejaDefenseur, AttaquesPercepteurs.VerifierDefense(a, 21, 4));
                Assert.Equal(MotifDefense.Attaquant, AttaquesPercepteurs.VerifierDefense(a, 11, 4));
                Assert.Equal(MotifDefense.Complete, AttaquesPercepteurs.VerifierDefense(a, 22, 1));
                Assert.Equal(MotifDefense.Aucun, AttaquesPercepteurs.VerifierDefense(a, 22, 4));
                Assert.Contains("complète", AttaquesPercepteurs.TexteDefense(MotifDefense.Complete, "fr"));
                Assert.Contains("full", AttaquesPercepteurs.TexteDefense(MotifDefense.Complete, "en"));
            }
            finally { AttaquesPercepteurs.Oublier(); }
        }

        // ─── Le niveau du percepteur ────────────────────────────────────────────────────────────

        [Fact]
        public void Le_niveau_vient_de_la_zone_de_la_guilde_ou_du_plus_haut()
        {
            Assert.Equal(40, AttaquesPercepteurs.Niveau("zone", 40, 120, 10));
            Assert.Equal(120, AttaquesPercepteurs.Niveau("guilde", 40, 120, 10));
            Assert.Equal(120, AttaquesPercepteurs.Niveau("plus_haut", 40, 120, 10));
            Assert.Equal(60, AttaquesPercepteurs.Niveau(" Plus_Haut ", 60, 3, 10));
            // Une guilde niveau 1 : jamais sous le minimum ; un mot inconnu : la zone ; jamais plus de 200.
            Assert.Equal(10, AttaquesPercepteurs.Niveau("guilde", 40, 1, 10));
            Assert.Equal(40, AttaquesPercepteurs.Niveau("n'importe", 40, 120, 10));
            Assert.Equal(40, AttaquesPercepteurs.Niveau(null, 40, 120, 10));
            Assert.Equal(200, AttaquesPercepteurs.Niveau("guilde", 40, 250, 10));
            // Départ : zone, et le premier défenseur pilote.
            Assert.Equal("zone", new ReglesCombatPercepteur().NiveauSource);
            Assert.True(new ReglesCombatPercepteur().Pilote);
        }

        [Fact]
        public void Les_nouveaux_reglages_sont_dans_le_panel()
        {
            var cles = new ReglagesPercepteurs().Declarer().Select(r => r.Cle).ToList();
            Assert.Contains(ReglagesPercepteurs.Pilote, cles);
            Assert.Contains(ReglagesPercepteurs.NiveauSource, cles);
            Assert.Equal(cles.Count, cles.Distinct().Count());
        }

        // ─── Les protections survivent au redémarrage ───────────────────────────────────────────

        [Fact]
        public void Une_defaite_reste_protegee_apres_un_redemarrage()
        {
            string chemin = Path.Combine(Path.GetTempPath(), $"percepteurs-protections-{Guid.NewGuid():N}.db");
            var avant = MagasinPercepteurs.Chaine;
            try
            {
                string chaine = new SqliteConnectionStringBuilder { DataSource = chemin, Pooling = false }.ToString();
                MagasinPercepteurs.Chaine = () => chaine;
                MagasinPercepteurs.Oublier();
                AttaquesPercepteurs.Oublier();

                var maintenant = DateTime.UtcNow;
                AttaquesPercepteurs.Proteger(11, 5, maintenant.AddMinutes(-10));
                MagasinPercepteurs.NoterProtection(12, 5, maintenant.AddDays(-3));   // très vieille : oubliée

                // « Redémarrage » : la mémoire est vidée, la base reste.
                AttaquesPercepteurs.Oublier();
                MagasinPercepteurs.Oublier();
                Assert.True(AttaquesPercepteurs.Protege(11, 5, maintenant, 60));
                Assert.False(AttaquesPercepteurs.Protege(11, 5, maintenant.AddMinutes(51), 60));
                Assert.False(AttaquesPercepteurs.Protege(11, 6, maintenant, 60));
                Assert.False(AttaquesPercepteurs.Protege(12, 5, maintenant, 24 * 60 * 7));
                // La vieille ligne est sortie de la table à la relecture.
                Assert.DoesNotContain(MagasinPercepteurs.Protections(DateTime.MinValue), x => x.Perso == 12);
                Assert.Contains(MagasinPercepteurs.Protections(DateTime.MinValue), x => x.Perso == 11 && x.Percepteur == 5);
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

        // ─── Les textes sortis du code ──────────────────────────────────────────────────────────

        [Fact]
        public void Chaque_phrase_des_percepteurs_est_dans_son_fichier_en_trois_langues()
        {
            string chemin = Path.Combine(Racine(), "datos", TextesPercepteurs.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            foreach (var langue in new[] { "fr", "es", "en" })
            {
                var phrases = doc.RootElement.GetProperty(langue);
                foreach (var cle in TextesPercepteurs.Cles)
                    Assert.False(string.IsNullOrWhiteSpace(phrases.GetProperty(cle).GetString()), $"{langue} {cle}");
            }
        }

        [Fact]
        public void Les_refus_d_attaque_se_lisent_dans_le_fichier_avec_leurs_valeurs()
        {
            var r = new ReglesCombatPercepteur();
            Assert.Equal("Il faut être niveau 50 pour attaquer un percepteur.", RegleAttaque.Texte(MotifRefusAttaque.NiveauTropBas, "fr", r, null));
            Assert.Contains("level 50", RegleAttaque.Texte(MotifRefusAttaque.NiveauTropBas, "en", r, null));
            Assert.Contains("60 min", RegleAttaque.Texte(MotifRefusAttaque.Protege, "es", r, null));
            Assert.Equal("", RegleAttaque.Texte(MotifRefusAttaque.Aucun, "fr", r, null));
            Assert.Contains("45 s", AttaquesPercepteurs.TexteAlerte("fr", "Incarnam", 45));
            Assert.Contains("Incarnam", AttaquesPercepteurs.TexteFin("en", true, "Incarnam"));
            Assert.Equal("Attaque lancée.", AttaquesPercepteurs.TexteAttaque("fr", 0));
            // Une langue inconnue prend le français.
            Assert.Equal(TextesPercepteurs.Get("fr", "annulee"), TextesPercepteurs.Get("de", "annulee"));
        }

        [Fact]
        public void Un_fichier_de_textes_change_change_la_phrase()
        {
            string chemin = Path.Combine(Path.GetTempPath(), $"textes-percepteurs-{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(chemin, "{\"fr\": {\"annulee\": \"Attaque stoppée.\"}}");
                TextesPercepteurs.CheminForce = chemin;
                Assert.Equal("Attaque stoppée.", TextesPercepteurs.Get("fr", "annulee"));
                Assert.Equal("Attaque stoppée.", TextesPercepteurs.Get("en", "annulee"));   // langue absente : le français du fichier
                Assert.Contains("own guild", TextesPercepteurs.Get("en", "refus_sa_guilde"));  // clé absente : repli du code
            }
            finally
            {
                TextesPercepteurs.CheminForce = null;
                try { File.Delete(chemin); } catch { }
            }
        }

        internal static string Racine()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "datos"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("datos");
        }
    }

    /// <summary>D1b-74 : l'XP gardée par le percepteur va à sa guilde quand on le récolte.</summary>
    [Collection("guild raids")]
    public sealed class XpPercepteurGuildeTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "xp-percepteur-" + Guid.NewGuid().ToString("N"));

        public XpPercepteurGuildeTests()
        {
            Directory.CreateDirectory(_dossier);
            GuildStore.ConnectionStringOverride = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
        }

        public void Dispose()
        {
            GuildStore.ConnectionStringOverride = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        [Fact]
        public void L_xp_du_percepteur_va_a_sa_guilde_a_la_recolte()
        {
            var guilde = GuildStore.Create(301, "Les Percepteurs", 1, 1, 0, 0);
            var p = new Percepteur(9, guilde.Id, 1000, 450, 300, 1, 5, 6, 301, 123, 0, 5_000);
            Assert.Equal(5_000, ServicePercepteurs.VerserXpALaGuilde(p, 301));
            Assert.Equal(5_000, GuildStore.GuildOf(301)!.Experience);
            // Sans XP (Altérya : 0 %), rien ne bouge ; une guilde disparue ne fait pas planter.
            Assert.Equal(0, ServicePercepteurs.VerserXpALaGuilde(p with { Xp = 0 }, 301));
            Assert.Equal(0, ServicePercepteurs.VerserXpALaGuilde(p with { Guilde = 999_999 }, 301));
            Assert.Equal(5_000, GuildStore.GuildOf(301)!.Experience);
        }
    }
}

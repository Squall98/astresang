using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    /// <summary>
    /// Le journal branché sur le bus du combat : un combat joué à la main (les mêmes appels que le
    /// moteur) doit se relire en entier, et les commandes du staff s'en servir.
    /// </summary>
    /// <remarks>
    /// Le journal est statique : toutes ses pruebas vivent dans une même collection, que xUnit ne fait
    /// jamais tourner en parallèle avec elle-même. Les combats des autres pruebas qui passent
    /// pendant ce temps s'écrivent aussi dans la base temporaire : on ne lit que les nôtres, par
    /// leur numéro.
    /// </remarks>
    [Collection("JournalCombats")]
    public class JournalCombatsTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "journal-combats-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinCombats _magasin;

        public JournalCombatsTests()
        {
            _magasin = new MagasinCombats(Path.Combine(_dossier, "combats.db"), Path.Combine(_dossier, "archives"));
            JournalCombats.Brancher(_magasin, new EcrivainCombats(direct: true));
        }

        public void Dispose()
        {
            JournalCombats.Debrancher();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch { }
        }

        private static Fighter Joueur(long id, int casilla) => new Fighter
        {
            Id = id, Name = "Essai" + id, Level = 50, CellId = casilla,
            MaxHP = 500, CurrentHP = 500, MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3,
            SpellIds = { 161 }, SpellGrades = { [161] = 3 },
        };

        private static Fighter Bouftou(long id, int casilla) => new Fighter
        {
            Id = id, Name = "Bouftou", IsMonster = true, MonsterId = 101, GradeIndex = 2, Level = 6, CellId = casilla,
            MaxHP = 40, CurrentHP = 40, MaxAP = 5, CurrentAP = 5, MaxMP = 3, CurrentMP = 3,
        };

        private static JsonElement Donnees(Evenement e) => JsonDocument.Parse(e.Donnees).RootElement;

        [Fact]
        public void Un_sort_de_comportement_et_un_piege_ont_leur_propre_ligne()
        {
            var fight = new FightInstance(990150, 1, 1);
            var joueur = Joueur(4243, 300);
            var bouftou = Bouftou(-1, 330);
            fight.AddPlayer(joueur);
            fight.AddMonster(bouftou);

            FightEvents.AvisarEmpieza(fight);
            long n = JournalCombats.NumeroDe(fight);
            FightEvents.AvisarLanzaConducta(fight, bouftou, new Lanzamiento(2000, 2, 330, -1, false, 0, "conduite"));
            FightEvents.AvisarLanzaGlifo(fight, joueur, new Lanzamiento(161, 3, 330, -1, false, 0, "piege"));
            FightEvents.AvisarAcaba(fight, true);

            var j = _magasin.Journal(n);
            Assert.Contains(j, e => e.Genre == "conduite" && e.Qui == -1);
            Assert.Contains(j, e => e.Genre == "piege" && e.Qui == 4243);
            // Pas un « sort » : le banc de rejeu ne doit pas les relancer, le moteur le fait seul.
            Assert.DoesNotContain(j, e => e.Genre == "sort");
        }

        [Fact]
        public void Un_combat_solo_se_relit_coup_par_coup()
        {
            var fight = new FightInstance(990101, 1, 1);
            var joueur = Joueur(4242, 300);
            var bouftou = Bouftou(-1, 330);
            fight.AddPlayer(joueur);
            fight.AddMonster(bouftou);
            joueur.CellId = 300;
            bouftou.CellId = 330;

            FightEvents.AvisarEmpieza(fight);
            long n = JournalCombats.NumeroDe(fight);
            Assert.True(n > 0);
            Assert.Equal(n, JournalCombats.CombatEnCoursDe(4242));

            // Tour du joueur : il marche de 300 à 302 (2 PM), puis lance son sort sur le bouftou.
            FightEvents.AvisarEmpiezaTurno(fight, joueur);
            joueur.CurrentMP -= 2;
            joueur.MoverA(302);
            FightEvents.AvisarCamina(fight, joueur, new[] { 300, 301, 302 });
            joueur.CurrentAP -= 4;
            FightEvents.AvisarLanza(fight, joueur, new Lanzamiento(161, 3, 330, -1, true, 4));
            bouftou.TakeDamage(25);                      // l'effet du sort
            bouftou.CellId = 331;                        // et une poussée
            FightEvents.AvisarAcabaTurno(fight, joueur);

            // Tour du bouftou : il frappe, et le joueur perd 12 PV.
            FightEvents.AvisarEmpiezaTurno(fight, bouftou);
            bouftou.CurrentAP -= 3;
            FightEvents.AvisarLanzaMonstruo(fight, bouftou, new Lanzamiento(2000, 2, 302, 4242, false, 3));
            joueur.TakeDamage(12);
            FightEvents.AvisarAcabaTurno(fight, bouftou);

            // Le joueur l'achève.
            FightEvents.AvisarEmpiezaTurno(fight, joueur);
            FightEvents.AvisarLanza(fight, joueur, new Lanzamiento(161, 3, 331, -1, false, 4));
            bouftou.TakeDamage(100);
            FightEvents.AvisarAcaba(fight, true);
            FightEvents.Repartir(fight, 4242, true, 130, 40);

            var r = _magasin.Lire(n)!;
            Assert.Equal("monstres", r.Genre);
            Assert.False(r.APlusieurs);
            Assert.Equal("bleu", r.Gagnant);
            Assert.NotNull(r.Fin);
            Assert.Equal("4242", r.Personnages);
            Assert.Equal(0, JournalCombats.CombatEnCoursDe(4242));

            var combattants = _magasin.Combattants(n);
            Assert.Equal(300, combattants.Single(c => c.Id == 4242).CaseDepart);
            Assert.Equal(330, combattants.Single(c => c.Id == -1).CaseDepart);
            Assert.Equal(101, combattants.Single(c => c.Id == -1).MonstreId);
            Assert.Contains("\"sorts\":[[161,3]]", combattants.Single(c => c.Id == 4242).Fiche);

            var j = _magasin.Journal(n);
            Assert.Equal(new[]
            {
                "debut", "tour", "deplacement", "sort", "effets", "fin_tour", "tour", "sort", "effets", "fin_tour",
                "tour", "sort", "effets", "fin", "gains",
            }, j.Select(e => e.Genre));
            Assert.Equal(Enumerable.Range(0, j.Count), j.Select(e => e.N));

            var marche = Donnees(j[2]);
            Assert.Equal(new[] { 300, 301, 302 }, marche.GetProperty("chemin").EnumerateArray().Select(x => x.GetInt32()));
            Assert.Equal(new[] { 3, 1 }, marche.GetProperty("pm").EnumerateArray().Select(x => x.GetInt32()));

            var sort = Donnees(j[3]);
            Assert.Equal(161, sort.GetProperty("sort").GetInt32());
            Assert.Equal(330, sort.GetProperty("case").GetInt32());
            Assert.Equal(-1, sort.GetProperty("cible").GetInt64());
            Assert.True(sort.GetProperty("critique").GetBoolean());
            Assert.Equal(new[] { 6, 2 }, sort.GetProperty("pa").EnumerateArray().Select(x => x.GetInt32()));

            // Ce que le sort a fait : le bouftou, 40 → 15 PV, poussé de 330 à 331. Le joueur n'y est
            // pas : ce qu'il a payé est dans la ligne du sort.
            var effets = Donnees(j[4]).EnumerateArray().ToList();
            Assert.Single(effets);
            Assert.Equal(-1, effets[0].GetProperty("id").GetInt64());
            Assert.Equal(new[] { 40, 15 }, effets[0].GetProperty("pv").EnumerateArray().Select(x => x.GetInt32()));
            Assert.Equal(new[] { 330, 331 }, effets[0].GetProperty("case").EnumerateArray().Select(x => x.GetInt32()));
            Assert.Equal(4242, j[4].Qui);

            var riposte = Donnees(j[8]).EnumerateArray().Single();
            Assert.Equal(4242, riposte.GetProperty("id").GetInt64());
            Assert.Equal(new[] { 500, 488 }, riposte.GetProperty("pv").EnumerateArray().Select(x => x.GetInt32()));
            Assert.Equal(-1, j[8].Qui);

            var mort = Donnees(j[12]).EnumerateArray().Single();
            Assert.True(mort.GetProperty("mort").GetBoolean());

            var gains = Donnees(j[14]);
            Assert.Equal(130, gains.GetProperty("xp").GetInt64());
            Assert.Equal(40, gains.GetProperty("kamas").GetInt64());
        }

        [Fact]
        public void Un_defi_est_un_combat_a_plusieurs()
        {
            var fight = new FightInstance(990102, 1, 1) { Reglas = FightRules.Desafio };
            fight.AddPlayer(Joueur(5001, 200));
            fight.AddOpponent(Joueur(5002, 250));

            FightEvents.AvisarEmpieza(fight);
            FightEvents.AvisarAcaba(fight, false);

            var r = _magasin.Lire(JournalCombats.NumeroDe(fight))!;
            Assert.Equal("defi", r.Genre);
            Assert.True(r.APlusieurs);
            Assert.Equal("rouge", r.Gagnant);
            Assert.Equal("5001 5002", r.Personnages);
        }

        [Fact]
        public void Une_invocation_arrive_avec_sa_fiche()
        {
            var fight = new FightInstance(990103, 1, 1);
            var joueur = Joueur(6001, 100);
            fight.AddPlayer(joueur);
            fight.AddMonster(Bouftou(-1, 150));
            FightEvents.AvisarEmpieza(fight);

            FightEvents.AvisarEmpiezaTurno(fight, joueur);
            FightEvents.AvisarLanza(fight, joueur, new Lanzamiento(2, 1, 101, 0, false, 2));
            var bouftou = Bouftou(-2, 101);
            bouftou.Invocador = joueur.Id;
            fight.Invocar(bouftou, joueur);
            FightEvents.AvisarAcabaTurno(fight, joueur);

            long n = JournalCombats.NumeroDe(fight);
            var j = _magasin.Journal(n);
            var arrivee = j.Single(e => e.Genre == "arrivee");
            Assert.Equal(-2, arrivee.Qui);
            Assert.Equal(6001, Donnees(arrivee).GetProperty("invocateur").GetInt64());
            Assert.Equal(3, _magasin.Combattants(n).Count);
            Assert.Equal(0, _magasin.Combattants(n).Single(c => c.Id == -2).Personnage);
        }

        [Fact]
        public void Garder_sans_numero_vise_le_combat_en_cours()
        {
            var fight = new FightInstance(990104, 1, 1);
            fight.AddPlayer(Joueur(7001, 100));
            fight.AddMonster(Bouftou(-1, 150));
            FightEvents.AvisarEmpieza(fight);
            long n = JournalCombats.NumeroDe(fight);

            var lignes = CommandesCombats.Garder("monstre qui joue mal", 7001, "MJ (compte 1)", _magasin,
                                                 JournalCombats.CombatEnCoursDe);
            Assert.Contains($"n°{n} gardé", lignes.Single());
            var r = _magasin.Lire(n)!;
            Assert.True(r.Garde);
            Assert.Equal("monstre qui joue mal", r.GardeMotif);
            Assert.Equal("MJ (compte 1)", r.GardePar);

            FightEvents.AvisarAcaba(fight, true);

            // Après le combat : son dernier combat.
            Assert.Contains("déjà gardé", CommandesCombats.Garder("", 7001, "MJ", _magasin, JournalCombats.CombatEnCoursDe).Single());
            Assert.Contains("garde retirée", CommandesCombats.Garder($"retirer {n}", 7001, "MJ", _magasin, JournalCombats.CombatEnCoursDe).Single());
            Assert.Contains("gardé sans limite", CommandesCombats.Garder($"{n} bug", 7001, "MJ", _magasin, JournalCombats.CombatEnCoursDe).Single());
            Assert.Contains("introuvable", CommandesCombats.Garder("999999", 7001, "MJ", _magasin, JournalCombats.CombatEnCoursDe).Single());
            Assert.Contains("Aucun combat", CommandesCombats.Garder("", 123456, "MJ", _magasin, JournalCombats.CombatEnCoursDe).Single());

            var resume = CommandesCombats.Combats(n.ToString(), 7001, _magasin);
            Assert.StartsWith($"n°{n} ·", resume[0]);
            Assert.Contains("gardé", resume[0]);
            Assert.Contains(CommandesCombats.Combats("moi", 7001, _magasin), l => l.StartsWith($"n°{n} ·"));
            Assert.StartsWith("Purge :", CommandesCombats.Combats("purge", 7001, _magasin).Single());
        }

        [Fact]
        public void Les_roles_des_commandes()
        {
            Assert.True(CommandesCombats.Connait(".garder"));
            Assert.True(CommandesCombats.Connait(".COMBATS"));
            Assert.False(CommandesCombats.Connait(".kamas"));
            Assert.Equal("combats.observer", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".garder", "purge"));
            Assert.Equal("combats.observer", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".combats", "12"));
            Assert.Equal("serveur.regler", Astresang.Server.Admin.Droits.RegistreCommandes.Droit(".combats", "purge"));
        }
    }
}

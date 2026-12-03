using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Astresang.Server.Handlers;
using Astresang.Server.Journaux.Combats;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Journaux.Combats
{
    /// <summary>
    /// Les classes qui branchent le journal des combats (<see cref="JournalCombats"/>, statique) et font
    /// jouer de vrais combats au banc : seules, après les collections parallèles.
    /// </summary>
    /// <remarks>
    /// Étape D1b-270t. Le balayage d'un monstre lit les cartes de <c>MapManager</c> (l'arène, ses cases,
    /// la ligne de vue), un état statique que d'autres classes reconstruisent en parallèle :
    /// <c>MapManager.Initialize()</c> vide tout, recharge les cases de combat puis, bien après, les
    /// fiches de carte. Entre les deux, l'arène retombe sur la carte 143138823 avec ses propres cases :
    /// le monstre 31 n'y frappe plus au premier tour, le banc le classe « ne-frappe-jamais » et rejoue
    /// les essais « loin » et « contact », d'où quatre niveaux relevés au lieu de deux dans les suites
    /// complètes (D1b-283, D1b-295), jamais en isolé. Une classe ne peut être que dans une collection,
    /// et celle-ci doit déjà garder le journal pour elle : elle ne tourne donc avec personne.
    /// </remarks>
    [CollectionDefinition("JournalCombats", DisableParallelization = true)]
    public sealed class CollectionJournalCombats { }

    /// <summary>
    /// Ce qui rend un combat rejouable (étape D1a-16) : le dé par combat, la photo, les gestes notés,
    /// la comparaison. Le rejeu complet, moteur et monstres compris, se contrôle avec les vraies
    /// données par <c>Astresang Rejeu.exe --autotest</c> et <c>--autotest-boss</c>.
    /// </summary>
    [Collection("JournalCombats")]
    public class BancRejeuTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "banc-rejeu-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinCombats _magasin;

        public BancRejeuTests()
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
            Id = id, Name = "Essai" + id, Level = 50, CellId = casilla, Initiative = 100,
            MaxHP = 500, CurrentHP = 500, MaxAP = 6, CurrentAP = 6, MaxMP = 3, CurrentMP = 3,
            SpellIds = { 161 }, SpellGrades = { [161] = 3 },
        };

        private static Fighter Bouftou(long id, int casilla) => new Fighter
        {
            Id = id, Name = "Bouftou", IsMonster = true, MonsterId = 101, GradeIndex = 2, Level = 6, CellId = casilla,
            MaxHP = 40, CurrentHP = 40, MaxAP = 5, CurrentAP = 5, MaxMP = 3, CurrentMP = 3,
        };

        [Theory]
        [InlineData(0, 16)]
        [InlineData(4, 20)]
        public async Task Le_balayage_utilise_le_grade_demande_dans_les_deux_combats(int grade, int niveau)
        {
            const int monstre = 31;
            MobSpawnManager.EnsureMonsterData();
            var niveauxAuDepart = new List<int>();
            void Relever(FightInstance combat)
            {
                var cible = combat.Rojo.FirstOrDefault(f => f.MonsterId == monstre);
                if (cible != null && combat.Azul.Any(f => f.Id == combat.FightId * 10 + 1))
                    niveauxAuDepart.Add(cible.Level);
            }
            FightEvents.Empieza += Relever;
            try
            {
                var resultat = await BancRejeu.BalayerUnMonstreAsync(
                    new CasDeMonstre { Id = "grade", Monstre = monstre, Grade = grade },
                    new ReglagesBalayage { RondesIa = 1 });
                Assert.Equal(new[] { niveau, niveau }, niveauxAuDepart);
                Assert.NotEmpty(resultat.Fin);
            }
            finally { FightEvents.Empieza -= Relever; }
        }

        // ─── Le dé ──────────────────────────────────────────────────────────────

        [Fact]
        public void La_meme_graine_donne_la_meme_serie()
        {
            var a = new DadoDeCombate(1234);
            var b = new DadoDeCombate(1234);
            var c = new DadoDeCombate(1235);

            var deA = Enumerable.Range(0, 50).Select(_ => a.Entre(0, 1000)).ToList();
            var deB = Enumerable.Range(0, 50).Select(_ => b.Entre(0, 1000)).ToList();
            var deC = Enumerable.Range(0, 50).Select(_ => c.Entre(0, 1000)).ToList();

            Assert.Equal(1234, a.Semilla);
            Assert.Equal(deA, deB);
            Assert.NotEqual(deA, deC);
            Assert.Equal(a.Siguiente(), b.Siguiente());
        }

        /// <summary>
        /// La série de .NET, écrite ici en dur : si elle changeait un jour, plus aucun combat noté ne
        /// se rejouerait. Autant le savoir par ce test que par un écart inexplicable.
        /// </summary>
        [Fact]
        public void La_serie_d_une_graine_ne_change_pas_avec_dotnet()
        {
            var d = new DadoDeCombate(42);
            Assert.Equal(new[] { 66, 14, 12, 52, 16 }, Enumerable.Range(0, 5).Select(_ => d.Entre(0, 100)));
        }

        [Fact]
        public void Chaque_combat_a_son_de()
        {
            var uno = new FightInstance(1, 1, 1);
            var otro = new FightInstance(2, 1, 1);
            Assert.NotSame(uno.Dado, otro.Dado);
        }

        [Fact]
        public void Le_de_d_un_combat_est_celui_de_sa_session()
        {
            var combat = new FightInstance(990201, 1, 1);
            combat.AddPlayer(Joueur(8201, 300));
            FightHandler.RejeuInstaller(combat);
            try
            {
                var sesion = GameSession.SinSocket();
                sesion.State.CharacterId = 8201;
                using (SessionContext.Push(sesion))
                {
                    Assert.Same(combat.Dado, FightHandler.ElDado());
                }
                Assert.Same(DadoDeCombate.Suelto, FightHandler.ElDado());
            }
            finally
            {
                FightHandler.RejeuRetirer(combat);
            }
        }

        // ─── La photo ───────────────────────────────────────────────────────────

        private static FightInstance CombatChargé()
        {
            var combat = new FightInstance(990202, 111, 222) { Reglas = FightRules.Desafio, ChallengeFocus = 5 };
            var a = Joueur(8301, 300);
            var b = Joueur(8302, 330);
            combat.AddPlayer(a);
            combat.AddOpponent(b);

            a.Otras[75] = 10;
            a.Recarga[161] = 2;
            a.LanzadosPorObjetivo[(161, 8302)] = 1;
            a.Escudar(50, 4);
            a.Erosionar(100, 10);
            a.TakeDamage(30);
            a.MoverA(301);
            a.Conducta = (77, 3);
            a.HechizosDeInvocado = new[] { (5, 2) };
            a.Buffs.PonerActitud(900, 3);
            a.Buffs.PonerEstado(56);
            a.Buffs.Enganchar(161, 3, 7, lanzador: 8302, puestoEnRonda: 1, critico: true);
            a.Buffs.ArmarFilas(162, 2, -1, 8302, 1, new[] { 11, 12 });
            a.SpellDamageBuffs[161] = (4, 9);

            combat.CastsThisTurn[(8301, 161)] = 2;
            combat.Telefrags[8301] = 8302;
            combat.RecuentosCumplidos.Add((8301, "EC"));
            combat.ChallengesFixed.Add((3, 40, 15));
            combat.StatisticsOf(8301).TurnsPlayed = 4;
            combat.Muertos.Add(b);
            combat.SiguienteEmbrujo();
            combat.SiguienteAccion();
            combat.StartFight();
            return combat;
        }

        [Fact]
        public void La_photo_remet_tout_y_compris_le_prive()
        {
            var combat = CombatChargé();
            string avant = PhotoCombat.Prendre(combat).ToJsonString();

            var remis = PhotoCombat.Remettre(JsonNode.Parse(avant)!.AsObject());

            // Rien de perdu : la photo du combat remis est la même, au caractère près.
            Assert.Equal(avant, PhotoCombat.Prendre(remis).ToJsonString());

            var a = remis.Buscar(8301)!;
            Assert.Equal(FightStates(combat), FightStates(remis));
            Assert.Same(FightRules.Desafio, remis.Reglas);
            Assert.Equal(111, remis.RoleplayMapId);
            Assert.Equal(222, remis.ArenaMapId);
            Assert.Equal(50, a.PuntosDeEscudo);
            Assert.Equal(10, a.VidaErosionada);
            Assert.Equal(300, a.CasillaAnterior);
            Assert.Equal((77, 3), a.Conducta);
            Assert.Equal(3, a.Buffs.GradoDeActitud(900));
            Assert.True(a.Buffs.TieneEstado(56));
            Assert.Equal(1, a.LanzadosPorObjetivo[(161, 8302)]);
            Assert.Equal((4, 9), a.SpellDamageBuffs[161]);
            Assert.Contains(a.Buffs.ActiveSpells, e => e.Filas != null && e.Filas.SetEquals(new[] { 11, 12 }));

            // Les mêmes personnes, pas des copies : le tour et les morts pointent sur les combattants.
            Assert.Same(remis.Buscar(8302), remis.Muertos.Single());
            Assert.All(remis.TurnOrder, f => Assert.Same(remis.Buscar(f.Id), f));
            Assert.Equal(2, remis.SiguienteEmbrujo());
            Assert.Equal(2, remis.SiguienteAccion());
        }

        private static string FightStates(FightInstance f) => $"{f.State} {f.RoundNumber} {f.CurrentTurnIndex} {f.CurrentFighter?.Id}";

        [Fact]
        public void La_photo_ne_prend_ni_le_de_ni_les_minuteurs()
        {
            var combat = CombatChargé();
            combat.TurnTimerCts = new System.Threading.CancellationTokenSource();
            string photo = PhotoCombat.Prendre(combat).ToJsonString();
            Assert.DoesNotContain("Dado", photo);
            Assert.DoesNotContain("TurnTimerCts", photo);
            Assert.DoesNotContain("StartedAt", photo);
            combat.CancelTurnTimer();
        }

        // ─── Ce que le journal note de plus ─────────────────────────────────────

        private static JsonElement Donnees(Evenement e) => JsonDocument.Parse(e.Donnees).RootElement;

        [Fact]
        public void Debut_porte_la_graine_et_la_photo()
        {
            var combat = new FightInstance(990203, 1, 1) { Dado = new DadoDeCombate(777) };
            combat.AddPlayer(Joueur(8401, 300));
            combat.AddMonster(Bouftou(-1, 330));
            FightEvents.AvisarEmpieza(combat);

            var debut = Donnees(_magasin.Journal(JournalCombats.NumeroDe(combat)).Single(e => e.Genre == "debut"));
            Assert.Equal(777, debut.GetProperty("graine").GetInt32());
            Assert.Equal(JsonValueKind.Null, debut.GetProperty("vagues").ValueKind);

            var remis = PhotoCombat.Remettre(JsonNode.Parse(debut.GetProperty("photo").GetRawText())!.AsObject());
            Assert.Equal(330, remis.Buscar(-1)!.CellId);
            Assert.True(remis.Buscar(-1)!.IsMonster);
        }

        [Fact]
        public void Annule_ferme_le_combat_sans_gagnant()
        {
            var combat = new FightInstance(990204, 1, 1);
            var joueur = Joueur(8501, 300);
            combat.AddPlayer(joueur);
            combat.AddMonster(Bouftou(-1, 330));
            FightEvents.AvisarEmpieza(combat);
            long n = JournalCombats.NumeroDe(combat);
            Assert.Equal(n, JournalCombats.CombatEnCoursDe(8501));

            FightEvents.AvisarAnula(combat);

            var r = _magasin.Lire(n)!;
            Assert.NotNull(r.Fin);
            Assert.Equal(JournalCombats.Annule, r.Gagnant);
            Assert.Equal(0, JournalCombats.CombatEnCoursDe(8501));
            Assert.Equal("annule", _magasin.Journal(n).Last().Genre);

            // Une seule fin : rien ne s'écrit plus après.
            int lignes = _magasin.Journal(n).Count;
            FightEvents.AvisarAnulaSinNadie(combat);
            FightEvents.AvisarAcaba(combat, true);
            Assert.Equal(lignes, _magasin.Journal(n).Count);
            Assert.Equal(JournalCombats.Annule, _magasin.Lire(n)!.Gagnant);
        }

        [Fact]
        public void Un_abandon_n_est_plus_ecrit_comme_une_mort()
        {
            var combat = new FightInstance(990205, 1, 1) { Reglas = FightRules.Desafio };
            var a = Joueur(8601, 300);
            var b = Joueur(8602, 330);
            combat.AddPlayer(a);
            combat.AddOpponent(b);
            FightEvents.AvisarEmpieza(combat);
            long n = JournalCombats.NumeroDe(combat);

            FightEvents.AvisarAbandona(combat, a);
            a.CurrentHP = 0;
            FightEvents.AvisarAcaba(combat, false);

            var j = _magasin.Journal(n);
            var abandon = j.Single(e => e.Genre == "abandon");
            Assert.Equal(8601, abandon.Qui);
            Assert.False(Donnees(abandon).GetProperty("dehors").GetBoolean());
            Assert.True(j.IndexOf(abandon) < j.FindIndex(e => e.Genre == "effets"));

            FightEvents.AvisarAbandonaDesdeFuera(combat, b);
            Assert.Equal(1, j.Count(e => e.Genre == "abandon"));
        }

        [Fact]
        public void Le_geste_gagner_du_staff_est_note()
        {
            var combat = new FightInstance(990206, 1, 1);
            combat.AddPlayer(Joueur(8701, 300));
            combat.AddMonster(Bouftou(-1, 330));
            FightEvents.AvisarEmpieza(combat);
            long n = JournalCombats.NumeroDe(combat);

            FightEvents.AvisarGanaElStaff(combat, FightInstance.Rojos);

            Assert.Equal("rouge", Donnees(_magasin.Journal(n).Single(e => e.Genre == "staff_gagne")).GetProperty("camp").GetString());
            Assert.Null(_magasin.Lire(n)!.Fin);
        }

        // ─── Ce que le banc envoie au moteur ────────────────────────────────────

        [Fact]
        public void Le_moteur_lit_les_gestes_du_banc()
        {
            var (carte, coins, _) = Astresang.Server.Network.FightProtocol.ReadMove(BancRejeu.TrameDeMarche(143138823, new[] { 300, 314, 328 }));
            Assert.Equal(143138823, carte);
            Assert.Equal(new[] { 300, 314, 328 }, coins);

            var (cell, sort) = Astresang.Server.Network.FightProtocol.ReadCast(BancRejeu.TrameDeSort(328, 161));
            Assert.Equal(328, cell);
            Assert.Equal(161, sort);
        }

        // ─── La comparaison ─────────────────────────────────────────────────────

        private static Evenement L(int n, string genre, string donnees = "{}", int ronde = 1, long qui = 1)
            => new Evenement(n, DateTime.UtcNow.AddSeconds(n), ronde, genre, qui, donnees);

        [Fact]
        public void La_comparaison_ne_regarde_pas_l_heure()
        {
            var r = new ResultatRejeu { Combat = 1 };
            BancRejeu.Comparer(new[] { L(0, "debut"), L(1, "fin") },
                               new[] { new Evenement(0, DateTime.UtcNow.AddHours(5), 1, "debut", 1, "{}"), L(1, "fin") }, r);
            Assert.True(r.Identique);
            Assert.Equal("", r.Ecart);
        }

        [Theory]
        [InlineData("effets", "{\"pv\":[10,5]}", 1, 1)]   // d'autres dégâts
        [InlineData("sort", "{}", 1, 1)]                   // autre chose
        [InlineData("effets", "{}", 2, 1)]                 // une autre ronde
        [InlineData("effets", "{}", 1, 2)]                 // quelqu'un d'autre
        public void La_comparaison_voit_le_moindre_ecart(string genre, string donnees, int ronde, long qui)
        {
            var r = new ResultatRejeu { Combat = 1 };
            BancRejeu.Comparer(new[] { L(0, "debut"), L(1, "effets") },
                               new[] { L(0, "debut"), L(1, genre, donnees, ronde, qui) }, r);
            Assert.False(r.Identique);
            Assert.Equal(1, r.LigneEcart);
            Assert.Contains("ligne 1", r.Ecart);
        }

        [Fact]
        public void Avec_une_autre_graine_seule_la_ligne_debut_ne_compte_pas()
        {
            var pareil = new ResultatRejeu { Combat = 1 };
            BancRejeu.Comparer(new[] { L(0, "debut", "{\"graine\":1}"), L(1, "fin") },
                               new[] { L(0, "debut", "{\"graine\":2}"), L(1, "fin") }, pareil, depuis: 1);
            Assert.True(pareil.Identique);

            var different = new ResultatRejeu { Combat = 1 };
            BancRejeu.Comparer(new[] { L(0, "debut", "{\"graine\":1}"), L(1, "effets", "{\"pv\":[10,5]}") },
                               new[] { L(0, "debut", "{\"graine\":2}"), L(1, "effets", "{\"pv\":[10,6]}") }, different, depuis: 1);
            Assert.False(different.Identique);
            Assert.Equal(1, different.LigneEcart);
        }

        [Fact]
        public void La_comparaison_voit_ce_qui_manque_et_ce_qui_est_en_trop()
        {
            var manque = new ResultatRejeu { Combat = 1 };
            BancRejeu.Comparer(new[] { L(0, "debut"), L(1, "fin") }, new[] { L(0, "debut") }, manque);
            Assert.False(manque.Identique);
            Assert.Equal("(rien)", manque.Obtenu);

            var trop = new ResultatRejeu { Combat = 1 };
            BancRejeu.Comparer(new[] { L(0, "debut") }, new[] { L(0, "debut"), L(1, "fin") }, trop);
            Assert.False(trop.Identique);
            Assert.Equal("(rien)", trop.Attendu);
        }

        [Fact]
        public void Un_ecart_deja_note_n_est_pas_efface_par_des_lignes_pareilles()
        {
            var r = new ResultatRejeu { Combat = 1, Ecart = "Le moteur a refusé un geste." };
            BancRejeu.Comparer(new[] { L(0, "debut") }, new[] { L(0, "debut") }, r);
            Assert.False(r.Identique);
            Assert.Equal("Le moteur a refusé un geste.", r.Ecart);
        }
    }

    /// <summary>
    /// Le banc ne prend jamais la racine du serveur pour la sienne (D1b-120, point 0.3 du tri des donjons) :
    /// sans cela, depuis une racine sans nom d'instance, il télécharge les listes d'IP comme le vrai serveur.
    /// Le vrai exécutable, dans une racine d'essai sans instancia.json, moteur jamais démarré.
    /// </summary>
    public class IsolementDuBancTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]     // --journaux lisait le serveur avant que la racine soit posée
        public async System.Threading.Tasks.Task Le_banc_prend_sa_copie_pour_racine_et_porte_un_nom(bool avecJournaux)
        {
            var sortie = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            var depot = sortie;
            while (depot != null && !Directory.Exists(Path.Combine(depot.FullName, "Astresang.Rejeu"))) depot = depot.Parent;
            Assert.NotNull(depot);
            string compile = Path.Combine(depot!.FullName, "Astresang.Rejeu", "bin", sortie.Parent!.Name, sortie.Name);
            Assert.True(File.Exists(Path.Combine(compile, "Astresang Rejeu.exe")), $"banc pas compilé : {compile}");

            string racine = Path.Combine(Path.GetTempPath(), "banc-isole-" + Guid.NewGuid().ToString("N"));
            try
            {
                string bin = Path.Combine(racine, "bin");
                foreach (string f in Directory.EnumerateFiles(compile, "*", SearchOption.AllDirectories))
                {
                    string vers = Path.Combine(bin, Path.GetRelativePath(compile, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(vers)!);
                    File.Copy(f, vers);
                }
                File.WriteAllText(Path.Combine(racine, ".astresang-root"), "");
                Directory.CreateDirectory(Path.Combine(racine, "bases"));
                Directory.CreateDirectory(Path.Combine(racine, "datos"));

                var depart = new System.Diagnostics.ProcessStartInfo(Path.Combine(bin, "Astresang Rejeu.exe"))
                {
                    WorkingDirectory = racine, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true,
                };
                depart.Environment.Remove("ASTRESANG_INSTANCIA");
                depart.ArgumentList.Add("--controle-racine");
                if (avecJournaux)
                {
                    depart.ArgumentList.Add("--journaux");
                    depart.ArgumentList.Add(racine);
                }
                using var banc = System.Diagnostics.Process.Start(depart)!;
                var lu = banc.StandardOutput.ReadToEndAsync();
                if (!banc.WaitForExit(120_000))
                {
                    banc.Kill(true);
                    Assert.Fail("le contrôle du banc ne finit pas");
                }
                var lignes = (await lu).Split('\n').Select(l => l.Trim()).ToList();

                Assert.Equal(0, banc.ExitCode);
                string attendu = Path.Combine(racine, "bases", "rejeu-" + banc.Id);
                Assert.Equal(attendu, lignes.Single(l => l.StartsWith("racine=")).Substring(7).TrimEnd(Path.DirectorySeparatorChar));
                Assert.Equal("instance=rejeu", lignes.Single(l => l.StartsWith("instance=")));
            }
            finally
            {
                try { Directory.Delete(racine, true); } catch { }
            }
        }
    }

    /// <summary>Le joueur et le verdict du banc des donjons (D1b-120, points 0.1, 0.2 et 0.4 du tri).</summary>
    public class VerdictDuBancTests
    {
        private static (FightInstance Combat, Fighter Joueur, Fighter Monstre) Combat()
        {
            var combat = new FightInstance(1, 1);
            var joueur = new Fighter { Id = 10, CellId = 300, MaxHP = 100, CurrentHP = 100 };
            var monstre = new Fighter { Id = -1, CellId = 330, IsMonster = true, MaxHP = 100, CurrentHP = 100 };
            combat.AddPlayer(joueur);
            combat.AddOpponent(monstre);
            combat.StartFight();
            return (combat, joueur, monstre);
        }

        [Theory]
        [InlineData(true, false, true)]
        [InlineData(false, false, false)]     // Solar : le joueur meurt avec le dernier monstre
        [InlineData(false, true, false)]
        [InlineData(true, true, false)]
        public void Gagne_veut_un_joueur_debout_et_plus_un_monstre(bool joueurDebout, bool monstreDebout, bool gagne)
        {
            var (combat, joueur, monstre) = Combat();
            if (!joueurDebout) joueur.CurrentHP = 0;
            if (!monstreDebout) monstre.CurrentHP = 0;

            Assert.Equal(gagne, BancRejeu.Gagne(combat));
            combat.CancelTurnTimer();
        }

        [Fact]
        public void Un_combat_fini_qui_attend_une_confirmation_fait_sortir_le_banc()
        {
            var (combat, _, monstre) = Combat();
            Assert.Null(BancRejeu.NAvancePlus(combat));
            monstre.CurrentHP = 0;
            combat.CheckFightEnd();      // fini pour les tours, sans écran de fin : le banc confirmait pour toujours

            Assert.Contains("Ended", BancRejeu.NAvancePlus(combat) ?? "");
            combat.CancelTurnTimer();
        }

        [Theory]
        [InlineData("JoueurDEssai")]
        [InlineData("JoueurSolide")]
        [InlineData("JoueurDeDonjon")]
        public void Le_joueur_du_banc_a_autant_de_Chance_que_d_Intelligence(string lequel)
        {
            var joueur = (Fighter)typeof(BancRejeu)
                .GetMethod(lequel, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, new object[] { 99L })!;

            Assert.Equal(joueur.Intelligence, joueur.Chance);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Admin.FichesPersonnages;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Ajouts.Ligues;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ligues
{
    [CollectionDefinition("Ligues", DisableParallelization = true)]
    public class CollectionLigues { }

    /// <summary>
    /// Étape D1b-279 : la fiche du jeu (lty), les compteurs du jour, les saisons et leurs récompenses,
    /// l'appariement par cote et les groupes dans la file du Kolizéum.
    /// </summary>
    [Collection("Ligues")]
    public class LiguesSaisonsTests
    {
        private static readonly DonneesLigues Data = DonneesLigues.Lire(Paths.Resolve(DonneesLigues.Fichier));
        private static readonly ParametresCote Elo = new(1000, 32, 0);
        private static readonly ParametresRecompense Fin = new(12736, 100, true, 90);
        private static readonly long Midi = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        private static SqliteConnection Base()
        {
            var c = new SqliteConnection("Data Source=:memory:");
            c.Open();
            return c;
        }

        private static ProtoField Champ(byte[] message, int numero)
            => ProtoMessage.Parse(message).Fields.Single(f => f.FieldNumber == numero);

        private static long Entier(byte[] message, int numero)
            => ProtoMessage.Parse(message).Fields.FirstOrDefault(f => f.FieldNumber == numero)?.VarIntValue ?? 0;

        // ─── La fiche du jeu (lty) ───────────────────────────────────────────────────────────

        [Fact]
        public void Le_lty_place_chaque_champ_lu_dans_le_client()
        {
            var cote = new CoteKolizeum(5, 2, 71, 1180, 17, 7, 3, 1250, Midi)
            { Jour = 20261130, VictoiresJour = 2, CombatsJour = 3 };
            var fin = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
            byte[] lty = MessageLigue.Construire(Data, fin, new[] { new MessageLigue.Ligne(cote, 4) }, 20261130);

            // f2 : la fin de saison, lue par le client avec DateTime.Parse(InvariantCulture, RoundtripKind).
            string date = System.Text.Encoding.UTF8.GetString(Champ(lty, 2).BytesValue);
            Assert.Equal(fin, DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

            var entrees = ProtoMessage.Parse(lty).Fields.Where(f => f.FieldNumber == 3).Select(f => f.BytesValue).ToList();
            Assert.Equal(4, entrees.Count);       // les quatre modes, comme l'officiel
            byte[] ltw = entrees[0];
            Assert.Equal(1, Entier(ltw, 1));      // mode 2 contre 2 = lsg 1
            Assert.Equal(1250, Entier(ltw, 2));   // meilleure cote (supposé)
            Assert.Equal(Data.LigueApres(null, 1250).Id, Entier(ltw, 3));   // meilleure ligue
            Assert.Equal(0, Entier(ltw, 4));      // plus de combats de placement
            Assert.Equal(7, Entier(ltw, 5));      // victoires de la saison
            Assert.Equal(10, Entier(ltw, 6));     // combats de la saison
            Assert.Equal(2, Entier(ltw, 7));      // victoires du jour
            Assert.Equal(3, Entier(ltw, 10));     // combats du jour
            byte[] ltu = Champ(ltw, 8).BytesValue;
            Assert.Equal(17, Entier(ltu, 1));     // ligue actuelle
            Assert.Equal(1180, Entier(ltu, 2));   // cote
            Assert.Equal(4, Entier(ltu, 4));      // rang (supposé)
            Assert.DoesNotContain(ProtoMessage.Parse(lty).Fields, f => f.FieldNumber == 1);

            // Un mode jamais joué : comme la capture de l'officiel (f3 = -1, f8 { f1 = -1 }), placement restant.
            byte[] vide = entrees.Single(e => Entier(e, 1) == 0);
            Assert.Equal(-1, Entier(vide, 3));
            Assert.Equal(MessageLigue.PlacementRestant, Entier(vide, 4));
            Assert.Equal(-1, Entier(Champ(vide, 8).BytesValue, 1));
        }

        [Fact]
        public void Le_lty_d_un_personnage_qui_n_a_jamais_joue_a_la_forme_de_la_capture()
        {
            // Capture de l'officiel (datos/world_etapa1_tras_elegir_personaje.bin) : la date ISO en f2, puis
            // pour chaque mode { f1 mode, f3 -1, f4 5, f8 { f1 -1 } } ; ici f4 vaut PlacementRestant.
            byte[] lty = MessageLigue.Construire(Data, new DateTime(2025, 3, 14, 20, 46, 31, DateTimeKind.Utc),
                Array.Empty<MessageLigue.Ligne>(), 20261130);
            string capture = "1218323032352d30332d31345432303a34363a33312e3539385a" +
                "1a1a18ffffffffffffffffff012005420b08ffffffffffffffffff01";
            string ici = Convert.ToHexString(lty).ToLowerInvariant();
            Assert.StartsWith("1214323032352d30332d31345432303a34363a33315a", ici);   // même champ, sans les millièmes
            Assert.Contains("1a1a18ffffffffffffffffff012001420b08ffffffffffffffffff01", ici);
            Assert.Contains("1a1c080318ffffffffffffffffff012001420b08ffffffffffffffffff01", ici);
            Assert.NotEmpty(capture);
        }

        [Fact]
        public void Le_mode_1_contre_1_ne_voyage_pas_et_les_compteurs_d_un_autre_jour_sont_a_zero()
        {
            var cote = new CoteKolizeum(5, 1, 71, 1016, 10, 1, 0, 1016, Midi) { Jour = 20261129, VictoiresJour = 4, CombatsJour = 4 };
            byte[] ltw = MessageLigue.Ltw(Data, new MessageLigue.Ligne(cote, 1), 20261130).Build();
            Assert.DoesNotContain(ProtoMessage.Parse(ltw).Fields, f => f.FieldNumber == 1 || f.FieldNumber == 7 || f.FieldNumber == 10);
            Assert.Equal(1, Entier(ltw, 5));
        }

        [Fact]
        public void Les_compteurs_du_jour_suivent_les_combats_et_repartent_le_lendemain()
        {
            using var c = Base();
            var a = new List<(long, string)> { (1, "A") };
            var b = new List<(long, string)> { (2, "B") };
            CalculLigues.Appliquer(c, Data, 71, a, b, true, Elo, Midi);
            CalculLigues.Appliquer(c, Data, 71, a, b, false, Elo, Midi + 60);
            var jour = MagasinLigues.Lire(c, 1, 1, 71)!;
            Assert.Equal((1, 2), jour.DuJour(20261130));
            CalculLigues.Appliquer(c, Data, 71, a, b, true, Elo, Midi + 86400);
            var lendemain = MagasinLigues.Lire(c, 1, 1, 71)!;
            Assert.Equal(20261201, lendemain.Jour);
            Assert.Equal((1, 1), lendemain.DuJour(20261201));
            Assert.Equal(2, lendemain.Victoires);
        }

        [Fact]
        public void Une_table_de_D1b_278_recoit_les_colonnes_du_jour()
        {
            using var c = Base();
            using (var sql = c.CreateCommand())
            {
                sql.CommandText = "CREATE TABLE ArenaRatings (CharacterId INTEGER NOT NULL, Mode INTEGER NOT NULL, Season INTEGER NOT NULL, " +
                                  "Rating INTEGER NOT NULL, League INTEGER NOT NULL, Wins INTEGER NOT NULL DEFAULT 0, Losses INTEGER NOT NULL DEFAULT 0, " +
                                  "Best INTEGER NOT NULL DEFAULT 0, UpdatedAt INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (CharacterId, Mode, Season));" +
                                  "INSERT INTO ArenaRatings VALUES (13825562, 1, 71, 1016, 10, 1, 0, 1016, 1);";
                sql.ExecuteNonQuery();
            }
            MagasinLigues.Initialiser(c);
            MagasinLigues.Initialiser(c);   // deux fois : rien ne casse
            var lu = MagasinLigues.Lire(c, 13825562, 1, 71)!;
            Assert.Equal(1016, lu.Cote);
            Assert.Equal(0, lu.Jour);
        }

        // ─── Saisons ─────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Une_saison_close_laisse_la_place_a_une_saison_du_serveur()
        {
            var maintenant = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(71, SaisonsLigues.Effective(Data, new Dictionary<int, long>(), maintenant, 90)!.Id);

            var closes = new Dictionary<int, long> { [71] = Midi };
            var s = SaisonsLigues.Effective(Data, closes, maintenant, 90)!;
            Assert.Equal(72, s.Id);
            Assert.Equal(maintenant, s.Debut);
            Assert.Equal(maintenant.AddDays(90), s.Fin);
            Assert.False(SaisonsLigues.DuClient(Data, 72));
            Assert.Equal(70, SaisonsLigues.Effective(Data, closes, maintenant, 90, imposee: 70)!.Id);
        }

        [Fact]
        public void Les_saisons_a_clore_d_elles_memes()
        {
            var maintenant = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
            var courante = SaisonsLigues.Effective(Data, new Dictionary<int, long>(), maintenant, 90);
            // La 70 jouée, laissée derrière par le calendrier : close. La 71 (dernière du client) continue.
            Assert.Equal(new[] { 70 }, SaisonsLigues.AClore(Data, new Dictionary<int, long>(), new[] { 70, 71 }, courante, maintenant));

            // Une saison du serveur se clôt à sa date de fin.
            var closes = new Dictionary<int, long> { [70] = Midi - 86400, [71] = Midi };
            var s72 = SaisonsLigues.Effective(Data, closes, maintenant, 90)!;
            Assert.Empty(SaisonsLigues.AClore(Data, closes, new[] { 72 }, s72, maintenant.AddDays(89)));
            Assert.Equal(new[] { 72 }, SaisonsLigues.AClore(Data, closes, new[] { 72 }, s72, maintenant.AddDays(90)));
        }

        [Fact]
        public void La_cloture_donne_selon_la_meilleure_ligue_et_jamais_deux_fois()
        {
            using var c = Base();
            MagasinLigues.Initialiser(c);
            MagasinLigues.Ecrire(c, new CoteKolizeum(1, 1, 71, 1016, 10, 1, 0, 1016, Midi));   // Bronze V
            MagasinLigues.Ecrire(c, new CoteKolizeum(1, 2, 71, 1100, 16, 3, 0, 1150, Midi));   // Argent I : sa meilleure
            MagasinLigues.Ecrire(c, new CoteKolizeum(2, 1, 71, 984, 10, 0, 1, 1000, Midi));    // Bronze V

            var r = SaisonsLigues.Clore(c, Data, 71, Fin, Midi, forcee: true);
            Assert.Equal(2, r.Count);
            var un = r.Single(x => x.Personnage == 1);
            Assert.Equal(Data.LigueApres(null, 1150).Id, un.Ligue);
            Assert.Equal(200, un.Quantite);                    // Argent = palier 2
            Assert.Equal(Data.ParId(un.Ligue)!.Ornement, un.Ornement);
            Assert.Equal(100, r.Single(x => x.Personnage == 2).Quantite);   // Bronze = palier 1
            Assert.Equal(12736, un.Objet);

            Assert.Empty(SaisonsLigues.Clore(c, Data, 71, Fin, Midi + 10, forcee: true));
            Assert.Equal(2, MagasinLigues.RecompensesEnAttente(c).Count);
            Assert.True(MagasinLigues.MarquerRemise(c, 1, 71, Midi));
            Assert.False(MagasinLigues.MarquerRemise(c, 1, 71, Midi));
            Assert.Single(MagasinLigues.RecompensesEnAttente(c));
        }

        [Fact]
        public void Les_paliers_suivent_les_ornements_du_client()
        {
            Assert.Equal(1, SaisonsLigues.Palier(Data, Data.Ligues[0]));
            Assert.Equal(1, SaisonsLigues.Palier(Data, Data.ParId(10)!));
            Assert.Equal(2, SaisonsLigues.Palier(Data, Data.ParId(16)!));
            Assert.True(SaisonsLigues.Palier(Data, Data.Ligues[^1]) > SaisonsLigues.Palier(Data, Data.ParId(16)!));
        }

        [Fact]
        public async Task Fin_de_saison_forcee_recompense_au_sac_et_nouvelle_saison()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"ligues-{Guid.NewGuid():N}.db");
            var chaine = ServiceLigues.Chaine;
            var heure = ServiceLigues.Maintenant;
            var horsJeu = ServiceLigues.DonnerHorsJeu;
            var ornement = ServiceLigues.DonnerOrnement;
            var faire = EnJeu.Faire;
            var sac = new List<(long, int, int)>();
            var ornements = new List<(long, int)>();
            try
            {
                ServiceLigues.Chaine = () => $"Data Source={fichier};Pooling=False";
                ServiceLigues.Maintenant = () => new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
                ServiceLigues.DonnerHorsJeu = (p, o, q) => sac.Add((p, o, q));
                ServiceLigues.DonnerOrnement = (p, o, _) => ornements.Add((p, o));
                // 21 est en jeu mais en combat : sa récompense attend ; 22 est hors jeu : elle va dans la base.
                bool enCombat = true;
                EnJeu.Faire = (p, o) => Task.FromResult<ResultatGeste?>(p == 21
                    ? (enCombat ? new ResultatGeste(false, "en-combat") : new ResultatGeste(true))
                    : null);

                ServiceLigues.Enregistrer(new() { (21L, "Gagnant") }, new() { (22L, "Perdant") }, true);
                Assert.Equal(2, ServiceLigues.CloreSaison(71, forcee: true));
                Assert.Equal(0, ServiceLigues.CloreSaison(71, forcee: true));

                Assert.Equal(1, await ServiceLigues.RemettreAsync());
                Assert.Equal(new[] { (22L, 12736, 100) }, sac);
                enCombat = false;
                Assert.Equal(1, await ServiceLigues.RemettreAsync());   // au tour suivant, en jeu
                Assert.Equal(0, await ServiceLigues.RemettreAsync());
                Assert.Equal(2, ornements.Count);

                // La saison suivante commence : les cotes repartent de la cote de départ.
                Assert.Equal(72, ServiceLigues.SaisonCourante(ServiceLigues.Donnees!)!.Id);
                var ch = ServiceLigues.Enregistrer(new() { (22L, "Perdant") }, new() { (21L, "Gagnant") }, true);
                Assert.All(ch, x => Assert.Equal(72, x.Saison));
                Assert.Equal(1016, ch.Single(x => x.Personnage == 22).Apres);

                byte[]? lty = ServiceLigues.FicheDuJeu(22);
                Assert.NotNull(lty);
                Assert.Equal(4, ProtoMessage.Parse(lty!).Fields.Count(f => f.FieldNumber == 3));
            }
            finally
            {
                ServiceLigues.Chaine = chaine;
                ServiceLigues.Maintenant = heure;
                ServiceLigues.DonnerHorsJeu = horsJeu;
                ServiceLigues.DonnerOrnement = ornement;
                EnJeu.Faire = faire;
                SqliteConnection.ClearAllPools();
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        // ─── Appariement par cote et groupes ─────────────────────────────────────────────────

        private static readonly DateTime T0 = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

        private static KoliseoQueue.Waiting W(long id, int cote, int ordre, int groupe = 0, int secondes = 0)
            => new() { CharacterId = id, Mode = 0, Rating = cote, Party = groupe, Order = ordre, Since = T0.AddSeconds(secondes) };

        [Fact]
        public void Deux_cotes_eloignees_ne_s_apparient_pas_d_abord()
        {
            var file = new List<KoliseoQueue.Waiting> { W(1, 1000, 1), W(2, 2000, 2) };
            var blocs = KoliseoQueue.Blocs(file, 1);
            Assert.Null(KoliseoQueue.Choisir(blocs, 1, T0));                  // 1 000 d'écart, 200 permis
            Assert.Null(KoliseoQueue.Choisir(blocs, 1, T0.AddMinutes(5)));    // 700 permis
            var apres = KoliseoQueue.Choisir(blocs, 1, T0.AddMinutes(8.5));   // 1 050 permis
            Assert.NotNull(apres);
            Assert.Equal(new long[] { 1 }, apres!.Value.Blue);
            Assert.Equal(new long[] { 2 }, apres.Value.Red);
            Assert.NotNull(KoliseoQueue.Choisir(blocs, 1, T0.AddSeconds(KoliseoQueue.AttenteMax)));
        }

        [Fact]
        public void Le_plus_ancien_prend_le_plus_proche_et_laisse_l_autre_attendre()
        {
            // 1 (1000) attend ; 2 (2000) arrive avant 3 (1100) : 1 joue contre 3.
            var file = new List<KoliseoQueue.Waiting> { W(1, 1000, 1), W(2, 2000, 2), W(3, 1100, 3) };
            var partie = KoliseoQueue.Choisir(KoliseoQueue.Blocs(file, 1), 1, T0);
            Assert.Equal(new long[] { 1 }, partie!.Value.Blue);
            Assert.Equal(new long[] { 3 }, partie.Value.Red);
        }

        [Fact]
        public void Les_camps_sont_equilibres_par_la_cote()
        {
            var file = new List<KoliseoQueue.Waiting> { W(1, 1150, 1), W(2, 1100, 2), W(3, 1000, 3), W(4, 950, 4) };
            var partie = KoliseoQueue.Choisir(KoliseoQueue.Blocs(file, 2), 2, T0);
            Assert.Equal(new long[] { 1, 4 }, partie!.Value.Blue);   // 1 050 de moyenne contre 1 050
            Assert.Equal(new long[] { 2, 3 }, partie.Value.Red);
        }

        [Fact]
        public void Un_groupe_invite_reste_dans_le_meme_camp()
        {
            // 1 et 3 sont groupés (groupe 77) ; 2 et 4 seuls. L'ordre d'arrivée les aurait séparés.
            var file = new List<KoliseoQueue.Waiting> { W(1, 1000, 1, 77), W(2, 1000, 2), W(3, 1000, 3, 77), W(4, 1000, 4) };
            var partie = KoliseoQueue.Choisir(KoliseoQueue.Blocs(file, 2), 2, T0);
            Assert.Equal(new long[] { 1, 3 }, partie!.Value.Blue);
            Assert.Equal(new long[] { 2, 4 }, partie.Value.Red);
        }

        [Fact]
        public void Un_groupe_trop_grand_pour_le_mode_part_en_solos_et_trois_groupes_de_deux_ne_font_pas_un_3_contre_3()
        {
            var trop = new List<KoliseoQueue.Waiting> { W(1, 1000, 1, 5), W(2, 1000, 2, 5) };
            Assert.Equal(2, KoliseoQueue.Blocs(trop, 1).Count);

            var paires = new List<KoliseoQueue.Waiting>
            {
                W(1, 1000, 1, 5), W(2, 1000, 2, 5), W(3, 1000, 3, 6), W(4, 1000, 4, 6), W(5, 1000, 5, 7), W(6, 1000, 6, 7),
            };
            Assert.Null(KoliseoQueue.Choisir(KoliseoQueue.Blocs(paires, 3), 3, T0));
            paires.Add(W(8, 1000, 8));
            paires.Add(W(9, 1000, 9));
            var partie = KoliseoQueue.Choisir(KoliseoQueue.Blocs(paires, 3), 3, T0);
            Assert.NotNull(partie);
            Assert.Equal(3, partie!.Value.Blue.Count);
            Assert.Equal(3, partie.Value.Red.Count);
            Assert.Contains(1, partie.Value.Blue);
            Assert.Contains(2, partie.Value.Blue);
        }

        [Fact]
        public void L_ecart_permis_grandit_avec_l_attente()
        {
            Assert.Equal(200, KoliseoQueue.EcartPermis(TimeSpan.Zero));
            Assert.Equal(700, KoliseoQueue.EcartPermis(TimeSpan.FromMinutes(5)));
            Assert.True(double.IsPositiveInfinity(KoliseoQueue.EcartPermis(TimeSpan.FromMinutes(10))));
        }
        // ─── D1b-279b : classement du jeu, lty du login ──────────────────────────────────────

        [Fact]
        public void Le_classement_sqlite_isole_chaque_mode_et_chaque_saison()
        {
            using var c = Base();
            MagasinLigues.Initialiser(c);
            var premier = new CoteKolizeum(2, 1, 71, 1200, 17, 6, 1, 1220, Midi);
            var second = new CoteKolizeum(1, 1, 71, 1100, 16, 4, 2, 1120, Midi);
            MagasinLigues.Ecrire(c, second);
            MagasinLigues.Ecrire(c, premier);
            MagasinLigues.Ecrire(c, premier with { Mode = 2, Cote = 1400 });
            MagasinLigues.Ecrire(c, premier with { Saison = 70, Cote = 1500 });

            Assert.Equal(new[] { premier, second }, MagasinLigues.Classement(c, 1, 71));
            Assert.Empty(MagasinLigues.Classement(c, 3, 71));
        }

        [Fact]
        public void Le_classement_range_par_cote_partage_les_egalites_et_filtre_le_nom()
        {
            var cotes = new[]
            {
                new CoteKolizeum(1, 1, 71, 1100, 16, 4, 1, 1100, 0),
                new CoteKolizeum(2, 1, 71, 1200, 17, 6, 0, 1200, 0),
                new CoteKolizeum(3, 1, 71, 1100, 16, 2, 2, 1150, 0),
                new CoteKolizeum(4, 1, 71, 900, 10, 0, 3, 1000, 0),
            };
            var noms = new Dictionary<long, string> { [1] = "Alpha", [2] = "Beta", [3] = "Gamma", [4] = "Delta" };
            Func<long, (string, int, int, int)?> perso = id => (noms[id], 8, 1, 200);
            var lignes = ClassementLigues.Classer(cotes, perso, null, 100);
            Assert.Equal(new long[] { 2, 1, 3, 4 }, lignes.Select(l => l.Cote.Personnage));
            Assert.Equal(new[] { 1, 2, 2, 4 }, lignes.Select(l => l.Rang));
            Assert.Equal(new long[] { 4 }, ClassementLigues.Classer(cotes, perso, "delt", 100).Select(l => l.Cote.Personnage));
            Assert.Equal(4, ClassementLigues.Classer(cotes, perso, "delt", 100).Single().Rang);
            Assert.Equal(2, ClassementLigues.Classer(cotes, perso, null, 2).Count);
            Assert.Equal(1, ClassementLigues.Mode(0));
            Assert.Equal(3, ClassementLigues.Mode(2));
        }

        [Fact]
        public void Une_ligne_du_classement_place_les_champs_lus_dans_le_client()
        {
            var l = new ClassementLigues.Ligne(3, new CoteKolizeum(13825562, 1, 71, 1030, 16, 5, 1, 1030, 0), "Essai", 8, 1, 200);
            byte[] iqx = ClassementLigues.Iqx(l).Build();
            Assert.Equal(3, Entier(iqx, 1));      // rang
            Assert.Equal(5, Entier(iqx, 2));      // victoires
            Assert.Equal(16, Entier(iqx, 4));     // ligue
            Assert.Equal(1030, Entier(iqx, 5));   // cote
            byte[] ipx = Champ(iqx, 3).BytesValue;
            Assert.Equal(290, Entier(ipx, 2));    // serveur
            Assert.Equal(8, Entier(ipx, 3));      // classe
            Assert.Equal("Essai", System.Text.Encoding.UTF8.GetString(Champ(ipx, 4).BytesValue));
            Assert.Equal(1, Entier(ipx, 5));      // sexe
            Assert.Equal(200, Entier(ipx, 6));    // niveau
            Assert.Equal(13825562, Entier(ipx, 7));
        }

        [Fact]
        public void Au_login_le_lty_de_la_capture_est_remplace_ou_retire()
        {
            var avant = Astresang.Server.Network.WorldEntry.FicheLigue;
            try
            {
                byte[] capture = ConnectionProtocol.Push("lty", Convert.FromHexString("1218323032352d30332d31345432303a34363a33312e3539385a"));
                var perso = new DatabaseManager.DbCharacter { Id = 77 };
                long vu = 0;
                Astresang.Server.Network.WorldEntry.FicheLigue = id => { vu = id; return new byte[] { 0x1a, 0x00 }; };
                byte[]? rehecho = Astresang.Server.Network.WorldEntry.Rebuilt(capture, "", perso);
                Assert.Equal(77, vu);
                Assert.Equal(new byte[] { 0x1a, 0x00 }, ConnectionProtocol.ReadPayload(rehecho!, "lty"));

                Astresang.Server.Network.WorldEntry.FicheLigue = _ => null;
                Assert.Empty(Astresang.Server.Network.WorldEntry.Rebuilt(capture, "", perso)!);   // vide = pas envoyé
                Astresang.Server.Network.WorldEntry.FicheLigue = _ => throw new InvalidOperationException("Fiche indisponible");
                Assert.Empty(Astresang.Server.Network.WorldEntry.Rebuilt(capture, "", perso)!);
                Astresang.Server.Network.WorldEntry.FicheLigue = null;
                Assert.Empty(Astresang.Server.Network.WorldEntry.Rebuilt(capture, "", perso)!);
            }
            finally { Astresang.Server.Network.WorldEntry.FicheLigue = avant; }
        }
    }
}

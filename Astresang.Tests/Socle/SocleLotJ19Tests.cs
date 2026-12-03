using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Admin.OuvertureDuServeur;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Diagnostics;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Astresang.Server.Reglages.Demarrage;
using Astresang.Server.Securite.Controles;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Socle
{
    /// <summary>
    /// Le socle du lot J19 (étape D1b-123), ce qui touche à une session ou à la base : sauvegarde en
    /// plein combat, double choix du personnage, double connexion, coupure à l'arrêt, .level.
    /// Un personnage à part dans la world.db des tests, retiré à la fin.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SocleSessionTests : IDisposable
    {
        private const long Perso = 9_000_000_123, Compte = 9_123;
        private const long Surface = 154010884, Arene = 153891076;

        private readonly TcpListener _ecoute = new(IPAddress.Loopback, 0);
        private readonly TcpClient _joueur = new();
        private readonly TcpClient _serveur;
        private readonly GameSession _session;

        public SocleSessionTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            using (var c = Ouvrir())
            {
                DatabaseManager.MoveScrollsOutOfTheBase(c);
                DatabaseManager.ColumnasDeVida(c);
                Executer(c, "DELETE FROM Characters WHERE Id = $id;");
                Executer(c, "INSERT INTO Characters (Id, AccountId, Name, Breed, Sex, Look, MapId, CellId, Kamas, Experience, Level) " +
                            $"VALUES ($id, {Compte}, 'Essai-Socle', 8, 0, '', {Surface}, 300, 1000, 0, 1);");
            }

            _ecoute.Start();
            _joueur.Connect((IPEndPoint)_ecoute.LocalEndpoint);
            _serveur = _ecoute.AcceptTcpClient();

            _session = new GameSession(_serveur.GetStream());
            _session.BindAccount(Compte, 290);
            var e = _session.State;
            e.CharacterId = Perso;
            e.CharacterName = "Essai-Socle";
            e.MapId = Surface;
            e.CellId = 300;
            e.Kamas = 1000;
            e.CharacterLevel = 1;
            e.Breed = 8;
            Assert.True(SessionRegistry.Register(_session));
            _session.EnterWorld();
        }

        public void Dispose()
        {
            GameNodeProxy.SesionesVivas.TryRemove(_session.Id, out _);
            SessionRegistry.Unregister(_session);
            _joueur.Dispose();
            _serveur.Dispose();
            _ecoute.Stop();
            using (var c = Ouvrir()) Executer(c, "DELETE FROM Characters WHERE Id = $id;");
            ReglagesServeur.Remplacer(null);
        }

        private static SqliteConnection Ouvrir()
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder(DatabaseManager.WorldConnectionString) { Pooling = false }.ToString());
            c.Open();
            return c;
        }

        private static void Executer(SqliteConnection c, string sql)
        {
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.Parameters.AddWithValue("$id", Perso);
            q.ExecuteNonQuery();
        }

        private static (long Carte, long Case, long Kamas, long Vie) EnBase()
        {
            using var c = Ouvrir();
            using var q = c.CreateCommand();
            q.CommandText = "SELECT MapId, CellId, Kamas, VieManquante FROM Characters WHERE Id = $id;";
            q.Parameters.AddWithValue("$id", Perso);
            using var r = q.ExecuteReader();
            Assert.True(r.Read());
            return (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
        }

        private void EntrerEnCombat()
        {
            var e = _session.State;
            e.RoleplayMapId = Surface;
            e.RoleplayCellId = 300;
            e.IsInFight = true;
            e.MapId = Arene;
            e.CellId = 189;
            e.VieManquante = 40;
            e.RegenerationStartedUtc = default;
        }

        private static long CaseDeRetour => MapManager.GetNearestWalkableCell(Surface, 300);

        // ─── INV-018 ───

        [Fact]
        public void Une_ecriture_en_plein_combat_n_ecrit_jamais_l_arene()
        {
            EntrerEnCombat();
            _session.State.Kamas = 1500;   // les gains de fin de combat s'écrivent avant le retour
            using (SessionContext.Push(_session)) DatabaseManager.SaveCurrentCharacter();

            Assert.Equal((Surface, CaseDeRetour, 1500L, 40L), EnBase());
            Assert.Equal(Arene, _session.State.MapId);   // la mémoire, elle, reste au combat
        }

        [Fact]
        public void Entre_la_fin_du_combat_et_le_retour_c_est_encore_la_surface()
        {
            EntrerEnCombat();
            _session.State.IsInFight = false;   // LeaveFight le baisse avant de changer la carte
            using (SessionContext.Push(_session)) DatabaseManager.SaveCurrentCharacter();
            Assert.Equal(Surface, EnBase().Carte);
        }

        [Fact]
        public void Revenu_sur_sa_carte_c_est_sa_position_qui_s_ecrit()
        {
            EntrerEnCombat();
            var e = _session.State;
            e.IsInFight = false;
            e.RoleplayMapId = 0;
            e.MapId = 154010883;
            e.CellId = 412;
            using (SessionContext.Push(_session)) DatabaseManager.SaveCurrentCharacter();
            Assert.Equal((154010883L, 412L), (EnBase().Carte, EnBase().Case));
        }

        [Fact]
        public async Task Au_lancement_du_combat_le_joueur_est_ecrit_tel_qu_il_y_entre()
        {
            EntrerEnCombat();
            _session.State.Kamas = 2222;
            Assert.Equal(1, await MicroSauvegardes.SauvegarderAuCombatAsync(new[] { Perso, -1L }, TimeSpan.FromSeconds(1)));
            Assert.Equal((Surface, CaseDeRetour, 2222L, 40L), EnBase());
        }

        [Fact]
        public async Task Serveur_tue_en_plein_combat_la_derniere_micro_sauvegarde_rend_un_etat_jouable()
        {
            EntrerEnCombat();
            _session.State.Kamas = 3333;
            var bilan = await MicroSauvegardes.SauvegarderLesConnectesAsync(TimeSpan.FromSeconds(1));
            Assert.True(bilan.EnCombat >= 1);

            // Le serveur relancé ne connaît que la base.
            var relance = GameSession.SinSocket();
            using (SessionContext.Push(relance)) Assert.True(DatabaseManager.LoadCharacter(Perso));
            Assert.Equal(Surface, relance.State.MapId);
            Assert.Equal(3333, relance.State.Kamas);
            Assert.Equal(40, relance.State.VieManquante);
            Assert.False(relance.State.IsInFight);
        }

        [Fact]
        public async Task L_instant_de_l_entree_en_combat_attend_le_passage_suivant()
        {
            _session.State.IsInFight = true;
            _session.State.MapId = Arene;
            var bilan = await MicroSauvegardes.SauvegarderLesConnectesAsync(TimeSpan.FromSeconds(1));
            Assert.True(bilan.Occupes >= 1);
            Assert.Equal(Surface, EnBase().Carte);
        }

        // ─── INV-183 ───

        private static byte[] Choix(string op, long id)
            => ConnectionProtocol.Push(op, Pb.New().Var(1, id).Build());

        [Fact]
        public void Le_second_kvw_du_jeu_est_ignore()
        {
            long avant = Triches.Total;
            using (SessionContext.Push(_session))
                Assert.True(CharacterSelectionHandler.IgnorerChoixEnJeu(_session, Choix(Op.Kvw, Perso)));
            Assert.Equal(avant, Triches.Total);
        }

        [Fact]
        public void Le_kwb_en_double_ne_nomme_personne_et_est_ignore()
        {
            using (SessionContext.Push(_session))
                Assert.True(CharacterSelectionHandler.IgnorerChoixEnJeu(_session, ConnectionProtocol.Push(Op.Kwb)));
        }

        [Fact]
        public void Un_autre_personnage_sans_quitter_le_monde_est_refuse()
        {
            using (SessionContext.Push(_session))
                Assert.False(CharacterSelectionHandler.IgnorerChoixEnJeu(_session, Choix(Op.Kvw, Perso + 1)));
            Assert.Contains(Triches.Dernieres, l => l.Contains($"choix du personnage {Perso + 1} sans quitter le monde"));
            Assert.Equal(Perso, _session.CharacterId);
        }

        // ─── INV-293 ───

        [Fact]
        public async Task Deux_connexions_au_meme_instant_une_seule_garde_le_personnage()
        {
            for (int tour = 0; tour < 50; tour++)
            {
                long perso = Perso + 1000 + tour;
                var enJeu = new Dictionary<Guid, long>();
                var depart = new Barrier(2);

                void Choisir(Guid moi)
                {
                    depart.SignalAndWait();
                    lock (ControleConnexion.PorteDe(perso))
                    {
                        bool libre = ControleConnexion.LibererLaPlace(perso, moi,
                            () => { lock (enJeu) return enJeu.Select(p => (p.Key, p.Value)).ToList(); },
                            id => { lock (enJeu) enJeu.Remove(id); },
                            TimeSpan.FromSeconds(1));
                        Thread.Yield();
                        if (libre) lock (enJeu) enJeu[moi] = perso;
                    }
                }

                await Task.WhenAll(
                    Task.Factory.StartNew(() => Choisir(Guid.NewGuid()), TaskCreationOptions.LongRunning),
                    Task.Factory.StartNew(() => Choisir(Guid.NewGuid()), TaskCreationOptions.LongRunning));
                Assert.Single(enJeu);
            }
        }

        // ─── INV-275 ───

        [Fact]
        public void A_l_arret_le_joueur_est_enregistre_et_sa_connexion_fermee()
        {
            GameNodeProxy.SesionesVivas[_session.Id] = _session;
            _session.State.Kamas = 4444;

            // Ici personne ne sort la session du registre : l'attente est bornée.
            Assert.True(GameNodeProxy.CouperLesJoueurs(TimeSpan.FromMilliseconds(200)) >= 1);

            Assert.Equal(4444, EnBase().Kamas);
            _joueur.ReceiveTimeout = 2000;
            int lu;
            try { lu = _joueur.GetStream().Read(new byte[8], 0, 8); }
            catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: not SocketError.TimedOut }) { lu = 0; }
            Assert.Equal(0, lu);
        }

        // ─── INV-286 ───

        [Fact]
        public async Task Level_ne_remet_pas_les_caracteristiques_a_zero()
        {
            var e = _session.State;
            e.CharacterLevel = 50;
            e.StatVitality = 30;
            e.StatStrength = 40;
            using (SessionContext.Push(_session))
            {
                await CommandHandler.SetLevelAsync(_serveur.GetStream(), 120);
                Assert.Equal((120, 30, 40), (e.CharacterLevel, e.StatVitality, e.StatStrength));
                await CommandHandler.SetLevelAsync(_serveur.GetStream(), 20);
                Assert.Equal((20, 30, 40), (e.CharacterLevel, e.StatVitality, e.StatStrength));
            }
        }
    }

    /// <summary>Le socle du lot J19, ce qui se juge sans session : journal, coupure, démarrage, réglages de copie, textes.</summary>
    [Collection("Réglages du serveur")]
    public sealed class SocleJournalEtReglagesTests : IDisposable
    {
        private readonly ServiceReglages _reglages;

        public SocleJournalEtReglagesTests()
        {
            Fonctions.Oublier();
            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);
        }

        public void Dispose() => ReglagesServeur.Remplacer(null);

        // ─── INV-105 ───

        [Theory]
        [InlineData(ProtocoleMaisons.ChangerCode)]
        [InlineData(ProtocoleMaisons.UtiliserCode)]
        [InlineData(ProtocoleMaisons.CodeSaisi)]
        public void Un_code_de_porte_ou_de_PIN_n_est_pas_au_journal_du_trafic(string type)
        {
            byte[] trame = ConnectionProtocol.Push(type, Pb.New().Str(1, "48215937").Build());
            byte[] propre = TrafficRedaction.Scrub(trame, trame.Length);

            string texte = Encoding.ASCII.GetString(propre);
            Assert.DoesNotContain("48215937", texte);
            Assert.Contains(Op.Uri(type), texte);   // on sait encore quel message c'était
            Assert.Equal(trame.Length, propre.Length);
        }

        [Fact]
        public void Un_autre_message_reste_lisible_au_journal_du_trafic()
        {
            byte[] trame = ConnectionProtocol.Push(Op.Ktm, Pb.New().Str(2, "bonjour").Build());
            Assert.Same(trame, TrafficRedaction.Scrub(trame, trame.Length));
        }

        [Fact]
        public void Un_message_inconnu_ne_donne_a_la_console_que_son_type_et_sa_forme()
        {
            byte[] trame = ConnectionProtocol.Push("zzq", Pb.New().Str(1, "0101").Var(2, 7).Build());
            string dit = UnknownPackets.Decrire(trame);
            Assert.Contains("zzq", dit);
            Assert.DoesNotContain("0101", dit);
        }

        [Theory]
        [InlineData("0101")]
        [InlineData("48215937")]
        [InlineData("mot de passe")]
        public void L_echantillon_d_un_message_inconnu_masque_les_textes(string secret)
        {
            byte[] corps = Pb.New().Var(2, 7).Str(1, secret).Msg(3, Pb.New().Var(4, 99).Str(5, secret)).Build();
            byte[] garde = Convert.FromHexString(UnknownPackets.Muestra(corps));

            Assert.DoesNotContain(secret, Encoding.UTF8.GetString(garde));
            Assert.Equal(corps.Length, garde.Length);
            Assert.Contains(ProtoMessage.Parse(garde).Fields, f => f.FieldNumber == 2 && f.VarIntValue == 7);
        }

        [Fact]
        public void Un_message_inconnu_du_jeu_n_est_pas_lisible_au_journal_du_trafic()
        {
            // La trame du client : racine 2 { 1 { type, corps }, 2 n° }, vue au rejeu du 22/11.
            byte[] corps = Pb.New().Str(1, "48215937").Var(3, 12).Build();
            byte[] trame = Pb.New().Msg(2, Pb.New()
                .Msg(1, Pb.New().Str(1, Op.Uri("zzq")).Bytes(2, corps)).Var(2, 4)).Build();

            byte[] propre = TrafficRedaction.MasquerSiInconnu(trame, trame.Length);
            string texte = Encoding.UTF8.GetString(propre);
            Assert.DoesNotContain("48215937", texte);
            Assert.Contains(Op.Uri("zzq"), texte);
            Assert.Equal(trame.Length, propre.Length);
        }

        [Fact]
        public void Un_message_connu_du_jeu_reste_entier_au_journal_du_trafic()
        {
            byte[] trame = ConnectionProtocol.Push(Op.Ktm, Pb.New().Str(2, "bonjour").Build());
            Assert.Same(trame, TrafficRedaction.MasquerSiInconnu(trame, trame.Length));
        }

        // ─── INV-439 ───

        [Fact]
        public void Un_message_connu_se_reecrit_a_chaque_demarrage()
        {
            string type = "q" + Guid.NewGuid().ToString("N")[..6];
            byte[] corps = Pb.New().Var(1, 5).Build();
            using (var c = new SqliteConnection(Paths.PacketTelemetryConnectionString + ";Pooling=False"))
            {
                c.Open();
                UnknownPackets.Record(type, 2, corps, UnknownPackets.Kind.Unhandled);
                Assert.Equal(1L, Vus(c, type));

                // Ce que fait un redémarrage : la ligne revient de la base avec son compte.
                UnknownPackets.Initialize();
                UnknownPackets.Record(type, 2, corps, UnknownPackets.Kind.Unhandled);
                Assert.Equal(2L, Vus(c, type));
            }
        }

        private static long Vus(SqliteConnection c, string type)
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Occurrences FROM PaquetesSinAtender WHERE Opcode = $o;";
            q.Parameters.AddWithValue("$o", type);
            return Convert.ToInt64(q.ExecuteScalar());
        }

        // ─── INV-172 ───

        [Fact]
        public async Task Un_message_de_l_ancienne_chaine_se_coupe_a_chaud_et_se_rallume()
        {
            var routes = new RegistreRoutes(() => new RoutesAncienneChaine().Messages());
            routes.Decouvrir();
            var session = GameSession.SinSocket();
            byte[] trame = ConnectionProtocol.Push(Op.Lsm);
            string texte = Encoding.UTF8.GetString(trame);

            Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(routes, session, null, trame, texte));
            Assert.True(_reglages.Changer("fonction.kolizeum.active", "false", "test").Ok);
            Assert.Equal(Aiguillage.Issue.FonctionCoupee, await Aiguillage.TraiterAsync(routes, session, null, trame, texte));
            Assert.True(_reglages.Changer("fonction.kolizeum.active", "true", "test").Ok);
            Assert.Equal(Aiguillage.Issue.PasAMoi, await Aiguillage.TraiterAsync(routes, session, null, trame, texte));
        }

        [Fact]
        public async Task Couper_les_ateliers_ne_prend_pas_le_message_d_une_autre_fenetre()
        {
            // kep est partagé : une route qui le prend (échange, banque…) passe avant le rôle de l'ancienne chaîne.
            int pris = 0;
            var routes = new RegistreRoutes(() => new RoutesAncienneChaine().Messages().Append(
                new RouteMessage(Op.Kep, "échange : prêt", _ => { pris++; return Task.CompletedTask; }) { Prend = _ => true }));
            Assert.True(_reglages.Changer("fonction.ateliers.active", "false", "test").Ok);

            var session = GameSession.SinSocket();
            session.BindAccount(9_124, 290);
            session.State.CharacterId = 9_000_000_124;
            session.EnterWorld();
            byte[] trame = ConnectionProtocol.Push(Op.Kep);
            Assert.Equal(Aiguillage.Issue.Traite,
                await Aiguillage.TraiterAsync(routes, session, null, trame, Encoding.UTF8.GetString(trame)));
            Assert.Equal(1, pris);
        }

        [Fact]
        public void Chaque_message_coupable_de_l_ancienne_chaine_y_est_bien_traite()
        {
            string source = Source("Astresang.Server", "Network", "GameNodeProxy.cs");
            var routes = new RoutesAncienneChaine().Messages().ToList();
            var types = routes.Select(r => r.Type).ToList();
            foreach (var r in routes)
                Assert.Single(Fonctions.Catalogue().Where(f => f.Roles.Any(p => r.Role.StartsWith(p, StringComparison.OrdinalIgnoreCase))));

            Assert.NotEmpty(types);
            foreach (string type in types)
            {
                Assert.Equal(3, type.Length);
                string op = "Op." + char.ToUpperInvariant(type[0]) + type[1..];
                Assert.True(source.Contains($"Op.Uri({op})"), $"{type} n'est pas traité par l'ancienne chaîne");
            }
        }

        // ─── INV-183, 197, 206 : le câblage ───

        [Fact]
        public void Le_choix_en_jeu_passe_avant_la_selection_dans_la_boucle()
        {
            string s = Source("Astresang.Server", "Network", "GameNodeProxy.cs");
            int garde = s.IndexOf("CharacterSelectionHandler.IgnorerChoixEnJeu(", StringComparison.Ordinal);
            int choix = s.IndexOf("CharacterSelectionHandler.HandleCharacterSelectionRequest(", StringComparison.Ordinal);
            Assert.InRange(garde, 0, choix);
        }

        [Fact]
        public void La_console_dit_le_vrai_port_du_jeu()
            => Assert.DoesNotContain("sur le port 5555 !", Source("Astresang.Server", "Network", "GameServerProxy.cs"));

        [Fact]
        public void La_publication_teste_dans_sa_configuration_et_nomme_l_echec()
        {
            string cible = Source("Astresang.Server", "Astresang.Server.csproj").Split('\n').Single(l => l.Contains("<Exec Command=\"dotnet test"));
            Assert.Contains("-c $(Configuration)", cible);
            Assert.Contains("console;verbosity=minimal", cible);
        }

        // ─── INV-198 ───

        private static ModuleDemarrage M(string nom, params string[] apres) => new(nom, nom, () => { }) { Apres = apres };

        private static string[] Ordre(params ModuleDemarrage[] modules)
            => RegistreDemarrage.Ordonner(modules).Select(m => m.Nom).ToArray();

        [Fact]
        public void Avant_le_premier_ne_fait_pas_passer_tous_les_autres()
            => Assert.Equal(new[] { "N", "A", "B", "C", "D" },
                Ordre(M("A"), M("B"), M("C"), M("D"), M("N") with { Avant = new[] { "A" } }));

        [Fact]
        public void Avant_emmene_seulement_ce_qu_il_attend_lui_meme()
            => Assert.Equal(new[] { "Y", "N", "A", "B", "C" },
                Ordre(M("A"), M("B"), M("C"), M("Y"), M("N", "Y") with { Avant = new[] { "A" } }));

        [Fact]
        public void Deux_avant_a_la_suite_gardent_leur_chaine()
            => Assert.Equal(new[] { "A", "O", "N", "B", "C" },
                Ordre(M("A"), M("B"), M("C"), M("N") with { Avant = new[] { "B" } }, M("O") with { Avant = new[] { "N" } }));

        // ─── INV-217 ───

        [Fact]
        public void Une_copie_peut_se_decaler_au_dela_de_10000()
        {
            var i = Instancia.Leer("{ \"desfase\": 20000 }");
            Assert.Equal(Instancia.JuegoDeSiempre + 20000, i.PuertoJuego);
            Assert.All(i.Puertos, p => Assert.InRange(p, 1, 65535));
            Assert.All(Instancia.Leer($"{{ \"desfase\": {Instancia.DesfaseMaximo} }}").Puertos, p => Assert.InRange(p, 1, 65535));
        }

        [Fact]
        public void Au_dela_du_dernier_port_la_copie_dit_pourquoi()
            => Assert.Contains(Instancia.DesfaseMaximo.ToString(), Assert.Throws<InvalidOperationException>(
                () => Instancia.Leer($"{{ \"desfase\": {Instancia.DesfaseMaximo + 1} }}")).Message);

        // ─── INV-202, 228 ───

        [Fact]
        public void Les_tests_n_ecrivent_pas_dans_les_vrais_journaux()
        {
            string temporaire = Path.GetFullPath(Path.GetTempPath());
            Assert.StartsWith(temporaire, Path.GetFullPath(Paths.ActivityLog), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(temporaire, Path.GetFullPath(Paths.DebugLog), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(temporaire, Path.GetFullPath(Paths.PacketTelemetryDb), StringComparison.OrdinalIgnoreCase);
        }

        // ─── INV-231 ───

        [Fact]
        public void Le_fichier_des_textes_du_staff_a_toutes_les_cles()
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Paths.Resolve(TextesCommandesStaff.Fichier)));
            var fr = doc.RootElement.GetProperty("fr");
            foreach (string cle in TextesCommandesStaff.Cles)
                Assert.False(string.IsNullOrWhiteSpace(fr.GetProperty(cle).GetString()), cle);
        }

        [Fact]
        public void Un_texte_change_dans_le_fichier_se_voit_et_un_fichier_absent_prend_le_repli()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"textes-staff-{Guid.NewGuid():N}.json");
            try
            {
                TextesCommandesStaff.CheminForce = fichier;
                Assert.Equal("Case 12.", TextesCommandesStaff.Get(TextesCommandesStaff.CaseFait, 12));
                File.WriteAllText(fichier, "{ \"fr\": { \"case.fait\": \"Te voilà case {0}.\" } }");
                Assert.Equal("Te voilà case 12.", TextesCommandesStaff.Get(TextesCommandesStaff.CaseFait, 12));
            }
            finally
            {
                TextesCommandesStaff.CheminForce = null;
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        // ─── INV-211 ───

        [Fact]
        public void Le_protocole_ecrit_dit_les_champs_que_le_jeu_lit()
        {
            string proto = Source("datos", "protocolo_3.6.10.10.proto").Replace("\r", "");
            string Message(string nom)
            {
                int debut = proto.IndexOf($"\nmessage {nom} {{", StringComparison.Ordinal);
                return proto[debut..proto.IndexOf("\n}", debut, StringComparison.Ordinal)];
            }
            Assert.Contains("lfi gcfo = 8;", Message("lnx"));
            Assert.Contains("int32 gcfs = 12;", Message("lnx"));
            Assert.Contains("int32 fxql = 6;", Message("khx"));
        }

        private static string Source(params string[] morceaux)
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "Astresang.sln")))
                    return File.ReadAllText(Path.Combine(new[] { d.FullName }.Concat(morceaux).ToArray()));
            }
            throw new InvalidOperationException("Racine du dépôt introuvable.");
        }
    }
}

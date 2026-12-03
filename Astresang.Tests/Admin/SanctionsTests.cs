using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Astresang.Server.Admin;
using Astresang.Server.Admin.ChatDuJeu;
using Astresang.Server.Admin.JournalDuStaff;
using Astresang.Server.Admin.SanctionsDuJeu;
using Astresang.Server.Admin.Socle;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Reglages;
using Astresang.World.Fights;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Les sanctions (étape DP-21) : l'échelle de départ, le malus dans la formule des taux, son décompte par les
    /// combats gagnés, le barème proposé, le muet des canaux publics, la levée, l'Émissaire et les routes.
    /// </summary>
    [Collection("Réglages du serveur")]
    public sealed class SanctionsTests : IDisposable
    {
        private const string CleApi = "cle-de-service-pour-les-tests";
        private const long Joueur = 3;
        private const long Perso = 300;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "sanctions-" + Guid.NewGuid().ToString("N"));
        private readonly string _conexion;
        private readonly ServiceReglages _reglages;
        private readonly Restrictions _restrictions;
        private readonly MagasinSanctions _magasin;
        private readonly MagasinJournalStaff _staff;
        private readonly RegistreTaux _registre;
        private readonly List<string> _dits = new();
        private DateTime _maintenant = new(2026, 11, 4, 3, 0, 0, DateTimeKind.Utc);

        public SanctionsTests()
        {
            Directory.CreateDirectory(_dossier);
            _conexion = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            using (var c = new SqliteConnection(_conexion))
            {
                c.Open();
                using var t = c.CreateCommand();
                t.CommandText = @"CREATE TABLE Restrictions (Id INTEGER PRIMARY KEY AUTOINCREMENT, Compte INTEGER NOT NULL, Genre TEXT NOT NULL,
                    Debut TEXT NOT NULL, Fin TEXT, Motif TEXT NOT NULL DEFAULT '', Source TEXT NOT NULL DEFAULT '', LeveeLe TEXT, LeveePar TEXT NOT NULL DEFAULT '');";
                t.ExecuteNonQuery();
            }
            _restrictions = new Restrictions(_conexion, () => _maintenant);
            Restrictions.Actuel = _restrictions;

            _reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            ReglagesServeur.Remplacer(_reglages);

            _magasin = new MagasinSanctions(_conexion);
            ServiceSanctions.PourLesTests(_magasin, () => _maintenant, p => p == Perso ? Joueur : p / 100,
                (compte, texte) => { lock (_dits) _dits.Add($"compte {compte} : {texte("fr")}"); },
                (perso, texte) => { lock (_dits) _dits.Add($"perso {perso} : {texte("fr")}"); });

            _registre = RegistreTaux.AvecLesSourcesDeBase();
            _registre.Inscrire(ServiceSanctions.SourceTaux());

            _staff = new MagasinJournalStaff(Path.Combine(_dossier, "journal-staff.db"));
            JournalStaff.Brancher(_staff);
            ServiceChat.Brancher(null, null);
            ServiceChat.PourLesTests(() => _maintenant, (_, _) => false, (_, _, _, _) => { });
            ServiceChat.OublierFlood(Joueur);
        }

        public void Dispose()
        {
            ServiceSanctions.PourLesTests(null);
            ServiceChat.PourLesTests();
            ServiceChat.OublierFlood(Joueur);
            Restrictions.Actuel = null;
            ReglagesServeur.Remplacer(null);
            JournalStaff.Brancher(null);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        private ContexteTaux Contexte(long perso = Perso) => new() { Niveau = 60, Personnage = perso, Reglages = _reglages, Maintenant = _maintenant };

        private Sanction Poser(string type, string motif = "Se fait porter en donjon", long compte = Joueur)
        {
            var r = ServiceSanctions.Appliquer(new DemandeSanction(compte, type, motif, 1, "compte1 (compte 1)"));
            Assert.True(r.Ok, r.Message);
            return r.Sanction!;
        }

        // ─── L'échelle ──────────────────────────────────────────────────────────────────────

        [Fact]
        public void L_echelle_de_depart_a_ses_six_marches_et_ne_reecrit_pas_un_type_change()
        {
            var types = _magasin.Types();
            Assert.Equal(new[] { "muet_public", "muet_partout", "malus_gains", "malus_emissaire", "ban_temporaire", "ban_definitif" },
                         types.Select(t => t.Code));
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, types.Select(t => t.Niveau));
            var malus = types.Single(t => t.Code == "malus_gains");
            Assert.Equal((50, 50, 0.5m), (malus.GainsGardes, malus.MalusCombats, malus.Facteur));
            Assert.Equal(60, types.Single(t => t.Code == "muet_public").MuetPublicMinutes);
            Assert.Equal(1440, types.Single(t => t.Code == "muet_partout").MuetMinutes);
            Assert.True(types.Single(t => t.Code == "malus_emissaire").InterditEmissaire);

            _magasin.EnregistrerType(malus with { MalusCombats = 30 }, "essai");
            var rouvert = new MagasinSanctions(_conexion);
            Assert.Equal(30, rouvert.Type("malus_gains")!.MalusCombats);
            Assert.True(rouvert.Type("malus_gains")!.DeBase);
        }

        [Fact]
        public void Un_type_sans_effet_ou_mal_ecrit_est_refuse()
        {
            Assert.NotEqual("", new TypeSanction { Code = "rien", Nom = "Rien", Niveau = 2 }.Erreur());
            Assert.NotEqual("", new TypeSanction { Code = "Pas bon!", Nom = "X", Niveau = 2, MuetMinutes = 5 }.Erreur());
            Assert.NotEqual("", new TypeSanction { Code = "malus", Nom = "X", Niveau = 2, GainsGardes = 50, MalusCombats = 10 }.Erreur());
            Assert.Equal("", new TypeSanction { Code = "avertissement_hdv", Nom = "Malus HDV", Niveau = 2, GainsGardes = 75,
                                                MalusCombats = 10, MalusGains = "kamas" }.Erreur());
        }

        // ─── Le malus dans la formule ───────────────────────────────────────────────────────

        [Fact]
        public void Le_malus_divise_par_deux_l_xp_le_butin_et_les_kamas_mais_pas_les_metiers()
        {
            decimal xpAvant = _registre.Calculer(GainTaux.Xp, Contexte()).Total;
            Poser("malus_gains");

            Assert.Equal(xpAvant / 2, _registre.Calculer(GainTaux.Xp, Contexte()).Total);
            var butin = _registre.Calculer(GainTaux.Butin, Contexte());
            Assert.Equal(0.5m, butin.Couches.Single(c => c.Couche == CoucheTaux.Malus).Facteur);
            Assert.Equal(0.5m, _registre.Calculer(GainTaux.Kamas, Contexte()).Couches.Single(c => c.Couche == CoucheTaux.Malus).Facteur);
            Assert.Equal(1m, _registre.Calculer(GainTaux.XpMetier, Contexte()).Couches.Single(c => c.Couche == CoucheTaux.Malus).Facteur);
            Assert.Equal(_registre.Appliquer(GainTaux.Xp, Contexte(999), 1000) / 2, _registre.Appliquer(GainTaux.Xp, Contexte(), 1000));

            // Un autre joueur n'a rien, et un contexte sans personnage non plus (métiers, outils).
            Assert.Equal(1m, _registre.Calculer(GainTaux.Xp, Contexte(999)).Couches.Single(c => c.Couche == CoucheTaux.Malus).Facteur);
            Assert.Equal(1m, _registre.Calculer(GainTaux.Xp, new ContexteTaux { Reglages = _reglages }).Couches.Last().Facteur);
        }

        [Fact]
        public void Taux_montre_le_malus_au_joueur()
        {
            Poser("malus_gains");
            var lignes = CommandesTaux.Lignes("", 60, Perso, "fr", _registre, _reglages, _maintenant);
            Assert.Contains(lignes, l => l.Contains("malus de sanction x0,5"));
        }

        [Fact]
        public void Deux_malus_ne_se_multiplient_pas()
        {
            Poser("malus_gains");
            Poser("malus_emissaire");
            Assert.Equal(0.5m, _registre.Calculer(GainTaux.Xp, Contexte()).Couches.Single(c => c.Couche == CoucheTaux.Malus).Facteur);
        }

        // ─── Le décompte ────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_malus_se_decompte_combat_gagne_par_combat_gagne_jusqu_a_sa_fin()
        {
            var s = Poser("malus_gains");
            Assert.Contains(_dits, d => d.StartsWith("compte 3 : Sanction : XP et butin divisés par 2. Motif : Se fait porter en donjon."));

            for (int i = 1; i <= 49; i++) ServiceSanctions.CombatGagne(Perso);
            Assert.Equal(1, _magasin.Lire(s.Id)!.CombatsRestants);
            Assert.Equal(0.5m, ServiceSanctions.FacteurPour(Perso, GainTaux.Xp));
            Assert.Contains("perso 300 : Malus de sanction : gains x0,5, encore 1 combat(s) gagné(s).", _dits);

            ServiceSanctions.CombatGagne(Perso);
            Assert.Equal(0, _magasin.Lire(s.Id)!.CombatsRestants);
            Assert.Equal(1m, ServiceSanctions.FacteurPour(Perso, GainTaux.Xp));
            Assert.Equal("perso 300 : Votre malus de sanction est terminé : vos gains redeviennent normaux.", _dits[^1]);
            Assert.False(_magasin.Lire(s.Id)!.EnCours(_maintenant));

            // Fini, il ne se décompte plus et ne dit plus rien.
            int dits = _dits.Count;
            ServiceSanctions.CombatGagne(Perso);
            Assert.Equal(dits, _dits.Count);
            Assert.Equal(0, _magasin.Lire(s.Id)!.CombatsRestants);
        }

        [Fact]
        public void Seul_un_combat_gagne_contre_des_monstres_compte()
        {
            var s = Poser("malus_gains");
            Repartir(FightRules.ContraMonstruos, gagne: false);
            Repartir(FightRules.Desafio, gagne: true);
            Repartir(FightRules.Koliseo, gagne: true);
            Assert.Equal(50, _magasin.Lire(s.Id)!.CombatsRestants);

            Repartir(FightRules.ContraMonstruos, gagne: true);
            Assert.Equal(49, _magasin.Lire(s.Id)!.CombatsRestants);
        }

        private static void Repartir(FightRules regles, bool gagne)
        {
            var combat = new FightInstance(1, 1) { Reglas = regles };
            ServiceSanctions.ApresRepartir(new Reparto(combat, Perso, gagne, 100, 10));
        }

        [Fact]
        public void Le_bus_du_combat_passe_par_le_decompte_et_le_reparto_reste_intact()
        {
            var s = Poser("malus_gains");
            FightEvents.AlRepartir += ServiceSanctions.ApresRepartir;
            try
            {
                var combat = new FightInstance(1, 1) { Reglas = FightRules.ContraMonstruos };
                var r = FightEvents.Repartir(combat, Perso, true, 500, 40);
                Assert.Equal((500L, 40L), (r.Experiencia, r.Kamas));
            }
            finally { FightEvents.AlRepartir -= ServiceSanctions.ApresRepartir; }
            Assert.Equal(49, _magasin.Lire(s.Id)!.CombatsRestants);
        }

        [Fact]
        public void Le_decompte_survit_a_un_redemarrage()
        {
            var s = Poser("malus_gains");
            for (int i = 0; i < 10; i++) ServiceSanctions.CombatGagne(Perso);
            ServiceSanctions.Brancher(new MagasinSanctions(_conexion));
            Assert.Equal(0.5m, ServiceSanctions.FacteurPour(Perso, GainTaux.Butin));
            Assert.Equal(40, ServiceSanctions.Magasin!.Lire(s.Id)!.CombatsRestants);
        }

        // ─── Le barème ──────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_bareme_propose_la_marche_suivante_sans_rien_poser()
        {
            Assert.Equal("muet_public", ServiceSanctions.Proposer(Joueur).Type!.Code);

            Poser("muet_public");
            var p = ServiceSanctions.Proposer(Joueur);
            Assert.Equal("muet_partout", p.Type!.Code);
            Assert.Contains("Marche suivante proposée", p.Raison);
            Assert.Single(_magasin.DuCompte(Joueur));

            Poser("malus_gains");
            Assert.Equal("malus_emissaire", ServiceSanctions.Proposer(Joueur).Type!.Code);
        }

        [Fact]
        public void Le_bareme_oublie_les_erreurs_et_les_vieilles_sanctions_et_s_arrete_en_haut()
        {
            var types = _magasin.Types();
            Sanction Une(int niveau, int ilYaJours, bool annulee = false)
                => new() { Id = niveau * 10 + ilYaJours, Niveau = niveau, Nom = "n" + niveau, Debut = _maintenant.AddDays(-ilYaJours), Annulee = annulee };

            Assert.Equal("muet_partout", ServiceSanctions.Proposer(types, new[] { Une(1, 10), Une(4, 10, annulee: true) }, _maintenant, 365).Type!.Code);
            Assert.Equal("muet_public", ServiceSanctions.Proposer(types, new[] { Une(3, 400) }, _maintenant, 365).Type!.Code);
            Assert.Equal("ban_definitif", ServiceSanctions.Proposer(types, new[] { Une(6, 1) }, _maintenant, 365).Type!.Code);

            // Un type éteint est sauté.
            var sansMuetPartout = types.Select(t => t.Code == "muet_partout" ? t with { Actif = false } : t).ToList();
            Assert.Equal("malus_gains", ServiceSanctions.Proposer(sansMuetPartout, new[] { Une(1, 2) }, _maintenant, 365).Type!.Code);
        }

        // ─── Le muet ────────────────────────────────────────────────────────────────────────

        [Fact]
        public void Le_muet_des_canaux_publics_laisse_prives_guilde_et_groupe()
        {
            Poser("muet_public", "Flood en commerce");
            VerdictChat Dire(int canal) => ServiceChat.Examiner(new MessageChat(Joueur, Perso, "Zorko", canal, "salut", "fr", 1,
                canal == CanauxChat.Prive ? 77 : 0, canal == CanauxChat.Prive ? "Ami" : ""));

            var general = Dire(CanauxChat.General);
            Assert.False(general.Passe);
            Assert.Contains("canaux publics", general.AuJoueur);
            Assert.False(Dire(CanauxChat.Commerce).Passe);
            Assert.True(Dire(CanauxChat.Prive).Passe);
            Assert.True(Dire(2).Passe);
            Assert.True(Dire(4).Passe);

            _maintenant = _maintenant.AddMinutes(61);
            Assert.True(Dire(CanauxChat.General).Passe);
        }

        [Fact]
        public void Le_muet_partout_ferme_tout_le_chat_24_h()
        {
            var s = Poser("muet_partout", "Insultes");
            Assert.Equal(_maintenant.AddHours(24), s.FinMuet);
            Assert.False(Restrictions.Verifier(Joueur, ActionControlee.Parler).Permis);
            Assert.Equal("sanction:" + s.Id, _restrictions.Actives(Joueur).Single().Source);
        }

        // ─── Lever, refuser ─────────────────────────────────────────────────────────────────

        [Fact]
        public void Lever_arrete_le_malus_et_le_muet_et_annuler_sort_du_bareme()
        {
            var malus = Poser("malus_gains");
            var muet = Poser("muet_partout");
            Assert.Equal("malus_emissaire", ServiceSanctions.Proposer(Joueur).Type!.Code);

            Assert.True(ServiceSanctions.Lever(malus.Id, "compte1", "Absence excusée", annuler: true).Ok);
            Assert.Equal(1m, ServiceSanctions.FacteurPour(Perso, GainTaux.Xp));
            Assert.Equal("malus_gains", ServiceSanctions.Proposer(Joueur).Type!.Code);

            Assert.True(ServiceSanctions.Lever(muet.Id, "compte1", "Il s'est excusé", annuler: false).Ok);
            Assert.True(Restrictions.Verifier(Joueur, ActionControlee.Parler).Permis);
            Assert.Equal("malus_gains", ServiceSanctions.Proposer(Joueur).Type!.Code);
            Assert.Equal("deja", ServiceSanctions.Lever(muet.Id, "compte1", "encore", false).Motif);
            Assert.Contains("compte 3 : Votre sanction « Muet partout » est levée.", _dits);
        }

        [Fact]
        public void Pas_de_sanction_sans_motif_ni_de_bannissement_sans_sa_table()
        {
            Assert.Equal("motif", ServiceSanctions.Appliquer(new DemandeSanction(Joueur, "malus_gains", "", 1, "x")).Motif);
            Assert.Equal("type", ServiceSanctions.Appliquer(new DemandeSanction(Joueur, "inconnu", "motif ok", 1, "x")).Motif);
            // DP-21b : un bannissement passe par la table des bannissements ; absente, rien n'est posé.
            Assert.Equal("base", ServiceSanctions.Appliquer(new DemandeSanction(Joueur, "ban_definitif", "Triche", 1, "x")).Motif);
            Assert.Empty(_magasin.DuCompte(Joueur));
        }

        [Fact]
        public void L_emissaire_interdit_jusqu_a_sa_prochaine_venue()
        {
            var s = Poser("malus_emissaire");
            Assert.True(ServiceSanctions.EmissaireInterdit(Joueur));
            for (int i = 0; i < 50; i++) ServiceSanctions.CombatGagne(Perso);
            Assert.True(_magasin.Lire(s.Id)!.EnCours(_maintenant));
            Assert.Equal(1, ServiceSanctions.EmissairePasse(Joueur));
            Assert.False(ServiceSanctions.EmissaireInterdit(Joueur));
            Assert.False(_magasin.Lire(s.Id)!.EnCours(_maintenant));
        }

        // ─── Les routes ─────────────────────────────────────────────────────────────────────

        private static Task<ReponseAdmin> Api(string methode, string route, string staff, string corps = "", string requete = "")
            => new ApiAdmin(() => CleApi, new ComptesFaux(), new ActionsFausses())
                .RepondreAsync(new DemandeAdmin(methode, "/admin/v1/sanctions/" + route, requete, CleApi, staff, corps));

        [Fact]
        public async Task Le_staff_pose_et_leve_par_l_api_et_le_journal_du_staff_le_garde()
        {
            var r = await Api("POST", "appliquer", "jeton-admin",
                JsonSerializer.Serialize(new { compte = Joueur, type = "malus_gains", motif = "Porté en donjon", combat = 0 }));
            Assert.Equal(200, r.Code);
            long id = JsonDocument.Parse(r.Json).RootElement.GetProperty("sanction").GetProperty("id").GetInt64();
            Assert.Equal(0.5m, ServiceSanctions.FacteurPour(Perso, GainTaux.Xp));

            var fiche = await Api("GET", "compte/" + Joueur, "jeton-admin");
            Assert.Equal(200, fiche.Code);
            var f = JsonDocument.Parse(fiche.Json).RootElement;
            Assert.Equal("malus_emissaire", f.GetProperty("proposition").GetProperty("type").GetString());
            Assert.Equal(1, f.GetProperty("enCours").GetArrayLength());
            Assert.Contains("malus encore 50 combat(s) sur 50", f.GetProperty("enCours")[0].GetProperty("reste").GetString());

            var levee = await Api("POST", id + "/lever", "jeton-admin", JsonSerializer.Serialize(new { motif = "Erreur de compte", annuler = true }));
            Assert.Equal(200, levee.Code);
            Assert.Equal(1m, ServiceSanctions.FacteurPour(Perso, GainTaux.Xp));

            var actions = _staff.Dernieres(100).Select(l => l.Action).ToList();
            Assert.Contains("sanction.poser", actions);
            Assert.Contains("sanction.annuler", actions);
        }

        [Fact]
        public async Task Un_joueur_ne_sanctionne_personne_et_un_bannissement_se_pose_avec_sa_table()
        {
            var r = await Api("POST", "appliquer", "jeton-joueur", JsonSerializer.Serialize(new { compte = 5, type = "muet_public", motif = "essai" }));
            Assert.Equal(403, r.Code);
            // Les bannissements (DP-21b) : sans leur table, le serveur le dit ; avec, le type se pose comme une sanction.
            var sansTable = await Api("POST", "appliquer", "jeton-admin", JsonSerializer.Serialize(new { compte = 5, type = "ban_temporaire", motif = "Triche" }));
            Assert.Equal(503, sansTable.Code);
            Assert.Empty(_magasin.DuCompte(5));
            ServiceBannissements.PourLesTests(new MagasinBannissements(_conexion), () => _maintenant, _ => { });
            try
            {
                var ban = await Api("POST", "appliquer", "jeton-admin", JsonSerializer.Serialize(new { compte = 5, type = "ban_temporaire", motif = "Triche" }));
                Assert.Equal(200, ban.Code);
                Assert.Equal(_maintenant.AddDays(7), _magasin.DuCompte(5).Single().FinBan);
            }
            finally { ServiceBannissements.PourLesTests(null); }
        }

        [Fact]
        public async Task Creer_un_type_demande_le_droit_de_regler_le_serveur()
        {
            string corps = JsonSerializer.Serialize(new
            {
                code = "malus_hdv", nom = "Malus de kamas", explication = "Arnaque à l'échange", niveau = 3,
                gainsGardes = 75, malusCombats = 20, malusGains = "kamas",
            });
            Assert.Equal(403, (await Api("PUT", "types", "jeton-modo", corps)).Code);
            var r = await Api("PUT", "types", "jeton-admin", corps);
            Assert.Equal(200, r.Code);
            var t = _magasin.Type("malus_hdv")!;
            Assert.Equal((75, 20, "kamas", false), (t.GainsGardes, t.MalusCombats, t.MalusGains, t.DeBase));

            Poser("malus_hdv");
            Assert.Equal(0.75m, ServiceSanctions.FacteurPour(Perso, GainTaux.Kamas));
            Assert.Equal(1m, ServiceSanctions.FacteurPour(Perso, GainTaux.Xp));

            var types = await Api("GET", "types", "jeton-admin");
            Assert.Contains("malus_hdv", types.Json);
        }

        // ─── Le rappel à l'entrée en jeu (DP-42) ────────────────────────────────────────────

        private IReadOnlyList<string> Rappel(string langue = "fr") => ServiceSanctions.LignesDuRappel(Joueur, langue);

        [Fact]
        public void Rappel_rien_a_dire_sans_sanction_en_cours()
        {
            Assert.Empty(Rappel());
            Assert.Empty(ServiceSanctions.LignesDuRappel(0, "fr"));
        }

        [Fact]
        public void Rappel_du_muet_partout_avec_le_temps_qui_reste()
        {
            Poser("muet_partout", "Insultes");
            _maintenant = _maintenant.AddMinutes(90);
            Assert.Equal(new[] { "Rappel, sanction en cours « Muet partout » (motif : Insultes) : pas de chat, encore 22 h 30 min." }, Rappel());

            _maintenant = _maintenant.AddHours(23);   // le muet est fini : plus rien à rappeler
            Assert.Empty(Rappel());
        }

        [Fact]
        public void Rappel_du_muet_des_canaux_publics_avec_le_temps_qui_reste()
        {
            Poser("muet_public", "Flood en commerce");
            _maintenant = _maintenant.AddMinutes(15).AddSeconds(10);   // 44 min 50 s : arrondi à la minute au-dessus
            Assert.Equal(new[] { "Rappel, sanction en cours « Muet dans les canaux publics » (motif : Flood en commerce) : " +
                                 "pas de canaux publics, encore 45 min (messages privés, guilde et groupe restent ouverts)." }, Rappel());
        }

        [Fact]
        public void Rappel_du_malus_de_gains_avec_les_combats_qui_restent()
        {
            Poser("malus_gains");
            for (int i = 0; i < 3; i++) ServiceSanctions.CombatGagne(Perso);
            Assert.Equal(new[] { "Rappel, sanction en cours « XP et butin divisés par 2 » (motif : Se fait porter en donjon) : " +
                                 "gains x0,5 (XP, butin, kamas), encore 47 combat(s) gagné(s) sur 50." }, Rappel());

            for (int i = 0; i < 47; i++) ServiceSanctions.CombatGagne(Perso);
            Assert.Empty(Rappel());
        }

        [Fact]
        public void Rappel_du_malus_et_de_l_emissaire_puis_de_l_emissaire_seul()
        {
            Poser("malus_emissaire", "Porté pendant l'Émissaire");
            Assert.Equal(new[] { "Rappel, sanction en cours « XP et butin divisés par 2, et interdit du prochain Émissaire » " +
                                 "(motif : Porté pendant l'Émissaire) : gains x0,5 (XP, butin, kamas), encore 50 combat(s) gagné(s) sur 50, " +
                                 "interdit de la prochaine venue de l'Émissaire." }, Rappel());

            for (int i = 0; i < 50; i++) ServiceSanctions.CombatGagne(Perso);
            Assert.Equal(new[] { "Rappel, sanction en cours « XP et butin divisés par 2, et interdit du prochain Émissaire » " +
                                 "(motif : Porté pendant l'Émissaire) : interdit de la prochaine venue de l'Émissaire." }, Rappel());

            ServiceSanctions.EmissairePasse(Joueur);
            Assert.Empty(Rappel());
        }

        [Fact]
        public void L_entree_en_jeu_relit_les_malus_changes_dans_la_base_hors_du_service()
        {
            // D1b-253 : un malus levé et un autre posé par écriture directe en base (page SQL du panel) ; sans relecture,
            // le combat suivant usait l'ancien, encore en mémoire, et le nouveau ne finissait jamais.
            var ancien = Poser("malus_gains");
            ServiceSanctions.CombatGagne(Perso);
            using (var c = new SqliteConnection(_conexion))
            {
                c.Open();
                using var u = c.CreateCommand();
                u.CommandText = "UPDATE Sanctions SET LeveeLe = '2026-11-04T03:00:00.000Z' WHERE Id = $i;";
                u.Parameters.AddWithValue("$i", ancien.Id);
                u.ExecuteNonQuery();
            }
            var nouveau = _magasin.Ajouter(ancien with { Id = 0, CombatsRestants = 1, CombatsTotal = 3, LeveeLe = null });

            Assert.NotEmpty(Rappel());
            ServiceSanctions.CombatGagne(Perso);
            Assert.Equal(0, _magasin.Lire(nouveau.Id)!.CombatsRestants);
            Assert.Equal(49, _magasin.Lire(ancien.Id)!.CombatsRestants);
            Assert.Equal("perso 300 : Votre malus de sanction est terminé : vos gains redeviennent normaux.", _dits[^1]);
        }

        [Fact]
        public void Rappel_d_un_malus_cree_dans_le_panel()
        {
            _magasin.EnregistrerType(new TypeSanction { Code = "malus_hdv", Nom = "Malus de kamas", Niveau = 3, GainsGardes = 75,
                                                        MalusCombats = 20, MalusGains = "kamas, metiers" }, "essai");
            Poser("malus_hdv", "Arnaque à l'échange");
            Assert.Equal(new[] { "Rappel, sanction en cours « Malus de kamas » (motif : Arnaque à l'échange) : " +
                                 "gains x0,75 (kamas, XP des métiers), encore 20 combat(s) gagné(s) sur 20." }, Rappel());
        }

        [Fact]
        public void Rappel_de_tous_les_malus_actifs_dans_l_ordre_et_pas_des_sanctions_levees()
        {
            var muet = Poser("muet_partout", "Insultes");
            Poser("malus_gains");
            var leve = Poser("muet_public", "Flood");
            Assert.True(ServiceSanctions.Lever(leve.Id, "compte1", "Erreur de cible", annuler: true).Ok);

            var lignes = Rappel();
            Assert.Equal(2, lignes.Count);
            Assert.StartsWith("Rappel, sanction en cours « Muet partout »", lignes[0]);
            Assert.StartsWith("Rappel, sanction en cours « XP et butin divisés par 2 »", lignes[1]);
            Assert.DoesNotContain(lignes, l => l.Contains("Flood"));

            // Un muet du même genre levé par une autre sanction : la restriction est partie, le rappel n'en parle plus.
            var second = Poser("muet_partout", "Récidive");
            Assert.True(ServiceSanctions.Lever(second.Id, "compte1", "Excuses", annuler: false).Ok);
            Assert.True(_magasin.Lire(muet.Id)!.FinMuet > _maintenant);
            lignes = Rappel();
            Assert.Single(lignes);
            Assert.Contains("XP et butin", lignes[0]);
        }

        [Fact]
        public void Rappel_sans_magasin_de_restrictions_prend_la_fin_du_muet_de_la_sanction()
        {
            Poser("muet_public", "Flood en commerce");
            Restrictions.Actuel = null;
            _maintenant = _maintenant.AddMinutes(30);
            Assert.Contains("pas de canaux publics, encore 30 min", Rappel().Single());
        }

        [Fact]
        public void Rappel_se_tait_si_son_reglage_ou_l_avertissement_est_coupe()
        {
            Poser("malus_gains");
            Assert.Single(Rappel());
            Assert.True(_reglages.Changer(ReglagesSanctions.RappelConnexion, "false", "essai").Ok);
            Assert.Empty(Rappel());
            Assert.True(_reglages.Changer(ReglagesSanctions.RappelConnexion, "true", "essai").Ok);
            Assert.True(_reglages.Changer(ReglagesSanctions.AvertirJoueur, "false", "essai").Ok);
            Assert.Empty(Rappel());
        }

        [Fact]
        public void Rappel_dans_la_langue_du_joueur()
        {
            Poser("malus_gains", "Carried in a dungeon");
            Assert.Equal("Reminder, sanction in progress “XP et butin divisés par 2” (reason: Carried in a dungeon): " +
                         "gains x0,5 (XP, loot, kamas), 50 won fight(s) left out of 50.", Rappel("en").Single());
            Assert.StartsWith("Recordatorio, sanción en curso", Rappel("es").Single());
        }

        [Fact]
        public void Le_muet_des_canaux_publics_se_dit_comme_tel_quand_il_est_pose()
        {
            Poser("muet_public", "Flood en commerce");
            Assert.Contains("compte 3 : Sanction : Muet dans les canaux publics. Motif : Flood en commerce. Effet : pas de canaux publics pendant 1 h.", _dits);
            Poser("muet_partout", "Insultes");
            Assert.Contains("compte 3 : Sanction : Muet partout. Motif : Insultes. Effet : pas de chat pendant 1 jour(s).", _dits);
        }

        [Fact]
        public void Les_durees_s_ecrivent_en_deux_unites_au_plus()
        {
            Assert.Equal("1 jour(s)", TextesSanctions.Duree(1440, "fr"));
            Assert.Equal("2 jour(s) 3 h", TextesSanctions.Duree(2 * 1440 + 3 * 60 + 12, "fr"));
            Assert.Equal("1 h", TextesSanctions.Duree(60, "fr"));
            Assert.Equal("1 h 30 min", TextesSanctions.Duree(90, "fr"));
            Assert.Equal("12 min", TextesSanctions.Duree(12, "fr"));
            Assert.Equal("3 día(s)", TextesSanctions.Duree(3 * 1440, "es"));
        }

        [Fact]
        public void Les_textes_des_sanctions_viennent_du_fichier_et_toutes_les_cles_y_sont()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d!.FullName, "datos", TextesSanctions.Fichier))))
                foreach (string langue in new[] { "fr", "es", "en" })
                    foreach (string cle in TextesSanctions.Cles)
                        Assert.True(doc.RootElement.GetProperty(langue).TryGetProperty(cle, out var v) && v.GetString()!.Length > 0,
                                    $"{langue} : clé absente : {cle}");

            // Une phrase changée dans le fichier se lit sans rien recompiler ; une clé absente prend le repli du code.
            string essai = Path.Combine(_dossier, "textes-sanctions.json");
            File.WriteAllText(essai, "{\"fr\": {\"rappel.ligne\": \"Toujours puni : {0} ({2})\"}}");
            TextesSanctions.CheminForce = essai;
            try
            {
                Poser("malus_gains");
                Assert.Equal("Toujours puni : XP et butin divisés par 2 (gains x0,5 (XP, butin, kamas), encore 50 combat(s) gagné(s) sur 50)",
                             Rappel().Single());
                Assert.StartsWith("Toujours puni", Rappel("en").Single());   // langue absente du fichier : son français
            }
            finally { TextesSanctions.CheminForce = null; }
        }
    }
}

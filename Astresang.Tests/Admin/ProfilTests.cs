using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Admin.ProfilPublic;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>
    /// Étape D4-13 : classements (Niveau, Guildes) et profil public avec confidentialité par bloc. La preuve de la fiche :
    /// le bloc « guilde » caché à un inconnu, et le compte de test absent des classements.
    /// </summary>
    [Collection("Profil")]
    public sealed class ProfilTests : IDisposable
    {
        // Comptes : 1 le joueur du profil, 2 un inconnu, 3 son ami, 4 de sa guilde, 5 un compte de test, 6 du staff (rôle en jeu), 7 staff (rôle choisi).
        private const long Lina = 1, Inconnu = 2, Ami = 3, Guildeux = 4, Testeur = 5, Staff = 6, Staff2 = 7;
        private const long Fortune = 9876543;

        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "astresang-profil-" + Guid.NewGuid().ToString("N"));
        private readonly MagasinProfil _m;
        private readonly string _monde;

        public ProfilTests()
        {
            Directory.CreateDirectory(_dossier);
            _monde = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            string comptes = $"Data Source={Path.Combine(_dossier, "auth.db").Replace('\\', '/')};Pooling=False";
            Executer(comptes,
                // Rôle 1 = joueur : la valeur que la vraie table donne à toute inscription (D1b-183 : avec 0 ici, le test ne voyait pas
                // que « Role > 0 » mettait chaque joueur dans le staff).
                "CREATE TABLE Accounts (Id INTEGER PRIMARY KEY, Login TEXT, Role INTEGER NOT NULL DEFAULT 1, CompteTest INTEGER NOT NULL DEFAULT 0, RoleStaff INTEGER);" +
                "INSERT INTO Accounts (Id, Login, Role, CompteTest, RoleStaff) VALUES (1,'lina',1,0,NULL),(2,'inconnu',1,0,NULL),(3,'ami',1,0,NULL)," +
                "(4,'guildeux',1,0,NULL),(5,'testeur',1,1,NULL),(6,'staff',3,0,NULL),(7,'staff2',1,0,2);");
            Executer(_monde,
                "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, AccountId INTEGER NOT NULL, Name TEXT NOT NULL, Breed INTEGER, Sex INTEGER, Level INTEGER, Kamas INTEGER, Experience INTEGER);" +
                $"INSERT INTO Characters VALUES (101,1,'Lina-Essai',8,1,150,{Fortune},5000),(102,2,'Inconnu-Essai',9,0,50,10,1),(103,3,'Ami-Essai',11,0,60,10,1)," +
                "(104,4,'Guildeux-Essai',2,1,70,10,1),(105,5,'Testeur-Essai',8,0,200,10,9),(106,6,'Staffeux-Essai',1,0,199,10,9),(107,7,'Moderateur-Essai',1,0,198,10,9)," +
                "(108,1,'Lina-Deux',3,1,150,10,4000);" +
                "CREATE TABLE Guilds (Id INTEGER PRIMARY KEY, Name TEXT, Level INTEGER, Experience INTEGER, GuildKamas INTEGER);" +
                $"INSERT INTO Guilds VALUES (1,'Les Veilleurs',12,100,{Fortune}),(2,'Guilde des Testeurs',50,999,0);" +
                "CREATE TABLE GuildMembers (CharacterId INTEGER PRIMARY KEY, GuildId INTEGER, Rank INTEGER);" +
                "INSERT INTO GuildMembers VALUES (101,1,1),(104,1,2),(105,1,3),(106,2,1);" +
                "CREATE TABLE CharacterItems (Id INTEGER PRIMARY KEY, CharacterId INTEGER, Uid INTEGER, Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);" +
                "INSERT INTO CharacterItems VALUES (1,101,1,694,1,6,'[]'),(2,101,2,739,1,7,'[]'),(3,101,3,7754,5,63,'[]');" +
                "CREATE TABLE CharacterAchievements (CharacterId INTEGER, AchievementId INTEGER, Claimed INTEGER);" +
                "INSERT INTO CharacterAchievements VALUES (101,1,1),(101,2,1),(101,3,0);" +
                "CREATE TABLE ContactsSociaux (Compte INTEGER NOT NULL, Cible INTEGER NOT NULL, Genre INTEGER NOT NULL, AjouteLe TEXT NOT NULL, PRIMARY KEY (Compte, Cible, Genre));" +
                "INSERT INTO ContactsSociaux VALUES (1,3,1,'x'),(2,1,1,'x');");   // Lina a l'ami en ami ; l'inconnu a ajouté Lina (ça ne fait pas de lui son ami)
            _m = new MagasinProfil(_monde, comptes, gid => gid == 694 ? "Coiffe d'essai" : gid == 739 ? "Cape d'essai" : "");
            ServiceProfil.Magasin = _m;
            ServiceProfil.Defaut = b => ReglagesProfil.DefautsDeDepart[b];
        }

        public void Dispose()
        {
            ServiceProfil.Magasin = null;
            ServiceProfil.Defaut = ReglagesProfil.Defaut;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, true); } catch (IOException) { }
        }

        private static void Executer(string connexion, string sql)
        {
            using var c = new SqliteConnection(connexion);
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = sql;
            q.ExecuteNonQuery();
        }

        private static JsonElement Json(object? o)
        {
            Assert.NotNull(o);
            return JsonDocument.Parse(JsonSerializer.Serialize(o, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })).RootElement;
        }

        private JsonElement Vue(long visiteur, bool commeInconnu = false) => Json(ServiceProfil.Vue(_m, "Lina-Essai", visiteur, commeInconnu));

        // ─── La preuve de la fiche ──────────────────────────────────────────────────────────

        [Fact]
        public void Preuve_le_bloc_guilde_regle_sur_amis_est_cache_a_un_inconnu()
        {
            Assert.Equal("Les Veilleurs", Vue(Inconnu).GetProperty("guilde").GetProperty("nom").GetString());   // par défaut : tout le monde

            Assert.True(_m.Changer(Lina, 101, BlocsProfil.Guilde, Audiences.Amis));

            var inconnu = Vue(Inconnu);
            Assert.Equal("inconnu", inconnu.GetProperty("relation").GetString());
            Assert.Equal(JsonValueKind.Null, inconnu.GetProperty("guilde").ValueKind);
            Assert.Contains("guilde", inconnu.GetProperty("caches").EnumerateArray().Select(x => x.GetString()));
            Assert.DoesNotContain("Veilleurs", inconnu.GetRawText());
            Assert.Equal(JsonValueKind.Null, inconnu.GetProperty("audiences").ValueKind);   // ses réglages ne se montrent qu'à lui
            Assert.Equal(JsonValueKind.Null, Json(ServiceProfil.Vue(_m, "Lina-Essai", 0)).GetProperty("guilde").ValueKind);   // pas connecté

            var ami = Vue(Ami);
            Assert.Equal("ami", ami.GetProperty("relation").GetString());
            Assert.Equal("Les Veilleurs", ami.GetProperty("guilde").GetProperty("nom").GetString());

            Assert.Equal("guilde", Vue(Guildeux).GetProperty("relation").GetString());
            Assert.Equal(JsonValueKind.Null, Vue(Guildeux).GetProperty("guilde").ValueKind);   // « amis » : pas la guilde

            var soi = Vue(Lina);
            Assert.True(soi.GetProperty("proprietaire").GetBoolean());
            Assert.Equal("Les Veilleurs", soi.GetProperty("guilde").GetProperty("nom").GetString());
            Assert.Equal("amis", soi.GetProperty("audiences").GetProperty("guilde").GetString());
            Assert.Equal(JsonValueKind.Null, Vue(Lina, commeInconnu: true).GetProperty("guilde").ValueKind);   // « voir comme un inconnu »
        }

        [Fact]
        public void Preuve_le_compte_de_test_et_le_staff_sont_absents_des_classements()
        {
            var niveau = _m.ClassementNiveau(100, ServiceProfil.Defaut);
            Assert.DoesNotContain(niveau, l => l.Nom is "Testeur-Essai" or "Staffeux-Essai" or "Moderateur-Essai");
            Assert.Equal(new[] { "Lina-Essai", "Lina-Deux", "Guildeux-Essai", "Ami-Essai", "Inconnu-Essai" }, niveau.Select(l => l.Nom));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, niveau.Select(l => l.Rang));

            var guildes = _m.ClassementGuildes(100);
            Assert.Single(guildes);   // la guilde du test et du staff n'a aucun membre qui compte
            Assert.Equal("Les Veilleurs", guildes[0].Nom);
            Assert.Equal(2, guildes[0].Membres);   // Lina et Guildeux, pas le compte de test

            Assert.Null(ServiceProfil.Vue(_m, "Testeur-Essai", Inconnu));   // ni profil public
            Assert.Null(ServiceProfil.Vue(_m, "Staffeux-Essai", Inconnu));
            Assert.Null(ServiceProfil.Vue(_m, "Moderateur-Essai", Inconnu));
            Assert.Null(ServiceProfil.Vue(_m, "Personne-De-Ce-Nom", Inconnu));
        }

        [Fact]
        public void Un_joueur_au_role_1_comme_a_l_inscription_n_est_pas_du_staff()
        {
            // D1b-183 : un ami inscrit par le site a Role = 1 ; il était compté dans le staff (« Role > 0 »), donc absent des
            // classements et sans profil public (« compte de test ou de l'équipe »).
            Assert.DoesNotContain(Lina, _m.ComptesDuStaff());
            Assert.Contains(Staff, _m.ComptesDuStaff());
            Assert.Contains(Staff2, _m.ComptesDuStaff());
            Assert.False(ServiceProfil.Cache(_m, Lina));
            Assert.NotNull(ServiceProfil.Vue(_m, "Lina-Essai", Inconnu));
        }

        // ─── Le reste ───────────────────────────────────────────────────────────────────────

        [Fact]
        public void La_fortune_n_apparait_jamais_meme_pour_le_proprietaire()
        {
            foreach (long v in new[] { Lina, Ami, Inconnu, 0L })
            {
                string json = Vue(v).GetRawText();
                Assert.DoesNotContain(Fortune.ToString(), json);
                Assert.DoesNotContain("kamas", json, StringComparison.OrdinalIgnoreCase);
            }
            string tout = JsonSerializer.Serialize(new object[] { _m.ClassementNiveau(100, ServiceProfil.Defaut), _m.ClassementGuildes(100), ServiceProfil.Miens(_m, Lina) });
            Assert.DoesNotContain(Fortune.ToString(), tout);
            Assert.DoesNotContain("kamas", tout, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Par_defaut_classe_niveau_et_guilde_pour_tous_equipement_et_succes_pour_les_amis()
        {
            var inconnu = Vue(Inconnu);
            Assert.Equal(150, inconnu.GetProperty("personnage").GetProperty("niveau").GetInt32());
            Assert.Equal(8, inconnu.GetProperty("personnage").GetProperty("classe").GetInt32());
            Assert.Equal(JsonValueKind.Null, inconnu.GetProperty("equipement").ValueKind);
            Assert.Equal(JsonValueKind.Null, inconnu.GetProperty("succes").ValueKind);
            Assert.Equal(new[] { "equipement", "succes" }, inconnu.GetProperty("caches").EnumerateArray().Select(x => x.GetString()));

            var ami = Vue(Ami);
            var objets = ami.GetProperty("equipement").EnumerateArray().ToList();
            Assert.Equal(2, objets.Count);   // l'objet du sac (place 63) n'est pas porté
            Assert.Equal("Coiffe d'essai", objets[0].GetProperty("nom").GetString());
            Assert.Equal(3, ami.GetProperty("succes").GetProperty("nombre").GetInt32());
            Assert.Empty(ami.GetProperty("caches").EnumerateArray());
        }

        [Fact]
        public void Guilde_laisse_voir_la_guilde_et_les_amis_personne_cache_a_tous_sauf_au_proprietaire()
        {
            _m.Changer(Lina, 101, BlocsProfil.Equipement, Audiences.Guilde);
            Assert.NotEqual(JsonValueKind.Null, Vue(Guildeux).GetProperty("equipement").ValueKind);
            Assert.NotEqual(JsonValueKind.Null, Vue(Ami).GetProperty("equipement").ValueKind);
            Assert.Equal(JsonValueKind.Null, Vue(Inconnu).GetProperty("equipement").ValueKind);

            _m.Changer(Lina, 101, BlocsProfil.Personnage, Audiences.Personne);
            Assert.Equal(JsonValueKind.Null, Vue(Ami).GetProperty("personnage").ValueKind);
            Assert.Equal("Lina-Essai", Vue(Inconnu).GetProperty("nom").GetString());   // le nom reste : c'est l'adresse du profil
            Assert.NotEqual(JsonValueKind.Null, Vue(Lina).GetProperty("personnage").ValueKind);
        }

        [Fact]
        public void Un_ennemi_n_est_pas_un_ami_et_ajouter_quelqu_un_ne_fait_pas_de_lui_son_ami()
        {
            Assert.False(_m.EstAmi(Lina, Inconnu));   // l'inconnu a Lina dans ses amis : ça ne lui ouvre rien
            Assert.True(_m.EstAmi(Lina, Ami));
            Executer(_monde, "INSERT INTO ContactsSociaux VALUES (1,3,2,'x');");
            Assert.False(_m.EstAmi(Lina, Ami));
        }

        [Fact]
        public void La_guilde_du_classement_suit_le_reglage_du_joueur()
        {
            Assert.Equal("Les Veilleurs", _m.ClassementNiveau(100, ServiceProfil.Defaut).First(l => l.Nom == "Lina-Essai").Guilde);
            _m.Changer(Lina, 101, BlocsProfil.Guilde, Audiences.Guilde);
            Assert.Null(_m.ClassementNiveau(100, ServiceProfil.Defaut).First(l => l.Nom == "Lina-Essai").Guilde);
            Assert.Equal("Les Veilleurs", _m.ClassementNiveau(100, ServiceProfil.Defaut).First(l => l.Nom == "Guildeux-Essai").Guilde);
            Assert.Equal(2, _m.ClassementNiveau(2, ServiceProfil.Defaut).Count);
        }

        [Fact]
        public void On_ne_regle_que_ses_propres_personnages_et_des_blocs_qui_existent()
        {
            Assert.False(_m.Changer(Inconnu, 101, BlocsProfil.Guilde, Audiences.Personne));
            Assert.False(_m.Changer(Lina, 101, "kamas", Audiences.Tous));
            Assert.False(_m.Changer(Lina, 101, BlocsProfil.Guilde, "monde"));
            Assert.True(_m.Changer(Lina, 108, BlocsProfil.Succes, Audiences.Tous));
            Assert.Equal("tous", _m.AudiencesDe(108, ServiceProfil.Defaut)[BlocsProfil.Succes]);
            Assert.Equal("amis", _m.AudiencesDe(101, ServiceProfil.Defaut)[BlocsProfil.Succes]);   // l'autre personnage ne change pas
        }

        [Fact]
        public void Les_routes_du_site()
        {
            var r = RoutesProfil.Repondre("GET", "classements/niveau", "max=2", "", 0);
            Assert.Equal(200, r.Code);
            Assert.Equal(2, JsonDocument.Parse(r.Json).RootElement.GetProperty("lignes").GetArrayLength());
            Assert.DoesNotContain("Testeur", RoutesProfil.Repondre("GET", "classements/niveau", "", "", 0).Json);
            Assert.Contains("Les Veilleurs", RoutesProfil.Repondre("GET", "classements/guildes", "", "", 0).Json);

            Assert.Equal(404, RoutesProfil.Repondre("GET", "profil/public/Testeur-Essai", "", "", 0).Code);
            Assert.Equal(200, RoutesProfil.Repondre("GET", "profil/public/lina-essai", "", "", 0).Code);   // sans tenir compte des majuscules

            Assert.Equal(401, RoutesProfil.Repondre("GET", "profil/miens", "", "", 0).Code);
            var miens = JsonDocument.Parse(RoutesProfil.Repondre("GET", "profil/miens", "", "", Lina).Json).RootElement;
            Assert.Equal(2, miens.GetProperty("personnages").GetArrayLength());

            var poste = RoutesProfil.Repondre("POST", "profil/confidentialite", "", "{\"personnage\":101,\"bloc\":\"guilde\",\"audience\":\"personne\"}", Lina);
            Assert.Equal(200, poste.Code);
            var vu = JsonDocument.Parse(RoutesProfil.Repondre("GET", "profil/public/Lina-Essai", "", "", Inconnu).Json).RootElement;
            Assert.Equal(JsonValueKind.Null, vu.GetProperty("guilde").ValueKind);
            Assert.Equal(404, RoutesProfil.Repondre("POST", "profil/confidentialite", "", "{\"personnage\":101,\"bloc\":\"guilde\",\"audience\":\"tous\"}", Inconnu).Code);
            Assert.Equal(400, RoutesProfil.Repondre("POST", "profil/confidentialite", "", "{\"personnage\":101,\"bloc\":\"kamas\",\"audience\":\"tous\"}", Lina).Code);
            Assert.Equal(404, RoutesProfil.Repondre("GET", "profil/autre", "", "", 0).Code);

            ServiceProfil.Magasin = null;
            Assert.Equal(503, RoutesProfil.Repondre("GET", "classements/niveau", "", "", 0).Code);
        }

        [Fact]
        public void Le_mod_recoit_l_adresse_du_profil_sur_le_site()
        {
            var (actif, adresse) = ModuleProfil.PourLeModBrut();
            Assert.True(actif);
            Assert.EndsWith("/profil/", adresse);
            Assert.StartsWith("http", adresse);
            Assert.True(RoutesProfil.Concerne("classements/niveau") && RoutesProfil.Concerne("profil/public/x") && !RoutesProfil.Concerne("compte"));
        }

        [Fact]
        public void Le_mod_ouvre_le_profil_du_site_seulement_si_le_serveur_le_dit()
        {
            var r = AstresangFix.Astresang.ReglagesVoirProfil.Lire("{\"actif\":true,\"adresse\":\"https://127.0.0.1:8891/profil/\"}");
            Assert.Equal("https://127.0.0.1:8891/profil/Lina-Essai", r.AdresseDe("Lina-Essai"));
            Assert.Equal("https://127.0.0.1:8891/profil/Nom%20Bizarre%2F..", r.AdresseDe("Nom Bizarre/.."));
            Assert.Null(r.AdresseDe(""));
            Assert.Null(AstresangFix.Astresang.ReglagesVoirProfil.Lire(null).AdresseDe("Lina-Essai"));                          // serveur muet : geste du jeu
            Assert.Null(AstresangFix.Astresang.ReglagesVoirProfil.Lire("{\"actif\":false,\"adresse\":\"https://x/profil/\"}").AdresseDe("Lina"));
            Assert.Null(AstresangFix.Astresang.ReglagesVoirProfil.Lire("{\"actif\":true,\"adresse\":\"javascript:alert(1)\"}").AdresseDe("Lina"));
            Assert.Equal(ModuleProfil.Sujet, AstresangFix.Astresang.ReglagesVoirProfil.Sujet);
        }

        /// <summary>
        /// La preuve sur le vrai site (essai de l'étape, pas la suite normale) : avec <c>ASTRESANG_PREUVE_PROFIL</c> = un dossier, écrit
        /// les réponses des vraies routes (ce scénario : guilde réglée sur « amis ») ; un petit serveur d'essai les rend au vrai site,
        /// que Chrome sans fenêtre regarde (developpement\D4-13-…\essais).
        /// </summary>
        [Fact]
        public void Preuve_reponses_des_vraies_routes_pour_le_site()
        {
            string? dossier = Environment.GetEnvironmentVariable("ASTRESANG_PREUVE_PROFIL");
            if (string.IsNullOrWhiteSpace(dossier)) return;
            Directory.CreateDirectory(dossier);
            Assert.Equal(200, RoutesProfil.Repondre("POST", "profil/confidentialite", "", "{\"personnage\":101,\"bloc\":\"guilde\",\"audience\":\"amis\"}", Lina).Code);
            void Ecrire(string nom, Astresang.Server.Admin.Socle.ReponseAdmin r) =>
                File.WriteAllText(Path.Combine(dossier, nom + ".json"), JsonSerializer.Serialize(new { code = r.Code, json = JsonDocument.Parse(r.Json).RootElement }));
            Ecrire("classements-niveau", RoutesProfil.Repondre("GET", "classements/niveau", "", "", 0));
            Ecrire("classements-guildes", RoutesProfil.Repondre("GET", "classements/guildes", "", "", 0));
            Ecrire("profil-Lina-Essai-anonyme", RoutesProfil.Repondre("GET", "profil/public/Lina-Essai", "", "", 0));
            Ecrire("profil-Lina-Essai-inconnu", RoutesProfil.Repondre("GET", "profil/public/Lina-Essai", "", "", Inconnu));
            Ecrire("profil-Lina-Essai-ami", RoutesProfil.Repondre("GET", "profil/public/Lina-Essai", "", "", Ami));
            Ecrire("profil-Lina-Essai-proprietaire", RoutesProfil.Repondre("GET", "profil/public/Lina-Essai", "", "", Lina));
            Ecrire("profil-Lina-Essai-comme-inconnu", RoutesProfil.Repondre("GET", "profil/public/Lina-Essai", "comme=inconnu", "", Lina));
            Ecrire("profil-Testeur-Essai-anonyme", RoutesProfil.Repondre("GET", "profil/public/Testeur-Essai", "", "", 0));
            Ecrire("miens-lina", RoutesProfil.Repondre("GET", "profil/miens", "", "", Lina));
        }
    }
}

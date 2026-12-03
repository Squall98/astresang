using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Ajouts.Prereglages;
using Astresang.Server.Ajouts.RechercheDonjon;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-98 : les défauts vus à l'écran par le bot (D1a-78, morceau 3).
    /// </summary>
    [Collection("Prereglages")]
    public sealed class DefautsVusEcranTests : IDisposable
    {
        private readonly string _dossier = Path.Combine(Path.GetTempPath(), "d1b98-" + Guid.NewGuid().ToString("N"));

        public DefautsVusEcranTests() => Directory.CreateDirectory(_dossier);

        public void Dispose()
        {
            NomsDonjons.CheminForce = null;
            NomsDonjons.TexteForce = null;
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dossier, recursive: true); } catch (IOException) { }
        }

        // ── 1. Nom du donjon dans la langue du joueur ──

        private static DungeonManager.Dungeon Chadalid() => new() { Id = 90, Name = "Cripta de Chadalid" };

        [Fact]
        public void Le_nom_du_donjon_vient_du_texte_du_client_dans_la_langue_du_joueur()
        {
            string f = Path.Combine(_dossier, "noms.json");
            File.WriteAllText(f, "{\"cles\": {\"90\": 4242}}");
            NomsDonjons.CheminForce = f;
            NomsDonjons.TexteForce = (cle, langue) => cle == 4242 && langue == "fr" ? "Crypte de Kardorim" : "";

            Assert.Equal("Crypte de Kardorim", NomsDonjons.Nom(Chadalid(), "fr"));
            Assert.Equal("Crypte de Kardorim", NomsDonjons.Nom(Chadalid(), null));       // pas de langue : français
            Assert.Equal("Cripta de Chadalid", NomsDonjons.Nom(Chadalid(), "es"));       // texte absent : repli
            Assert.Equal("Bouftou", NomsDonjons.Nom(new DungeonManager.Dungeon { Id = 1, Name = "Bouftou" }, "fr")); // pas de clé
            Assert.Equal(4242, NomsDonjons.Cle(90));
        }

        [Fact]
        public void Sans_fichier_le_nom_reste_celui_des_donnees()
        {
            NomsDonjons.CheminForce = Path.Combine(_dossier, "absent.json");
            Assert.Equal("Cripta de Chadalid", NomsDonjons.Nom(Chadalid(), "fr"));
        }

        [Fact]
        public void Le_fichier_des_noms_couvre_les_187_donjons()
        {
            string? datos = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "datos", NomsDonjons.Fichier))) { datos = Path.Combine(d.FullName, "datos"); break; }
            Assert.NotNull(datos);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(datos!, NomsDonjons.Fichier)));
            using var donjons = JsonDocument.Parse(File.ReadAllText(Path.Combine(datos!, "dungeons.json")));
            var cles = doc.RootElement.GetProperty("cles");
            foreach (var d in donjons.RootElement.EnumerateObject())
                Assert.True(cles.TryGetProperty(d.Name, out var k) && k.GetInt64() > 0, $"donjon {d.Name} sans clé");
            Assert.Equal("Crypte de Kardorim", doc.RootElement.GetProperty("fr").GetProperty("90").GetString());
        }

        // ── 4. Préréglages : choisir un ensemble dans la fiche ──

        [Fact]
        public void Choisir_un_ensemble_repond_ihz_avec_l_ensemble()
        {
            Assert.Equal("iin", ServicePrereglages.Choisir);
            Assert.Single(ServicePrereglages.Routes, r => r.Op == "iin");

            var p = new Prereglage("uuid-c", 1, "Terre", 3, Array.Empty<ObjetPrereglage>(), DateTime.UtcNow, 0);
            var champs = ProtoMessage.Parse(ServicePrereglages.ReponseChoix(p, null)).Fields.ToList();
            Assert.Equal(1UL, (ulong)champs.Single(f => f.FieldNumber == 1).VarIntValue);   // réussi
            var ihr = ProtoMessage.Parse(champs.Single(f => f.FieldNumber == 4).BytesValue).Fields;
            Assert.Equal("uuid-c", Encoding.UTF8.GetString(ihr.Single(f => f.FieldNumber == 10).BytesValue));
            Assert.Empty(ServicePrereglages.ReponseChoix(null, null));                       // échec : f1 = 0
        }

        // ── 5. Coffre de guilde : la phrase de l'onglet modifié ──

        [Fact]
        public void L_onglet_modifie_a_sa_phrase_avec_son_nom_ou_son_numero()
        {
            Assert.Equal("Onglet 1 du coffre modifié.", Server.Ajouts.CoffreGuilde.CoffreGuilde.TexteModifie("fr", 1, "Ressources"));
            Assert.Equal("Pestaña 2 del cofre modificada.", Server.Ajouts.CoffreGuilde.CoffreGuilde.TexteModifie("es", 2, "  "));
        }

        // ── 8. Tout fusionner : « arrêt » une seule fois ──

        [Fact]
        public void La_fin_de_tout_fusionner_ne_double_pas_arret()
        {
            Assert.Equal(", arrêt : Dommages a baissé.", WorkshopHandler.FinDuJournal("arrêt : Dommages a baissé"));
            Assert.Equal(", arrêt : maximum atteint.", WorkshopHandler.FinDuJournal("maximum atteint"));
            Assert.Equal(".", WorkshopHandler.FinDuJournal(null));
        }

        // ── 6. Piles identiques regroupées ──

        private string Base()
        {
            string cs = $"Data Source={Path.Combine(_dossier, "world.db").Replace('\\', '/')};Pooling=False";
            using var c = new SqliteConnection(cs);
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE CharacterItems (CharacterId INTEGER, Uid INTEGER PRIMARY KEY, Gid INTEGER, Quantity INTEGER, Position INTEGER, Effects TEXT);" +
                              "INSERT INTO CharacterItems VALUES (7, 100, 289, 4, 63, '[]');" +
                              "INSERT INTO CharacterItems VALUES (7, 101, 289, 9, 63, '[]');" +
                              "INSERT INTO CharacterItems VALUES (7, 102, 2414, 1, 63, '[{\"e\":125,\"v\":10}]');" +
                              "INSERT INTO CharacterItems VALUES (7, 103, 2414, 1, 6, '[{\"e\":125,\"v\":12}]');" +
                              "INSERT INTO CharacterItems VALUES (8, 104, 289, 1, 63, '[]');";
            cmd.ExecuteNonQuery();
            return cs;
        }

        [Fact]
        public void Un_objet_identique_rejoint_la_pile_du_sac()
        {
            string cs = Base();
            Assert.Equal(100, RegroupementPiles.PileDe(cs, 7, 289, ""));                       // vide = « [] »
            Assert.Equal(14, RegroupementPiles.Ajouter(cs, 7, 100, 10));
            Assert.Equal(102, RegroupementPiles.PileDe(cs, 7, 2414, "[{\"e\":125,\"v\":10}]"));
            Assert.Equal(0, RegroupementPiles.PileDe(cs, 7, 2414, "[{\"e\":125,\"v\":12}]"));  // porté (6), pas dans le sac
            Assert.Equal(0, RegroupementPiles.PileDe(cs, 7, 2414, "[{\"e\":125,\"v\":11}]"));  // autres effets
            Assert.Equal(0, RegroupementPiles.PileDe(cs, 7, 1568, "[]"));                     // pas de pile
            Assert.Equal(-1, RegroupementPiles.Ajouter(cs, 7, 104, 1));                       // pile d'un autre personnage
            Assert.Equal(-1, RegroupementPiles.Ajouter(cs, 7, 103, 1));                       // objet porté
            Assert.True(RegroupementPiles.MemesEffets(null, "[]"));
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text;
using Astresang.Server;
using Astresang.Server.Ajouts.Tenues;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Étape D1b-05 : les tenues de la fenêtre Cosmétique (enregistrer, dupliquer, renommer, porter).</summary>
    [Collection("Tenues")]
    public sealed class TenuesTests : IDisposable
    {
        private const long Perso = 990_005_001;

        public TenuesTests()
        {
            Wardrobe.Initialize();
            Nettoyer();
        }

        public void Dispose() => Nettoyer();

        // ─── Étape D1b-60 : suppression, corps, tête, attente ─────────────────

        [Fact]
        public void D1b133_un_titre_ou_un_ornement_non_possede_est_ote()
        {
            long[] titres = { 5, 9 }, ornements = { 14 };
            Assert.Equal((5, 14), ServiceTenues.SeulementPossedes(5, 14, titres, ornements, true, true));
            Assert.Equal((0, 14), ServiceTenues.SeulementPossedes(77, 14, titres, ornements, true, true));
            Assert.Equal((5, 0), ServiceTenues.SeulementPossedes(5, 176, titres, ornements, true, true));
            Assert.Equal((0, 0), ServiceTenues.SeulementPossedes(0, 0, titres, ornements, true, true));
            // Catalogue illisible : on ne sait pas, on ne retire rien.
            Assert.Equal((77, 176), ServiceTenues.SeulementPossedes(77, 176, titres, ornements, false, false));
            Assert.Equal("true", new ReglagesTenues().Declarer().Single(r => r.Cle == ReglagesTenues.OterNonPossedes).Defaut);
        }

        [Fact]
        public void D1b133_chaque_visage_rare_existe_pour_les_deux_sexes_de_sa_classe()
        {
            // INV-137/140 : le déblocage « des deux sexes » est deux têtes, une par sexe, pas une tête commune.
            using var doc = JsonDocument.Parse(File.ReadAllText(Astresang.Launcher.Paths.HeadsJson));
            var rares = doc.RootElement.GetProperty("heads").EnumerateObject()
                .Where(h => h.Value.GetProperty("creation").GetInt32() == 0)
                .Select(h => (Id: int.Parse(h.Name), Classe: h.Value.GetProperty("breed").GetInt32(),
                              Sexe: h.Value.GetProperty("gender").GetInt32())).ToList();
            Assert.NotEmpty(rares);
            foreach (var parClasse in rares.GroupBy(h => h.Classe))
            {
                Assert.Equal(new[] { 0, 1 }, parClasse.Select(h => h.Sexe).OrderBy(s => s));
                foreach (var h in parClasse)
                {
                    Assert.True(HeadTable.IsValidFor(h.Id, h.Classe, h.Sexe));
                    Assert.False(HeadTable.IsValidFor(h.Id, h.Classe, 1 - h.Sexe));
                }
            }
        }

        [Fact]
        public void La_suppression_repond_par_lxl_par_defaut()
        {
            // Lu dans le client : lxl { f1: succès } retire la tuile notée à l'envoi de lyr.
            Assert.Equal(13, ServiceTenues.GenreSuppression);
            Assert.Equal("lxl", ServiceTenues.ReponseSuppression);
            Assert.Equal("13", new ReglagesTenues().Declarer()
                .Single(r => r.Cle == ReglagesTenues.ReponseSuppression).Defaut);
        }

        [Fact]
        public void Les_trois_choix_de_la_fenetre_ont_leur_route_et_leur_reponse()
        {
            var routes = new RoutesTenues().Messages().Select(r => r.Type).ToList();
            foreach (var m in new[] { "lyo", "lwl", "lwu", "lyr" }) Assert.Contains(m, routes);
            Assert.Equal(("lyz", 1), ServiceTenues.ReponseDe("lyo"));
            Assert.Equal(("lye", 2), ServiceTenues.ReponseDe("lwl"));
            Assert.Equal(("lwn", 2), ServiceTenues.ReponseDe("lwu"));
            Assert.Equal(2, ServiceTenues.ChampValeur("lyo"));   // lyo { f1: string, f2: corps }
            Assert.Equal(1, ServiceTenues.ChampValeur("lwl"));
            Assert.Equal(1, ServiceTenues.ChampValeur("lwu"));
        }

        [Fact]
        public void Corps_tete_et_attente_vont_dans_la_tenue_portee_a_la_sauvegarde()
        {
            MagasinTenues.Assurer(Perso, "uuid-premiere");
            Assert.True(ServiceTenues.Noter(Perso, "lwl", 396));
            Assert.True(ServiceTenues.Noter(Perso, "lwu", 3));
            Assert.True(ServiceTenues.Noter(Perso, "lyo", 66));
            Assert.True(ServiceTenues.Noter(Perso, "lwl", 163));   // le dernier choix compte
            Assert.False(ServiceTenues.Noter(Perso, "lwl", -5));    // hors bornes : refusé
            Assert.False(ServiceTenues.Noter(Perso, "lwl", ServiceTenues.ValeurMaximum + 1L));

            // Rien d'écrit avant Sauvegarder.
            Assert.Equal(0, MagasinTenues.Une(Perso, "uuid-premiere")!.Tete);

            Assert.True(ServiceTenues.AppliquerBrouillon(Perso, "uuid-premiere"));
            var t = MagasinTenues.Une(Perso, "uuid-premiere")!;
            Assert.Equal((66, 163, 3), (t.Icone, t.Tete, t.Attente));
            Assert.False(ServiceTenues.AppliquerBrouillon(Perso, "uuid-premiere"));   // déjà appliqué

            // Un choix seul ne touche pas les deux autres.
            ServiceTenues.Noter(Perso, "lwu", 25);
            ServiceTenues.AppliquerBrouillon(Perso, "uuid-premiere");
            t = MagasinTenues.Une(Perso, "uuid-premiere")!;
            Assert.Equal((66, 163, 25), (t.Icone, t.Tete, t.Attente));
        }

        [Fact]
        public void Porter_une_autre_tenue_oublie_les_choix_pas_sauvegardes()
        {
            MagasinTenues.Assurer(Perso, "uuid-premiere");
            MagasinTenues.Creer(Perso, "uuid-2", "Deux", Array.Empty<Wardrobe.Worn>(), 0, 0);
            ServiceTenues.Noter(Perso, "lwl", 396);
            Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-2", 0).Result);
            Assert.False(ServiceTenues.AppliquerBrouillon(Perso, "uuid-2"));
            Assert.Equal(0, MagasinTenues.Une(Perso, "uuid-2")!.Tete);
        }

        [Fact]
        public void Dupliquer_garde_corps_tete_et_attente()
        {
            var source = MagasinTenues.Creer(Perso, "uuid-src", "Source", Array.Empty<Wardrobe.Worn>(), 0, 0, 66, 396, 3);
            Assert.Equal((66, 396, 3), (source.Icone, source.Tete, source.Attente));
            Assert.True(MagasinTenues.Choisir(Perso, "uuid-src", null, 0, null));   // 0 = remis « pas choisi »
            Assert.Equal((66, 0, 3), (MagasinTenues.Une(Perso, "uuid-src")!.Icone, MagasinTenues.Une(Perso, "uuid-src")!.Tete,
                                      MagasinTenues.Une(Perso, "uuid-src")!.Attente));
            Assert.False(MagasinTenues.Choisir(Perso + 1, "uuid-src", 1, 1, 1));   // pas à lui
        }

        [Fact]
        public void Le_bloc_porte_corps_tete_et_attente_sinon_la_tete_du_personnage()
        {
            var perso = new DatabaseManager.DbCharacter { Id = Perso, Breed = 11, Sex = 0, Level = 200, HeadId = 169, Name = "Essai" };
            long Champ(byte[] b, int n) => ProtoMessage.Parse(b).Fields.First(f => f.FieldNumber == n && f.WireType == 0).VarIntValue;

            var choisie = MagasinTenues.Creer(Perso, "uuid-choix", "Choix", Array.Empty<Wardrobe.Worn>(), 0, 0, 66, 396, 3);
            var b = ConnectionProtocol.StoredOutfitBody(perso, choisie);
            Assert.Equal(66, Champ(b, 5));
            Assert.Equal(396, Champ(b, 11));
            Assert.Equal(3, Champ(b, 8));
            Assert.Equal(1, Champ(b, 15));

            // Sans choix : la tête du personnage (plus son niveau), et l'attente de repli 25.
            var vide = MagasinTenues.Creer(Perso, "uuid-vide", "Vide", Array.Empty<Wardrobe.Worn>(), 0, 0);
            b = ConnectionProtocol.StoredOutfitBody(perso, vide);
            Assert.Equal(169, Champ(b, 11));
            Assert.Equal(25, Champ(b, 8));
        }

        // ─── Étape D1b-79 : la tête choisie change aussi la tête sur la carte ──────

        /// <summary>Un Sacrieur (classe 11), garçon, tête 161 ; 396 et 163 sont aussi à lui, 421 non (classe 17).</summary>
        private static DatabaseManager.DbCharacter Sacrieur(int tete = 161)
            => new() { Id = Perso, Breed = 11, Sex = 0, Level = 200, HeadId = tete, Name = "Essai" };

        private static Tenue AvecTete(int tete)
            => new("u", Perso, "T", Array.Empty<Wardrobe.Worn>(), 0, 0, DateTime.UtcNow, 0, 0, tete, 0);

        [Fact]
        public void Le_reglage_tete_sur_carte_est_oui_par_defaut()
        {
            var r = new ReglagesTenues().Declarer().Single(x => x.Cle == ReglagesTenues.TeteSurCarte);
            Assert.Equal("true", r.Defaut);
            Assert.True(ServiceTenues.TeteSurCarteParDefaut);
        }

        [Fact]
        public void Seule_une_tete_de_sa_classe_et_de_son_sexe_passe_sur_la_carte()
        {
            var perso = Sacrieur();
            Assert.Equal(396, ServiceTenues.TeteACopier(perso, AvecTete(396), actif: true));
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(396), actif: false));   // réglage coupé
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(0), actif: true));      // pas choisie
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(161), actif: true));    // déjà la sienne
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(421), actif: true));    // autre classe
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(169), actif: true));    // autre sexe
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(999_999), actif: true)); // inconnue
        }

        // ─── Étape D1b-93 : les têtes 600 et plus passent sur la carte ──────────

        [Fact]
        public void Une_tete_600_et_plus_de_sa_classe_et_de_son_sexe_passe_sur_la_carte()
        {
            // heads.json : 620 = Sacrieur garçon, 621 = Sacrieur fille, 632 = Huppermage garçon (classe 17) ; aucune de création.
            var t620 = HeadTable.Find(620);
            Assert.NotNull(t620);
            Assert.False(t620!.Creation);
            Assert.Equal((11, 0), (t620.Breed, t620.Gender));
            Assert.False(HeadTable.IsValidAtCreation(620, 11, 0));   // l'écran de création ne la propose pas
            Assert.True(HeadTable.IsValidFor(620, 11, 0));

            var perso = Sacrieur();
            Assert.Equal(620, ServiceTenues.TeteACopier(perso, AvecTete(620), actif: true));   // valable : acceptée
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(620), actif: false));         // réglage coupé
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(632), actif: true));          // hors classe : refusée
            Assert.Null(ServiceTenues.TeteACopier(perso, AvecTete(621), actif: true));          // autre sexe : refusée
            Assert.False(HeadTable.IsValidFor(632, 11, 0));
            Assert.False(HeadTable.IsValidFor(0, 11, 0));
            Assert.False(HeadTable.IsValidFor(999_999, 11, 0));
        }

        [Fact]
        public void Toutes_les_tetes_600_et_plus_ne_vont_qu_a_leur_classe_et_leur_sexe()
        {
            for (int id = 600; id < 638; id++)
            {
                var h = HeadTable.Find(id);
                Assert.NotNull(h);
                int autreClasse = h!.Breed == 1 ? 2 : 1;
                Assert.True(HeadTable.IsValidFor(id, h.Breed, h.Gender), $"tête {id}");
                Assert.False(HeadTable.IsValidFor(id, autreClasse, h.Gender), $"tête {id} hors classe");
                Assert.False(HeadTable.IsValidFor(id, h.Breed, 1 - h.Gender), $"tête {id} autre sexe");
            }
        }

        [Fact]
        public void Porter_une_tenue_avec_une_tete_600_la_met_sur_la_carte()
        {
            var perso = Sacrieur();
            MagasinTenues.Assurer(Perso, "uuid-premiere");
            MagasinTenues.Creer(Perso, "uuid-600", "Six cents", Array.Empty<Wardrobe.Worn>(), 0, 0, 0, 620, 0);
            MagasinTenues.Creer(Perso, "uuid-huppermage", "Huppermage", Array.Empty<Wardrobe.Worn>(), 0, 0, 0, 632, 0);

            var ecrites = Simuler(perso, () =>
            {
                Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-600", 0).Result);
                Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-huppermage", 0).Result);   // portée, tête refusée
            });
            Assert.Equal(new[] { 620 }, ecrites);
            Assert.Equal(620, perso.HeadId);
        }

        /// <summary>Remplace lecture et écriture du personnage le temps d'un test ; rend les têtes écrites.</summary>
        private static System.Collections.Generic.List<int> Simuler(DatabaseManager.DbCharacter perso, Action corps)
        {
            var ecrites = new System.Collections.Generic.List<int>();
            var lire = ServiceTenues.LirePersonnageBase;
            var ecrire = ServiceTenues.EcrireTete;
            ServiceTenues.LirePersonnageBase = id => id == perso.Id ? perso : null;
            ServiceTenues.EcrireTete = (id, t) => { ecrites.Add(t); perso.HeadId = t; return true; };
            try { corps(); }
            finally { ServiceTenues.LirePersonnageBase = lire; ServiceTenues.EcrireTete = ecrire; }
            return ecrites;
        }

        [Fact]
        public void Sauvegarder_une_tete_la_met_sur_la_carte()
        {
            var perso = Sacrieur();
            MagasinTenues.Assurer(Perso, "uuid-premiere");
            var ecrites = Simuler(perso, () =>
            {
                ServiceTenues.Noter(Perso, "lwl", 396);
                ServiceTenues.AppliquerBrouillon(Perso, "uuid-premiere");
                Assert.True(ServiceTenues.AppliquerTete(perso, MagasinTenues.Une(Perso, "uuid-premiere")!));
                // Sauvegarder encore sans rien changer : rien à réécrire.
                Assert.False(ServiceTenues.AppliquerTete(perso, MagasinTenues.Une(Perso, "uuid-premiere")!));
            });
            Assert.Equal(new[] { 396 }, ecrites);
            Assert.Equal(396, perso.HeadId);
        }

        [Fact]
        public void Porter_une_tenue_change_la_tete_et_la_tenue_quittee_garde_la_sienne()
        {
            var perso = Sacrieur();
            MagasinTenues.Assurer(Perso, "uuid-premiere");                       // sans tête choisie
            MagasinTenues.Creer(Perso, "uuid-2", "Deux", Array.Empty<Wardrobe.Worn>(), 0, 0, 0, 396, 0);
            MagasinTenues.Creer(Perso, "uuid-3", "Trois", Array.Empty<Wardrobe.Worn>(), 0, 0, 0, 421, 0); // pas à lui

            var ecrites = Simuler(perso, () =>
            {
                Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-2", 0).Result);
                // La première tenue montrait la tête du personnage : elle la garde.
                Assert.Equal(161, MagasinTenues.Une(Perso, "uuid-premiere")!.Tete);
                Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-premiere", 0).Result);
                Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-3", 0).Result);  // portée, tête refusée
            });
            Assert.Equal(new[] { 396, 161 }, ecrites);
            Assert.Equal(161, perso.HeadId);
            // Les prendes de la tenue sont toujours recopiées (rien de cassé côté tenues multiples).
            Assert.Equal("uuid-3", MagasinTenues.Portee(Perso));
        }

        [Fact]
        public void La_tete_s_ecrit_dans_la_colonne_HeadId_du_personnage()
        {
            string fichier = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"tenues-tete-{Guid.NewGuid():N}.db");
            var avant = MagasinTenues.Chaine;
            try
            {
                using (var c = new SqliteConnection("Data Source=" + fichier))
                {
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "CREATE TABLE Characters (Id INTEGER PRIMARY KEY, HeadId INTEGER); INSERT INTO Characters VALUES (7, 161);";
                    cmd.ExecuteNonQuery();
                }
                MagasinTenues.Chaine = () => "Data Source=" + fichier;
                Assert.True(MagasinTenues.EcrireTete(7, 396));
                Assert.False(MagasinTenues.EcrireTete(8, 396));   // personnage absent
                Assert.False(MagasinTenues.EcrireTete(7, 0));     // jamais « sans tête »
                using var lu = new SqliteConnection("Data Source=" + fichier);
                lu.Open();
                using var q = lu.CreateCommand();
                q.CommandText = "SELECT HeadId FROM Characters WHERE Id = 7;";
                Assert.Equal(396L, (long)q.ExecuteScalar()!);
            }
            finally
            {
                MagasinTenues.Chaine = avant;
                SqliteConnection.ClearAllPools();
            }
        }

        private static void Nettoyer()
        {
            ServiceTenues.Brouillons.TryRemove(Perso, out _);
            using var c = MagasinTenues.Ouvrir();
            foreach (var sql in new[]
            {
                "DELETE FROM tenues WHERE Personnage = $p;",
                "DELETE FROM tenues_portees WHERE Personnage = $p;",
                "DELETE FROM CharacterAppearance WHERE CharacterId = $p;",
                "DELETE FROM CharacterWardrobe WHERE CharacterId = $p;",
            })
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$p", Perso);
                cmd.ExecuteNonQuery();
            }
        }

        [Fact]
        public void Les_prendes_s_ecrivent_et_se_relisent()
        {
            var prendes = new[]
            {
                new Wardrobe.Worn(10, 29_426_000, 29426, false),
                new Wardrobe.Worn(1, 22_497_000, 22497, true),
            };
            var relues = MagasinTenues.Lire(MagasinTenues.Ecrire(prendes));
            Assert.Equal(2, relues.Count);
            Assert.Equal(1, relues[0].Slot);      // rangées par hueco
            Assert.True(relues[0].Hidden);
            Assert.Equal(29426, relues[1].Gid);
            Assert.Equal(29_426_000, relues[1].Uid);
            Assert.Empty(MagasinTenues.Lire(""));
            Assert.Single(MagasinTenues.Lire("x;10:5:6:0;1:2"));   // le reste est ignoré
        }

        [Fact]
        public void Un_personnage_sans_tenue_recoit_la_sienne_portee()
        {
            Wardrobe.Wear(Perso, 10, 29_426_000, 29426);
            var (toutes, portee) = MagasinTenues.Assurer(Perso, "uuid-premiere");
            Assert.Single(toutes);
            Assert.Equal("uuid-premiere", portee);
            Assert.Equal(MagasinTenues.NomParDefaut, toutes[0].Nom);
            Assert.Equal(29426, Assert.Single(toutes[0].Prendes).Gid);

            // Une deuxième fois : rien de plus.
            var (encore, _) = MagasinTenues.Assurer(Perso, "uuid-autre");
            Assert.Single(encore);
        }

        [Fact]
        public void Trois_tenues_et_passage_de_l_une_a_l_autre()
        {
            Wardrobe.Wear(Perso, 10, 29_426_000, 29426);
            MagasinTenues.Assurer(Perso, "uuid-1");
            MagasinTenues.Creer(Perso, "uuid-2", "Cape", new[] { new Wardrobe.Worn(11, 22_497_000, 22497, false) }, 0, 0);
            MagasinTenues.Creer(Perso, "uuid-3", "Bouclier", new[] { new Wardrobe.Worn(15, 18_000_000, 18000, false) }, 0, 0);
            Assert.Equal(3, MagasinTenues.De(Perso).Count);

            foreach (var (uuid, gid) in new[] { ("uuid-2", 22497), ("uuid-3", 18000), ("uuid-1", 29426), ("uuid-3", 18000) })
            {
                Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, uuid, 0).Result);
                Assert.Equal(uuid, MagasinTenues.Portee(Perso));
                Assert.Equal(gid, Assert.Single(Wardrobe.AppearanceOf(Perso)).Gid);
            }
        }

        [Fact]
        public void Le_refus_de_creation_dit_le_maximum_dans_les_trois_langues()
        {
            string racine = AppContext.BaseDirectory;
            var d = new DirectoryInfo(racine);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string chemin = Path.Combine(d!.FullName, "datos", TextesTenues.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr").EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList();
            Assert.Equal(TextesTenues.Cles.OrderBy(n => n), fr);
            foreach (string langue in new[] { "es", "en" })
                Assert.Equal(fr, doc.RootElement.GetProperty(langue).EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList());

            TextesTenues.CheminForce = chemin;
            try
            {
                Assert.Contains("nombre maximum", TextesTenues.Get("fr", TextesTenues.Maximum, 3));
                Assert.Contains("3", TextesTenues.Get("fr", TextesTenues.Maximum, 3));
                Assert.Contains("maximum", TextesTenues.Get("en", TextesTenues.Maximum, 3));
                Assert.Contains("máximo", TextesTenues.Get("es", TextesTenues.Maximum, 3));
                Assert.Contains("nombre maximum", TextesTenues.Get("de", TextesTenues.Maximum, 3));   // langue inconnue : français
            }
            finally { TextesTenues.CheminForce = null; }
        }

        [Fact]
        public void Le_corps_d_un_refus_est_echec_plus_raison()
        {
            var champs = ProtoMessage.Parse(ServiceTenues.CorpsRefus("Maximum atteint")).Fields;
            Assert.Equal(0, champs.First(f => f.FieldNumber == 1).VarIntValue);
            Assert.Equal("Maximum atteint", Encoding.UTF8.GetString(champs.First(f => f.FieldNumber == 2).BytesValue));
            Assert.DoesNotContain(champs, f => f.FieldNumber == 3);   // pas de tenue
        }

        [Fact]
        public void Le_reglage_du_nombre_de_tenues_reste_entre_1_et_50()
        {
            Assert.Equal(1, ServiceTenues.Borner(0));
            Assert.Equal(1, ServiceTenues.Borner(1));
            Assert.Equal(3, ServiceTenues.Borner(3));
            Assert.Equal(MagasinTenues.Maximum, ServiceTenues.Borner(999));
        }

        [Fact]
        public void Creer_renommer_supprimer()
        {
            MagasinTenues.Assurer(Perso, "uuid-premiere");
            var t = MagasinTenues.Creer(Perso, "uuid-2", "  Noël rouge\n", Array.Empty<Wardrobe.Worn>(), 181, 18);
            Assert.Equal("Noël rouge", t.Nom);
            Assert.Equal(181, t.Titre);
            Assert.Equal(2, MagasinTenues.De(Perso).Count);
            Assert.Equal("uuid-2", MagasinTenues.De(Perso)[1].Uuid);   // dans l'ordre de création

            Assert.True(MagasinTenues.Renommer(Perso, "uuid-2", "Hiver"));
            Assert.Equal("Hiver", MagasinTenues.Une(Perso, "uuid-2")!.Nom);
            Assert.False(MagasinTenues.Renommer(Perso, "uuid-inconnu", "x"));
            Assert.False(MagasinTenues.Renommer(Perso + 1, "uuid-2", "pas à lui"));

            Assert.Equal(MagasinTenues.NomParDefaut, MagasinTenues.NomPropre("   "));
            Assert.Equal(40, MagasinTenues.NomPropre(new string('a', 90)).Length);

            Assert.True(MagasinTenues.Supprimer(Perso, "uuid-2"));
            Assert.Single(MagasinTenues.De(Perso));
        }

        [Fact]
        public void Porter_une_tenue_change_l_aspect_le_titre_et_l_ornement()
        {
            Wardrobe.Wear(Perso, 10, 29_426_000, 29426);
            MagasinTenues.Assurer(Perso, "uuid-premiere");
            MagasinTenues.Creer(Perso, "uuid-cape", "Cape", new[] { new Wardrobe.Worn(11, 22_497_000, 22497, true) }, 181, 18);

            Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-cape", 0).Result);
            var aspect = Wardrobe.AppearanceOf(Perso);
            var cape = Assert.Single(aspect);
            Assert.Equal(22497, cape.Gid);
            Assert.True(cape.Hidden);
            Assert.Equal((181, 18), Wardrobe.Of(Perso));
            Assert.Equal("uuid-cape", MagasinTenues.Portee(Perso));

            // Déjà portée, ou pas à lui : rien ne bouge.
            Assert.False(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-cape", 0).Result);
            Assert.False(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-de-quelqu-un-d-autre", 0).Result);

            // Et retour à la première : le chapeau revient.
            Assert.True(ServiceTenues.PorterSiAutreAsync(Perso, "uuid-premiere", 0).Result);
            Assert.Equal(29426, Assert.Single(Wardrobe.AppearanceOf(Perso)).Gid);
        }

        [Fact]
        public void Le_bloc_d_une_tenue_guardee_porte_son_nom_et_sa_classe()
        {
            var perso = new DatabaseManager.DbCharacter { Id = Perso, Breed = 11, Sex = 0, Level = 1, Name = "Essai" };
            var t = MagasinTenues.Creer(Perso, "uuid-bloc", "Hiver", new[] { new Wardrobe.Worn(10, 29_426_000, 29426, false) }, 0, 0);

            var champs = ProtoMessage.Parse(ConnectionProtocol.StoredOutfitBody(perso, t)).Fields;
            string Texte(int n) => Encoding.UTF8.GetString(champs.First(f => f.FieldNumber == n).BytesValue);
            long Nombre(int n) => champs.First(f => f.FieldNumber == n && f.WireType == 0).VarIntValue;

            Assert.Equal("uuid-bloc", Texte(7));
            Assert.Equal("Hiver", Texte(13));
            Assert.Equal(25, Nombre(8));
            Assert.Equal(1, Nombre(15));
            Assert.Contains(champs, f => f.FieldNumber == 12);   // l'aspect
            Assert.Single(champs, f => f.FieldNumber == 17);     // une prende

            // La liste : une entrée par tenue (f1), et la portée répétée en f2.
            MagasinTenues.Porter(Perso, "uuid-bloc");
            var liste = ProtoMessage.Parse(ConnectionProtocol.BuildOutfits(perso)).Fields;
            Assert.Single(liste, f => f.FieldNumber == 1);
            var f2 = Assert.Single(liste, f => f.FieldNumber == 2);
            Assert.Contains("uuid-bloc", Encoding.UTF8.GetString(f2.BytesValue));
        }
    }
}

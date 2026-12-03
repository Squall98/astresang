using System;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Server;
using Astresang.Server.Ajouts.Mondes;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Deux mondes, test et officiel (étape D1b-04).</summary>
    [Collection("Réglages du serveur")]
    public sealed class MondesTests : IDisposable
    {
        private const long Joueur = 10, Staff = 20, Beta = 30;

        public MondesTests()
        {
            ReglagesServeur.Remplacer(new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement));
            Mondes.DroitsEssai = c => c switch
            {
                Staff => (true, false),
                Beta => (false, true),
                _ => (false, false),
            };
        }

        public void Dispose()
        {
            Mondes.DroitsEssai = null;
            ReglagesServeur.Remplacer(null);
        }

        private static DatabaseManager.DbServer[] Base() => new[]
        {
            new DatabaseManager.DbServer { Id = 290, Name = "Officiel", Type = 1, Joinable = true, IsDefault = true },
        };

        [Fact]
        public void Le_monde_de_test_est_coupe_au_depart_et_personne_ne_le_voit()
        {
            Assert.False(Mondes.TestActif);
            foreach (long compte in new[] { Joueur, Staff, Beta })
                Assert.Equal(new[] { 290 }, Mondes.Liste(compte, Base()).Select(s => s.Id));
            Assert.NotNull(Mondes.Refus(Staff, Mondes.IdTest));
        }

        [Fact]
        public void Allume_seuls_le_staff_et_les_beta_testeurs_le_voient_et_y_entrent()
        {
            ReglagesServeur.Actuel.Changer(ReglagesMondes.TestActif, "oui", "test");

            Assert.Equal(new[] { 290 }, Mondes.Liste(Joueur, Base()).Select(s => s.Id));
            Assert.Equal(new[] { 290, 291 }, Mondes.Liste(Staff, Base()).Select(s => s.Id));
            Assert.Equal(new[] { 290, 291 }, Mondes.Liste(Beta, Base()).Select(s => s.Id));

            // Demandé à la main par un joueur (le jeu ne le lui montre pas) : refusé quand même.
            Assert.NotNull(Mondes.Refus(Joueur, 291));
            Assert.Null(Mondes.Refus(Staff, 291));
            Assert.Null(Mondes.Refus(Beta, 291));
        }

        [Fact]
        public void Une_ligne_291_de_la_base_ne_montre_pas_le_test_a_un_joueur()
        {
            var base_ = Base().Append(new DatabaseManager.DbServer { Id = 291, Name = "Imagiro", Joinable = true }).ToArray();
            Assert.Equal(new[] { 290 }, Mondes.Liste(Joueur, base_).Select(s => s.Id));
        }

        [Fact]
        public void Maintenance_le_staff_entre_les_joueurs_voient_la_carte_grisee()
        {
            ReglagesServeur.Actuel.Changer(ReglagesMondes.TestActif, "oui", "test");
            ReglagesServeur.Actuel.Changer(ReglagesMondes.EtatTest, Mondes.Maintenance, "test");

            Assert.Equal(Mondes.CodeOuvert, Mondes.EtatAffiche(Staff, 291));
            Assert.Equal(Mondes.CodeMaintenance, Mondes.EtatAffiche(Beta, 291));
            Assert.Null(Mondes.Refus(Staff, 291));
            Assert.NotNull(Mondes.Refus(Beta, 291));
            Assert.Equal(Mondes.CodeOuvert, Mondes.EtatAffiche(Joueur, 290));
        }

        [Fact]
        public void Ferme_personne_n_entre()
        {
            ReglagesServeur.Actuel.Changer(ReglagesMondes.TestActif, "oui", "test");
            ReglagesServeur.Actuel.Changer(ReglagesMondes.EtatTest, Mondes.Ferme, "test");
            ReglagesServeur.Actuel.Changer(ReglagesMondes.EtatOfficiel, Mondes.Ferme, "test");

            Assert.Equal(Mondes.CodeFerme, Mondes.EtatAffiche(Staff, 291));
            Assert.Equal(Mondes.CodeFerme, Mondes.EtatAffiche(Joueur, 290));
            Assert.NotNull(Mondes.Refus(Staff, 291));
        }

        [Fact]
        public void Le_jeu_rejoint_le_monde_de_test_a_son_adresse()
        {
            ReglagesServeur.Actuel.Changer(ReglagesMondes.TestHote, "10.0.0.5", "test");
            ReglagesServeur.Actuel.Changer(ReglagesMondes.TestPort, "6205", "test");

            Assert.True(Mondes.EstAilleurs(291));
            Assert.False(Mondes.EstAilleurs(290));
            Assert.Equal(("10.0.0.5", 6205), Mondes.Adresse(291));
            Assert.Equal(("127.0.0.1", Astresang.Server.Program.gamePort), Mondes.Adresse(290));
        }

        [Fact]
        public void La_liste_porte_l_etat_de_chaque_monde()
        {
            var servers = new[]
            {
                new DatabaseManager.DbServer { Id = 290, Type = 1 },
                new DatabaseManager.DbServer { Id = 291, Type = 1 },
            };
            byte[] trame = ConnectionProtocol.BuildAuthenticationAccepted("fr", 1, "Essai", "0001", "2027-01-01T00:00:00+01:00",
                servers, Array.Empty<DatabaseManager.DbCharacter>(), id => id == 291 ? Mondes.CodeMaintenance : Mondes.CodeOuvert);

            ProtoMessage Sous(ProtoMessage m, int n) => ProtoMessage.Parse(m.Fields.First(f => f.FieldNumber == n).BytesValue);
            var liste = Sous(Sous(Sous(Sous(ProtoMessage.Parse(trame), 2), 3), 1), 4);
            var entrees = liste.Fields.Where(f => f.FieldNumber == 1).Select(f => ProtoMessage.Parse(f.BytesValue)).ToList();
            Assert.Equal(2, entrees.Count);
            Assert.DoesNotContain(entrees[0].Fields, f => f.FieldNumber == 2);                 // ouvert : rien, comme avant
            Assert.Equal(1, entrees[1].Fields.Single(f => f.FieldNumber == 2).VarIntValue);   // maintenance
        }

        [Fact]
        public void Instancia_lit_auth_et_monde()
        {
            var i = Instancia.Leer(@"{ ""nombre"": ""monde-test"", ""desfase"": 50, ""bases"": ""bases/monde-test"", ""auth"": ""bases"", ""monde"": ""test"" }");
            Assert.True(i.EsMondeTest);
            Assert.Equal(5605, i.PuertoJuego);
            string raiz = Path.GetTempPath();
            Assert.Equal(Path.GetFullPath(Path.Combine(raiz, "bases")), i.CarpetaDeAuth(raiz));
            Assert.Null(Instancia.DeSiempre().CarpetaDeAuth(raiz));
            Assert.False(Instancia.DeSiempre().EsMondeTest);
            Assert.Throws<InvalidOperationException>(() => Instancia.Leer(@"{ ""monde"": ""autre"" }"));
            Assert.Throws<InvalidOperationException>(() => Instancia.Leer(@"{ ""auth"": """" }"));
        }
    }

    /// <summary>Le ticket d'entrée du monde de test, déposé dans auth.db (étape D1b-04).</summary>
    [Collection("Réglages du serveur")]
    public sealed class TicketsPartagesTests : IDisposable
    {
        private readonly string _base = Path.Combine(Path.GetTempPath(), $"tickets-mondes-{Guid.NewGuid():N}.db");

        public TicketsPartagesTests() => TicketsPartages.CheminEssai = _base;

        public void Dispose()
        {
            TicketsPartages.CheminEssai = null;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(_base); } catch { }
        }

        private static SessionRegistry.Ticket Ticket(int serveur, DateTime? cree = null) => new()
        {
            Value = Guid.NewGuid().ToString("N"),
            AccountId = 7,
            ServerId = serveur,
            Language = "fr",
            Created = cree ?? DateTime.UtcNow,
        };

        [Fact]
        public void Un_ticket_depose_se_reprend_une_seule_fois()
        {
            var t = Ticket(291);
            Assert.True(TicketsPartages.Deposer(t));
            var repris = TicketsPartages.Prendre(t.Value.ToUpperInvariant(), 291, TimeSpan.FromMinutes(5));
            Assert.NotNull(repris);
            Assert.Equal(7, repris!.AccountId);
            Assert.Equal(291, repris.ServerId);
            Assert.Equal("fr", repris.Language);
            Assert.Null(TicketsPartages.Prendre(t.Value, 291, TimeSpan.FromMinutes(5)));
        }

        [Fact]
        public void Un_ticket_du_test_ne_fait_pas_entrer_dans_l_officiel()
        {
            var t = Ticket(291);
            TicketsPartages.Deposer(t);
            Assert.Null(TicketsPartages.Prendre(t.Value, 290, TimeSpan.FromMinutes(5)));
            Assert.NotNull(TicketsPartages.Prendre(t.Value, 291, TimeSpan.FromMinutes(5))); // pas brûlé par l'essai
        }

        [Fact]
        public void Un_ticket_perime_ou_inconnu_est_refuse()
        {
            var vieux = Ticket(291, DateTime.UtcNow.AddMinutes(-6));
            TicketsPartages.Deposer(vieux);
            Assert.Null(TicketsPartages.Prendre(vieux.Value, 291, TimeSpan.FromMinutes(5)));
            Assert.Null(TicketsPartages.Prendre("inconnu", 291, TimeSpan.FromMinutes(5)));
            Assert.Null(TicketsPartages.Prendre("", 291, TimeSpan.FromMinutes(5)));
        }

        [Fact]
        public void L_officiel_ne_garde_pas_en_memoire_un_ticket_du_monde_de_test()
        {
            var t = SessionRegistry.Issue(7, 291, "fr", ailleurs: true);
            Assert.Null(SessionRegistry.Redeem(t.Value)); // ce processus est l'officiel
            Assert.NotNull(TicketsPartages.Prendre(t.Value, 291, TimeSpan.FromMinutes(5)));
        }

        [Fact]
        public void Le_retour_a_la_liste_depuis_le_test_est_reconnu_une_fois_par_l_officiel()
        {
            string id = Guid.NewGuid().ToString(); // l'id de session du kqr : 36 caractères
            Assert.True(TicketsPartages.DeposerRetour(7, id));
            Assert.Equal(7, Mondes.CompteDuRetour(id)); // ce processus est l'officiel
            Assert.Equal(0, Mondes.CompteDuRetour(id)); // brûlé
            Assert.Equal(0, Mondes.CompteDuRetour("inconnu"));
            Assert.Equal(0, Mondes.CompteDuRetour(null));
        }

        [Fact]
        public void Un_jeton_de_retour_n_ouvre_aucun_monde_et_un_ticket_n_est_pas_un_retour()
        {
            string id = Guid.NewGuid().ToString();
            TicketsPartages.DeposerRetour(7, id);
            Assert.Null(TicketsPartages.Prendre(id, 291, TimeSpan.FromMinutes(5)));
            var t = Ticket(291);
            TicketsPartages.Deposer(t);
            Assert.Equal(0, TicketsPartages.PrendreRetour(t.Value));
            Assert.Equal(7, TicketsPartages.PrendreRetour(id));
        }

        [Fact]
        public void Un_jeton_de_retour_perime_est_refuse()
        {
            string id = Guid.NewGuid().ToString();
            TicketsPartages.Deposer(new SessionRegistry.Ticket
            {
                Value = id, AccountId = 7, ServerId = TicketsPartages.Retour, Language = "",
                Created = DateTime.UtcNow - TicketsPartages.RetourExpiration - TimeSpan.FromMinutes(1),
            });
            Assert.Equal(0, TicketsPartages.PrendreRetour(id));
        }
    }
}

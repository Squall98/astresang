using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Fenetres;
using Astresang.Server.Ajouts.Guilde;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-212 : le seul « occupé » du serveur (défaut n° 8, famille), le premier pas avec une
    /// fenêtre ouverte (n° 8) et le réglage de la gemme de guilde (n° 11).
    /// </summary>
    [Collection("Boites")]
    public sealed class OccupationPremierPasTests : IDisposable
    {
        private const long Perso = 990_212_001;
        private const long Carte = 154010883;
        private readonly List<IDisposable> _a_fermer = new();
        private readonly List<GameSession> _sessions = new();

        public void Dispose()
        {
            ReglagesFenetres.PremierPasForce = null;
            foreach (var s in _sessions) EtatModules.Oublier(s);
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
        }

        private (GameSession Session, NetworkStream Client) Joueur()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            var client = new TcpClient();
            client.Connect((IPEndPoint)ecoute.LocalEndpoint);
            var serveur = ecoute.AcceptTcpClient();
            ecoute.Stop();
            _a_fermer.Add(client);
            _a_fermer.Add(serveur);
            var s = new GameSession(serveur.GetStream());
            s.BindAccount(Perso, 1);
            s.State.CharacterId = Perso;
            s.State.MapId = Carte;
            _sessions.Add(s);
            return (s, client.GetStream());
        }

        private static async Task<List<string>> Recues(NetworkStream client, int n = 10)
        {
            var ops = new List<string>();
            for (int i = 0; i < n; i++)
            {
                var lecture = Astresang.Protocol.NetworkMessage.ReadFrameAsync(client);
                if (await Task.WhenAny(lecture, Task.Delay(600)) != lecture) break;
                string texte = Encoding.ASCII.GetString(await lecture);
                int at = texte.IndexOf(ConnectionProtocol.UriPrefix, StringComparison.Ordinal);
                ops.Add(at < 0 ? "?" : new string(texte.Substring(at + ConnectionProtocol.UriPrefix.Length).TakeWhile(char.IsLetter).ToArray()));
            }
            return ops;
        }

        // ─── Le seul « occupé » ───────────────────────────────────────────────

        [Fact]
        public void Libre_puis_chaque_fenetre_compte()
        {
            var (s, _) = Joueur();
            Assert.Null(Occupation.Fenetre(s));
            Assert.False(Occupation.Occupe(s));

            s.State.OpenZaapMapId = Carte;
            Assert.Equal("zaap", Occupation.Fenetre(s));
            s.State.OpenZaapMapId = 0;

            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166 };
            Assert.Equal("atelier", Occupation.Fenetre(s));
            s.State.Workshop = null;

            s.State.IsChestOpen = true;
            Assert.Equal("coffre du havre-sac", Occupation.Fenetre(s));
            s.State.IsChestOpen = false;

            s.State.OpenDialogueNpcId = 42;
            Assert.Equal("dialogue", Occupation.Fenetre(s));
            Assert.True(Occupation.Occupe(s));
            Assert.False(Occupation.EnCombat(s));
        }

        [Fact]
        public void Les_anciens_occupe_passent_tous_par_le_meme()
        {
            var (s, _) = Joueur();
            s.State.OpenZaapMapId = Carte;   // le zaap : aucun des quatre anciens ne le comptait
            Assert.True(Astresang.Server.Ajouts.Echange.Echanges.Occupe(s));
            Assert.True(Astresang.Server.Ajouts.Agression.Guetteur.Occupe(s));
            s.State.OpenZaapMapId = 0;
            Assert.False(Astresang.Server.Ajouts.Echange.Echanges.Occupe(s));

            s.State.FightId = 12;
            Assert.True(Occupation.EnCombat(s));
            Assert.True(Astresang.Server.Ajouts.Echange.Echanges.Occupe(s));
        }

        // ─── Le premier pas ───────────────────────────────────────────────────

        [Fact]
        public void Mode_lu_du_reglage_fermer_par_defaut()
        {
            Assert.Equal(ReglagesFenetres.ModePremierPas.Fermer, ReglagesFenetres.LireMode(null));
            Assert.Equal(ReglagesFenetres.ModePremierPas.Fermer, ReglagesFenetres.LireMode("n'importe"));
            Assert.Equal(ReglagesFenetres.ModePremierPas.Refuser, ReglagesFenetres.LireMode(" Refuser "));
            Assert.Equal(ReglagesFenetres.ModePremierPas.Rien, ReglagesFenetres.LireMode("rien"));
            Assert.Equal(ReglagesFenetres.ModePremierPas.Fermer, ReglagesFenetres.PremierPas());
            Assert.Contains(new ReglagesFenetres().Declarer(), r => r.Cle == ReglagesFenetres.AuPremierPas);
        }

        [Fact]
        public async Task Fermer_le_premier_pas_ferme_la_fenetre_et_le_dit_au_jeu()
        {
            var (s, client) = Joueur();
            ReglagesFenetres.PremierPasForce = ReglagesFenetres.ModePremierPas.Fermer;
            s.State.Workshop = new WorkshopHandler.Bench { ElementId = 1, SkillId = 166, Magus = true };
            s.State.OpenZaapMapId = Carte;

            Assert.True(await FenetresAuChangementDeCarte.AvantLaMarcheAsync(s, "marche"));
            Assert.Null(s.State.Workshop);
            Assert.Equal(0, s.State.OpenZaapMapId);
            Assert.Null(Occupation.Fenetre(s));
            var ops = await Recues(client);
            Assert.Contains(Op.Khd, ops);   // l'atelier
            Assert.Contains(Op.Kld, ops);   // le zaap
        }

        [Fact]
        public async Task Refuser_le_premier_pas_garde_la_fenetre()
        {
            var (s, client) = Joueur();
            ReglagesFenetres.PremierPasForce = ReglagesFenetres.ModePremierPas.Refuser;
            s.State.OpenZaapMapId = Carte;

            Assert.False(await FenetresAuChangementDeCarte.AvantLaMarcheAsync(s, "marche"));
            Assert.Equal(Carte, s.State.OpenZaapMapId);
            Assert.Empty(await Recues(client, 2));
        }

        [Fact]
        public async Task Rien_et_sans_fenetre_le_pas_passe_sans_rien_fermer()
        {
            var (s, _) = Joueur();
            Assert.True(await FenetresAuChangementDeCarte.AvantLaMarcheAsync(s, "marche"));   // aucune fenêtre

            ReglagesFenetres.PremierPasForce = ReglagesFenetres.ModePremierPas.Rien;
            s.State.OpenZaapMapId = Carte;
            Assert.True(await FenetresAuChangementDeCarte.AvantLaMarcheAsync(s, "marche"));
            Assert.Equal(Carte, s.State.OpenZaapMapId);
        }

        [Fact]
        public async Task Une_commande_d_artisan_refuse_le_pas_meme_en_fermer()
        {
            var (s, _) = Joueur();
            ReglagesFenetres.PremierPasForce = ReglagesFenetres.ModePremierPas.Fermer;
            s.State.Commission = new Commission { CrafterId = 1, CustomerId = Perso, SkillId = 11 };
            Assert.False(await FenetresAuChangementDeCarte.AvantLaMarcheAsync(s, "marche"));
            Assert.NotNull(s.State.Commission);
        }

        // ─── La gemme de guilde (n° 11) ───────────────────────────────────────

        [Fact]
        public void La_gemme_de_guilde_est_un_reglage_oui_par_defaut()
        {
            var reglages = new ReglagesGuilde().Declarer().ToList();
            var gemme = Assert.Single(reglages, r => r.Cle == ReglagesGuilde.CreationGemmeReglage);
            Assert.Equal("true", gemme.Defaut);
            var objet = Assert.Single(reglages, r => r.Cle == ReglagesGuilde.CreationGemmeObjetReglage);
            Assert.Equal("1575", objet.Defaut);
            Assert.True(ReglagesGuilde.CreationAvecGemme());
            Assert.Equal(GuildHandler.GuildalogemTemplate, ReglagesGuilde.GemmeDeCreation());
        }
    }
}

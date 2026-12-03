using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Emotes;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-72 : les attitudes tenues montrées à qui arrive sur la carte, et les émoticônes vues par la carte.
    /// Des joueurs branchés par de vraies connexions locales, comme les tests des canaux du chat (D1b-30).
    /// </summary>
    public sealed class AttitudesTenuesTests : IDisposable
    {
        private readonly List<IDisposable> _a_fermer = new();

        public void Dispose()
        {
            foreach (var d in _a_fermer) { try { d.Dispose(); } catch { } }
        }

        private sealed class Retrait : IDisposable
        {
            private readonly GameSession _s;
            public Retrait(GameSession s) => _s = s;
            public void Dispose() { SessionRegistry.Unregister(_s); AttitudesTenues.Oublier(_s.CharacterId); }
        }

        private (GameSession Session, NetworkStream Client) Joueur(long compte, long perso, string nom, long carte, int caseJoueur)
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
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.CharacterName = nom;
            s.State.MapId = carte;
            s.State.CellId = caseJoueur;
            s.EnterWorld();
            Assert.True(SessionRegistry.Register(s));
            _a_fermer.Add(new Retrait(s));
            return (s, client.GetStream());
        }

        private static async Task<byte[]> Recu(NetworkStream client, int ms = 400)
        {
            var tout = new MemoryStream();
            var buffer = new byte[8192];
            var fin = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < fin)
            {
                if (client.DataAvailable)
                {
                    int n = await client.ReadAsync(buffer);
                    if (n <= 0) break;
                    tout.Write(buffer, 0, n);
                }
                else await Task.Delay(20);
            }
            return tout.ToArray();
        }

        private static string Texte(byte[] b) => Encoding.UTF8.GetString(b);

        // ─── Les attitudes tenues ─────────────────────────────────────────────────────────────

        [Fact]
        public void Le_catalogue_dit_quelles_attitudes_se_tiennent_et_dans_quelle_pose()
        {
            var assis = Attitudes.Fiche(1)!;
            Assert.True(AttitudesTenues.SeTient(assis));
            Assert.Equal("AnimEmoteSit_Statique", AttitudesTenues.AnimationPourArrivant(assis));
            Assert.Equal("AnimEmoteJuggle_Statique", AttitudesTenues.AnimationPourArrivant(Attitudes.Fiche(ModuleAttitudes.Jongler)!));
            var aura = Attitudes.Fiche(22)!;                                // « Aura de puissance » : pas d'animation
            Assert.True(AttitudesTenues.SeTient(aura));
            Assert.Equal("", AttitudesTenues.AnimationPourArrivant(aura));
            Assert.False(AttitudesTenues.SeTient(Attitudes.Fiche(2)!));     // un signe de la main ne dure pas
            Assert.Equal(63, CatalogueAttitudes.Toutes.Count(a => a.AnimationFixe.Length > 0));   // client 3.6.10.11 (D1b-136 : 352 et 353 en moins, 51 en plus)
        }

        [Fact]
        public void Une_tenue_tombe_si_le_joueur_bouge_combat_ou_joue_une_attitude_breve()
        {
            const long perso = 8_972_000_001;
            try
            {
                AttitudesTenues.Noter(perso, Attitudes.Fiche(1)!, 1001, 300, 123);
                var t = AttitudesTenues.De(perso)!;
                Assert.True(AttitudesTenues.TientEncore(t, 1001, 300, enCombat: false));
                Assert.False(AttitudesTenues.TientEncore(t, 1001, 301, enCombat: false));   // il a marché
                Assert.False(AttitudesTenues.TientEncore(t, 1002, 300, enCombat: false));   // autre carte
                Assert.False(AttitudesTenues.TientEncore(t, 1001, 300, enCombat: true));
                AttitudesTenues.Noter(perso, Attitudes.Fiche(2)!, 1001, 300, 456);           // un signe : l'assis tombe
                Assert.Null(AttitudesTenues.De(perso));
            }
            finally { AttitudesTenues.Oublier(perso); }
        }

        [Fact]
        public async Task Qui_arrive_voit_le_joueur_assis_et_plus_rien_une_fois_qu_il_a_marche()
        {
            const long carte = 97_200_101;
            var (assis, _) = Joueur(972001, 8_972_001_001, "Assis", carte, 300);
            AttitudesTenues.Noter(assis.CharacterId, Attitudes.Fiche(1)!, carte, 300, 1_700_000_000_000);

            var (arrivant, arrivantLit) = Joueur(972002, 8_972_001_002, "Arrivant", carte, 120);
            Assert.Equal(1, await AttitudesTenues.MontrerAArrivantAsync(arrivant, carte));
            string lu = Texte(await Recu(arrivantLit));
            Assert.Contains("type.ankama.com/khh", lu);
            Assert.Contains("AnimEmoteSit_Statique", lu);

            assis.State.CellId = 301;   // il s'est levé et a marché
            var (autre, autreLit) = Joueur(972003, 8_972_001_003, "Autre", carte, 121);
            Assert.Equal(0, await AttitudesTenues.MontrerAArrivantAsync(autre, carte));
            Assert.DoesNotContain("khh", Texte(await Recu(autreLit, 200)));
            Assert.Null(AttitudesTenues.De(assis.CharacterId));
        }

        // ─── Les émoticônes ───────────────────────────────────────────────────────────────────

        [Fact]
        public void L_emoticone_se_lit_et_se_renvoie_avec_la_forme_lue_dans_le_client()
        {
            Assert.Equal(7, ProtocoleEmotes.LireEmoticone(new byte[] { 0x10, 0x07 }));       // hov { f2: 7 } (erj.bbso)
            Assert.Equal(3, ProtocoleEmotes.LireEmoticone(new byte[] { 0x08, 0x03 }));       // f1 en secours
            Assert.Equal(0, ProtocoleEmotes.LireEmoticone(null));
            var hoc = ProtoMessage.Parse(ProtocoleEmotes.ConstruireEmoticone(7, 8_972_000_009, 972009)).Fields;
            Assert.Equal(8_972_000_009, (long)hoc.Single(f => f.FieldNumber == 2).VarIntValue);   // l'acteur
            Assert.Equal(972009, (long)hoc.Single(f => f.FieldNumber == 3).VarIntValue);           // le compte : bulle sur l'acteur
            Assert.Equal(7, (long)hoc.Single(f => f.FieldNumber == 4).VarIntValue);                // l'émoticône
            Assert.DoesNotContain(hoc, f => f.FieldNumber == 1);
        }

        [Fact]
        public void Une_emoticone_hors_bornes_ou_trop_rapprochee_est_refusee()
        {
            var t = new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);
            Assert.Null(Emoticones.Refus(5, t, null, 500));
            Assert.Equal("hors bornes", Emoticones.Refus(0, t, null, 500));
            Assert.Equal("hors bornes", Emoticones.Refus(0x10000, t, null, 500));
            Assert.Equal("trop vite", Emoticones.Refus(5, t, t.AddMilliseconds(-200), 500));
            Assert.Null(Emoticones.Refus(5, t, t.AddMilliseconds(-600), 500));
            Assert.Contains(new Emoticones().Messages(), r => r.Type == "hov");
        }

        [Fact]
        public async Task L_emoticone_est_vue_par_la_carte_pas_par_les_autres_cartes()
        {
            const long carte = 97_200_202;
            var (rieur, rieurLit) = Joueur(972011, 8_972_002_001, "Rieur", carte, 200);
            var (_, voisinLit) = Joueur(972012, 8_972_002_002, "Voisin", carte, 201);
            var (_, loinLit) = Joueur(972013, 8_972_002_003, "Loin", 97_200_203, 201);

            await Emoticones.MontrerAsync(rieur, 12);

            Assert.Contains("type.ankama.com/hoc", Texte(await Recu(voisinLit)));
            Assert.Contains("type.ankama.com/hoc", Texte(await Recu(rieurLit)));   // le retour pose sa propre bulle
            Assert.DoesNotContain("hoc", Texte(await Recu(loinLit, 200)));
        }
    }
}

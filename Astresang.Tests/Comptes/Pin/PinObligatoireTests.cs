using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Pin;
using Astresang.Server.Network;
using Astresang.Server.Securite.ListesIp;
using Xunit;

namespace Astresang.Tests.Comptes.Pin
{
    /// <summary>
    /// Étape D1b-215 (DV.169) : le code PIN obligatoire à l'entrée en jeu. Choisi à la première entrée d'un compte sans
    /// PIN (on ne joue pas sans), puis demandé à chaque entrée sauf depuis une IP de confiance (30 jours) ; PIN faux : même
    /// limite d'essais et même gel ; les gestes du jeu sont retenus tant que le PIN n'est pas tapé.
    /// </summary>
    [Collection("Secrets")]
    public sealed class PinObligatoireTests : IDisposable
    {
        private const string Pin = "2580";
        private const string Lyon = "90.84.0.1";
        private const string Paris = "90.85.0.2";
        private const string Fenetre = "type.ankama.com/" + ProtocoleMaisons.FenetreCode;

        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private DateTime _maintenant = new(2026, 11, 25, 1, 0, 0, DateTimeKind.Utc);
        private string _ip = Lyon;

        public PinObligatoireTests()
        {
            _b.Ips[Lyon] = new InfosIp { Ip = Lyon, Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            _b.Ips[Paris] = new InfosIp { Ip = Paris, Pays = "France", Ville = "Paris", Operateur = "Orange" };
            _b.Maintenant = _maintenant;
            ServiceComptes.Actuel = _b.Service;
            PinEnJeu.Maintenant = () => _maintenant;
            PinEnJeu.Lancement = _ => ("pc-a", _ip);
        }

        public void Dispose()
        {
            ServiceComptes.Actuel = _avant;
            PinEnJeu.Vider();
            _b.Dispose();
        }

        private void Avancer(TimeSpan d) { _maintenant += d; _b.Maintenant = _maintenant; }

        private long AvecPin(string login = "lina")
        {
            long id = _b.Actif(login, login + "@example.com");
            Assert.True(_b.Service.CreerPinSite(id, Pin, Pin, "mot de passe sur", "", Lyon).Ok);   // choisi sur le site
            return id;
        }

        private static GameSession Entrer(Tuyau t, long compte, long perso = 7)
        {
            var s = new GameSession(t.Serveur);
            s.BindAccount(compte, 1, "fr");
            s.State.CharacterId = perso;
            s.EnterWorld();
            return s;
        }

        // ─── Première entrée sans PIN : choisi, on ne joue pas sans ─────────────────────────

        [Fact]
        public async Task Sans_PIN_la_premiere_entree_fait_choisir_le_PIN_et_retient_le_jeu()
        {
            long id = _b.Actif("nina", "nina@example.com");
            using var t = new Tuyau();
            var s = Entrer(t, id);

            Assert.Equal(EtatPin.ACreer, PinObligatoire.Decider(s));
            Assert.True(PinObligatoire.Retenu(s));
            Assert.True(PinObligatoire.Retient(s, Op.Jrw));          // marcher : retenu
            Assert.True(PinObligatoire.Retient(s, Op.Iov));          // parler à un PNJ : retenu
            Assert.False(PinObligatoire.Retient(s, Op.Ktm));         // le chat reste libre

            await PinObligatoire.OuvrirAsync(s, "essai", forcer: true);
            string lu = t.Lire();
            Assert.Contains(Fenetre, lu);
            Assert.Contains("Pour jouer, choisissez maintenant votre code PIN", lu);
            Assert.DoesNotContain("plus tard", lu);                  // plus de « plus tard »

            await PinEnJeu.CodeTapeAsync(s, Pin);
            await PinEnJeu.CodeTapeAsync(s, Pin);
            lu = t.Lire();
            Assert.Contains("Code PIN enregistré", lu);
            Assert.False(PinObligatoire.Retenu(s));
            Assert.False(PinObligatoire.Retient(s, Op.Jrw));

            // L'IP où il a été choisi est de confiance : l'entrée suivante ne demande rien.
            using var t2 = new Tuyau();
            Assert.Equal(EtatPin.Libre, PinObligatoire.Decider(Entrer(t2, id)));
        }

        [Fact]
        public async Task Un_geste_retenu_le_dit_et_rouvre_la_fenetre_pas_plus_d_une_fois_par_relance()
        {
            long id = _b.Actif("lola", "lola@example.com");
            using var t = new Tuyau();
            var s = Entrer(t, id);
            PinObligatoire.Decider(s);

            await PinObligatoire.RetenirAsync(new ContexteMessage(s, t.Serveur, Array.Empty<byte>(), "", Op.Iov));
            string lu = t.Lire();
            Assert.Contains("Tapez d'abord votre code PIN", lu);
            Assert.Contains(Fenetre, lu);

            // Tout de suite après : dit, mais la fenêtre n'est pas renvoyée en rafale.
            await PinObligatoire.RetenirAsync(new ContexteMessage(s, t.Serveur, Array.Empty<byte>(), "", Op.Hqa));
            lu = t.Lire();
            Assert.Contains("Tapez d'abord votre code PIN", lu);
            Assert.DoesNotContain(Fenetre, lu);

            Avancer(TimeSpan.FromSeconds(30));
            await PinObligatoire.RetenirAsync(new ContexteMessage(s, t.Serveur, Array.Empty<byte>(), "", Op.Iwo));
            Assert.Contains(Fenetre, t.Lire());
        }

        // ─── Ensuite : demandé, sauf depuis une IP de confiance ─────────────────────────────

        [Fact]
        public async Task Avec_PIN_il_est_demande_puis_l_IP_devient_de_confiance_30_jours()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Entrer(t, id);
            Assert.Equal(EtatPin.ADemander, PinObligatoire.Decider(s));   // choisi sur le site : l'IP n'est pas encore de confiance

            await PinObligatoire.OuvrirAsync(s, "essai", forcer: true);
            string lu = t.Lire();
            Assert.Contains("Pour jouer, tapez votre code PIN", lu);
            Assert.Contains(Fenetre, lu);

            await PinEnJeu.CodeTapeAsync(s, Pin);
            Assert.Contains("Code PIN accepté", t.Lire());
            Assert.False(PinObligatoire.Retenu(s));

            // Même IP, un autre jour : rien. Une autre IP : redemandé.
            Avancer(TimeSpan.FromDays(10));
            using var t2 = new Tuyau();
            Assert.Equal(EtatPin.Libre, PinObligatoire.Decider(Entrer(t2, id)));
            _ip = Paris;
            using var t3 = new Tuyau();
            Assert.Equal(EtatPin.ADemander, PinObligatoire.Decider(Entrer(t3, id)));

            // Au-delà de pin.ip_duree_jours (30), l'IP de Lyon n'est plus de confiance.
            _ip = Lyon;
            Avancer(TimeSpan.FromDays(21));
            using var t4 = new Tuyau();
            Assert.Equal(EtatPin.ADemander, PinObligatoire.Decider(Entrer(t4, id)));
        }

        [Fact]
        public async Task PIN_faux_la_fenetre_se_rouvre_puis_le_gel_retient_le_jeu()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Entrer(t, id);
            PinObligatoire.Decider(s);
            await PinObligatoire.OuvrirAsync(s, "essai", forcer: true);
            t.Lire();

            await PinEnJeu.CodeTapeAsync(s, "9999");
            string lu = t.Lire();
            Assert.Contains("Encore 2 essais", lu);                  // même limite d'essais que le PIN d'avant
            Assert.Contains(Fenetre, lu);                            // rouverte d'elle-même
            Assert.True(PinObligatoire.Retenu(s));

            await PinEnJeu.CodeTapeAsync(s, "9998");
            t.Lire();
            await PinEnJeu.CodeTapeAsync(s, "9997");                 // le troisième : gel
            lu = t.Lire();
            Assert.Contains("Actions à risque bloquées", lu);
            Assert.True(PinObligatoire.Retenu(s));

            // Pendant le gel : le jeu reste retenu, la fenêtre ne s'ouvre plus (aucun essai possible), le gel est dit.
            Avancer(TimeSpan.FromSeconds(30));
            await PinObligatoire.RetenirAsync(new ContexteMessage(s, t.Serveur, Array.Empty<byte>(), "", Op.Iov));
            lu = t.Lire();
            Assert.Contains("Vous ne pouvez pas jouer pour le moment", lu);
            Assert.DoesNotContain(Fenetre, lu);
        }

        [Fact]
        public async Task Un_changement_de_mot_de_passe_ou_la_case_PC_partage_retirent_la_confiance_de_l_IP()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Entrer(t, id);
            PinObligatoire.Decider(s);
            await PinObligatoire.OuvrirAsync(s, "essai", forcer: true);
            await PinEnJeu.CodeTapeAsync(s, Pin);
            using var t2 = new Tuyau();
            Assert.Equal(EtatPin.Libre, PinObligatoire.Decider(Entrer(t2, id)));

            Avancer(TimeSpan.FromMinutes(1));
            Assert.True(_b.Service.ChangerMotDePasse(id, 0, "mot de passe sur", "un autre mot de passe", "", Lyon).Ok);
            Avancer(TimeSpan.FromMinutes(1));
            using var t3 = new Tuyau();
            Assert.Equal(EtatPin.ADemander, PinObligatoire.Decider(Entrer(t3, id)));

            // De nouveau de confiance, puis la case « toujours me demander le PIN » : redemandé, IP oubliées.
            var s4 = Entrer(t3, id);
            await PinObligatoire.OuvrirAsync(s4, "essai", forcer: true);
            await PinEnJeu.CodeTapeAsync(s4, Pin);
            Assert.Equal(1, _b.Service.Pins.NombreIps(id, _maintenant));
            _b.Service.ChangerToujoursDemander(id, true, Lyon);
            Assert.Equal(0, _b.Service.Pins.NombreIps(id, _maintenant));
            using var t5 = new Tuyau();
            Assert.Equal(EtatPin.ADemander, PinObligatoire.Decider(Entrer(t5, id)));
        }

        [Fact]
        public void Les_reglages_obligatoire_et_memoriser_ip_changent_la_regle()
        {
            long id = AvecPin();
            _b.Service.VerifierPin(new ContextePin(id, "pc-a", Lyon, "x"), Pin);   // l'IP de Lyon devient de confiance
            using var t = new Tuyau();
            Assert.Equal(EtatPin.Libre, PinObligatoire.Decider(Entrer(t, id)));

            _b.Service.ReglesDuPin = () => new ReglesPin { MemoriserIp = false };
            Assert.Equal(EtatPin.ADemander, PinObligatoire.Decider(Entrer(t, id)));   // demandé à chaque entrée

            _b.Service.ReglesDuPin = () => new ReglesPin { Obligatoire = false };
            var s = Entrer(t, id);
            Assert.Equal(EtatPin.Libre, PinObligatoire.Decider(s));
            Assert.False(PinObligatoire.Retenu(s));
            Assert.False(PinObligatoire.Actif());

            _b.Service.ReglesDuPin = () => new ReglesPin();
            Assert.True(PinObligatoire.Actif());                     // oui au départ
            Assert.True(new ReglesPin().Obligatoire && new ReglesPin().MemoriserIp && new ReglesPin().IpDureeJours == 30);
        }

        [Fact]
        public void Le_PIN_est_coupe_au_depart_sans_garde_fou_et_l_obligatoire_garde_le_sien()
        {
            // D1b-261a (DV.198) : pin.actif « non » au départ, réglable au panel, sans garde-fou de production ;
            // pin.obligatoire garde le sien (et ne sert que PIN allumé).
            var declares = new ReglagesPin().Declarer().ToDictionary(r => r.Cle);
            Assert.Equal("false", declares[ReglagesPin.Actif].Defaut);
            Assert.Null(declares[ReglagesPin.Actif].Dangereux);
            Assert.Equal("true", declares[ReglagesPin.Obligatoire].Defaut);
            Assert.True(declares[ReglagesPin.Obligatoire].EstDangereux("false"));
        }

        [Fact]
        public void Les_routes_retiennent_les_gestes_du_jeu_et_jamais_hors_du_monde()
        {
            var routes = new RoutesPinObligatoire().Messages().ToList();
            Assert.Equal(PinObligatoire.GestesPossibles.Length, routes.Count);
            Assert.All(routes, r => Assert.NotNull(r.Prend));        // routes à condition : sans verrou, le message suit son chemin
            Assert.Contains(routes, r => r.Type == Op.Jrw);
            Assert.Contains(routes, r => r.Type == Op.Jqk);

            long id = _b.Actif("mila", "mila@example.com");
            using var t = new Tuyau();
            var s = Entrer(t, id);
            Assert.False(PinObligatoire.Retient(s, Op.Jrw));         // rien décidé : rien retenu
            PinObligatoire.Decider(s);
            Assert.True(PinObligatoire.Retient(s, Op.Jrw));
            s.LeaveWorld();
            Assert.False(PinObligatoire.Retient(s, Op.Jrw));
        }

        /// <summary>Un vrai socket local : ce que le serveur écrit au jeu se relit en texte.</summary>
        private sealed class Tuyau : IDisposable
        {
            private readonly TcpListener _ecoute;
            private readonly TcpClient _client;
            public NetworkStream Serveur { get; }

            public Tuyau()
            {
                _ecoute = new TcpListener(IPAddress.Loopback, 0);
                _ecoute.Start();
                _client = new TcpClient();
                _client.Connect((IPEndPoint)_ecoute.LocalEndpoint);
                Serveur = new NetworkStream(_ecoute.AcceptSocket(), ownsSocket: true);
            }

            public string Lire()
            {
                var lu = new MemoryStream();
                var tampon = new byte[8192];
                var flux = _client.GetStream();
                for (int i = 0; i < 5; i++)
                {
                    Thread.Sleep(40);
                    while (_client.Available > 0) lu.Write(tampon, 0, flux.Read(tampon, 0, tampon.Length));
                }
                return Encoding.UTF8.GetString(lu.ToArray());
            }

            public void Dispose()
            {
                Serveur.Dispose();
                _client.Dispose();
                _ecoute.Stop();
            }
        }
    }
}

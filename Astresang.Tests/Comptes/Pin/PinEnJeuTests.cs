using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Protocol;
using Astresang.Server.Admin;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Ajouts.Maisons;
using Astresang.Server.Comptes;
using Astresang.Server.Comptes.Pin;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Securite.ListesIp;
using Xunit;

namespace Astresang.Tests.Comptes.Pin
{
    /// <summary>
    /// Étape DL-14 : le code PIN en jeu. La fenêtre (celle des codes de maison du client : kia, puis khv/izq, réponse khu),
    /// son branchement sur les gestes (détruire, poubelle, supprimer un personnage) et sur la garde des transactions
    /// (échange, HDV, coffres…), l'empreinte du PC qui suit le ticket du launcher jusqu'au jeu.
    /// Preuve attendue : PIN demandé une fois puis mémorisé ; suppression toujours protégée ; 3 erreurs → gel puis déblocage.
    /// </summary>
    [Collection("Secrets")]
    public sealed class PinEnJeuTests : IDisposable
    {
        private const string Pin = "2580";
        private const string Lyon = "90.84.0.1";
        private const string Fenetre = "type.ankama.com/" + ProtocoleMaisons.FenetreCode;
        private const string Reponse = "type.ankama.com/" + ProtocoleMaisons.ResultatCode;

        private readonly Banc _b = new();
        private readonly ServiceComptes? _avant = ServiceComptes.Actuel;
        private DateTime _maintenant = new(2026, 11, 20, 1, 0, 0, DateTimeKind.Utc);
        private string _pc = "pc-a";

        public PinEnJeuTests()
        {
            _b.Ips[Lyon] = new InfosIp { Ip = Lyon, Pays = "France", Ville = "Lyon", Operateur = "Orange" };
            _b.Maintenant = _maintenant;
            ServiceComptes.Actuel = _b.Service;
            PinEnJeu.Maintenant = () => _maintenant;
            PinEnJeu.Lancement = _ => (_pc, Lyon);
        }

        public void Dispose()
        {
            ServiceComptes.Actuel = _avant;
            PinEnJeu.Vider();
            for (long id = 1; id <= 10; id++) ClientLaunchRegistry.RemoveByAccount(id);
            _b.Dispose();
        }

        private void Avancer(TimeSpan d) { _maintenant += d; _b.Maintenant = _maintenant; }

        private long AvecPin(string login = "lina")
        {
            long id = _b.Actif(login, login + "@example.com");
            // Choisi ailleurs (un autre PC) : pas encore mémorisé ici.
            Assert.True(_b.Service.CreerPin(new ContextePin(id, "pc-du-site", Lyon, "site"), Pin, Pin).Ok);
            return id;
        }

        private static GameSession Session(Tuyau t, long compte, string langue = "fr")
        {
            var s = new GameSession(t.Serveur);
            s.BindAccount(compte, 1, langue);
            return s;
        }

        private static Func<Task> Compter(int[] fois) => () => { fois[0]++; return Task.CompletedTask; };

        // ─── PIN demandé une fois, puis mémorisé ────────────────────────────────────────────

        [Fact]
        public async Task Le_PIN_est_demande_une_fois_puis_memorise_sur_ce_PC()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var fois = new int[1];

            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(fois)));
            string lu = t.Lire();
            Assert.Contains(Fenetre, lu);                       // la fenêtre du code s'ouvre
            Assert.Contains("Entrez votre code PIN", lu);
            Assert.True(PinEnJeu.FenetreOuverte(s));
            Assert.Equal(0, fois[0]);

            await PinEnJeu.CodeTapeAsync(s, Pin);
            lu = t.Lire();
            Assert.Contains(Reponse, lu);
            Assert.Contains("Code PIN accepté", lu);
            Assert.Equal(1, fois[0]);                           // le geste a repris tout seul
            Assert.False(PinEnJeu.FenetreOuverte(s));

            // Même connexion, autre geste protégé : plus rien à demander.
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.JeterDetruire, Compter(fois)));
            // Une autre connexion au jeu, le lendemain, depuis le même PC : toujours mémorisé.
            Avancer(TimeSpan.FromDays(1));
            using var t2 = new Tuyau();
            var s2 = Session(t2, id);
            Assert.True(await PinEnJeu.ExigerAsync(s2, ActionControlee.Echanger, null));
            Assert.DoesNotContain(Fenetre, t2.Lire());

            // Un autre PC : redemandé.
            _pc = "pc-b";
            using var t3 = new Tuyau();
            Assert.False(await PinEnJeu.ExigerAsync(Session(t3, id), ActionControlee.Echanger, null));
            Assert.Contains(Fenetre, t3.Lire());
        }

        [Fact]
        public async Task Se_balader_parler_combattre_jamais_de_PIN()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.Parler, null));
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.ParlerPublic, null));
            Assert.Equal("", t.Lire());
        }

        [Fact]
        public async Task La_garde_des_transactions_demande_le_PIN_a_qui_donne_puis_laisse_passer()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var vente = new Transaction(GenreTransaction.Hdv, new Partie(id, 0), null, Array.Empty<ObjetTransfere>(), 500);

            VerdictGarde v;
            using (SessionContext.Push(s)) v = GardeTransactions.Verifier(vente, "fr");
            Assert.Equal(MotifRefus.CodePin, v.Motif);
            Assert.Contains("Entrez votre code PIN", v.Texte);  // l'appelant le montre
            string lu = t.Lire();
            Assert.Contains(Fenetre, lu);
            Assert.DoesNotContain("Entrez votre code PIN", lu); // pas deux fois la même ligne

            await PinEnJeu.CodeTapeAsync(s, Pin);
            Assert.Contains("refaire votre action", t.Lire());   // pas de geste à reprendre : le joueur le refait
            using (SessionContext.Push(s)) Assert.True(GardeTransactions.Verifier(vente, "fr").Permis);
        }

        [Fact]
        public void La_garde_ne_demande_rien_sans_objet_ni_kamas_qui_sortent_ni_pour_la_banque_ni_sans_connexion()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var moi = new Partie(id, 0);
            using (SessionContext.Push(s))
            {
                // Ouvrir un échange (rien ne passe encore), la banque, la vente à un PNJ : pas de PIN.
                Assert.True(GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange, moi, new Partie(id + 1, 9), Array.Empty<ObjetTransfere>()), "fr").Permis);
                Assert.True(GardeTransactions.Verifier(new Transaction(GenreTransaction.Banque, moi, moi, Array.Empty<ObjetTransfere>(), 50), "fr").Permis);
                Assert.True(GardeTransactions.Verifier(new Transaction(GenreTransaction.VentePnj, moi, null, Array.Empty<ObjetTransfere>(), 50), "fr").Permis);
                // Ce qu'un autre compte reçoit ne lui demande rien : seul celui qui donne tape son PIN.
                Assert.Null(PinEnJeu.PourLaGarde(new Transaction(GenreTransaction.Echange, new Partie(id + 1, 9), moi, Array.Empty<ObjetTransfere>(), 50)));
            }
            // Aucune connexion au jeu pour ce compte (outil, staff) : rien n'est demandé.
            Assert.Null(PinEnJeu.PourLaGarde(new Transaction(GenreTransaction.Hdv, moi, null, Array.Empty<ObjetTransfere>(), 50)));
            Assert.DoesNotContain(Fenetre, t.Lire());
        }

        // ─── Le premier PIN, choisi en jeu ──────────────────────────────────────────────────

        [Fact]
        public async Task Sans_PIN_on_le_choisit_deux_fois_dans_la_fenetre_puis_le_geste_reprend()
        {
            long id = _b.Actif();
            using var t = new Tuyau();
            var s = Session(t, id);
            var fois = new int[1];

            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.JeterDetruire, Compter(fois)));
            string lu = t.Lire();
            Assert.Contains("Choisissez votre code PIN", lu);
            Assert.Contains(Fenetre, lu);

            await PinEnJeu.CodeTapeAsync(s, "1234");            // trop simple : refusé, rien n'est gardé
            Assert.Contains("trop simple", t.Lire());
            Assert.False(PinEnJeu.FenetreOuverte(s));

            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.JeterDetruire, Compter(fois)));
            t.Lire();
            await PinEnJeu.CodeTapeAsync(s, Pin);
            lu = t.Lire();
            Assert.Contains("Retapez votre nouveau code PIN", lu);
            Assert.Contains(Fenetre, lu);                       // la fenêtre se rouvre pour confirmer
            await PinEnJeu.CodeTapeAsync(s, Pin);
            Assert.Contains("Code PIN enregistré", t.Lire());
            Assert.Equal(1, fois[0]);
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));   // et mémorisé ici
            Assert.Equal(EtatPin.ADemander, _b.Service.PinRequis(new ContextePin(id, "pc-z", Lyon, "autre"), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public async Task Deux_PIN_differents_au_choix_ne_creent_rien()
        {
            long id = _b.Actif();
            using var t = new Tuyau();
            var s = Session(t, id);
            await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null);
            await PinEnJeu.CodeTapeAsync(s, Pin);
            await PinEnJeu.CodeTapeAsync(s, "2581");
            Assert.Contains("ne sont pas pareils", t.Lire());
            Assert.Equal(EtatPin.ACreer, _b.Service.PinRequis(PinEnJeu.Contexte(s), ActionControlee.Hdv).Etat);
        }

        // ─── La suppression d'un personnage : toujours le PIN ───────────────────────────────

        // ─── Supprimer un personnage (correctif DL-17 : le PIN dans la fenêtre de suppression) ─────────────

        /// <summary>L'empreinte que le client met dans kvu f2 pour cette réponse (forme du fichier pin_suppression.json).</summary>
        private static string Empreinte(long perso, string reponse) => EmpreinteSuppression.Calculer("md5", "{0}~{1}", perso, reponse);

        [Fact]
        public async Task Supprimer_un_personnage_demande_toujours_le_PIN_dans_la_fenetre_de_suppression()
        {
            const long Perso = 7_701;
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null);
            await PinEnJeu.CodeTapeAsync(s, Pin);               // mémorisé pour ce PC
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));
            t.Lire();

            // La confirmation (kvu) sans fenêtre ouverte pour ce personnage : refusée, même avec la bonne empreinte.
            var sans = await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, Pin));
            Assert.False(sans.Permise);
            Assert.Contains("tapez votre code PIN", sans.Redemander!.Texte);

            // Le clic sur la corbeille (kwa) : la question va dans la fenêtre de suppression (kvn f2, f3 vrai), plus
            // dans la fenêtre des codes de maison (kia), absente à cet écran.
            var q = PinEnJeu.PreparerSuppression(s, id, Perso);
            Assert.NotNull(q);
            Assert.Contains("Pour supprimer ce personnage, tapez votre code PIN", q!.Texte);
            Assert.DoesNotContain(Fenetre, t.Lire());
            byte[] kvn = ConnectionProtocol.ReadPayload(CharacterDeletionHandler.ConfirmationFrame("Vos-Xx", q.Texte), Op.Kvn)!;
            var champs = ProtoMessage.Parse(kvn).Fields;
            Assert.Equal("Vos-Xx", Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 1).BytesValue));
            Assert.Equal(q.Texte, Encoding.UTF8.GetString(champs.Single(f => f.FieldNumber == 2).BytesValue));
            Assert.Equal(1, champs.Single(f => f.FieldNumber == 3).VarIntValue);
            // Sans PIN demandé, la fenêtre reste celle d'avant : le nom seul.
            Assert.Single(ProtoMessage.Parse(ConnectionProtocol.ReadPayload(CharacterDeletionHandler.ConfirmationFrame("Vos-Xx", null), Op.Kvn)!).Fields);

            // Un PIN faux : refusé, la fenêtre se rouvre et dit les essais restants.
            var faux = await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, "1357"));
            Assert.False(faux.Permise);
            Assert.Contains("tapez votre code PIN", faux.Redemander!.Texte);

            // Le bon PIN, pour un autre personnage : non.
            Assert.False((await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso + 1, Empreinte(Perso + 1, Pin))).Permise);

            // Le bon PIN pour ce personnage : permise, une seule fois.
            PinEnJeu.PreparerSuppression(s, id, Perso);
            Assert.True((await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, Pin))).Permise);
            Assert.False((await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, Pin))).Permise);

            // Trop tard : la fenêtre ne vaut que pin.jeu.suppression_secondes (120).
            PinEnJeu.PreparerSuppression(s, id, Perso);
            Avancer(TimeSpan.FromSeconds(121));
            Assert.False((await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, Pin))).Permise);
        }

        [Fact]
        public async Task Sans_PIN_on_le_choisit_deux_fois_dans_la_fenetre_de_suppression()
        {
            const long Perso = 7_702;
            long id = _b.Actif("zoe", "zoe@example.com");
            using var t = new Tuyau();
            var s = Session(t, id);

            var q = PinEnJeu.PreparerSuppression(s, id, Perso);
            Assert.Contains("choisissez-en un", q!.Texte);
            // Une forme refusée (0000) : la fenêtre redemande, rien n'est créé.
            var refus = await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, "0000"));
            Assert.False(refus.Permise);
            Assert.Contains("choisissez-en un", refus.Redemander!.Texte);
            // Le PIN choisi, puis confirmé : créé, et la suppression passe (tapé deux fois à l'instant).
            var choisi = await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, Pin));
            Assert.False(choisi.Permise);
            Assert.Contains("Retapez le même code PIN", choisi.Redemander!.Texte);
            // Vu en jeu : la fenêtre rouverte renvoie kvu sans numéro ; celui de la fenêtre ouverte est repris.
            Assert.Equal(Perso, PinEnJeu.SuppressionEnAttente(s));
            Assert.True((await PinEnJeu.ConfirmerSuppressionAsync(s, id, Perso, Empreinte(Perso, Pin))).Permise);
            Assert.True(CodePin.Verifier(PinEnJeu.Contexte(s), Pin).Ok);
        }

        [Fact]
        public void L_empreinte_retrouve_le_PIN_quelle_que_soit_la_forme_du_fichier()
        {
            const long Perso = 13_825_563;
            Assert.Equal("2580", EmpreinteSuppression.Trouver(Perso, EmpreinteSuppression.Calculer("md5", "{0}~{1}", Perso, "2580"), 4, 6));
            Assert.Equal("482913", EmpreinteSuppression.Trouver(Perso, EmpreinteSuppression.Calculer("md5", "{1}", Perso, "482913").ToUpperInvariant(), 4, 6));
            Assert.Null(EmpreinteSuppression.Trouver(Perso, EmpreinteSuppression.Calculer("md5", "{0}~{1}", Perso, "Vos-Xx"), 4, 6));
            Assert.Null(EmpreinteSuppression.Trouver(Perso, "pas-de-l-hexadecimal", 4, 6));
            Assert.Null(EmpreinteSuppression.Trouver(Perso, "", 4, 6));
            // Fenêtre rouverte : le client forme son texte avec 0 au lieu du numéro.
            Assert.Equal("58204", EmpreinteSuppression.Trouver(Perso, EmpreinteSuppression.Calculer("md5", "{0}~{1}", 0, "58204"), 4, 6));
        }

        [Fact]
        public async Task PIN_coupe_la_suppression_passe_sans_rien_demander()
        {
            long id = AvecPin();
            _b.Service.ReglesDuPin = () => new ReglesPin { Actif = false };
            Assert.Null(PinEnJeu.PreparerSuppression(null, id, 5));
            Assert.True((await PinEnJeu.ConfirmerSuppressionAsync(null, id, 5, "")).Permise);
            ServiceComptes.Actuel = null;                       // pas de service des comptes (outils) : pareil
            Assert.True((await PinEnJeu.ConfirmerSuppressionAsync(null, id, 5, "")).Permise);
        }

        // ─── 3 erreurs : gel, puis déblocage ────────────────────────────────────────────────

        [Fact]
        public async Task Trois_PIN_faux_gelent_les_actions_a_risque_puis_le_lien_debloque()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var fois = new int[1];

            await PinEnJeu.ExigerAsync(s, ActionControlee.Echanger, Compter(fois));
            await PinEnJeu.CodeTapeAsync(s, "9999");
            Assert.Contains("Encore 2 essais", t.Lire());
            await PinEnJeu.ExigerAsync(s, ActionControlee.Echanger, Compter(fois));
            await PinEnJeu.CodeTapeAsync(s, "9998");
            Assert.Contains("Encore 1 essai", t.Lire());
            await PinEnJeu.ExigerAsync(s, ActionControlee.Echanger, Compter(fois));
            await PinEnJeu.CodeTapeAsync(s, "9997");
            Assert.Contains("Actions à risque bloquées", t.Lire());
            Assert.Equal(0, fois[0]);

            // Gelé : plus de fenêtre, le motif à la place ; le bon PIN lui-même ne passe plus ; la garde refuse aussi.
            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(fois)));
            string lu = t.Lire();
            Assert.DoesNotContain(Fenetre, lu);
            Assert.Contains("Actions à risque bloquées", lu);
            Assert.False(_b.Service.VerifierPin(PinEnJeu.Contexte(s), Pin).Ok);
            using (SessionContext.Push(s))
            {
                var v = GardeTransactions.Verifier(new Transaction(GenreTransaction.Echange, new Partie(id, 0), new Partie(id + 1, 3), Array.Empty<ObjetTransfere>(), 10), "fr");
                Assert.False(v.Permis);
                Assert.Contains("Actions à risque bloquées", v.Texte);
            }
            // Se balader et combattre restent permis.
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.Parler, null));
            Assert.Contains(_b.AlertesStaff, a => a.Contains("PIN gelé") && a.Contains(Lyon));   // le staff est prévenu, avec l'IP du ticket

            // « C'est moi : débloquer » (l'email) : nouveau PIN, gel levé.
            string jeton = Banc.JetonDe(_b.Email(id, TextesPin.Gele));
            var r = _b.Service.ReinitialiserPin(jeton, "3691", "3691", Lyon);
            Assert.True(r.Ok, r.Motif);
            Assert.True(Banc.Json(r).GetProperty("debloque").GetBoolean());

            // Le PIN a changé : redemandé, et le nouveau passe.
            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(fois)));
            Assert.Contains(Fenetre, t.Lire());
            await PinEnJeu.CodeTapeAsync(s, "3691");
            Assert.Equal(1, fois[0]);
        }

        [Fact]
        public async Task Le_gel_finit_tout_seul_apres_la_duree_reglee()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            for (int i = 0; i < 3; i++)
            {
                await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null);
                await PinEnJeu.CodeTapeAsync(s, "999" + i);
            }
            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));
            Avancer(TimeSpan.FromMinutes(61));
            t.Lire();
            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));
            Assert.Contains(Fenetre, t.Lire());                 // de nouveau la fenêtre, plus le gel
            await PinEnJeu.CodeTapeAsync(s, Pin);
            Assert.True(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));
        }

        // ─── La fenêtre ─────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Une_fenetre_perimee_ne_verifie_rien_et_ne_compte_pas_d_essai()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var fois = new int[1];
            await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(fois));
            Avancer(TimeSpan.FromSeconds(121));
            await PinEnJeu.CodeTapeAsync(s, Pin);
            Assert.Contains("a expiré", t.Lire());
            Assert.Equal(0, fois[0]);
            Assert.Equal(EtatPin.ADemander, _b.Service.PinRequis(PinEnJeu.Contexte(s), ActionControlee.Hdv).Etat);
        }

        [Fact]
        public async Task Un_code_ne_sert_qu_une_fois_et_sans_fenetre_il_va_aux_maisons()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var fois = new int[1];
            var routes = new RoutesPinEnJeu().Messages().ToList();
            Assert.Equal(new[] { ProtocoleMaisons.UtiliserCode, ProtocoleMaisons.CodeSaisi, ProtocoleMaisons.ChangerCode }, routes.Select(r => r.Type));
            Assert.All(routes, r => Assert.False(r.DansLeMonde));      // aussi à l'écran des personnages
            var essai = new ContexteMessage(s, t.Serveur, Array.Empty<byte>(), "", ProtocoleMaisons.UtiliserCode);
            Assert.All(routes, r => Assert.False(r.Prend!(essai)));     // pas de fenêtre du PIN : la maison prend son code

            await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(fois));
            Assert.All(routes, r => Assert.True(r.Prend!(essai)));
            byte[] khv = ConnectionProtocol.Push(ProtocoleMaisons.UtiliserCode, Pb.New().Str(1, Pin).Build());
            await routes[0].Traiter(essai with { Payload = khv });
            await routes[0].Traiter(essai with { Payload = khv });     // le même code deux fois : rien de plus
            Assert.Equal(1, fois[0]);
            Assert.False(routes[0].Prend!(essai));
        }

        [Fact]
        public async Task Le_code_saisi_khw_que_le_jeu_envoie_est_pris_par_la_fenetre_du_PIN()
        {
            // Essai en jeu du 21/11 : dans « Saisie du code », le jeu envoie khw { f1: code } (pas khv) ;
            // sans route, le PIN restait sans réponse et l'achat d'une maison était refusé (« CodePin »).
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            var fois = new int[1];
            var khw = new RoutesPinEnJeu().Messages().Single(r => r.Type == ProtocoleMaisons.CodeSaisi);
            var essai = new ContexteMessage(s, t.Serveur, Array.Empty<byte>(), "", ProtocoleMaisons.CodeSaisi);
            Assert.False(khw.Prend!(essai));
            await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(fois));
            Assert.True(khw.Prend!(essai));
            await khw.Traiter(essai with { Payload = ConnectionProtocol.Push(ProtocoleMaisons.CodeSaisi, Pb.New().Str(1, Pin).Build()) });
            Assert.Equal(1, fois[0]);
            Assert.Contains(new RoutesMaisons().Messages(), r => r.Type == ProtocoleMaisons.CodeSaisi);   // sans fenêtre du PIN : la porte
        }

        [Fact]
        public void La_fenetre_a_autant_de_cases_que_le_PIN_le_plus_long_8_au_plus()
        {
            Assert.Equal(6, PinEnJeu.ChiffresFenetre());
            _b.Service.ReglesDuPin = () => new ReglesPin { LongueurMax = 12 };
            Assert.Equal(PinEnJeu.ChiffresMaxFenetre, PinEnJeu.ChiffresFenetre());
        }

        [Fact]
        public async Task En_anglais_et_en_espagnol()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id, "es");
            await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, Compter(new int[1]));
            await PinEnJeu.CodeTapeAsync(s, Pin);
            Assert.Contains("Código PIN aceptado", t.Lire());
            using var t2 = new Tuyau();
            _pc = "pc-en";
            var s2 = Session(t2, id, "en");
            await PinEnJeu.ExigerAsync(s2, ActionControlee.Hdv, null);
            await PinEnJeu.CodeTapeAsync(s2, Pin);
            Assert.Contains("PIN accepted", t2.Lire());
        }

        // ─── Les gestes : poubelle ──────────────────────────────────────────────────────────

        [Fact]
        public async Task La_poubelle_s_ouvre_apres_le_PIN()
        {
            long id = AvecPin();
            using var t = new Tuyau();
            var s = Session(t, id);
            using (SessionContext.Push(s))
            {
                await BinHandler.OpenAsync(t.Serveur, 1234, 153);
                string lu = t.Lire();
                Assert.Contains(Fenetre, lu);
                Assert.DoesNotContain("type.ankama.com/" + Op.Kci, lu);
                await PinEnJeu.CodeTapeAsync(s, Pin);
                Assert.Contains("type.ankama.com/" + Op.Kci, t.Lire());   // elle s'ouvre toute seule
                Assert.True(s.State.IsBinOpen);
            }
        }

        // ─── L'empreinte du PC : du launcher au jeu ─────────────────────────────────────────

        [Fact]
        public async Task L_empreinte_du_PC_suit_le_ticket_et_le_PIN_reste_memorise_d_une_partie_a_l_autre()
        {
            PinEnJeu.Vider();                                   // le vrai chemin : le registre des lancements
            PinEnJeu.Maintenant = () => _maintenant;
            long id = AvecPin();
            string jeton = LauncherTests.EntrerLauncher(_b, id, appareil: "pc-api");

            Assert.Equal(200, Api("ticket", new { jeton, appareil = "pc-api", idioma = "fr" }));
            Assert.True(ClientLaunchRegistry.TryGetByAccount(id, out var lancement));
            string empreinte = lancement!.Appareil;
            Assert.False(string.IsNullOrEmpty(empreinte));
            Assert.NotEqual("pc-api", empreinte);              // l'empreinte gardée par le serveur, jamais la valeur brute

            using var t = new Tuyau();
            var s = Session(t, id);
            Assert.Equal(empreinte, PinEnJeu.Contexte(s).Appareil);
            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));
            await PinEnJeu.CodeTapeAsync(s, Pin);

            // Le jeu se ferme, le joueur relance depuis le même PC : nouvelle connexion, PIN toujours mémorisé.
            Assert.Equal(200, Api("fin", new { jeton, appareil = "pc-api" }));
            Assert.Equal(200, Api("ticket", new { jeton, appareil = "pc-api", idioma = "fr" }));
            Assert.True(ClientLaunchRegistry.TryGetByAccount(id, out var relance));
            Assert.Equal(empreinte, relance!.Appareil);
            using var t2 = new Tuyau();
            Assert.True(await PinEnJeu.ExigerAsync(Session(t2, id), ActionControlee.Hdv, null));
            Assert.DoesNotContain(Fenetre, t2.Lire());
        }

        private int Api(string route, object corps)
        {
            var r = ControlApi.Responder(LauncherApi.Prefixe + route, "POST", JsonSerializer.Serialize(corps), null, _b.Ip);
            Assert.NotNull(r);
            return r!.Value.Codigo;
        }

        // ─── D1b-208 (suggestion n° 4) : le PIN proposé dès la connexion ───────────────────────

        [Fact]
        public async Task Sans_PIN_il_est_propose_a_la_connexion_une_seule_fois_et_se_choisit()
        {
            PropositionPin.Oublier();
            long id = _b.Actif("nina", "nina@example.com");
            using var t = new Tuyau();
            var s = Session(t, id);

            Assert.True(await PropositionPin.ProposerAsync(s, actif: true));
            string lu = t.Lire();
            Assert.Contains(Fenetre, lu);
            Assert.Contains("pas encore de code PIN", lu);
            Assert.True(PinEnJeu.FenetreOuverte(s));

            await PinEnJeu.CodeTapeAsync(s, Pin);
            await PinEnJeu.CodeTapeAsync(s, Pin);
            lu = t.Lire();
            Assert.Contains("Code PIN enregistré", lu);
            Assert.DoesNotContain("refaire votre action", lu);   // rien à refaire : c'était une proposition

            // Une seule fois, et plus rien une fois le PIN choisi.
            using var t2 = new Tuyau();
            Assert.False(await PropositionPin.ProposerAsync(Session(t2, id), actif: true));
            Assert.DoesNotContain(Fenetre, t2.Lire());
        }

        [Fact]
        public async Task Fermer_la_proposition_remet_a_la_premiere_action_protegee()
        {
            PropositionPin.Oublier();
            long id = _b.Actif("lola", "lola@example.com");
            using var t = new Tuyau();
            var s = Session(t, id);
            Assert.True(await PropositionPin.ProposerAsync(s, actif: true));
            t.Lire();
            // La fenêtre est fermée sans code (plus tard) : elle expire ; l'HDV redemande comme avant.
            Avancer(TimeSpan.FromMinutes(10));
            await PinEnJeu.CodeTapeAsync(s, "");
            t.Lire();
            Assert.False(await PinEnJeu.ExigerAsync(s, ActionControlee.Hdv, null));
            Assert.Contains(Fenetre, t.Lire());
        }

        [Fact]
        public async Task Rien_n_est_propose_avec_un_PIN_ou_le_reglage_coupe()
        {
            PropositionPin.Oublier();
            long avec = AvecPin();
            using var t = new Tuyau();
            Assert.False(await PropositionPin.ProposerAsync(Session(t, avec), actif: true));
            long sans = _b.Actif("mila", "mila@example.com");
            Assert.False(await PropositionPin.ProposerAsync(Session(t, sans), actif: false));
            Assert.DoesNotContain(Fenetre, t.Lire());
            Assert.True(ReglagesPropositionPin.Actif());   // oui au départ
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

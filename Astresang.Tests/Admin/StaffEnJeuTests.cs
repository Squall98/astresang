using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Astresang.Server.Admin.StaffDuJeu;
using Astresang.Server.Handlers;
using Astresang.Server.Ajouts.Commun;
using Astresang.Server.Network;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Astresang.Tests.Admin
{
    /// <summary>Les noms interdits (DP-20) : liste, chiffres déguisés, insultes, ressemblance avec le staff, passe-droits, forme du jeu.</summary>
    public class NomsInterditsTests
    {
        private static ListesNoms Listes(IEnumerable<string>? interdits = null, IEnumerable<PasseDroitNom>? passe = null,
                                         IEnumerable<string>? chat = null, IEnumerable<(string, long)>? staff = null, bool forme = true)
            => new((interdits ?? NomsInterdits.LireMots(ReglagesStaffEnJeuDepart)).ToList(), (passe ?? []).ToList(),
                   (chat ?? ["salope", "nazi"]).ToList(), (staff ?? [("Kaelis", 7L)]).ToList(), forme);

        private static string ReglagesStaffEnJeuDepart => NomsInterdits.NormaliserMots(
            "admin\nmodo\nmoderateur\nmj\ngm\nstaff\nfondateur\nanimateur\nankama")!;

        [Theory]
        [InlineData("M0d0")]
        [InlineData("Modo")]
        [InlineData("Moddo")]
        [InlineData("Môdo")]
        [InlineData("Admin")]
        [InlineData("Superadmin")]
        [InlineData("Mj")]
        [InlineData("Bob-Mj")]
        [InlineData("Le-Modo-Fou")]
        [InlineData("Ankamaster")]
        public void Un_nom_qui_fait_passer_pour_le_staff_est_refuse(string nom)
            => Assert.Equal(NomsInterdits.MotifInterdit, NomsInterdits.Juger(nom, "joueur", 1, Listes())?.Motif);

        [Theory]
        [InlineData("Amjad")]
        [InlineData("Gmork")]
        [InlineData("Bob")]
        [InlineData("Essaizero")]
        [InlineData("Kra-Moulin")]
        public void Un_nom_ordinaire_passe(string nom)
            => Assert.Null(NomsInterdits.Juger(nom, "joueur", 1, Listes()));

        [Theory]
        [InlineData("Kaelis")]
        [InlineData("Kaeliss")]
        [InlineData("Ka3lis")]
        [InlineData("Kaelys")]
        [InlineData("Kelis")]
        public void Un_nom_qui_ressemble_a_celui_d_un_membre_du_staff_est_refuse(string nom)
            => Assert.Equal(NomsInterdits.MotifRessemblance, NomsInterdits.Juger(nom, "joueur", 1, Listes())?.Motif);

        [Fact]
        public void Le_membre_du_staff_peut_prendre_un_nom_qui_ressemble_au_sien()
            => Assert.Null(NomsInterdits.Juger("Kaeliss", "kaelis", 7, Listes()));

        [Fact]
        public void Un_nom_court_du_staff_ne_compte_qu_a_l_identique()
        {
            var l = Listes(staff: [("Lou", 9L)]);
            Assert.Equal(NomsInterdits.MotifRessemblance, NomsInterdits.Juger("Lou", "x", 1, l)?.Motif);
            Assert.Null(NomsInterdits.Juger("Loup", "x", 1, l));
        }

        [Fact]
        public void Un_passe_droit_laisse_ce_compte_seul_prendre_le_nom()
        {
            var l = Listes(passe: [new PasseDroitNom("Modo", "lemodo")]);
            Assert.Null(NomsInterdits.Juger("Modo", "lemodo", 3, l));
            Assert.Equal(NomsInterdits.MotifInterdit, NomsInterdits.Juger("Modo", "autre", 4, l)?.Motif);
        }

        [Theory]
        [InlineData("Salopette")] // un mot de 4 lettres ou plus compte au milieu d'un nom
        [InlineData("Nazikiller")]
        [InlineData("Sal0pe")]
        public void Les_mots_du_filtre_du_chat_comptent_aussi(string nom)
            => Assert.Equal(NomsInterdits.MotifInsulte, NomsInterdits.Juger(nom, "x", 1, Listes())?.Motif);

        [Theory]
        [InlineData("[MJ]Bob")]
        [InlineData("Bob Bob")]
        [InlineData("bob")]
        [InlineData("Bo1")]
        [InlineData("A-b-c-d")]
        [InlineData("Élise")]
        [InlineData("Abcdefghijklmnopqrstu")]
        public void La_forme_du_jeu_est_revérifiée(string nom)
            => Assert.Equal(NomsInterdits.MotifForme, NomsInterdits.Juger(nom, "x", 1, Listes(interdits: [], staff: []))?.Motif);

        [Fact]
        public void Sans_la_forme_du_jeu_les_accents_passent_mais_jamais_un_crochet()
        {
            var l = Listes(interdits: [], staff: [], forme: false);
            Assert.Null(NomsInterdits.Juger("Élise", "x", 1, l));
            Assert.Equal(NomsInterdits.MotifForme, NomsInterdits.Juger("[MJ]Bob", "x", 1, l)?.Motif);
        }

        [Fact]
        public void Les_reglages_se_remettent_en_forme_ou_sont_refuses()
        {
            Assert.Equal("Admin\nmodo", NomsInterdits.NormaliserMots("Admin, modo\nM0d0;"));
            Assert.Null(NomsInterdits.NormaliserMots("ad<min"));
            Assert.Equal("Modo:lemodo", NomsInterdits.NormaliserPasseDroits(" Modo : lemodo \nmodo:lemodo"));
            Assert.Null(NomsInterdits.NormaliserPasseDroits("Modo"));
            Assert.Null(NomsInterdits.NormaliserPasseDroits("Mo do:x"));
        }

        [Fact]
        public void La_liste_de_depart_est_acceptee_par_son_propre_reglage()
            => Assert.NotNull(NomsInterdits.NormaliserMots(ReglagesStaffEnJeu.InterditsDeDepart));
    }

    /// <summary>Le staff en jeu (DP-20) : marque, invisibilité (qui voit qui, annonces filtrées), messages privés bloqués.</summary>
    [Collection("Accroches")]
    public class StaffEnJeuTests : IDisposable
    {
        private const long CompteMj = 9100, CompteJoueur = 9200, CompteModo = 9300;

        public StaffEnJeuTests()
        {
            StaffEnJeu.Vider();
            StaffEnJeu.StaffEssai = c => c == CompteMj || c == CompteModo;
            StaffEnJeu.MarqueEssai = "[MJ]";
        }

        public void Dispose()
        {
            StaffEnJeu.Vider();
            StaffEnJeu.StaffEssai = null;
            StaffEnJeu.MarqueEssai = null;
            Accroches.RetirerFiltreVisibilite("essai-staff");
        }

        [Fact]
        public void La_marque_est_posee_par_le_serveur_devant_le_staff_seulement()
        {
            Assert.Equal("[MJ] Kaelis", StaffEnJeu.NomQuiParle(CompteMj, "Kaelis"));
            Assert.Equal("Bob", StaffEnJeu.NomQuiParle(CompteJoueur, "Bob"));
            StaffEnJeu.MarqueEssai = "";
            Assert.Equal("Kaelis", StaffEnJeu.NomQuiParle(CompteMj, "Kaelis"));
        }

        [Theory]
        [InlineData("[MJ] Kaelis", "Kaelis")]
        [InlineData("<color=#E8A33D>[MJ]</color> Kaelis", "Kaelis")]
        [InlineData("Kaelis", "Kaelis")]
        [InlineData("[#KEKA-BRON#]", "")]
        public void La_marque_se_retire_pour_repondre(string montre, string nom)
            => Assert.Equal(nom, StaffEnJeu.SansMarque(montre));

        [Fact]
        public void Invisible_seulement_s_il_le_choisit_et_reste_du_staff()
        {
            Assert.False(StaffEnJeu.EstInvisible(CompteMj));
            StaffEnJeu.Poser(CompteMj, new EtatStaff(true, false));
            Assert.True(StaffEnJeu.EstInvisible(CompteMj));
            StaffEnJeu.StaffEssai = _ => false; // son rôle lui est retiré
            Assert.False(StaffEnJeu.EstInvisible(CompteMj));
        }

        [Fact]
        public void Les_messages_prives_bloques_laissent_repondre_qui_il_vient_d_ecrire()
        {
            Assert.False(StaffEnJeu.MpRefuse(CompteMj, 555));
            StaffEnJeu.Poser(CompteMj, new EtatStaff(false, true));
            Assert.True(StaffEnJeu.MpRefuse(CompteMj, 555));
            StaffEnJeu.NoterEcrit(CompteMj, 555);
            Assert.False(StaffEnJeu.MpRefuse(CompteMj, 555));
            Assert.True(StaffEnJeu.MpRefuse(CompteMj, 556));
            StaffEnJeu.Poser(CompteMj, new EtatStaff(false, false));
            Assert.False(StaffEnJeu.MpRefuse(CompteMj, 556));
        }

        [Fact]
        public void L_etat_est_garde_dans_la_base_et_relu()
        {
            string fichier = Path.Combine(Path.GetTempPath(), $"staff-{Guid.NewGuid():N}.db");
            string cx = $"Data Source={fichier};Pooling=False";
            try
            {
                StaffEnJeu.Ouvrir(cx);
                StaffEnJeu.Poser(CompteMj, new EtatStaff(true, true));
                StaffEnJeu.Poser(CompteModo, new EtatStaff(false, false));
                StaffEnJeu.Vider();
                StaffEnJeu.StaffEssai = c => c == CompteMj || c == CompteModo;
                Assert.False(StaffEnJeu.EstInvisible(CompteMj));
                StaffEnJeu.Ouvrir(cx);
                Assert.Equal(new EtatStaff(true, true), StaffEnJeu.Etat(CompteMj));
                Assert.Equal(new EtatStaff(false, false), StaffEnJeu.Etat(CompteModo));
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { File.Delete(fichier); } catch (IOException) { }
            }
        }

        [Fact]
        public void Le_staff_voit_l_invisible_les_joueurs_non_et_lui_voit_tout()
        {
            var mj = Session(CompteMj, 71001);
            var joueur = Session(CompteJoueur, 71002);
            var modo = Session(CompteModo, 71003);
            Assert.True(SessionRegistry.Register(mj) && SessionRegistry.Register(joueur) && SessionRegistry.Register(modo));
            try
            {
                Accroches.AjouterFiltreVisibilite("essai-staff", StaffEnJeu.Voit);
                StaffEnJeu.Poser(CompteMj, new EtatStaff(true, false));
                Assert.False(Accroches.Voit(joueur.CharacterId, mj));
                Assert.True(Accroches.Voit(modo.CharacterId, mj));
                Assert.True(Accroches.Voit(mj.CharacterId, joueur));
                Assert.True(Accroches.Voit(mj.CharacterId, mj));

                // Ce qui parle de lui (sa marche, son arrivée) ne part pas au joueur ; une ligne de chat si.
                byte[] marche = ConnectionProtocol.BuildActorLeft(mj.CharacterId);
                var cibles = new[] { joueur, modo };
                var restent = SessionRegistry.SansLesAveugles(cibles, marche, mj.Id);
                Assert.Equal(new[] { modo }, restent);
                byte[] autre = ConnectionProtocol.BuildActorLeft(424242);
                Assert.Equal(cibles, SessionRegistry.SansLesAveugles(cibles, autre, mj.Id));

                StaffEnJeu.Poser(CompteMj, new EtatStaff(false, false));
                Assert.Equal(cibles, SessionRegistry.SansLesAveugles(cibles, marche, mj.Id));
            }
            finally
            {
                SessionRegistry.Unregister(mj);
                SessionRegistry.Unregister(joueur);
                SessionRegistry.Unregister(modo);
            }
        }

        [Theory]
        [InlineData(300L)]
        [InlineData(71001L)]
        [InlineData(13825564L)]
        public void Un_paquet_parle_d_un_acteur_s_il_porte_son_numero(long numero)
        {
            Assert.True(SessionRegistry.ParleDe(ConnectionProtocol.BuildActorLeft(numero), numero));
            Assert.False(SessionRegistry.ParleDe(ConnectionProtocol.BuildActorLeft(numero + 1), numero));
        }

        [Theory]
        [InlineData("", false, true)]
        [InlineData("", true, false)]
        [InlineData("oui", true, true)]
        [InlineData("non", false, false)]
        [InlineData("peut-être", false, null)]
        public void Les_commandes_basculent_ou_suivent_le_mot(string mot, bool actuel, bool? attendu)
            => Assert.Equal(attendu, ModuleStaffEnJeu.Choix(mot, actuel));

        private static GameSession Session(long compte, long perso)
        {
            var s = GameSession.SinSocket();
            s.BindAccount(compte, 1);
            s.State.CharacterId = perso;
            s.State.MapId = 990001;
            s.EnterWorld();
            return s;
        }
    }
}

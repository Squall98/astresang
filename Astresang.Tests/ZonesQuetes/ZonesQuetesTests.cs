using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.ZonesQuetes;
using Astresang.Server.Reglages;
using Astresang.World.Content;
using Xunit;

namespace Astresang.Tests.ZonesQuetes
{
    /// <summary>
    /// Zones fermées par une quête (étape D1b-09) : la liste du réglage, le jugement d'un passage,
    /// et la phrase dite au joueur. Le branchement dans les handlers est prouvé en jeu.
    /// </summary>
    [Collection("Réglages du serveur")]
    public class ZonesQuetesTests
    {
        private static readonly Lieu Astrub = new(95, 0);
        private static readonly Lieu Cania = new(53, 0);
        private static readonly Lieu Frigost = new(600, 20);
        private static readonly Lieu FrigostVillage = new(601, 20);

        /// <summary>Un joueur qui a fini ces quêtes et a ce niveau.</summary>
        private static Criterion.Resolver Joueur(int niveau, params int[] quetesFinies) => c => c.Code switch
        {
            "Qf" => c.Operator == '=' ? (quetesFinies.Contains((int)c.Value) ? Answer.True : Answer.False)
                  : c.Operator == '!' ? (quetesFinies.Contains((int)c.Value) ? Answer.False : Answer.True)
                  : Answer.Unknown,
            "PL" => Criterion.Compare(c.Operator, niveau, c.Value),
            _ => Answer.Unknown,
        };

        private static List<Verrou> Liste(string texte)
        {
            Assert.True(VerrousDeZones.Lire(texte, out var verrous, out string erreur), erreur);
            return verrous;
        }

        [Fact]
        public void Au_depart_tout_est_ouvert()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal("", s.Valeur(ReglagesZonesQuetes.Liste));
            Assert.True(s.Booleen(ReglagesZonesQuetes.Actif));
            Assert.True(VerrousDeZones.Lire(s.Valeur(ReglagesZonesQuetes.Liste), out var verrous, out _));
            Assert.Empty(verrous);
            Assert.True(VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(1)).Ouvert);
        }

        [Fact]
        public void La_liste_se_lit_et_se_remet_en_forme()
        {
            var verrous = Liste(" 53 : Qf=489 ;r20:Qf = 489 & PL>59 ; ");
            Assert.Equal(2, verrous.Count);
            Assert.Equal(new Verrou(false, 53, "Qf=489"), verrous[0]);
            Assert.Equal(new Verrou(true, 20, "Qf=489&PL>59"), verrous[1]);
            Assert.Equal("53:Qf=489 ; r20:Qf=489&PL>59", VerrousDeZones.Normaliser(" 53 : Qf=489 ;r20:Qf = 489 & PL>59 ; "));
        }

        [Theory]
        [InlineData("53")]                 // sans condition
        [InlineData("abc:Qf=1")]           // zone illisible
        [InlineData("53:Xx=1")]            // lettre inconnue du serveur
        [InlineData("53:Qf=")]             // condition coupée
        [InlineData("53:Qf=abc")]          // argument pas un nombre
        public void Une_liste_illisible_est_refusee_par_le_reglage(string texte)
        {
            Assert.Null(VerrousDeZones.Normaliser(texte));

            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            var r = s.Changer(ReglagesZonesQuetes.Liste, texte, "test");
            Assert.False(r.Ok);
            Assert.Equal("", s.Valeur(ReglagesZonesQuetes.Liste));
        }

        [Fact]
        public void Le_reglage_accepte_une_liste_juste_et_la_garde_en_forme()
        {
            var s = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            var r = s.Changer(ReglagesZonesQuetes.Liste, "53:Qf=489;r20:PL>59", "test");
            Assert.True(r.Ok);
            Assert.Equal("53:Qf=489 ; r20:PL>59", s.Valeur(ReglagesZonesQuetes.Liste));
        }

        [Fact]
        public void Zone_fermee_refusee_puis_ouverte_quand_la_quete_est_finie()
        {
            var verrous = Liste("53:Qf=489");

            var refus = VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(200));
            Assert.False(refus.Ouvert);
            Assert.Equal(verrous[0], refus.Ferme);

            Assert.True(VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(1, 489)).Ouvert);
            // Rien ne change ailleurs.
            Assert.True(VerrousDeZones.Juger(Cania, Astrub, verrous, Joueur(1)).Ouvert);
            Assert.True(VerrousDeZones.Juger(Astrub, Frigost, verrous, Joueur(1)).Ouvert);
        }

        [Fact]
        public void Une_region_ferme_toutes_ses_sous_zones_et_on_s_y_promene_une_fois_dedans()
        {
            var verrous = Liste("r20:Qf=489&PL>59");

            Assert.False(VerrousDeZones.Juger(Astrub, Frigost, verrous, Joueur(100)).Ouvert);
            Assert.False(VerrousDeZones.Juger(Astrub, FrigostVillage, verrous, Joueur(30, 489)).Ouvert);
            Assert.True(VerrousDeZones.Juger(Astrub, FrigostVillage, verrous, Joueur(60, 489)).Ouvert);

            // Déjà dans la région (entré avant la fermeture) : il passe d'une sous-zone à l'autre, et il sort.
            Assert.True(VerrousDeZones.Juger(Frigost, FrigostVillage, verrous, Joueur(1)).Ouvert);
            Assert.True(VerrousDeZones.Juger(Frigost, Astrub, verrous, Joueur(1)).Ouvert);
        }

        [Fact]
        public void On_ne_bloque_jamais_quelqu_un_dans_une_zone_fermee()
        {
            var verrous = Liste("r20:Qf=1 ; 53:Qf=2");
            var verdict = VerrousDeZones.Juger(Frigost, Cania, verrous, Joueur(1));
            Assert.True(verdict.Ouvert);
            Assert.Contains("zone fermée", verdict.Note);
        }

        [Fact]
        public void Deux_verrous_sur_la_meme_zone_doivent_etre_remplis_tous_les_deux()
        {
            var verrous = Liste("53:Qf=1 ; 53:PL>99");
            Assert.False(VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(150)).Ouvert);
            Assert.False(VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(50, 1)).Ouvert);
            Assert.True(VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(150, 1)).Ouvert);
        }

        [Fact]
        public void Une_condition_inconnue_ferme_plutot_que_d_ouvrir()
        {
            var verrous = new List<Verrou> { new(false, 53, "Zz=1") };
            Assert.False(VerrousDeZones.Juger(Astrub, Cania, verrous, Joueur(200, 1)).Ouvert);
        }

        [Fact]
        public void Une_carte_sans_sous_zone_connue_n_est_jamais_fermee()
        {
            var verrous = Liste("53:Qf=1 ; r20:Qf=1");
            Assert.True(VerrousDeZones.Juger(Astrub, new Lieu(0, 0), verrous, Joueur(1)).Ouvert);
        }

        [Fact]
        public void Le_refus_dit_la_quete_ou_le_niveau_qui_manque()
        {
            Assert.Equal(new List<int> { 489, 12 }, VerrousDeZones.QuetesAFinir("(Qf=489|Qc=489)&Qf=12&PL>59"));
            Assert.Empty(VerrousDeZones.QuetesAFinir("Qf!489"));
            Assert.Equal(60, VerrousDeZones.NiveauDemande("Qf=1&PL>59"));
            Assert.Equal(0, VerrousDeZones.NiveauDemande("Qf=1"));

            Assert.Equal("« Champs » est fermée pour vous.", TextesZones.Get("fr", "ferme.zone", "Champs"));
            Assert.Equal("Finish the quest \"X\" first.", TextesZones.Get("en", "manque.quete", "X"));
            Assert.Equal("Hay que ser al menos de nivel 60.", TextesZones.Get("es", "manque.niveau", 60));
        }
    }
}

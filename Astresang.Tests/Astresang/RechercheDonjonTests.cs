using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.RechercheDonjon;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// La recherche de donjon (étape D1b-21, IV.19, RF.42, V.7, MA.22) : la file Duo / Équipe, le
    /// contrôle de présence de 60 s, le blocage de 10 min, le retour en file à sa place, le bonus de
    /// groupe dans le plafond, et les messages décodés de la fenêtre officielle.
    /// </summary>
    public class RechercheDonjonTests
    {
        private static readonly DateTime T0 = new(2026, 11, 8, 8, 0, 0);
        private const int Crypte = 90;
        private const int Autre = 91;

        private static FileDonjon NouvelleFile(Func<long, bool>? occupe = null) => new()
        {
            DelaiReponse = () => TimeSpan.FromSeconds(60),
            Blocage = () => TimeSpan.FromMinutes(10),
            Occupe = occupe ?? (_ => false),
        };

        private static Inscrit Seul(long id, bool duo = true, bool equipe = true, params int[] donjons)
            => new() { Joueurs = new[] { id }, Donjons = new HashSet<int>(donjons.Length == 0 ? new[] { Crypte } : donjons), Duo = duo, Equipe = equipe };

        private static Inscrit Groupe(int groupe, bool duo, bool equipe, params long[] ids)
            => new() { Joueurs = ids, Groupe = groupe, Donjons = new HashSet<int> { Crypte }, Duo = duo, Equipe = equipe };

        private static Controle Trouve(List<Evenement> evts) => Assert.Single(evts.OfType<GroupeTrouve>()).Controle;

        // ─── La file ─────────────────────────────────────────────────────────────

        [Fact]
        public void Deux_joueurs_en_Duo_forment_un_groupe_et_partent_quand_les_deux_acceptent()
        {
            var file = NouvelleFile();
            Assert.Null(file.Inscrire(Seul(1, equipe: false), T0));
            Assert.Empty(file.Tic(T0));
            Assert.Null(file.Inscrire(Seul(2, equipe: false), T0.AddSeconds(5)));

            var c = Trouve(file.Tic(T0.AddSeconds(6)));
            Assert.Equal(Crypte, c.Donjon);
            Assert.Equal(new long[] { 1, 2 }, c.Joueurs);
            Assert.Equal(T0.AddSeconds(66), c.Echeance);
            Assert.Equal(0, file.EnAttente);

            var e1 = file.Repondre(1, true, T0.AddSeconds(10));
            Assert.Single(e1.OfType<ReponseDonnee>());
            Assert.Empty(e1.OfType<GroupePret>());
            var e2 = file.Repondre(2, true, T0.AddSeconds(12));
            Assert.Same(c, Assert.Single(e2.OfType<GroupePret>()).Controle);
            Assert.Equal(0, file.ControlesEnCours);
        }

        [Fact]
        public void Un_refus_bloque_dix_minutes_et_l_autre_reste_en_file_a_sa_place()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0.AddSeconds(30));
            Trouve(file.Tic(T0.AddSeconds(31)));
            file.Repondre(1, true, T0.AddSeconds(35));

            var annule = Assert.Single(file.Repondre(2, false, T0.AddSeconds(40)).OfType<GroupeAnnule>());
            Assert.Equal(CauseEchec.Refus, annule.Cause);
            Assert.Equal(new long[] { 2 }, annule.Fautifs);
            Assert.Equal(new long[] { 1 }, annule.RetournentEnFile);

            Assert.Equal(T0.AddSeconds(40).AddMinutes(10), file.BloqueJusqua(2, T0.AddMinutes(1)));
            string? non = file.Inscrire(Seul(2), T0.AddMinutes(5));
            Assert.NotNull(non);
            Assert.Contains("bloquée", non);
            Assert.Contains("min", non);

            // Celui qui avait accepté est toujours en file, depuis son heure d'arrivée.
            var (attend, _) = file.Ou(1);
            Assert.Equal(T0, attend!.Depuis);

            // Dix minutes plus tard, le refuseur peut revenir, et le groupe se reforme.
            Assert.Null(file.BloqueJusqua(2, T0.AddSeconds(41).AddMinutes(10)));
            Assert.Null(file.Inscrire(Seul(2), T0.AddSeconds(41).AddMinutes(10)));
            Trouve(file.Tic(T0.AddSeconds(42).AddMinutes(10)));
        }

        [Fact]
        public void Sans_reponse_en_60_secondes_le_silencieux_est_bloque()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0);
            Trouve(file.Tic(T0));
            file.Repondre(2, true, T0.AddSeconds(20));

            Assert.Empty(file.Tic(T0.AddSeconds(59)).OfType<GroupeAnnule>());
            var annule = Assert.Single(file.Tic(T0.AddSeconds(60)).OfType<GroupeAnnule>());
            Assert.Equal(CauseEchec.Delai, annule.Cause);
            Assert.Equal(new long[] { 1 }, annule.Fautifs);
            Assert.NotNull(file.BloqueJusqua(1, T0.AddMinutes(5)));
            Assert.Null(file.BloqueJusqua(2, T0.AddMinutes(5)));
            Assert.Equal(1, file.EnAttente);
        }

        [Fact]
        public void Quitter_pendant_le_controle_ne_bloque_pas_mais_le_groupe_ne_part_pas()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0);
            Trouve(file.Tic(T0));

            var annule = Assert.Single(file.Quitter(1).OfType<GroupeAnnule>());
            Assert.Equal(CauseEchec.Depart, annule.Cause);
            Assert.Null(file.BloqueJusqua(1, T0.AddSeconds(1)));
            Assert.Equal(1, file.EnAttente);
            Assert.Equal((null, null), file.Ou(1));
        }

        [Fact]
        public void Un_groupe_de_trois_est_complete_a_quatre_par_la_file()
        {
            var file = NouvelleFile();
            Assert.Null(file.Inscrire(Groupe(70001, duo: true, equipe: true, 10, 11, 12), T0));
            Assert.Null(file.Inscrire(Seul(13), T0.AddSeconds(1)));

            var c = Trouve(file.Tic(T0.AddSeconds(2)));
            Assert.Equal(4, c.Taille);
            Assert.Equal(new long[] { 10, 11, 12, 13 }, c.Joueurs);
        }

        [Fact]
        public void Un_groupe_de_trois_ne_peut_pas_choisir_la_file_Duo_seule()
        {
            var file = NouvelleFile();
            string? non = file.Inscrire(Groupe(70001, duo: true, equipe: false, 10, 11, 12), T0);
            Assert.NotNull(non);
            Assert.Contains("Équipe", non);
        }

        [Fact]
        public void Equipe_seule_attend_quatre_joueurs()
        {
            var file = NouvelleFile();
            for (long id = 1; id <= 3; id++) file.Inscrire(Seul(id, duo: false), T0);
            Assert.Empty(file.Tic(T0));
            file.Inscrire(Seul(4, duo: false), T0);
            Assert.Equal(4, Trouve(file.Tic(T0)).Taille);
        }

        [Fact]
        public void Duo_et_Equipe_coches_partent_sur_le_premier_groupe_complet()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0);
            Assert.Equal(2, Trouve(file.Tic(T0)).Taille);
        }

        [Fact]
        public void Deux_groupes_deja_formes_ne_sont_pas_fondus_en_un()
        {
            var file = NouvelleFile();
            file.Inscrire(Groupe(1, true, true, 1, 2), T0);
            file.Inscrire(Groupe(2, true, true, 3, 4), T0);
            var evts = file.Tic(T0);
            // Chaque groupe de deux part seul en Duo : jamais les deux groupes ensemble.
            Assert.Equal(2, evts.OfType<GroupeTrouve>().Count());
            Assert.All(evts.OfType<GroupeTrouve>(), t => Assert.Single(t.Controle.Unites));
        }

        [Fact]
        public void Un_joueur_en_combat_reste_en_file_mais_n_est_pas_choisi()
        {
            bool enCombat = true;
            var file = NouvelleFile(id => id == 2 && enCombat);
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0);
            Assert.Empty(file.Tic(T0));
            Assert.Equal(2, file.EnAttente);
            enCombat = false;
            Trouve(file.Tic(T0.AddSeconds(1)));
        }

        [Fact]
        public void Les_donjons_coches_ne_se_melangent_pas()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1, true, true, Crypte), T0);
            file.Inscrire(Seul(2, true, true, Autre), T0);
            Assert.Empty(file.Tic(T0));
            file.Inscrire(Seul(3, true, true, Autre, Crypte), T0.AddSeconds(1));
            var c = Trouve(file.Tic(T0.AddSeconds(1)));
            Assert.Contains(3L, c.Joueurs);
        }

        [Fact]
        public void On_ne_s_inscrit_pas_deux_fois_ni_sans_donjon()
        {
            var file = NouvelleFile();
            Assert.Null(file.Inscrire(Seul(1), T0));
            Assert.NotNull(file.Inscrire(Seul(1), T0));
            Assert.NotNull(file.Inscrire(new Inscrit { Joueurs = new long[] { 5 }, Donjons = new HashSet<int>(), Duo = true }, T0));
        }

        [Fact]
        public void Au_depart_celui_qui_n_a_plus_sa_clef_sort_sans_blocage_et_les_autres_restent()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0);
            var c = Trouve(file.Tic(T0));
            file.Repondre(1, true, T0);
            file.Repondre(2, true, T0);

            var annule = file.EchecAuDepart(c, new long[] { 2 });
            Assert.Equal(CauseEchec.Acces, annule.Cause);
            Assert.Null(file.BloqueJusqua(2, T0.AddSeconds(1)));
            Assert.Equal(new long[] { 1 }, annule.RetournentEnFile);
        }

        [Fact]
        public void Le_reste_se_dit_en_minutes_et_secondes()
        {
            Assert.Equal("10 min 00 s", FileDonjon.Reste(TimeSpan.FromMinutes(10)));
            Assert.Equal("45 s", FileDonjon.Reste(TimeSpan.FromSeconds(45)));
        }

        // ─── Le bonus de groupe (RF.42) ──────────────────────────────────────────

        [Theory]
        [InlineData(1, 0)]
        [InlineData(2, 10)]
        [InlineData(3, 0)]
        [InlineData(4, 20)]
        [InlineData(6, 20)]
        public void Le_bonus_vaut_10_a_deux_20_a_quatre_rien_a_trois(int joueurs, int attendu)
            => Assert.Equal(attendu, BonusGroupeDonjon.Pourcent(joueurs, 10, 0, 20));

        [Fact]
        public void Le_bonus_compte_dans_le_plafond_des_bonus_personnels()
        {
            var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            var registre = RegistreTaux.AvecLesSourcesDeBase();
            registre.Inscrire(new SourceTaux(BonusGroupeDonjon.NomSource, CoucheTaux.Personnel,
                (g, _) => g is GainTaux.Xp or GainTaux.Butin ? BonusGroupeDonjon.Pourcent(4, 10, 0, 20) : 0m));
            registre.Inscrire(new SourceTaux("potion", CoucheTaux.Personnel, (g, _) => g == GainTaux.Xp ? 40m : 0m));

            var calcul = registre.Calculer(GainTaux.Xp, new ContexteTaux { Niveau = 120, Reglages = reglages });
            var perso = calcul.Couches.Single(c => c.Couche == CoucheTaux.Personnel);
            Assert.True(perso.Plafonnee);
            Assert.Equal(1.5m, perso.Facteur);
            Assert.Contains(perso.Lignes, l => l.Source == BonusGroupeDonjon.NomSource && l.Valeur == 20m);
        }

        [Fact]
        public void La_source_inscrite_ne_donne_rien_hors_d_un_donjon()
        {
            var reglages = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            var source = BonusGroupeDonjon.Source();
            Assert.Equal(0m, source.Valeur(GainTaux.Xp, new ContexteTaux { Personnage = 987654321, Reglages = reglages }));
            Assert.Equal(0m, source.Valeur(GainTaux.Kamas, new ContexteTaux { Personnage = 987654321, Reglages = reglages }));
        }

        [Fact]
        public void Les_reglages_ont_les_valeurs_de_depart_des_decisions()
        {
            // D1b-237 (DV.184) : bonus à deux et à quatre coupés au départ (0, comme l'officiel) ; réglables au panel.
            var r = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.Equal(60, r.Entier("recherche_donjon.secondes_reponse"));
            Assert.Equal(10, r.Entier("recherche_donjon.minutes_blocage"));
            Assert.Equal(20, r.Entier("recherche_donjon.ecart_niveau"));
            Assert.Equal(0, r.Entier("recherche_donjon.bonus_duo"));
            Assert.Equal(0, r.Entier("recherche_donjon.bonus_trois"));
            Assert.Equal(0, r.Entier("recherche_donjon.bonus_equipe"));
            Assert.True(r.Booleen("recherche_donjon.bonus_amis"));
            Assert.False(r.Booleen("recherche_donjon.fenetre"));
        }

        // ─── Les messages de la fenêtre officielle ───────────────────────────────

        [Fact]
        public void La_demande_classique_donne_les_donjons_coches_en_liste_tassee_ou_non()
        {
            byte[] tasse = Pb.New().Msg(1, Pb.New().Packed(1, new long[] { 90, 3, 164 })).Build();
            Assert.Equal(new[] { 90, 3, 164 }, ProtocoleRechercheDonjon.DonjonsDemandes(tasse));
            byte[] libre = Pb.New().Msg(1, Pb.New().Var(1, 90).Var(1, 7)).Build();
            Assert.Equal(new[] { 90, 7 }, ProtocoleRechercheDonjon.DonjonsDemandes(libre));
            Assert.False(ProtocoleRechercheDonjon.EstAleatoire(tasse));

            byte[] aleatoire = Pb.New().Msg(3, Pb.New().Var(1, 2)).Build();
            Assert.True(ProtocoleRechercheDonjon.EstAleatoire(aleatoire));
            Assert.Empty(ProtocoleRechercheDonjon.DonjonsDemandes(aleatoire));
        }

        [Fact]
        public void Le_groupe_trouve_porte_chacun_son_etat_le_temps_et_le_donjon()
        {
            var file = NouvelleFile();
            file.Inscrire(Seul(1), T0);
            file.Inscrire(Seul(2), T0);
            var c = Trouve(file.Tic(T0));
            file.Repondre(1, true, T0.AddSeconds(10));

            byte[] kif = ProtocoleRechercheDonjon.Controle(c, T0.AddSeconds(10), 1, id => id == 1 ? (1, 8) : (0, 11));
            var champs = ProtoMessage.Parse(kif).Fields;
            var membres = champs.Where(f => f.FieldNumber == 1).Select(f => ProtoMessage.Parse(f.BytesValue).Fields).ToList();
            Assert.Equal(2, membres.Count);
            Assert.Equal(1, membres[0].Single(f => f.FieldNumber == 1).VarIntValue);   // a accepté
            Assert.Equal(8, membres[0].Single(f => f.FieldNumber == 3).VarIntValue);   // sa classe
            Assert.DoesNotContain(membres[1], f => f.FieldNumber == 1);              // attend encore
            Assert.Equal(50, champs.Single(f => f.FieldNumber == 2).VarIntValue);      // secondes restantes
            Assert.Equal(1, champs.Single(f => f.FieldNumber == 3).VarIntValue);       // a déjà répondu
            Assert.Equal(Crypte, champs.Single(f => f.FieldNumber == 4).VarIntValue);
        }

        [Fact]
        public void La_commande_est_au_catalogue_pour_tous_les_joueurs()
        {
            var fiche = CommandHandler.Catalogue.Single(f => f.Nom == ".recherche");
            Assert.Equal(CommandHandler.CategorieJoueurs, fiche.Categorie);
            Assert.Contains(".rdd", fiche.Alias);
        }
    }
}

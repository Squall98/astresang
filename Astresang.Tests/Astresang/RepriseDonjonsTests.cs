using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Astresang.Server.Ajouts.RechercheDonjon;
using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Reprise des donjons en groupe (étape D1b-56, reprise de D1b-08 et D1b-21) : l'accord de chacun
    /// avant d'être amené devant l'entrée, et les messages qui ferment le popup de la recherche de donjon.
    /// </summary>
    public class RepriseDonjonsTests
    {
        private static readonly DateTime T0 = new(2026, 11, 17, 21, 0, 0);

        private static PropositionAppel Prop(long membre, DateTime echeance)
            => new(membre, 1, "Chef", 90, 120063489, echeance);

        // ─── L'accord avant de venir devant l'entrée ─────────────────────────────

        [Fact]
        public void Une_proposition_se_prend_une_fois_dans_le_delai()
        {
            var p = new PropositionsAppel();
            p.Proposer(Prop(2, T0.AddSeconds(60)));
            Assert.True(p.EnAttente(2, T0.AddSeconds(30)));
            var prise = p.Prendre(2, T0.AddSeconds(30));
            Assert.NotNull(prise);
            Assert.Equal(90, prise!.Donjon);
            Assert.Null(p.Prendre(2, T0.AddSeconds(31)));   // déjà répondu
        }

        [Fact]
        public void Une_proposition_expiree_ne_fait_venir_personne()
        {
            var p = new PropositionsAppel();
            p.Proposer(Prop(2, T0.AddSeconds(60)));
            Assert.False(p.EnAttente(2, T0.AddSeconds(61)));
            Assert.Null(p.Prendre(2, T0.AddSeconds(61)));
        }

        [Fact]
        public void La_derniere_proposition_remplace_la_precedente_et_chacun_a_la_sienne()
        {
            var p = new PropositionsAppel();
            p.Proposer(Prop(2, T0.AddSeconds(60)));
            p.Proposer(Prop(2, T0.AddSeconds(120)) with { Donjon = 91 });
            p.Proposer(Prop(3, T0.AddSeconds(60)));
            Assert.Equal(91, p.Prendre(2, T0.AddSeconds(90))!.Donjon);
            Assert.Null(p.Prendre(4, T0));
            Assert.NotNull(p.Prendre(3, T0));
        }

        [Fact]
        public void L_accord_est_demande_par_defaut_avec_60_secondes()
        {
            var r = new ServiceReglages(ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly), null, Profil.Developpement);
            Assert.True(r.Booleen(AppelDuGroupe.CleAccord));
            Assert.Equal(60, r.Entier(AppelDuGroupe.CleSecondes));
            Assert.Equal(0, r.Entier("recherche_donjon.raison_annulation"));
            Assert.False(r.Booleen("recherche_donjon.fenetre"));   // pas encore revu à l'écran
        }

        [Fact]
        public void La_commande_venir_est_au_catalogue_pour_tous_les_joueurs()
        {
            var fiche = CommandHandler.Catalogue.Single(f => f.Nom == ".venir");
            Assert.Equal(CommandHandler.CategorieJoueurs, fiche.Categorie);
        }

        [Fact]
        public void Les_textes_de_l_appel_sont_dans_le_fichier_dans_les_trois_langues()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "Astresang.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string chemin = Path.Combine(d!.FullName, "datos", TextesDonjonsGroupe.Fichier);
            using var doc = JsonDocument.Parse(File.ReadAllText(chemin));
            var fr = doc.RootElement.GetProperty("fr").EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList();
            Assert.Contains("proposition", fr);
            foreach (string langue in new[] { "es", "en" })
                Assert.Equal(fr, doc.RootElement.GetProperty(langue).EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList());

            TextesDonjonsGroupe.CheminForce = chemin;
            try
            {
                Assert.Equal("Chef te propose de venir devant l'entrée de « Crypte ». Tape .venir oui pour y aller (ou .venir non), dans les 60 secondes.",
                             TextesDonjonsGroupe.Get("fr", "proposition", "Chef", "Crypte", 60));
                Assert.StartsWith("Chef te propone", TextesDonjonsGroupe.Get("es", "proposition", "Chef", "Crypte", 60));
                Assert.StartsWith("Chef invites", TextesDonjonsGroupe.Get("en", "proposition", "Chef", "Crypte", 60));
                Assert.StartsWith("Chef te propose", TextesDonjonsGroupe.Get("de", "proposition", "Chef", "Crypte", 60));   // langue inconnue : français
            }
            finally { TextesDonjonsGroupe.CheminForce = null; }
        }

        [Fact]
        public void Sans_fichier_les_textes_prennent_le_francais_de_repli()
        {
            TextesDonjonsGroupe.CheminForce = Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}.json");
            try { Assert.Equal("Bob ne vient pas.", TextesDonjonsGroupe.Get("en", "refuse_appelant", "Bob")); }
            finally { TextesDonjonsGroupe.CheminForce = null; }
        }

        // ─── Le popup de la recherche de donjon se ferme ─────────────────────────

        [Fact]
        public void L_entree_porte_le_donjon_dans_le_premier_choix()
        {
            var champs = ProtoMessage.Parse(ProtocoleRechercheDonjon.EntreeDans(90)).Fields;
            var f1 = Assert.Single(champs);
            Assert.Equal(1, f1.FieldNumber);
            Assert.Equal(90, Assert.Single(ProtoMessage.Parse(f1.BytesValue).Fields, g => g.FieldNumber == 1).VarIntValue);
            Assert.Equal("kjl", ProtocoleRechercheDonjon.Entree);
        }

        [Fact]
        public void Annulation_et_sortie_sans_raison_sont_vides_et_avec_raison_la_portent()
        {
            Assert.Empty(ProtocoleRechercheDonjon.AnnulationPour(0));
            Assert.Empty(ProtocoleRechercheDonjon.SortiePour(0));
            Assert.Equal(3, Assert.Single(ProtoMessage.Parse(ProtocoleRechercheDonjon.AnnulationPour(3)).Fields).VarIntValue);
            Assert.Equal(("kjv", "kje"), (ProtocoleRechercheDonjon.Annulation, ProtocoleRechercheDonjon.Sortie));
        }

        [Fact]
        public void Apres_un_refus_le_popup_se_ferme_chez_tous_et_seul_le_fautif_sort_de_la_file()
        {
            var file = new FileDonjon
            {
                DelaiReponse = () => TimeSpan.FromSeconds(60),
                Blocage = () => TimeSpan.FromMinutes(10),
                Occupe = _ => false,
            };
            file.Inscrire(new Inscrit { Joueurs = new long[] { 1 }, Donjons = new HashSet<int> { 90 }, Duo = true, Equipe = true }, T0);
            file.Inscrire(new Inscrit { Joueurs = new long[] { 2 }, Donjons = new HashSet<int> { 90 }, Duo = true, Equipe = true }, T0);
            Assert.Single(file.Tic(T0).OfType<GroupeTrouve>());
            var annule = Assert.Single(file.Repondre(2, false, T0.AddSeconds(5)).OfType<GroupeAnnule>());

            var (fermer, sortent) = ProtocoleRechercheDonjon.FenetresApresAnnulation(annule);
            Assert.Equal(new long[] { 1, 2 }, fermer.OrderBy(x => x));
            Assert.Equal(new long[] { 2 }, sortent);
        }
    }
}

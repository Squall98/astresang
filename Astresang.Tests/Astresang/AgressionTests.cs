using System;
using System.Collections.Generic;
using System.Linq;
using Astresang.Server.Ajouts.Agression;
using Astresang.Server.Managers;
using Astresang.World.Content;
using Astresang.World.Maps;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>Les monstres agressifs (étape D1b-34) : la règle officielle et les données du client.</summary>
    public class AgressionTests
    {
        private const int Joueur = 300;
        private static readonly Agression.Fiche Classique = new(3, 50, 10_000, "PO=9910");
        private static readonly Agression.Fiche Toujours = new(3, -200, 10_000, "PO=9910");

        private static int CaseA(int distance)
            => Enumerable.Range(0, 560).First(c => MapGeometry.Distance(c, Joueur) == distance);

        private static MobSpawnManager.MobGroup Groupe(long id, int cellule, params (int Monstre, int Niveau)[] membres)
            => new()
            {
                MobId = id,
                CellId = cellule,
                Members = membres.Select(m => new MobSpawnManager.MobMember
                {
                    Monster = new MobSpawnManager.MonsterData { Id = m.Monstre },
                    Level = m.Niveau,
                }).ToList(),
            };

        private static Agression.Menace? Choisir(IEnumerable<MobSpawnManager.MobGroup> groupes, int niveau,
                                                 Func<int, Agression.Fiche>? fiches = null, bool immunise = false,
                                                 Func<MobSpawnManager.MobGroup, bool>? occupe = null, long delai = -1)
            => Agression.Choisir(groupes, Joueur, niveau, fiches ?? (_ => Classique), _ => immunise,
                                 occupe ?? (_ => false), delai);

        [Fact]
        public void Ecart_de_niveau_officiel_plus_de_50()
        {
            Assert.True(Agression.NiveauPermet(Classique, 140, 80));
            Assert.False(Agression.NiveauPermet(Classique, 140, 90));   // exactement 50 : épargné
            Assert.True(Agression.NiveauPermet(Classique, 140, 89));
            Assert.False(Agression.NiveauPermet(Classique, 30, 1));
        }

        [Fact]
        public void Toujours_agressif_quel_que_soit_le_niveau()
        {
            Assert.True(Agression.NiveauPermet(Toujours, 1, 200));
        }

        [Fact]
        public void Vision_zero_jamais_agressif()
        {
            var paisible = new Agression.Fiche(0, 50, 10_000, "");
            Assert.False(Agression.NiveauPermet(paisible, 200, 1));
            Assert.Null(Choisir(new[] { Groupe(-1, CaseA(1), (1, 200)) }, 1, _ => paisible));
        }

        [Fact]
        public void Attaque_dans_la_vision_pas_au_dela()
        {
            var pres = Choisir(new[] { Groupe(-1, CaseA(3), (1, 120)) }, 10);
            Assert.NotNull(pres);
            Assert.Equal(3, pres!.Distance);
            Assert.Equal(10_000, pres.DelaiMs);

            Assert.Null(Choisir(new[] { Groupe(-1, CaseA(4), (1, 120)) }, 10));
        }

        [Fact]
        public void Personnage_trop_fort_epargne()
        {
            Assert.Null(Choisir(new[] { Groupe(-1, CaseA(1), (1, 60)) }, 10));
        }

        [Fact]
        public void Immunite_des_donnees_epargne()
        {
            Assert.Null(Choisir(new[] { Groupe(-1, CaseA(1), (1, 120)) }, 10, immunise: true));
        }

        [Fact]
        public void Groupe_deja_en_combat_n_attaque_pas()
        {
            Assert.Null(Choisir(new[] { Groupe(-1, CaseA(1), (1, 120)) }, 10, occupe: g => g.MobId == -1));
        }

        [Fact]
        public void Un_seul_monstre_assez_fort_suffit()
        {
            var g = Groupe(-1, CaseA(2), (1, 20), (2, 120));
            Assert.NotNull(Choisir(new[] { g }, 10));
        }

        [Fact]
        public void Le_plus_proche_puis_le_plus_fort()
        {
            var loin = Groupe(-1, CaseA(3), (1, 200));
            var pres = Groupe(-2, CaseA(1), (1, 100));
            var presFort = Groupe(-3, CaseA(1), (1, 150));
            var m = Choisir(new[] { loin, pres, presFort }, 10);
            Assert.Equal(-3, m!.Groupe.MobId);
        }

        [Fact]
        public void Delai_force_par_le_reglage()
        {
            var m = Choisir(new[] { Groupe(-1, CaseA(1), (1, 120)) }, 10, delai: 2000);
            Assert.Equal(2000, m!.DelaiMs);
        }

        [Fact]
        public void Immunite_critere_rempli_inconnu_ou_faux()
        {
            Criterion.Resolver aLeTouflage = c => c.Code == "PO" ? Answer.True : Answer.Unknown;
            Criterion.Resolver sansTouflage = c => c.Code == "PO" ? Answer.False : Answer.Unknown;
            Assert.True(Agression.Immunise("PO=9910", aLeTouflage));
            Assert.False(Agression.Immunise("PO=9910", sansTouflage));
            // Ce que le serveur ne sait pas lire épargne : mieux vaut ne pas attaquer sur un doute.
            Assert.True(Agression.Immunise("PO=9910|HA=87", sansTouflage));
            Assert.False(Agression.Immunise("", sansTouflage));
        }

        [Fact]
        public void Lit_les_champs_du_client()
        {
            var f = Agression.Analyser("{\"aggressiveZoneSize\":3,\"aggressiveLevelDiff\":-200,\"aggressiveAttackDelay\":10000,\"aggressiveImmunityCriterion\":\"PO=9910\"}");
            Assert.Equal(new Agression.Fiche(3, -200, 10_000, "PO=9910"), f);
            Assert.False(Agression.Analyser("{}").Agressif);
        }

        [Fact]
        public void Duree_de_marche()
        {
            Assert.Equal(0, Agression.DureeMarcheMs(new long[] { Joueur }));
            Assert.Equal(500, Agression.DureeMarcheMs(new long[] { Joueur, CaseA(1) }));
            Assert.Equal(1000, Agression.DureeMarcheMs(new long[] { Joueur, CaseA(4) }));
        }

        [Fact]
        public void Les_donnees_du_monde_ont_des_agressifs()
        {
            // world.db du dépôt : 4 252 modèles sur 5 134 voient à 3 cases ou plus (mesuré le 08/11/2026).
            var bouftou = Agression.FicheDe(101);
            Assert.True(bouftou.Agressif);
            Assert.Equal(50, bouftou.EcartNiveau);
        }

        // ─── Étape D1b-55 : Touflage, alerte, veille ───────────────────────────────

        private sealed class Faits : IFaitsDuButin
        {
            public int Touflages;
            public int Niveau => 10;
            public long Carte => 1000;
            public int SousZone => 10;
            public bool MonstreBoss => false;
            public int Quantite(int objet) => objet == 9910 ? Touflages : 0;
            public bool QueteFinie(int quete) => false;
            public bool QueteEnCours(int quete) => false;
            public bool ObjectifFait(int objectif) => false;
            public bool ObjectifOuvert(int objectif) => false;
            public bool SuccesObtenu(int succes) => false;
            public int NiveauMetier(int metier) => 0;
            public bool ArmeDeChasse => false;
        }

        [Fact]
        public void Le_Touflage_retire_en_marchant_ne_protege_plus()
        {
            // Le critère des données (PO=9910) lu par ConditionsDuButin, comme le fait le guet.
            var faits = new Faits { Touflages = 1 };
            Criterion.Resolver repondre = c => ConditionsDuButin.Repondre(c, faits);
            var groupe = new[] { Groupe(-1, CaseA(1), (1, 120)) };
            Agression.Menace? Menace() => Agression.Choisir(groupe, Joueur, 10, _ => Classique,
                critere => Agression.Immunise(critere, repondre), _ => false);

            Assert.Null(Menace());                       // Touflage dans le sac : épargné
            faits.Touflages = 0;                         // une marche l'a retiré (effet 760, D1b-49)
            Assert.NotNull(Menace());                    // le groupe peut attaquer
        }

        private static Agression.Menace Vu(long groupe, int delai = 10_000)
            => new(Groupe(groupe, CaseA(1), (1, 120)), 1, delai);

        [Fact]
        public void Veille_une_menace_nouvelle_met_l_alerte_et_lance_le_delai()
        {
            var pas = Agression.Decider(Vu(-1), false, null, 0, 1000, true, 2000);
            Assert.Equal(Agression.Geste.Alerter, pas.Geste);
            Assert.Equal(2000, pas.AttenteMs);           // borné par la veille
            Assert.False(pas.RetirerAlerte);

            // Sans veille : on attend tout le délai, comme avant.
            Assert.Equal(10_000, Agression.Decider(Vu(-1), false, null, 0, 1000, true, 0).AttenteMs);
        }

        [Fact]
        public void Veille_la_meme_menace_attaque_a_l_heure()
        {
            var avant = Agression.Decider(Vu(-1), false, -1, 11_000, 10_500, true, 2000);
            Assert.Equal(Agression.Geste.Attendre, avant.Geste);
            Assert.Equal(500, avant.AttenteMs);
            Assert.Equal(Agression.Geste.Attaquer, Agression.Decider(Vu(-1), false, -1, 11_000, 11_000, true, 2000).Geste);
        }

        [Fact]
        public void Veille_occupe_l_alerte_s_en_va_et_on_regarde_encore()
        {
            // En dialogue au moment de l'attaque : pas d'attaque, alerte retirée, nouvelle veille.
            var pas = Agression.Decider(Vu(-1), true, -1, 11_000, 12_000, true, 2000);
            Assert.Equal(Agression.Geste.Attendre, pas.Geste);
            Assert.True(pas.RetirerAlerte);

            // Sorti du dialogue sans bouger : la menace revient, l'alerte et le délai repartent en entier.
            var apres = Agression.Decider(Vu(-1), false, null, 0, 14_000, true, 2000);
            Assert.Equal(Agression.Geste.Alerter, apres.Geste);
        }

        [Fact]
        public void Veille_un_autre_groupe_remplace_l_alerte()
        {
            var pas = Agression.Decider(Vu(-2), false, -1, 11_000, 10_000, true, 2000);
            Assert.Equal(Agression.Geste.Alerter, pas.Geste);
            Assert.True(pas.RetirerAlerte);
        }

        [Fact]
        public void Veille_s_arrete_sans_groupe_capable_ou_sans_reglage()
        {
            Assert.Equal(Agression.Geste.Arreter, Agression.Decider(null, false, null, 0, 0, false, 2000).Geste);
            Assert.Equal(Agression.Geste.Arreter, Agression.Decider(null, false, null, 0, 0, true, 0).Geste);
            var pas = Agression.Decider(null, false, -1, 0, 0, true, 2000);
            Assert.Equal(Agression.Geste.Attendre, pas.Geste);   // le groupe est parti en combat : on attend qu'il revienne
            Assert.True(pas.RetirerAlerte);
        }

        [Fact]
        public void Peut_menacer_selon_le_niveau_seulement()
        {
            var groupes = new[] { Groupe(-1, CaseA(10), (1, 120)) };   // loin : la distance ne compte pas ici
            Assert.True(Agression.PeutMenacer(groupes, 10, _ => Classique));
            Assert.False(Agression.PeutMenacer(groupes, 100, _ => Classique));
            Assert.False(Agression.PeutMenacer(System.Array.Empty<MobSpawnManager.MobGroup>(), 10, _ => Classique));
        }

        private static Dictionary<int, long> Lire(byte[] message)
        {
            var champs = new Dictionary<int, long>();
            var entree = new Google.Protobuf.CodedInputStream(message);
            uint tag;
            while ((tag = entree.ReadTag()) != 0)
            {
                Assert.Equal(0, (int)(tag & 7));          // que des entiers
                champs[(int)(tag >> 3)] = entree.ReadInt64();
            }
            return champs;
        }

        [Fact]
        public void Alerte_dans_la_forme_du_client()
        {
            // MonsterAngryAtPlayerEvent (hpk) : f1 groupe, f2 heure de l'attaque, f3 personnage, f5 heure de l'alerte.
            var champs = Lire(Agression.Alerte(-1_000_000, 42, 1_700_000_000_000, 1_700_000_010_000));
            Assert.Equal(-1_000_000, champs[1]);
            Assert.Equal(1_700_000_010_000, champs[2]);
            Assert.Equal(42, champs[3]);
            Assert.Equal(1_700_000_000_000, champs[5]);
            Assert.Equal(4, champs.Count);
            Assert.Equal("hpk", Agression.OpAlerte);

            var fin = Lire(Agression.FinAlerte(-1_000_000));
            Assert.Equal(-1_000_000, Assert.Single(fin).Value);
            Assert.Equal("hpl", Agression.OpFinAlerte);
        }
    }
}

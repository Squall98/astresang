using System;
using System.Linq;
using Astresang.Protocol;
using Astresang.Protocol;
using Astresang.Server.Ajouts.CombatsGroupe;
using Astresang.Server.Network;
using Astresang.World.Fights;
using Xunit;

namespace Astresang.Tests.Combat
{
    /// <summary>
    /// Rejoindre un combat par l'épée (étape D1b-241) : qui peut entrer, ce que lit le serveur du clic
    /// (mesuré en jeu), les verrous du chef et ce que voient les autres joueurs de la carte.
    /// </summary>
    public class RejoindreCombatTests
    {
        private const long Carte = 154010883, Groupe = -1021225;

        private static (FightInstance Fight, RejoindreCombat.Ouvert Ouvert) Combat(long id, int joueurs = 1)
        {
            var f = new FightInstance(id, Carte, 153883910) { DefenderLeaderId = Groupe };
            for (int i = 1; i <= joueurs; i++)
                f.AddPlayer(new Fighter { Id = i, Name = "J" + i, Level = 50, MaxHP = 100, CurrentHP = 100 });
            f.AddMonster(new Fighter { Id = -1, Name = "M", IsMonster = true, MonsterId = 3273, MaxHP = 10, CurrentHP = 10 });
            var o = new RejoindreCombat.Ouvert { Combat = id, Carte = Carte, CaseBleue = 356, CaseRouge = 300 };
            return (f, o);
        }

        private static RejoindreCombat.Demandeur Libre(long id = 99, bool groupe = false)
            => new(id, Carte, false, groupe, true, true);

        // ─── Qui entre ──────────────────────────────────────────────────────

        [Fact]
        public void Un_joueur_libre_de_la_carte_entre_pendant_le_placement()
        {
            var (f, o) = Combat(1);
            Assert.Equal(RejoindreCombat.Refus.Aucun, RejoindreCombat.Verifier(f, o, 1, Libre(), 8));
        }

        [Fact]
        public void Trop_tard_une_fois_le_combat_commence()
        {
            var (f, o) = Combat(2);
            f.StartFight();
            Assert.Equal(RejoindreCombat.Refus.TropTard, RejoindreCombat.Verifier(f, o, 1, Libre(), 8));
        }

        [Fact]
        public void Ni_d_une_autre_carte_ni_deja_en_combat_ni_deja_dedans()
        {
            var (f, o) = Combat(3);
            Assert.Equal(RejoindreCombat.Refus.AutreCarte,
                RejoindreCombat.Verifier(f, o, 1, Libre() with { Carte = 1 }, 8));
            Assert.Equal(RejoindreCombat.Refus.DejaEnCombat,
                RejoindreCombat.Verifier(f, o, 1, Libre() with { EnCombat = true }, 8));
            Assert.Equal(RejoindreCombat.Refus.DejaEnCombat, RejoindreCombat.Verifier(f, o, 1, Libre(id: 1), 8));
        }

        [Fact]
        public void L_epee_rouge_ne_fait_pas_entrer_chez_les_monstres()
        {
            var (f, o) = Combat(4);
            // Le clic mesuré sur l'épée rouge porte l'id du groupe de monstres.
            Assert.Equal(RejoindreCombat.Refus.CampDesMonstres, RejoindreCombat.Verifier(f, o, Groupe, Libre(), 8));
            Assert.Equal(RejoindreCombat.Refus.CampDesMonstres, RejoindreCombat.Verifier(f, o, -1, Libre(), 8));
        }

        [Fact]
        public void Huit_joueurs_au_plus()
        {
            var (f, o) = Combat(5, joueurs: 8);
            Assert.Equal(RejoindreCombat.Refus.Complet, RejoindreCombat.Verifier(f, o, 1, Libre(), 8));
            var (f7, o7) = Combat(6, joueurs: 7);
            Assert.Equal(RejoindreCombat.Refus.Aucun, RejoindreCombat.Verifier(f7, o7, 1, Libre(), 8));
            Assert.Equal(RejoindreCombat.Refus.Complet, RejoindreCombat.Verifier(f7, o7, 1, Libre(), 4));
        }

        [Fact]
        public void Ferme_personne_ne_rentre_groupe_seulement_les_membres_du_groupe_du_chef()
        {
            var (f, o) = Combat(7);
            o.Options[RejoindreCombat.OptionGroupe] = true;
            Assert.Equal(RejoindreCombat.Refus.GroupeSeulement, RejoindreCombat.Verifier(f, o, 1, Libre(), 8));
            Assert.Equal(RejoindreCombat.Refus.Aucun, RejoindreCombat.Verifier(f, o, 1, Libre(groupe: true), 8));
            o.Options[RejoindreCombat.OptionFerme] = true;
            Assert.Equal(RejoindreCombat.Refus.Ferme, RejoindreCombat.Verifier(f, o, 1, Libre(groupe: true), 8));
        }

        [Fact]
        public void Quete_et_expedition_gardent_leurs_regles()
        {
            var (f, o) = Combat(8);
            Assert.Equal(RejoindreCombat.Refus.Quete,
                RejoindreCombat.Verifier(f, o, 1, Libre() with { AUneQueteValide = false }, 8));
            Assert.Equal(RejoindreCombat.Refus.Expedition,
                RejoindreCombat.Verifier(f, o, 1, Libre() with { ExpeditionPermet = false }, 8));
            Assert.Equal(RejoindreCombat.Refus.Inconnu, RejoindreCombat.Verifier(null, o, 1, Libre(), 8));
            Assert.Equal(RejoindreCombat.Refus.Inconnu, RejoindreCombat.Verifier(f, null, 1, Libre(), 8));
        }

        // ─── Le clic ────────────────────────────────────────────────────────

        [Fact]
        public void Le_clic_mesure_sur_l_epee_se_lit()
        {
            // kay de 14 octets reçu le 28/11/2026 en jeu : épée rouge du combat 1002.
            byte[] kay = Convert.FromHexString("08D7D5C1FFFFFFFFFFFF0110EA07");
            var (chef, combat) = RejoindreCombat.Lire(ConnectionProtocol.Push(RejoindreCombat.OpRejoindre, kay));
            Assert.Equal(Groupe, chef);
            Assert.Equal(1002, combat);
            Assert.Equal((0L, 0L), RejoindreCombat.Lire(ConnectionProtocol.Push(Op.Hqa, kay)));
        }

        // ─── Les verrous ────────────────────────────────────────────────────

        [Fact]
        public void Seul_le_chef_bascule_un_verrou_et_seulement_en_placement()
        {
            var (f, o) = Combat(900001, joueurs: 2);
            RejoindreCombat.Poser(o);
            try
            {
                Assert.False(RejoindreCombat.Basculer(f, 2, RejoindreCombat.OptionFerme));   // pas le chef
                Assert.True(RejoindreCombat.Basculer(f, 1, RejoindreCombat.OptionFerme));
                Assert.True(o.Options[RejoindreCombat.OptionFerme]);
                Assert.True(RejoindreCombat.Basculer(f, 1, RejoindreCombat.OptionFerme));
                Assert.False(o.Options[RejoindreCombat.OptionFerme]);
                Assert.False(RejoindreCombat.Basculer(f, 1, 7));                              // option inconnue
                f.StartFight();
                Assert.False(RejoindreCombat.Basculer(f, 1, RejoindreCombat.OptionGroupe));
            }
            finally { RejoindreCombat.Oublier(o.Combat); }
        }

        [Fact]
        public void L_option_du_client_se_lit_et_zero_ne_s_ecrit_pas()
        {
            Assert.Equal(2, RejoindreCombat.LireOption(ConnectionProtocol.Push(RejoindreCombat.OpBasculer, new byte[] { 0x08, 0x02 })));
            Assert.Equal(0, RejoindreCombat.LireOption(ConnectionProtocol.Push(RejoindreCombat.OpBasculer, Array.Empty<byte>())));
            Assert.Equal(-1, RejoindreCombat.LireOption(ConnectionProtocol.Push(Op.Hqa, new byte[] { 0x08, 0x02 })));
            // kau : f3 option, f4 état, f5 combat (comme les quatre du placement, qui n'ont pas de f4).
            Assert.Equal(new byte[] { 0x18, 0x02, 0x20, 0x01, 0x28, 0x0A }, RejoindreCombat.OptionMaj(10, 2, true));
            Assert.Equal(new byte[] { 0x28, 0x0A }, RejoindreCombat.OptionMaj(10, 0, false));
        }

        // ─── Ce que voit la carte ───────────────────────────────────────────

        [Fact]
        public void Les_epees_portent_les_deux_camps_leurs_cases_et_le_combat()
        {
            var (f, o) = Combat(1002, joueurs: 2);
            var lny = ProtoMessage.Parse(RejoindreCombat.CombatCommun(f, o).Build());
            Assert.Equal(1002, lny.Fields.Single(x => x.FieldNumber == 6).VarIntValue);
            Assert.Equal(4, lny.Fields.Single(x => x.FieldNumber == 2).VarIntValue);
            Assert.Equal(2, lny.Fields.Count(x => x.FieldNumber == 3));
            Assert.Equal(2, lny.Fields.Count(x => x.FieldNumber == 5));
            var cases = lny.Fields.Single(x => x.FieldNumber == 1).BytesValue;
            Assert.Equal(new byte[] { 0xE4, 0x02, 0xAC, 0x02 }, cases);   // 356 puis 300, empaquetées

            var bleu = ProtoMessage.Parse(lny.Fields.First(x => x.FieldNumber == 3).BytesValue);
            Assert.Equal(1, bleu.Fields.Single(x => x.FieldNumber == 3).VarIntValue);           // le chef
            var membres = ProtoMessage.Parse(bleu.Fields.Single(x => x.FieldNumber == 5).BytesValue);
            Assert.Equal(2, membres.Fields.Count(x => x.FieldNumber == 1));
            var rouge = ProtoMessage.Parse(lny.Fields.Last(x => x.FieldNumber == 3).BytesValue);
            Assert.Equal(Groupe, rouge.Fields.Single(x => x.FieldNumber == 3).VarIntValue);
            Assert.Equal(1, rouge.Fields.Single(x => x.FieldNumber == 6).VarIntValue);          // camp 1
        }

        [Fact]
        public void Par_defaut_l_epee_est_ouverte_et_l_entree_automatique_coupee()
        {
            var epee = new ReglagesRejoindreCombat().Declarer().Single();
            Assert.Equal(RejoindreCombat.CleActif, epee.Cle);
            Assert.Equal("true", epee.Defaut, ignoreCase: true);
            var auto = new ReglagesCombatsGroupe().Declarer().Single(r => r.Cle == CombatsGroupe.CleActif);
            Assert.Equal("false", auto.Defaut, ignoreCase: true);
        }
    }
}

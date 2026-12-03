using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Astresang.Server.Ajouts.Familiers;
using Astresang.Server.Ajouts.Hdv;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Familiers
{
    /// <summary>
    /// Étape D1b-134 (INV-636, 671, 676, 683) : l'infobulle d'un familier disait « ??? niveau N » et
    /// « Expérience : Maximum » pour tous. Le niveau (2821) part avec le type de l'objet dans son premier
    /// dé, l'XP (2819) avec le seuil du niveau suivant dans son second dé (0 au niveau 100) ; forme vue à
    /// l'écran (essais e1 à e4). Un test par message qui porte un objet ; la base ne change pas.
    /// </summary>
    [Collection("familiers-en-base")]
    public sealed class InfobulleFamiliersTests : IDisposable
    {
        private const int Chacha = 1728;       // familier, type 18
        private const int Montilier = 12541;   // montilier, type 121
        private const int Pain = 468;          // n'évolue pas

        public InfobulleFamiliersTests()
        {
            AffichageFamiliers.TypePourTests = gid => gid switch { Chacha => 18, Montilier => 121, Pain => 33, _ => null };
        }

        public void Dispose() => AffichageFamiliers.TypePourTests = null;

        /// <summary>Niveau 35 avec 380 XP : 356 au début du niveau, 397 pour le suivant.</summary>
        private static List<Equipment.ItemEffect> Niveau35() => new()
        {
            new(138, 29, 0, 0), new(752, 18, 0, 0),
            new(ReglesFamiliers.EffetNiveau, 35, 0, 0), new(ReglesFamiliers.EffetXp, 380, 0, 0),
        };

        private const string Niveau35Json = "[[138,29,0,0],[752,18,0,0],[2821,35,0,0],[2819,380,0,0]]";

        /// <summary>Les trois nombres (f6) de l'effet <paramref name="effet"/> dans un corps d'objet { f1, f2*, f3, f4 }.</summary>
        private static (long, long, long) Des(byte[] corps, int effet, int champ = 2)
        {
            foreach (var f in ProtoMessage.Parse(corps).Fields.Where(f => f.FieldNumber == champ))
            {
                var e = ProtoMessage.Parse(f.BytesValue).Fields;
                if ((int)e.Single(x => x.FieldNumber == 11).VarIntValue != effet) continue;
                var six = e.SingleOrDefault(x => x.FieldNumber == 6);
                if (six == null) return (-1, -1, -1);   // pas en dés : l'ancienne forme
                var d = ProtoMessage.Parse(six.BytesValue).Fields;
                long V(int n) => d.Where(x => x.FieldNumber == n).Select(x => (long)x.VarIntValue).FirstOrDefault();
                return (V(1), V(2), V(3));
            }
            throw new Xunit.Sdk.XunitException($"effet {effet} absent");
        }

        private static void FormeNiveau35(byte[] corps, int type, int champ = 2)
        {
            Assert.Equal((35L, (long)type, 0L), Des(corps, ReglesFamiliers.EffetNiveau, champ));
            Assert.Equal((380L, 356L, 397L), Des(corps, ReglesFamiliers.EffetXp, champ));
        }

        /// <summary>Le corps d'objet (f5) d'une entrée { f1: case, f5: corps }.</summary>
        private static byte[] Corps(byte[] entree)
            => ProtoMessage.Parse(entree).Fields.Single(f => f.FieldNumber == 5).BytesValue;

        [Fact]
        public void Les_effets_envoyes_portent_type_debut_et_seuil_sans_toucher_l_objet()
        {
            var effets = Niveau35();
            var envoi = AffichageFamiliers.PourEnvoi(Chacha, effets).ToList();
            Assert.Equal(new Equipment.ItemEffect(2821, 35, 18, 0), envoi.Single(e => e.Effect == 2821));
            Assert.Equal(new Equipment.ItemEffect(2819, 380, 356, 397), envoi.Single(e => e.Effect == 2819));
            Assert.Equal(new Equipment.ItemEffect(138, 29, 0, 0), envoi[0]);
            Assert.Equal(0, effets.Single(e => e.Effect == 2821).DiceNum);   // la liste de l'objet n'a pas bougé

            // Niveau 100 : « Maximum » (second dé à 0) ; niveau 0 : seuil 1.
            Assert.Equal(new Equipment.ItemEffect(2819, ReglesFamiliers.XpMax, 0, 0),
                         AffichageFamiliers.Xp(ReglesFamiliers.XpMax));
            Assert.Equal(new Equipment.ItemEffect(2819, 0, 0, 1), AffichageFamiliers.Xp(0));

            // Le montilier a son type ; un objet sans niveau ni XP ressort tel quel.
            Assert.Equal(121, AffichageFamiliers.PourEnvoi(Montilier, Niveau35()).Single(e => e.Effect == 2821).DiceNum);
            var pain = new List<Equipment.ItemEffect> { new(110, 10, 0, 0) };
            Assert.Same(pain, AffichageFamiliers.PourEnvoi(Pain, pain));
        }

        [Fact]
        public void Corps_d_objet_iuj_atelier_echange()
            => FormeNiveau35(ConnectionProtocol.ItemBody(Chacha, Niveau35(), 1, 77).Build(), 18);

        [Fact]
        public void Objet_qui_arrive_au_coffre_ou_au_sac()
        {
            var objet = new HavenBagStore.StoredItem { Uid = 78, Gid = Montilier, Quantity = 1, Effects = Niveau35Json };
            var racine = ProtoMessage.Parse(ConnectionProtocol.BuildItemArrived(2, objet)).Fields.Single();
            FormeNiveau35(Corps(racine.BytesValue), 121);
        }

        [Fact]
        public void Contenu_du_coffre()
        {
            var objet = new HavenBagStore.StoredItem { Uid = 79, Gid = Chacha, Quantity = 1, Effects = Niveau35Json };
            var ligne = ProtoMessage.Parse(ConnectionProtocol.BuildStorageContent(new[] { objet })).Fields.Single(f => f.FieldNumber == 1);
            FormeNiveau35(Corps(ligne.BytesValue), 18);
        }

        [Fact]
        public void Inventaire_a_l_entree()
        {
            var session = GameSession.SinSocket();
            var objet = new Equipment.Item { Uid = 80, Template = Chacha, Position = Mounts.Slot, Quantity = 1 };
            objet.Effects.AddRange(Niveau35());
            session.State.EquipmentItems[objet.Uid] = objet;
            byte[] ivx;
            using (SessionContext.Push(session)) ivx = ConnectionProtocol.BuildInventory();
            var ligne = ProtoMessage.Parse(ivx).Fields.Single(f => f.FieldNumber == 3);
            FormeNiveau35(Corps(ligne.BytesValue), 18);
            Assert.Equal(0, objet.Effects.Single(e => e.Effect == 2821).DiceNum);
        }

        [Fact]
        public void Boutique_du_pnj()
        {
            var effets = (Dictionary<int, string>)typeof(NpcShops)
                .GetField("_effects", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            bool avait = effets.TryGetValue(Chacha, out var ancien);
            effets[Chacha] = Niveau35Json;
            try
            {
                var entree = ProtoMessage.Parse(ConnectionProtocol.BuildShop(1, new[] { Chacha })).Fields.Single(f => f.FieldNumber == 1);
                FormeNiveau35(entree.BytesValue, 18, champ: 4);   // la boutique met les effets en f4
            }
            finally
            {
                if (avait) effets[Chacha] = ancien!; else effets.Remove(Chacha);
            }
        }
        // ─── Étape D1b-155 : le familier mis en vente à l'HDV ───────────────────────────────

        private static MagasinHdv.Offre OffreChacha()
            => new(1, 9, 2, 3, 81, Chacha, 1, 5000, Niveau35Json, 1000, 1000 + 3600);

        /// <summary>Le corps de l'objet (kfa) dans f<paramref name="champ"/> d'un message.</summary>
        private static byte[] Sous(byte[] corps, int champ)
            => ProtoMessage.Parse(corps).Fields.First(f => f.FieldNumber == champ).BytesValue;

        [Fact]
        public void Hdv_offre_ajoutee_a_mes_ventes()
            => FormeNiveau35(Sous(ProtocoleHdv.OffreEnVente(OffreChacha(), 1000), 1), 18);

        [Fact]
        public void Hdv_mes_ventes_a_l_ouverture()
        {
            var d = new ProtocoleHdv.Descripteur(1, 9, 200, 20, 2f, 1f, 24, new[] { 18 }, new[] { 1, 10, 100 });
            var kbw = Sous(ProtocoleHdv.OuvrirVente(d, new[] { OffreChacha() }, 1000), 1);
            FormeNiveau35(Sous(kbw, 2), 18);
        }

        [Fact]
        public void Hdv_offres_d_un_objet_a_l_achat()
        {
            var kbr = Sous(ProtocoleHdv.OffresObjet(18, Chacha, new[] { OffreChacha() }, new[] { 1, 10, 100 }), 3);
            FormeNiveau35(kbr, 18, champ: 4);
        }

        [Fact]
        public void Hdv_historique_des_ventes()
        {
            var ligne = new VentesHdv.LigneHistorique(9, Chacha, 1, 5000, Niveau35Json, 1000, true);
            var laq = Sous(ProtocoleHdv.HistoriqueVentes(new[] { ligne }), 3);
            FormeNiveau35(Sous(laq, 5), 18, champ: 4);
        }
    }

    /// <summary>Étape D1b-134, G170 (INV-124) : « utiliser plusieurs » fait une ligne de chat par sorte, pas par objet.</summary>
    public sealed class MessagesRegroupesTests
    {
        [Fact]
        public void Vingt_pains_font_une_ligne_et_le_reste_garde_son_ordre()
        {
            var messages = new List<MessageJeu>();
            for (int i = 0; i < 20; i++) messages.Add(MessageJeu.VieRendue(10));
            messages.Add(MessageJeu.ObjetObtenu(2, 289));
            messages.Add(MessageJeu.ObjetObtenu(3, 289));
            messages.Add(MessageJeu.ObjetObtenu(1, 290));                // autre objet : sa ligne
            messages.Add(MessageJeu.XpMetier(50, 24));
            messages.Add(MessageJeu.XpMetier(50, 26));                   // autre métier : sa ligne
            messages.Add(MessageJeu.PasLesConditions);                   // un refus n'est pas additionné
            messages.Add(MessageJeu.PasLesConditions);

            var g = MessagesRegroupes.Regrouper(messages);

            Assert.Equal(7, g.Count);
            Assert.Equal(new[] { "200" }, g[0].Parametres);
            Assert.Equal(new[] { "5", "289" }, g[1].Parametres);
            Assert.Equal(new[] { "1", "290" }, g[2].Parametres);
            Assert.Equal(new[] { "50", "24" }, g[3].Parametres);
            Assert.Equal(new[] { "50", "26" }, g[4].Parametres);
            Assert.Equal(MessageJeu.PasLesConditions, g[5]);
            Assert.Equal(MessageJeu.PasLesConditions, g[6]);
            Assert.Equal(new[] { "10" }, messages[0].Parametres);         // les messages d'origine n'ont pas bougé
        }

        [Fact]
        public void Vingt_croquettes_font_un_seul_avis_du_premier_niveau_au_dernier()
        {
            Func<long, long, long, string> texte = (recu, avant, apres) => $"{recu} XP, niveau {avant} -> {apres}";
            var avis = new List<AvisUsage>();
            for (int i = 0; i < 20; i++) avis.Add(new AvisUsage("familier:77", 500, 10 + i, 11 + i, texte));
            avis.Add(new AvisUsage("familier:78", 500, 3, 3, texte));     // un autre familier : son avis

            var g = MessagesRegroupes.Regrouper(avis);

            Assert.Equal(2, g.Count);
            Assert.Equal("10000 XP, niveau 10 -> 30", g[0].Ecrire());
            Assert.Equal("500 XP, niveau 3 -> 3", g[1].Ecrire());
        }

        [Fact]
        public void Un_seul_usage_ne_change_rien()
        {
            var un = new List<MessageJeu> { MessageJeu.XpGagnee(1000) };
            Assert.Equal(un, MessagesRegroupes.Regrouper(un));
        }
    }
}

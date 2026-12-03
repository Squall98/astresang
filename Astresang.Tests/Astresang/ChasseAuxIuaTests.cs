using System.Linq;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Objets;
using Astresang.Server.Ajouts.Percepteurs;
using Astresang.Server.Handlers;
using Astresang.Server.Managers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// D1b-99, chasse aux <c>iua</c> (21/11) : <c>iua</c> sur une case déjà affichée AJOUTE sa quantité (D1b-17) ;
    /// le reste ou le total d'une pile du sac part donc en <c>ivj</c> (ou <c>ium</c> si elle est vide), par une seule
    /// aide (<see cref="PilesAffichees"/>). Un test par envoi corrigé.
    /// </summary>
    public sealed class ChasseAuxIuaTests
    {
        /// <summary>uid et quantité d'un ivj : { f3 { f2 uid, f3 quantité } }.</summary>
        private static (long Uid, int Quantite) Ivj(byte[] trame)
        {
            Assert.Null(ConnectionProtocol.ReadPayload(trame, Op.Iua));
            byte[]? ivj = ConnectionProtocol.ReadPayload(trame, Op.Ivj);
            Assert.NotNull(ivj);
            var f3 = ProtoMessage.Parse(ProtoMessage.Parse(ivj!).Fields.Single(f => f.FieldNumber == 3).BytesValue).Fields;
            return ((long)f3.Single(f => f.FieldNumber == 2).VarIntValue, (int)f3.Single(f => f.FieldNumber == 3).VarIntValue);
        }

        private static PlayerItem Ligne(long uid, int gid, int quantite) => new() { Uid = uid, ItemId = gid, Quantity = quantite, Position = 63, RawEffects = "[]" };

        [Fact]
        public void L_aide_commune_envoie_le_total_en_ivj_ium_si_vide_et_iua_pour_une_ligne_neuve()
        {
            Assert.Equal((42L, 9), Ivj(PilesAffichees.Total(42, 9)));
            Assert.NotNull(ConnectionProtocol.ReadPayload(PilesAffichees.Total(42, 0), Op.Ium));

            var neuf = new HavenBagStore.StoredItem { Uid = 43, Gid = 289, Quantity = 4, Effects = "[]" };
            Assert.NotNull(ConnectionProtocol.ReadPayload(PilesAffichees.Arrivee(neuf, dejaAffichee: false), Op.Iua));
            Assert.Equal((43L, 4), Ivj(PilesAffichees.Arrivee(neuf, dejaAffichee: true)));
        }

        // ServicePercepteurs.ConsommerAsync (poser un percepteur prend 1 potion de la pile).
        [Fact]
        public void Poser_un_percepteur_envoie_le_reste_des_potions_en_ivj()
        {
            Assert.Equal((42L, 2), Ivj(ServicePercepteurs.PotionPrise(42, 2)));
            Assert.NotNull(ConnectionProtocol.ReadPayload(ServicePercepteurs.PotionPrise(42, 0), Op.Ium));
        }

        // ServicePercepteurs.DonnerAsync (récolte : les objets du percepteur arrivent dans le sac).
        [Fact]
        public void La_recolte_d_un_percepteur_envoie_le_total_d_une_pile_deja_dans_le_sac()
        {
            using (SessionContext.Push(GameSession.SinSocket()))
            {
                Equipment.Add(42, 289, 10, Equipment.Bag, "[]");
                var messages = PilesAffichees.Suivre(new[] { Ligne(42, 289, 13), Ligne(43, 421, 2) });

                Assert.Equal((42L, 13), Ivj(messages[0]));                              // la pile de 10 grandit : 13
                Assert.NotNull(ConnectionProtocol.ReadPayload(messages[1], Op.Iua));    // une ligne neuve
                Assert.Equal(13, Equipment.ByUid(42)!.Quantity);
                Assert.Equal(2, Equipment.ByUid(43)!.Quantity);
            }
        }

        // FightRewards.EntregarBotin (butin, puis la part d'un percepteur vaincu sur le même objet).
        [Fact]
        public void Le_butin_d_un_combat_envoie_iua_pour_une_pile_neuve_puis_ivj_pour_la_meme_qui_grandit()
        {
            using (SessionContext.Push(GameSession.SinSocket()))
            {
                var butin = PilesAffichees.Suivre(new[] { Ligne(50, 289, 3) });
                var partDuPercepteur = PilesAffichees.Suivre(new[] { Ligne(50, 289, 5) });

                Assert.NotNull(ConnectionProtocol.ReadPayload(butin.Single(), Op.Iua));
                Assert.Equal((50L, 5), Ivj(partDuPercepteur.Single()));
            }
        }

        // ChestHandler.AnnounceAsync (déposer une partie d'une pile dans le coffre du havre-sac).
        [Fact]
        public void Deposer_une_partie_au_coffre_du_havre_sac_envoie_le_reste_du_sac_en_ivj()
        {
            var resteDuSac = new HavenBagStore.StoredItem { Uid = 42, Gid = 289, Quantity = 6, Effects = "[]" };
            Assert.Equal((42L, 6), Ivj(ChestHandler.LoQueQueda(haciaElCofre: true, resteDuSac)));

            // Sortir une partie : le reste du coffre garde son itd.
            Assert.NotNull(ConnectionProtocol.ReadPayload(ChestHandler.LoQueQueda(haciaElCofre: false, resteDuSac), Op.Itd));
        }

        // DestroyItemHandler.DestroyAsync (détruire une partie d'une pile).
        [Fact]
        public void Detruire_une_partie_d_une_pile_envoie_son_reste_en_ivj()
        {
            Assert.Equal((42L, 7), Ivj(DestroyItemHandler.LoQueQueda(42, 7)));
        }

        // Equipment.TakeAsync (une quête prend des objets d'une pile).
        [Fact]
        public void Une_quete_qui_prend_une_partie_d_une_pile_envoie_son_reste_en_ivj()
        {
            Assert.Equal((42L, 5), Ivj(Equipment.LeftOf(42, 5)));
        }
    }
}

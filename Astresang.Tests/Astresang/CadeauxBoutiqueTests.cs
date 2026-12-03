using System;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Network;
using Astresang.Tests.Content;
using Xunit;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-201 : « Un nouvel achat/cadeau est disponible dans l'interface Boutique » (texte 1096464 du
    /// client) à chaque connexion, sans aucun cadeau.
    /// </summary>
    /// <remarks>
    /// Lu dans le client (ees.luv, le gestionnaire du jtg, pseudo-code dans
    /// developpement\D1b-201-derniers-restes\ees_luv.md) : il compte les cadeaux du champ 3, garde le compte
    /// précédent, et avertit quand un jtg arrive avec PLUS de cadeaux que le précédent (le tout premier jtg
    /// ne fait qu'armer l'avis). Or le jtg de la liste des personnages part vide (0), puis le bloc 2 de
    /// l'entrée en jeu rejouait celui de la capture, qui porte les cadeaux du compte enregistré
    /// (« Diploma de hermano de armas »…) : 0 puis N, l'avis à chaque entrée. Le bloc 2 envoie maintenant le
    /// catalogue du compte (ConnectionProtocol.BuildGiftCatalogue), vide tant qu'il n'a pas de cadeau.
    /// </remarks>
    [Collection(EntreeEnJeu.Nom)]
    public sealed class CadeauxBoutiqueTests
    {
        private static readonly DatabaseManager.DbCharacter Perso = new() { Id = 990_201_001, Name = "Essai" };

        private static bool Charger()
        {
            string manifeste = Paths.ContentFile("world/entry.json");
            if (!File.Exists(manifeste)) return false;
            WorldEntryContent.Load(manifeste);
            return true;
        }

        [Fact]
        public void Le_jtg_capture_du_bloc_2_porte_des_cadeaux()
        {
            // La cause, gardée en test : si la capture change, ce test le dit.
            if (!Charger()) return;
            var jtg = WorldEntryContent.Rows(WorldEntry.BlockAfterConfirm).FirstOrDefault(r => r.Opcode == Op.Jtg);
            Assert.NotNull(jtg);
            byte[]? corps = ConnectionProtocol.ReadPayload(jtg!.Frame, Op.Jtg);
            Assert.NotNull(corps);
            Assert.Contains(ProtoMessage.Parse(corps!).Fields, f => f.FieldNumber == 3);
        }

        [Fact]
        public void Le_bloc_2_n_envoie_que_le_catalogue_du_compte()
        {
            if (!Charger()) return;
            var trames = WorldEntry.AfterConfirmFrames(Perso);

            var jtg = trames.Where(t => ConnectionProtocol.ReadPayload(t, Op.Jtg) != null).ToList();
            Assert.Single(jtg);
            Assert.Equal(ConnectionProtocol.BuildGiftCatalogue(), ConnectionProtocol.ReadPayload(jtg[0], Op.Jtg));
        }

        [Fact]
        public void Le_bloc_2_garde_ses_autres_messages()
        {
            if (!Charger()) return;
            var trames = WorldEntry.AfterConfirmFrames(Perso);
            Assert.Equal(WorldEntryContent.Rows(WorldEntry.BlockAfterConfirm).Count, trames.Count);
            Assert.Contains(trames, t => ConnectionProtocol.ReadPayload(t, "jby") != null);
        }

        [Fact]
        public void Sans_cadeau_aucun_jtg_n_en_porte()
        {
            // Liste des personnages et bloc 2 : le client ne voit jamais le compte monter, donc pas d'avis.
            Assert.Empty(ConnectionProtocol.BuildGiftCatalogue());
            byte[] liste = ConnectionProtocol.CharacterListFrames(Array.Empty<DatabaseManager.DbCharacter>()).Last();
            Assert.Equal(Array.Empty<byte>(), ConnectionProtocol.ReadPayload(liste, Op.Jtg));
        }
    }
}

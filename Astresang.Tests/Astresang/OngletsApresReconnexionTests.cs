using System;
using System.IO;
using System.Linq;
using Astresang.Launcher;
using Astresang.Protocol;
using Astresang.Server;
using Astresang.Server.Ajouts.Boites;
using Astresang.Server.Network;
using Astresang.Tests.Content;
using Xunit;
using static Astresang.Tests.Ajouts.OngletsApresAtelierTests;

namespace Astresang.Tests.Ajouts
{
    /// <summary>
    /// Étape D1b-88 : le bloc 1 de l'entrée en jeu (content/world/entry.json, « afterCharacter ») porte un
    /// hlm capturé VIDE. À une reconnexion le client redemande ce bloc : il part deux fois, et le second
    /// hlm vide passait après celui de ServiceBoites.EntreeAsync et effaçait les onglets d'inventaire
    /// (preuve en jeu de D1b-27, bilan D1b-23). Ce hlm est maintenant refait avec les boîtes du personnage.
    /// </summary>
    [Collection(EntreeEnJeu.Nom)]
    public sealed class OngletsApresReconnexionTests : IDisposable
    {
        private const long Perso = 990_088_021;

        public OngletsApresReconnexionTests() => Nettoyer();
        public void Dispose() => Nettoyer();

        private static void Nettoyer()
        {
            foreach (var b in MagasinBoites.De(Perso)) MagasinBoites.Retirer(Perso, b.Uuid);
        }

        /// <summary>Le hlm du bloc 1 tel que le manifeste le donne ; à défaut, la même enveloppe vide.</summary>
        private static byte[] HlmDuBloc1()
        {
            string manifeste = Paths.ContentFile("world/entry.json");
            if (File.Exists(manifeste))
            {
                WorldEntryContent.Load(manifeste);
                var ligne = WorldEntryContent.Rows(WorldEntry.BlockAfterCharacter).FirstOrDefault(r => r.Opcode == Op.Hlm);
                if (ligne != null) return ligne.Frame;
            }
            return ConnectionProtocol.Push(Op.Hlm, Array.Empty<byte>());
        }

        [Fact]
        public void Le_hlm_du_bloc_d_entree_porte_les_onglets_du_personnage()
        {
            string runes = CreerBoite(Perso, "Runes Vi");
            var perso = new DatabaseManager.DbCharacter { Id = Perso, Name = "Essai" };

            byte[]? refait = WorldEntry.Rebuilt(HlmDuBloc1(), "", perso);

            Assert.NotNull(refait);
            byte[] corps = ConnectionProtocol.ReadPayload(refait!, Op.Hlm) ?? Array.Empty<byte>();
            Assert.Equal(new[] { (runes, "Runes Vi") }, Boites(corps));
            Assert.Equal(ServiceBoites.ContenuPour(Perso), corps);
        }

        [Fact]
        public void Le_bloc_d_entree_a_bien_un_hlm_a_refaire()
        {
            string manifeste = Paths.ContentFile("world/entry.json");
            if (!File.Exists(manifeste)) return;
            WorldEntryContent.Load(manifeste);
            Assert.Contains(WorldEntryContent.Rows(WorldEntry.BlockAfterCharacter), r => r.Opcode == Op.Hlm);
        }
    }
}

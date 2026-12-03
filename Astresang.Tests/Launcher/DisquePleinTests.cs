using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Astresang.Launcher.Lancement;
using Astresang.Launcher.Socle;
using Xunit;

namespace Astresang.Tests.Launcher
{
    /// <summary>
    /// Étape D1b-183 (parcours d'un ami) : disque plein pendant « mise-a-jour », le joueur lisait « Le lancement s'est
    /// arrêté : Une erreur est survenue (mise-a-jour). ». La chaîne rend maintenant le motif « disque-plein », qui a sa phrase.
    /// </summary>
    public sealed class DisquePleinTests
    {
        private sealed class EtapeQuiLance : IEtapeLancement
        {
            private readonly Exception _ex;
            public EtapeQuiLance(Exception ex) => _ex = ex;
            public string Nom => "mise-a-jour";
            public Task<ResultatEtape> Executer(ContexteLancement contexte, CancellationToken annuler) => throw _ex;
        }

        private static IOException DisquePlein() => new("Espace insuffisant sur le disque.", unchecked((int)0x80070070));

        [Fact]
        public async Task Un_disque_plein_donne_le_motif_disque_plein()
        {
            var r = await new ChaineLancement().Ajouter(new EtapeQuiLance(DisquePlein())).Lancer(new ContexteLancement());
            Assert.False(r.Ok);
            Assert.Equal("mise-a-jour", r.EtapeEchouee);
            Assert.Equal(ChaineLancement.MotifDisquePlein, r.Motif);
        }

        [Fact]
        public async Task Meme_enveloppe_dans_une_autre_exception()
        {
            var ex = new InvalidOperationException("état non gardé", DisquePlein());
            var r = await new ChaineLancement().Ajouter(new EtapeQuiLance(ex)).Lancer(new ContexteLancement());
            Assert.Equal(ChaineLancement.MotifDisquePlein, r.Motif);
        }

        [Fact]
        public async Task Une_autre_erreur_garde_le_nom_de_l_etape()
        {
            var r = await new ChaineLancement().Ajouter(new EtapeQuiLance(new IOException("fichier pris", unchecked((int)0x80070020))))
                .Lancer(new ContexteLancement());
            Assert.Equal("mise-a-jour", r.Motif);
        }

        [Fact]
        public void Le_motif_a_sa_phrase()
        {
            string t = TextesLanceur.Actuels.T("motifs.disque-plein");
            Assert.Contains("place sur le disque", t);
        }
    }
}

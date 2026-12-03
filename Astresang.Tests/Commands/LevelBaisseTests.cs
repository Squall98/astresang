using System.Linq;
using Astresang.Launcher;
using Astresang.Server.Handlers;
using Astresang.Server.Reglages;
using Xunit;

namespace Astresang.Tests.Commands
{
    /// <summary>
    /// Étape D1b-50 : « .level » vers le bas envoie le message de montée (kua) si le réglage le dit, pour que
    /// la jauge d'XP du jeu prenne le nouveau niveau (patch du mod NiveauBaisse : niveau posé sans fenêtre).
    /// </summary>
    public sealed class LevelBaisseTests
    {
        [Theory]
        [InlineData(49, 50, true, true)]    // montée : toujours
        [InlineData(49, 50, false, true)]
        [InlineData(50, 49, true, true)]    // baisse : selon le réglage
        [InlineData(50, 49, false, false)]
        [InlineData(50, 50, true, false)]   // même niveau : jamais
        public void Le_message_de_montee_part_en_montant_et_en_baissant_selon_le_reglage(int ancien, int nouveau, bool reglage, bool attendu)
            => Assert.Equal(attendu, CommandHandler.DoitEnvoyerKua(ancien, nouveau, reglage));

        [Fact]
        public void Le_reglage_est_declare_et_vaut_oui_au_depart()
        {
            var r = ReglagesServeur.DeclaresDans(typeof(ReglagesServeur).Assembly)
                                   .Single(x => x.Cle == ReglagesNiveau.KuaEnBaissant);
            Assert.Equal("true", r.Defaut);
            var s = new ServiceReglages(new[] { r }.ToList(), null, Profil.Developpement);
            Assert.True(s.Booleen(ReglagesNiveau.KuaEnBaissant));
        }
    }
}

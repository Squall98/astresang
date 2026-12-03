using System;
using Astresang.Server.Managers;
using Xunit;

namespace Astresang.Tests.Auth
{
    /// <summary>
    /// Les attentes qui s'allongent : 1 min, puis 5 min, puis 30 min [A3].
    /// </summary>
    [Collection("LoginThrottle")]
    public class LoginThrottleStepsTests : IDisposable
    {
        private static readonly DateTime Midi = new DateTime(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);

        public LoginThrottleStepsTests() => LoginThrottle.Clear();
        public void Dispose() => LoginThrottle.Clear();

        /// <summary>Cinq essais faux à l'heure dite, depuis une adresse pour un compte.</summary>
        private static void CinqFaux(DateTime quand, string ip = "1.2.3.4", string compte = "keka")
        {
            for (int i = 0; i < LoginThrottle.MaxAttempts; i++)
                Assert.True(LoginThrottle.TryBegin(ip, compte, quand, out _), $"essai {i + 1} à {quand:HH:mm:ss}");
        }

        [Fact]
        public void Les_valeurs_de_depart_sont_5_essais_15_minutes_et_1_5_30()
        {
            Assert.Equal(5, LoginThrottle.MaxAttempts);
            Assert.Equal(TimeSpan.FromMinutes(15), LoginThrottle.Window);
            Assert.Equal(new[] { 1, 5, 30 }, ReglagesConnexion.LirePaliers("1,5,30"));
            Assert.Equal(3, LoginThrottle.Steps.Count);
            Assert.Equal(TimeSpan.FromHours(24), LoginThrottle.Forget);
        }

        [Fact]
        public void Chaque_blocage_attend_plus_longtemps_que_le_precedent()
        {
            DateTime t = Midi;

            CinqFaux(t);
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", t, out string e1));
            Assert.Contains("1 min", e1);
            t = t.AddMinutes(1);

            CinqFaux(t);
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", t.AddSeconds(1), out string e2b));
            Assert.Contains("5 min", e2b);
            t = t.AddMinutes(5);

            CinqFaux(t);
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", t.AddMinutes(29), out _));
            t = t.AddMinutes(30);

            // Le dernier palier se répète.
            CinqFaux(t);
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", t.AddMinutes(29), out string e4));
            Assert.Contains("min", e4);
            Assert.True(LoginThrottle.TryBegin("1.2.3.4", "keka", t.AddMinutes(30), out _));
        }

        [Fact]
        public void Attendre_sans_frapper_compte_quand_meme_comme_un_blocage()
        {
            // Sinon il suffirait de ne jamais frapper pendant l'attente pour rester au premier palier.
            CinqFaux(Midi);
            DateTime apres = Midi.AddMinutes(2);
            CinqFaux(apres);
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", apres.AddMinutes(4), out _));
            Assert.True(LoginThrottle.TryBegin("1.2.3.4", "keka", apres.AddMinutes(5), out _));
        }

        [Fact]
        public void Apres_24_heures_calmes_on_revient_a_la_premiere_attente()
        {
            CinqFaux(Midi);
            CinqFaux(Midi.AddMinutes(1));
            // Le 2e blocage n'est compté qu'au prochain essai : pour l'instant, un seul.
            Assert.Equal(1, LoginThrottle.LevelOf("user:keka"));

            DateTime lendemain = Midi.AddMinutes(6).AddHours(24);
            CinqFaux(lendemain);
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", lendemain.AddSeconds(59), out _));
            Assert.True(LoginThrottle.TryBegin("1.2.3.4", "keka", lendemain.AddMinutes(1), out _));
            Assert.Equal(1, LoginThrottle.LevelOf("user:keka"));
        }

        [Fact]
        public void Quatre_essais_toutes_les_61_secondes_ne_passent_plus_sous_la_limite()
        {
            // Avec l'ancienne fenêtre d'une minute, ce rythme ne bloquait jamais.
            DateTime t = Midi;
            for (int i = 0; i < 4; i++) Assert.True(LoginThrottle.TryBegin("1.2.3.4", "keka", t, out _));
            t = t.AddSeconds(61);
            Assert.True(LoginThrottle.TryBegin("1.2.3.4", "keka", t, out _));
            Assert.False(LoginThrottle.TryBegin("1.2.3.4", "keka", t.AddSeconds(1), out _));
        }

        [Fact]
        public void Le_bon_mot_de_passe_efface_le_palier_du_compte()
        {
            CinqFaux(Midi);
            CinqFaux(Midi.AddMinutes(1), ip: "1.2.3.4");
            Assert.Equal(1, LoginThrottle.LevelOf("user:keka"));

            // Le propriétaire entre depuis chez lui, une fois l'attente passée.
            DateTime t = Midi.AddMinutes(7);
            Assert.True(LoginThrottle.TryBegin("9.9.9.9", "keka", t, out _));
            LoginThrottle.Succeeded("9.9.9.9", "keka");
            Assert.Equal(0, LoginThrottle.LevelOf("user:keka"));
        }

        [Theory]
        [InlineData("1,5,30", "1,5,30")]
        [InlineData("2; 10 ;60", "2,10,60")]
        [InlineData("1", "1")]
        public void Les_paliers_se_reglent(string tape, string range)
        {
            Assert.Equal(range, string.Join(",", ReglagesConnexion.LirePaliers(tape)!));
        }

        [Theory]
        [InlineData("")]
        [InlineData("5,1")]
        [InlineData("0,5")]
        [InlineData("1,x")]
        [InlineData("-1")]
        public void Des_paliers_qui_baissent_ou_abimes_sont_refuses(string tape)
        {
            Assert.Null(ReglagesConnexion.LirePaliers(tape));
        }
    }
}

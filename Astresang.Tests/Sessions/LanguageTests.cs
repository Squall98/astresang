using Astresang.Server.Handlers;
using Astresang.Server.Network;
using Xunit;

namespace Astresang.Tests.Sessions
{
    /// <summary>
    /// The language a client was launched with follows it to the session, and every command has
    /// something to say in all three.
    /// </summary>
    /// <remarks>
    /// These two arrived as startup guards in PR #15. They are pure code checks — no data file
    /// decides whether a catalogue has the same keys in three languages — so they live here, where
    /// they run in a second under `dotnet test`, and not on every single boot. Same rule that took
    /// the collision formula and the fight sheet out of the startup guard.
    /// </remarks>
    public class LanguageTests
    {
        [Fact]
        public void The_second_socket_keeps_the_language_the_first_one_chose()
        {
            // A session is bound over two sockets: one issues the ticket, another redeems it. The
            // language is chosen on the first and has to survive to the second, or every reply the
            // player gets comes back in the wrong language.
            SessionRegistry.AssertLanguageFollowsTicket();
        }

        [Fact]
        public void Every_command_text_exists_in_all_three_languages()
        {
            // A missing key does not throw when it is looked up: it falls back, and the player gets
            // one line in French in the middle of a Spanish conversation. Nobody reports that.
            CommandTexts.AssertCatalogs();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("de")]
        public void No_language_or_an_unknown_one_means_French(string? code)
        {
            Assert.Equal(Astresang.Launcher.UI.Language.Fr, Astresang.Launcher.UI.LauncherTexts.FromCode(code));
            Assert.Equal("fr", SessionRegistry.Issue(1, 1, code!).Language);
            Assert.Equal(CommandTexts.Get("fr", "usage.teleport"), CommandTexts.Get(code ?? "", "usage.teleport"));
        }

        [Theory]
        [InlineData("fr")]
        [InlineData("en")]
        [InlineData("es")]
        [InlineData(" ES ")]
        public void A_language_already_chosen_stays_as_it_is(string code)
        {
            string chosen = code.Trim().ToLowerInvariant();
            var language = Astresang.Launcher.UI.LauncherTexts.FromCode(code);

            Assert.Equal(chosen, Astresang.Launcher.UI.LauncherTexts.Code(language));
            Assert.Equal(chosen, SessionRegistry.Issue(1, 1, code).Language);
        }

        [Fact]
        public void A_session_starts_in_French()
        {
            Assert.Equal("fr", new Astresang.Server.SessionState().Language);
            Assert.Equal("fr", SessionRegistry.Issue(1, 1).Language);
            Assert.Equal("fr", ConnectionProtocol.ClientLanguage);
            Assert.Equal(Astresang.Launcher.UI.Language.Fr, default(Astresang.Launcher.UI.Language));
        }
    }
}

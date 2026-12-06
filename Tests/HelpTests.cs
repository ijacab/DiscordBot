using DiscordBot.Managers;
using System.Linq;
using Xunit;

namespace Tests
{
    public class HelpTests
    {
        [Fact]
        public void ShortDescription_IsTheFirstSentence_CutShort()
        {
            Assert.Equal("", CommandManager.ShortDescription(null));
            Assert.Equal("Lists the commands.", CommandManager.ShortDescription("Lists the commands. `.help <command>` shows one in full."));
            Assert.Equal("One line", CommandManager.ShortDescription("One line\nsecond line"));

            string longText = "Buys whole shares of a stock, or property: `.buy property mansion`, `.buy business casino` or `.buy house` (cash only, stamp duty on top).";
            string cut = CommandManager.ShortDescription(longText);
            Assert.True(cut.Length <= CommandManager.ShortDescriptionLength + 3, cut);
            Assert.EndsWith("…", cut.TrimEnd('`'));
            Assert.Equal(0, cut.Count(c => c == '`') % 2); //never leaves a code span open
        }
    }
}

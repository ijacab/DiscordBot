using DiscordBot.Services;
using System.Linq;
using Xunit;

namespace Tests
{
    /// <summary>Components V2 text replies: long text is split into messages that each stay under Discord's text limit.</summary>
    public class ComponentsV2TextTests
    {
        [Fact]
        public void ShortText_IsOneChunk_Unchanged()
        {
            var chunks = ComponentsV2Text.Chunks("line one\nline two");
            Assert.Equal(new[] { "line one\nline two" }, chunks);
        }

        [Fact]
        public void LongText_SplitsAtLineBreaks_AndEveryChunkFits()
        {
            string line = new string('x', 300);
            string text = string.Join("\n", Enumerable.Repeat(line, 40)); //about 12,000 characters
            var chunks = ComponentsV2Text.Chunks(text);

            Assert.True(chunks.Count > 1);
            Assert.All(chunks, c => Assert.True(c.Length <= ComponentsV2Text.MaxChunkChars));
            Assert.Equal(text, string.Join("\n", chunks)); //nothing lost, nothing reordered
        }

        [Fact]
        public void EmptyText_IsOneEmptyChunk()
        {
            Assert.Equal(new[] { "" }, ComponentsV2Text.Chunks(""));
        }
    }
}

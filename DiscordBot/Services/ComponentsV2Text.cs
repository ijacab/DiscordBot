using Discord;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiscordBot.Services
{
    /// <summary>
    /// A text reply as Components V2: a container with a heading and text blocks (markdown), and any buttons or menus under them.
    /// V2 messages can't carry an embed or content, and all their text together is capped at 4000 characters, so long text is
    /// split into several messages at line breaks.
    /// </summary>
    public static class ComponentsV2Text
    {
        /// <summary>Text per message, under Discord's 4000-character limit for all text in a V2 message (the heading takes some of it).</summary>
        public const int MaxChunkChars = 3_500;

        /// <summary>Splits text into pieces of at most <see cref="MaxChunkChars"/>, at line breaks where it can.</summary>
        public static IReadOnlyList<string> Chunks(string text)
        {
            var chunks = new List<string>();
            var current = new System.Text.StringBuilder();
            foreach (string line in (text ?? "").Split('\n'))
            {
                string piece = line.Length > MaxChunkChars ? line.Substring(0, MaxChunkChars) : line;
                if (current.Length > 0 && current.Length + piece.Length + 1 > MaxChunkChars)
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                }
                if (current.Length > 0) current.Append('\n');
                current.Append(piece);
            }
            if (current.Length > 0 || chunks.Count == 0) chunks.Add(current.ToString());
            return chunks;
        }

        /// <summary>Sends <paramref name="body"/> under <paramref name="title"/>. The buttons or menus in <paramref name="rows"/> go under the last message.</summary>
        public static async Task SendAsync(IMessageChannel channel, string title, string body, ComponentBuilder rows = null, Color? accent = null)
        {
            var chunks = Chunks(body);
            for (int i = 0; i < chunks.Count; i++)
            {
                var container = new ContainerBuilder().WithAccentColor(accent ?? Color.DarkPurple);
                if (i == 0 && !string.IsNullOrEmpty(title))
                    container.AddComponent(new TextDisplayBuilder($"### {title}"));
                container.AddComponent(new TextDisplayBuilder(chunks[i]));
                if (i == chunks.Count - 1 && rows != null)
                    foreach (var row in rows.ActionRows)
                        container.AddComponent(row);
                var components = new ComponentBuilderV2().AddComponent(container).Build();
                await channel.SendMessageAsync(components: components, flags: MessageFlags.ComponentsV2);
            }
        }
    }
}

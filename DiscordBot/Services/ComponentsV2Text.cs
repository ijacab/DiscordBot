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

        /// <summary>
        /// Sends a heading, <paramref name="sections"/> each in their own block with a divider between them, and a small-print
        /// <paramref name="footer"/>. Falls back to plain split text when everything together is too long for one message.
        /// </summary>
        public static async Task SendSectionsAsync(IMessageChannel channel, string title, IReadOnlyList<string> sections, string footer = null, ComponentBuilder rows = null, Color? accent = null)
        {
            sections = sections.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            int total = (title?.Length ?? 0) + (footer?.Length ?? 0) + sections.Sum(s => s.Length);
            if (total > MaxChunkChars)
            {
                await SendAsync(channel, title, string.Join("\n\n", sections) + (footer != null ? "\n\n-# " + footer : ""), rows, accent);
                return;
            }
            var container = new ContainerBuilder().WithAccentColor(accent ?? Color.DarkPurple);
            if (!string.IsNullOrEmpty(title))
                container.AddComponent(new TextDisplayBuilder($"### {title}"));
            for (int i = 0; i < sections.Count; i++)
            {
                if (i > 0) container.AddComponent(new SeparatorBuilder(true, SeparatorSpacingSize.Small));
                container.AddComponent(new TextDisplayBuilder(sections[i]));
            }
            if (!string.IsNullOrEmpty(footer))
                container.AddComponent(new TextDisplayBuilder("-# " + footer)); //small grey print
            if (rows != null)
                foreach (var row in rows.ActionRows)
                    container.AddComponent(row);
            await channel.SendMessageAsync(components: new ComponentBuilderV2().AddComponent(container).Build(), flags: MessageFlags.ComponentsV2);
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

using Discord;
using DiscordBot.Games.Models;
using DiscordBot.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DiscordBot.Games
{
    /// <summary>What `.gta` looks like: the job's embed, its buttons, the end screens and the garage. Text only, no money or rules.</summary>
    public static class GtaView
    {
        /// <summary>The component id prefix for `.gta` buttons.</summary>
        public const string Prefix = "gta";

        public static string Stars(int stars) => new string('⭐', stars) + string.Concat(Enumerable.Repeat("▫️", GtaGame.MaxStars - stars));

        /// <summary>The chase strip: the cops behind you, one car per star (up to five), and what you're driving.</summary>
        public static string Strip(GtaRun run)
        {
            string car = run.LastCar?.Emoji ?? "🚶";
            return run.Stars == 0 ? $"🌴🏢🌴🏬🌴 {car}💨" : $"{string.Concat(Enumerable.Repeat("🚓", run.Stars))}💨 {car}💨";
        }

        public static Embed Playing(GtaSession s)
        {
            var run = s.Run;
            var text = new StringBuilder();
            text.AppendLine($"{s.Weather} · 📍 {s.District} · stake {Money.Format(run.Bet)}");
            text.AppendLine(Strip(run));
            text.AppendLine();
            text.AppendLine(run.HasCar
                ? $"💼 Haul **{Money.Format(run.Haul)}** (x{run.Multiple:0.##}) · {run.Steals} car{(run.Steals == 1 ? "" : "s")} · {Stars(run.Stars)}"
                : $"💼 Stake **{Money.Format(run.Haul)}** · no car yet · {Stars(run.Stars)}");
            foreach (string line in s.Log) text.AppendLine(line);
            text.AppendLine();
            if (run.Hunted)
            {
                text.AppendLine("🚨 **The cops are on you!** Shake them or give up:");
                foreach (var move in GtaGame.ChaseMoves)
                    text.AppendLine($"{move.Emoji} {move.Name} · {GtaGame.ChanceOf(move.Multiple):0.#%} to get away" + (move.Multiple > 1 ? $", haul x{move.Multiple:0.##}" : ""));
                text.AppendLine($"🙌 Surrender · costs {GtaGame.SurrenderFee:0%} of the haul, certain");
                text.AppendLine("Get caught and they take everything.");
            }
            else
            {
                text.AppendLine("**On the street** (a bigger car multiplies the haul more, and is harder to get away with):");
                foreach (var car in s.Street)
                    text.AppendLine($"{car.Emoji} {car.Name} · x{car.Multiple:0.##} · {GtaGame.ChanceOf(car.Multiple):0.#%} to get away" + (car.Heat > 0 ? $" · +{car.Heat}⭐" : ""));
                text.AppendLine($"Caught = lose the haul. The cops come at {GtaGame.WantedAt}⭐. 🏁 Race x{GtaGame.RaceMultiple:0.##} at {GtaGame.ChanceOf(GtaGame.RaceMultiple):0.#%}, 🎨 respray -{GtaGame.RespraySplash:0%} for one star.");
            }
            text.AppendLine();
            text.Append(s.Radio);
            return new EmbedBuilder()
                .WithTitle($"🚨 {s.Name}'s job")
                .WithDescription(text.ToString())
                .WithColor(run.Hunted ? Color.Red : run.Stars > 0 ? Color.Orange : Color.Blue)
                .Build();
        }

        /// <summary>The frame shown while a move plays out (no buttons).</summary>
        public static Embed Suspense(GtaSession s, string line) => new EmbedBuilder()
            .WithTitle($"🚨 {s.Name}'s job")
            .WithDescription($"{s.Weather} · 📍 {s.District}\n{Strip(s.Run)}\n\n{line}")
            .WithColor(Color.LightGrey)
            .Build();

        public static MessageComponent Buttons(GtaSession s)
        {
            var run = s.Run;
            string owner = s.UserId.ToString();
            var builder = new ComponentBuilder();
            if (run.Hunted)
            {
                foreach (var move in GtaGame.ChaseMoves)
                    builder.WithButton($"{move.Emoji} {move.Name} · {GtaGame.ChanceOf(move.Multiple):0%}", ComponentId.Build(Prefix, "chase", owner, move.Id.ToString()), ButtonStyle.Primary, row: 0);
                builder.WithButton($"🙌 Surrender (-{GtaGame.SurrenderFee:0%})", ComponentId.Build(Prefix, "surrender", owner), ButtonStyle.Danger, row: 1);
                return builder.Build();
            }

            foreach (var car in s.Street)
                builder.WithButton($"{car.Emoji} x{car.Multiple:0.##} · {GtaGame.ChanceOf(car.Multiple):0%}", ComponentId.Build(Prefix, "steal", owner, car.Id.ToString()),
                    car.Heat >= 3 ? ButtonStyle.Danger : ButtonStyle.Secondary, row: 0);
            builder.WithButton("💰 Chop shop", ComponentId.Build(Prefix, "sell", owner), ButtonStyle.Success, disabled: !run.HasCar, row: 1);
            builder.WithButton($"🏁 Race x{GtaGame.RaceMultiple:0.##}", ComponentId.Build(Prefix, "race", owner), ButtonStyle.Primary, disabled: !run.HasCar, row: 1);
            builder.WithButton("🎨 Respray", ComponentId.Build(Prefix, "respray", owner), ButtonStyle.Secondary, disabled: !run.HasCar || run.Stars < 1, row: 1);
            return builder.Build();
        }

        /// <summary>Another job for the same share of the player's cash.</summary>
        public static MessageComponent Again(ulong userId, double share) => new ComponentBuilder()
            .WithButton($"🚗 Again · {Money.ShareLabel(share)}", ComponentId.Build(Prefix, "repeat", userId.ToString(), share.ToString(CultureInfo.InvariantCulture)), ButtonStyle.Primary)
            .Build();

        public static Embed Sold(GtaSession s, double paid, double cash, string extra, string why)
        {
            var run = s.Run;
            string text = $"**{Money.Format(paid)}** for {run.Steals} car{(run.Steals == 1 ? "" : "s")} (x{paid / run.Bet:0.##}, {Money.Signed(paid - run.Bet)}).{why}\nCash: {Money.Format(cash)}" + (extra.Length > 0 ? "\n" + extra : "");
            return new EmbedBuilder()
                .WithTitle($"💰 {s.Name} cleared out the garage")
                .WithDescription(string.Join("\n", s.Log.Append(text)))
                .WithColor(paid >= run.Bet ? Color.Green : Color.Gold)
                .Build();
        }

        public static Embed Busted(GtaSession s, double cash, string extra) => new EmbedBuilder()
            .WithTitle($"🚔 {s.Name} got BUSTED")
            .WithDescription(string.Join("\n", s.Log.Append($"Lost **{Money.Format(s.Run.Bet)}**. The cops thank you for your contribution.\nCash: {Money.Format(cash)}" + (extra.Length > 0 ? "\n" + extra : ""))))
            .WithColor(Color.Red)
            .Build();

        public static Embed Refunded(GtaSession s, double cash) => new EmbedBuilder()
            .WithTitle($"⏳ {s.Name} stood around on the street")
            .WithDescription($"You never stole a thing, so the stake went back: {Money.Format(s.Run.Bet)}.\nCash: {Money.Format(cash)}")
            .WithColor(Color.LightGrey)
            .Build();

        /// <summary>`.gta garage`: every kind of car with how often it was stolen, and the rest of the career.</summary>
        public static Embed Garage(string name, GtaRecord record)
        {
            var text = new StringBuilder();
            foreach (var car in GtaGame.Cars)
            {
                int n = record.Count(car);
                text.AppendLine(n > 0 ? $"{car.Emoji} {car.Name} · x{n}" : $"🔒 {car.Name} · not yet (x{car.Multiple:0.##}, {GtaGame.ChanceOf(car.Multiple):0.#%})");
            }
            text.AppendLine();
            text.AppendLine($"Collected {record.Collected}/{GtaGame.Cars.Count} kinds · {record.TotalStolen} stolen in all" + (record.IsLegend ? " · 🏆 **Los Santos Legend**" : ""));
            text.AppendLine($"💰 {record.Getaways} getaways · best haul {Money.Format(record.BestHaul)} · 🚔 {record.Busts} busts");
            text.AppendLine($"🛣️ {record.ChaseEscapes} chases shaken · 🙌 {record.Surrenders} surrenders · 🏁 races {record.RacesWon}-{record.RacesLost}");
            return new EmbedBuilder().WithTitle($"🏠 {name}'s garage").WithDescription(text.ToString()).WithColor(Color.DarkBlue).Build();
        }

        public static string Help => $"🚨 **Grand Theft Auto**: `.gta 1000` puts $1,000 up and drops you on a street of parked cars.\n\n"
            + "Pick one to steal. Get away and your haul is multiplied by the car's number; get caught and the cops take the lot. Bigger cars pay more but are harder to get away with, and add wanted stars.\n\n"
            + $"At {GtaGame.WantedAt}⭐ the cops are on you: shake them (back alleys, roadblock or bridge jump, all gambles) or surrender for {GtaGame.SurrenderFee:0%} of the haul. "
            + $"A 🎨 respray ({GtaGame.RespraySplash:0%}) takes a star off first, a 🏁 street race doubles the haul or loses it, and the 💰 chop shop pays out.\n\n"
            + $"The haul tops out at {GtaGame.MaxMultiple:0}x the stake. A job left alone for {GtaGame.IdleLimit.TotalMinutes:0} minutes is sold for you. "
            + $"`.gta` alone bets the minimum ({Money.MinBetShare:P0} of your cash); `.gta garage [name]` shows the collection.\n\n"
            + $"Every gamble pays back {GtaGame.Payback:P0} on average, however you play.";
    }
}

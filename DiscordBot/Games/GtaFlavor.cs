using DiscordBot.Models;
using System;
using System.Collections.Generic;

namespace DiscordBot.Games
{
    /// <summary>All of `.gta`'s words: the districts, the radio, what happens in each move and the cheat codes. No rules in here.</summary>
    public static class GtaFlavor
    {
        private static readonly string[] _districts =
        {
            "Vinewood Hills", "Del Perro Pier", "Little Seoul", "Mirror Park", "Grove Street", "Sandy Shores",
            "Vespucci Beach", "La Mesa", "Rockford Plaza", "the docks", "Paleto Bay", "Davis",
        };

        private static readonly string[] _weather = { "☀️ clear", "🌧️ raining", "🌫️ foggy", "⛈️ stormy", "🌇 sunset", "🌙 night", "💨 windy" };

        private static readonly string[] _radio =
        {
            "📻 *Static 107.2*: \"...and that was the sound of a man making a terrible decision. Next up, more of them.\"",
            "📻 *Lonely Hearts FM*: \"Call in and tell us who took your car. We're hoping it's you.\"",
            "📻 *Weazel News*: \"Police ask the public to report anyone who looks like they're enjoying themselves.\"",
            "📻 *Radio Los Santos*: \"Traffic is bad. It'll be worse once you get here.\"",
            "📻 *Talk of the Town*: \"Crime is down 3%, which our sources say is just what's being reported. Here's a man on fire.\"",
            "📻 *Static 107.2*: \"If you're listening to this in a stolen vehicle, you have excellent taste in radio and poor taste in everything else.\"",
            "📻 *Weazel News*: \"A local gambler says he can stop whenever he wants. He's been saying it since Tuesday.\"",
            "📻 *Lonely Hearts FM*: \"This one goes out to the guy who just bet the rent on a tank.\"",
        };

        private static readonly string[] _stolen =
        {
            "The owner was in the shop. You were gone in 8 seconds.",
            "Keys were in it. Honestly, that's on them.",
            "A teenager on a balcony filmed the whole thing. He's selling it already.",
            "You hotwired it with a hairpin and a bad attitude.",
            "Nobody saw you. A pigeon did, but pigeons don't testify.",
        };

        private static readonly Dictionary<string, string> _cheats = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HESOYAM"] = "💸 Nice try. This isn't that kind of game, there's no cash cheat and no one will hand you $250,000.",
            ["LEAVEMEALONE"] = "🚔 The cops don't work like that. You want your stars gone, pay the Pay 'n' Spray or surrender like everyone else.",
            ["AIWPRTON"] = $"🚁 You don't get a helicopter for free. Steal one ({GtaGame.ChanceOf(GtaGame.Cars[6].Multiple):0.#%} a go).",
            ["PANZER"] = $"🪖 A tank, on the house? Steal one, and be quick, it's {GtaGame.ChanceOf(GtaGame.Cars[7].Multiple):0.#%} a go.",
            ["ROCKETMAN"] = "🎒 You strap a jetpack on and promptly fall off the roof. The bet is yours either way.",
            ["BAGOWNZIT"] = "🔫 Not a gun game. Unfortunately for you, the cops don't know that.",
            ["ASPIRINE"] = "💊 You feel a little better. Nothing else changed.",
            ["UZUMYMW"] = "🎰 Every cheat code is a scam, but that one's ours. Go and play `.gta`.",
            ["JUMPJET"] = "✈️ You've read the wrong guide. This one has no planes, just cars and bad ideas.",
            ["TURTLEMAN"] = $"🐢 Slow and steady doesn't pay. Take the scooter, x{GtaGame.Cars[0].Multiple:0.##} and a clear conscience.",
        };

        public static string District(Random random) => _districts[random.Next(_districts.Length)];
        public static string Weather(Random random) => _weather[random.Next(_weather.Length)];
        public static string Radio(Random random) => _radio[random.Next(_radio.Length)];

        /// <summary>The answer to a cheat code, or null when it isn't one of them.</summary>
        public static string Cheat(string code) => !string.IsNullOrWhiteSpace(code) && _cheats.TryGetValue(code.Trim(), out string reply) ? reply : null;

        /// <summary>The suspense line shown while the move plays out (the result is already decided).</summary>
        public static string Suspense(GtaStepKind kind, GtaCar car, GtaChaseMove move) => kind switch
        {
            GtaStepKind.Steal => $"🔧 Jimmying the {car.Name.ToLower()} {car.Emoji}…",
            GtaStepKind.Chase => $"🚨 You {move.Verb}…",
            GtaStepKind.Race => "🏁 Engines revving at the lights…",
            _ => "…",
        };

        /// <summary>One line for what a step did, for the job's log. <paramref name="random"/> picks the wording.</summary>
        public static string Describe(GtaStep step, Random random)
        {
            string haul = Money.Format(step.HaulAfter);
            switch (step.Kind)
            {
                case GtaStepKind.Steal when step.Survived:
                    return $"{step.Car.Emoji} Got away with a **{step.Car.Name.ToLower()}**, haul x{step.Car.Multiple:0.##} → **{haul}**. {_stolen[random.Next(_stolen.Length)]}" + StarNote(step);
                case GtaStepKind.Steal:
                    return $"🚔 Pulled over in the **{step.Car.Name.ToLower()}**. The cops took the lot ({Money.Format(step.HaulBefore)}).";
                case GtaStepKind.Chase when step.Survived:
                    return $"🛣️ You {step.Move.Verb} and lose them. Stars gone" + (step.Move.Multiple > 1 ? $", and you find x{step.Move.Multiple:0.##} in the wreckage: **{haul}**." : $". **{haul}** still in the garage.");
                case GtaStepKind.Chase:
                    return $"💥 You {step.Move.Verb} and the cops are on you in seconds. They take the lot ({Money.Format(step.HaulBefore)}).";
                case GtaStepKind.Race when step.Survived:
                    return $"🏁 You win the street race and the pink slip: haul x{GtaGame.RaceMultiple:0.##} → **{haul}**.";
                case GtaStepKind.Race:
                    return $"🏁 You lose the street race, and he keeps the whole haul ({Money.Format(step.HaulBefore)}).";
                case GtaStepKind.Respray:
                    return $"🎨 Pay 'n' Spray: {Money.Format(step.HaulBefore - step.HaulAfter)} for a new colour, one star gone. Haul **{haul}**.";
                default:
                    return $"🙌 You put your hands up. The fine is {Money.Format(step.HaulBefore - step.HaulAfter)}, and every star is gone. Haul **{haul}**.";
            }
        }

        private static string StarNote(GtaStep step) => step.StarsAfter > step.StarsBefore
            ? $" ⭐ {step.StarsAfter} wanted" + (step.StarsAfter >= GtaGame.WantedAt ? ", **the cops are on you!**" : ".")
            : "";
    }
}

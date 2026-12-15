using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ArrivalMeetings;

// Kept independent of Unity so ambiguous names and model output can be tested.
internal static class MeetingIntent
{
    // Build once per candidate scan. Duplicate names (including the player's)
    // cannot safely identify one NPC by a mention alone.
    internal sealed class NameIndex
    {
        private readonly Dictionary<string, int> firstNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> ambiguous = new(StringComparer.OrdinalIgnoreCase);

        internal NameIndex(IEnumerable<string> allNames)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in allNames)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim();
                if (!names.Add(name)) ambiguous.Add(name);
                string first = First(name);
                firstNames.TryGetValue(first, out int count);
                firstNames[first] = count + 1;
            }
        }

        private static string First(string name)
        {
            int space = name.IndexOf(' ');
            return space < 0 ? name : name.Substring(0, space);
        }

        internal bool Mentions(string text, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(text)) return false;
            name = name.Trim();
            if (ambiguous.Contains(name)) return false;
            string first = First(name);
            bool unique = firstNames.TryGetValue(first, out int count) && count == 1;
            if (name.Length == first.Length) return unique && ContainsName(text, name);
            return ContainsName(text, name) || (unique && first.Length >= 3 && ContainsName(text, first));
        }
    }

    private static bool Word(char c) => char.IsLetter(c) || char.IsNumber(c) || c == '_';

    private static bool ContainsName(string text, string name)
    {
        int start = 0;
        while ((start = text.IndexOf(name, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = start + name.Length;
            if ((start == 0 || !Word(text[start - 1])) && (end == text.Length || !Word(text[end]))) return true;
            start++;
        }
        return false;
    }

    internal static int[] ParseSelection(string? answer, int candidateCount, int maximum)
    {
        string text = (answer ?? "").Trim();
        if (text.Length > 512 || maximum <= 0 || candidateCount <= 0 || text.Equals("NONE", StringComparison.OrdinalIgnoreCase)) return Array.Empty<int>();
        // No fuzzy matching, substring extraction, or random fallback for malformed answers.
        if (!Regex.IsMatch(text, @"\AMEET: *[1-9][0-9]*(?: *, *[1-9][0-9]*)*\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return Array.Empty<int>();
        var result = new List<int>();
        foreach (string part in text.Substring(5).Split(','))
        {
            if (!int.TryParse(part.Trim(), out int id) || id < 1 || id > candidateCount)
                return Array.Empty<int>();
            if (!result.Contains(id - 1)) result.Add(id - 1);
        }
        return result.Take(Math.Max(0, maximum)).ToArray();
    }

    internal static string Question(string destination, IReadOnlyList<string> candidates, int maximum) =>
        "The game's location-change action has just moved the conversation to " + destination + ". " +
        "From the recent conversation, which listed people did the group explicitly come HERE to meet, " +
        "visit, find, speak to, or join right now? Select only intended meeting targets at THIS destination. " +
        "Do not select people merely mentioned, building owners named in a location, people the group is " +
        "leaving, rejected/negated plans, hypothetical meetings, or meetings planned for later or elsewhere. " +
        "If intent is unclear, select nobody. At most " + maximum + " people.\n" +
        string.Join("\n", candidates.Select((name, i) => (i + 1) + ": " + name)) +
        "\nReply with exactly NONE or MEET: followed by comma-separated numeric IDs, for example MEET: 1, 2. " +
        "Do not include explanation, JSON, or markdown.";
}

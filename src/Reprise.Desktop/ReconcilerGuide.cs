using Reprise.Core;

namespace Reprise.Desktop;

public static class ReconcilerGuide
{
    public static string Describe(IEnumerable<MusicOption>? options, IReadOnlyDictionary<uint, string> choices)
    {
        if (options == null)
            return "1 of 3 · Choose Pak files. Hold Ctrl to select 2–64 different audio Paks in one dialog. " +
                "Reprise checks them against the original bank. Selecting a new batch resets your choices.";

        int remaining = 0;
        foreach (var group in options.GroupBy(option => option.Id))
        {
            if (!choices.TryGetValue(group.Key, out var package))
            {
                remaining++;
                continue;
            }
            var selected = group.First(option => option.Package == package);
            if (selected.LinkedId is uint partner && choices.GetValueOrDefault(partner) != package)
                return $"2 of 3 · Keep {group.Key}.wem and {partner}.wem together. " +
                    "Choose the same Pak for both parts to preserve the set’s timing and repeat mode.";
        }
        if (remaining > 0)
            return $"2 of 3 · Choices left: {remaining}. Preview versions without selecting them, then pick a source in each dropdown. " +
                "Game timing can cut a song short. Mod timing uses the mod’s bank edits. Keep linked parts together.";

        return "3 of 3 · Review the track list. Reprise keeps identical independent versions once. " +
            "Choose Export combined mod and enter a new name. Wait for verification, then test the combined Pak alone. Your input Paks stay unchanged.";
    }
}

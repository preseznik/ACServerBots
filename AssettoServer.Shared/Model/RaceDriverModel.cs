using System;
using System.Collections.Generic;
using System.Linq;

namespace AssettoServer.Shared.Model;

public enum RaceDriverModel
{
    Classic,
    LearnedRacecraft
}

public static class RaceDriverSupport
{
    public const string Car = "ks_mazda_mx5_cup";
    public const int MaximumParticipants = 8;

    public static string? UnsupportedReason(string track, string? layout, IEnumerable<string> racingModels,
        int updateHz, bool balanced)
    {
        if (!string.Equals(track, "magione", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(layout))
            return "Learned Racecraft requires Magione.";
        var models = racingModels.ToArray();
        if (models.Length > MaximumParticipants)
            return "Learned Racecraft supports at most eight racing participants.";
        if (models.Length == 0 || models.Any(model => !string.Equals(model, Car, StringComparison.OrdinalIgnoreCase)))
            return "Learned Racecraft requires a Mazda MX-5 Cup for every racing participant.";
        if (updateHz != 60 || !balanced)
            return "Learned Racecraft requires Balanced physics at 60 Hz.";
        return null;
    }
}

// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using osu.Game.Beatmaps.Legacy;
using osu.Game.Online.API;
using osu.Game.Rulesets;

namespace osu.Game.Tournament.Models
{
    public class RoundBeatmap
    {
        public int ID;
        public string Mods = string.Empty;

        public string Note = string.Empty;

        public TournamentScoringMode ScoringMode = TournamentScoringMode.Score;

        public List<APIMod[]> FreeModPreviews = new List<APIMod[]>();

        internal IReadOnlyList<APIMod> GetModsForDisplay(Ruleset ruleset)
        {
            var mod = ruleset.CreateModFromAcronym(Mods);
            return mod == null ? Array.Empty<APIMod>() : new[] { new APIMod(mod) };
        }

        [JsonProperty("AllowFreeMods")]
        private LegacyMods LegacyFreeModPreviews
        {
            set => FreeModPreviews = CreateFreeModPreviews(value);
        }

        public static List<APIMod[]> CreateDefaultFreeModPreviews() =>
            TournamentGameBase.FreeModAcronyms.Select(mod => mod == "NM" ? Array.Empty<APIMod>() : new[] { new APIMod { Acronym = mod } }).ToList();

        public static List<APIMod[]> CreateFreeModPreviews(LegacyMods flags) =>
            Enum.GetValues<LegacyMods>()
                .Where(mod => mod != LegacyMods.None && flags.HasFlag(mod))
                .Select(mod => mod == LegacyMods.NoMod ? Array.Empty<APIMod>() : new[] { new APIMod { Acronym = TournamentGameBase.ConvertToAcronym(mod) } })
                .ToList();

        public static string FormatPreview(APIMod[] mods) => mods.Length == 0 ? "NM" : string.Join(" + ", mods.Select(mod => mod.ToString()));

        [JsonProperty("BeatmapInfo")]
        public TournamentBeatmap? Beatmap;
    }
}

// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using osu.Framework.Bindables;
using osu.Game.Online.API;

namespace osu.Game.Tournament.Models
{
    public class ModMultiplierSetting
    {
        public APIMod? Mod { get; set; }

        public bool Matches(APIMod played) =>
            Mod != null && Mod.Acronym == played.Acronym && Mod.Settings.Count == played.Settings.Count
            && (Mod.Equals(played) || JToken.DeepEquals(JObject.FromObject(Mod.Settings), JObject.FromObject(played.Settings)));

        [JsonProperty("ModAcronym")]
        private string? legacyModAcronym
        {
            set => Mod ??= string.IsNullOrEmpty(value) ? null : new APIMod { Acronym = value };
        }

        public BindableDouble Multiplier { get; set; } = new BindableDouble(1)
        {
            MinValue = 0,
            MaxValue = 10,
            Precision = 0.1,
            Default = 1,
        };
    }
}

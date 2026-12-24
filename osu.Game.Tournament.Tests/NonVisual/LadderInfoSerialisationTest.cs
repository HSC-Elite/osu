// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Beatmaps.Legacy;
using osu.Game.Online.API;
using osu.Game.Rulesets.Osu;
using osu.Game.Scoring;
using osu.Game.Tournament.Models;

namespace osu.Game.Tournament.Tests.NonVisual
{
    [TestFixture]
    public class LadderInfoSerialisationTest
    {
        [Test]
        public void TestDeserialise()
        {
            var ladder = createSampleLadder();
            string serialised = JsonConvert.SerializeObject(ladder);

            JsonConvert.DeserializeObject<LadderInfo>(serialised, new JsonPointConverter());
        }

        [Test]
        public void TestSerialise()
        {
            var ladder = createSampleLadder();
            JsonConvert.SerializeObject(ladder);
        }

        [Test]
        public void TestFreeModPreviewsRoundTrip()
        {
            var flags = LegacyMods.Hidden | LegacyMods.NoMod;
            var map = JsonConvert.DeserializeObject<RoundBeatmap>($$"""{"AllowFreeMods":{{(ulong)flags}}}""")!;
            Assert.That(map.FreeModPreviews, Has.Count.EqualTo(2));
            Assert.That(map.FreeModPreviews[0][0].Acronym, Is.EqualTo("HD"));
            Assert.That(map.FreeModPreviews[1], Is.Empty);

            map.FreeModPreviews.Add(new[] { new APIMod { Acronym = "HD" }, new APIMod { Acronym = "DT", Settings = { ["speed_change"] = 1.2 } } });
            string json = JsonConvert.SerializeObject(map);
            Assert.That(json, Does.Not.Contain("AllowFreeMods"));
            var restored = JsonConvert.DeserializeObject<RoundBeatmap>(json)!;
            Assert.That(restored.FreeModPreviews, Is.EqualTo(map.FreeModPreviews));
        }

        [Test]
        public void TestConfiguredModMultiplier()
        {
            var ladder = new LadderInfo();
            var ruleset = new OsuRuleset();
            var customDt = new APIMod { Acronym = "DT", Settings = { ["speed_change"] = 1.2 } };
            ladder.ModMultiplierSettings.Add(JsonConvert.DeserializeObject<ModMultiplierSetting>("""{"ModAcronym":"DT","Multiplier":1.1}""")!);
            ladder.ModMultiplierSettings.Add(new ModMultiplierSetting { Mod = customDt, Multiplier = { Value = 1.3 } });

            string json = JsonConvert.SerializeObject(ladder);
            Assert.That(json, Does.Not.Contain("ModAcronym"));
            var restored = JsonConvert.DeserializeObject<LadderInfo>(json)!;
            Assert.That(restored.GetScoreMultiplier([new APIMod { Acronym = "DT" }.ToMod(ruleset)]), Is.EqualTo(1.1).Within(0.001));
            Assert.That(restored.GetScoreMultiplier([customDt.ToMod(ruleset)]), Is.EqualTo(1.3).Within(0.001));
            customDt.Settings["speed_change"] = 1.4;
            Assert.That(restored.GetScoreMultiplier([customDt.ToMod(ruleset)]), Is.EqualTo(1));
        }

        private static LadderInfo createSampleLadder()
        {
            var match = TournamentTestScene.CreateSampleMatch();

            return new LadderInfo
            {
                PlayersPerTeam = { Value = 4 },
                Teams =
                {
                    match.Team1.Value!,
                    match.Team2.Value!,
                },
                Rounds =
                {
                    new TournamentRound
                    {
                        Beatmaps =
                        {
                            new RoundBeatmap { Beatmap = TournamentTestScene.CreateSampleBeatmap() },
                            new RoundBeatmap { Beatmap = TournamentTestScene.CreateSampleBeatmap() },
                        }
                    }
                },

                Matches =
                {
                    match,
                },
                Progressions =
                {
                    new TournamentProgression(1, 2),
                    new TournamentProgression(1, 3, true),
                }
            };
        }
    }
}

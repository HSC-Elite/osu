// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using NUnit.Framework;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Testing;
using osu.Game.Online.API;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Catch;
using osu.Game.Rulesets.Mania;
using osu.Game.Rulesets.Osu;
using osu.Game.Rulesets.Taiko;
using osu.Game.Tournament.Components;
using osu.Game.Tournament.Models;

namespace osu.Game.Tournament.Tests.Components
{
    [TestFixture]
    public partial class TestSceneSongBar : TournamentScreenTestScene
    {
        private InspectableSongBar songBar = null!;
        private TournamentBeatmap ladderBeatmap = null!;

        [SetUpSteps]
        public override void SetUpSteps()
        {
            base.SetUpSteps();

            AddStep("setup picks bans", () =>
            {
                ladderBeatmap = CreateSampleBeatmap();
                Ladder.CurrentMatch.Value!.PicksBans.Add(new BeatmapChoice
                {
                    BeatmapID = ladderBeatmap.OnlineID,
                    Team = TeamColour.Red,
                    Type = ChoiceType.Pick,
                });
            });

            AddStep("create bar", () => Child = songBar = new InspectableSongBar
            {
                RelativeSizeAxes = Axes.X,
                Anchor = Anchor.Centre,
                Origin = Anchor.Centre
            });
            AddUntilStep("wait for loaded", () => songBar.IsLoaded);
        }

        [Test]
        public void TestSongBar()
        {
            AddStep("set beatmap", () =>
            {
                var beatmap = CreateAPIBeatmap(Ruleset.Value);

                beatmap.CircleSize = 3.4f;
                beatmap.ApproachRate = 6.8f;
                beatmap.OverallDifficulty = 5.5f;
                beatmap.StarRating = 4.56f;
                beatmap.DrainRate = 1.23f;
                beatmap.Length = 123456;
                beatmap.BPM = 133;
                beatmap.OnlineID = ladderBeatmap.OnlineID;

                songBar.Beatmap = new TournamentBeatmap(beatmap);
            });

            AddStep("set mods to HR", () => songBar.Mods = [new APIMod { Acronym = "HR" }]);
            AddStep("set mods to DT", () => songBar.Mods = [new APIMod { Acronym = "DT", Settings = { ["speed_change"] = 1.2 } }]);
            AddAssert("custom DT scales BPM", () => songBar.BpmAndLength.Bpm, () => Is.EqualTo(133 * 1.2).Within(0.01));
            AddAssert("custom DT scales duration", () => songBar.BpmAndLength.Length, () => Is.EqualTo(123456 / 1.2).Within(0.01));
            AddStep("use default DT", () => songBar.Mods = [new APIMod { Acronym = "DT" }]);
            AddAssert("default DT scales BPM", () => songBar.BpmAndLength.Bpm, () => Is.EqualTo(133 * 1.5).Within(0.01));
            AddStep("set mods to HDHRDT", () => songBar.Mods = [new APIMod { Acronym = "HD" }, new APIMod { Acronym = "HR" }, new APIMod { Acronym = "DT" }]);

            AddStep("unset mods", () => songBar.Mods = []);

            var showcaseRuleset = new Bindable<RulesetInfo>(new ManiaRuleset().RulesetInfo);
            AddStep("use osu bracket and mania showcase", () =>
            {
                Ruleset.Value = new OsuRuleset().RulesetInfo;
                songBar.SetRulesetSource(showcaseRuleset);
            });
            AddAssert("show mania stats", () => songBar.FirstStat, () => Is.EqualTo("准度要求"));
            AddStep("switch showcase to catch", () => showcaseRuleset.Value = new CatchRuleset().RulesetInfo);
            AddAssert("follow showcase switch", () => songBar.FirstStat, () => Is.EqualTo("水果大小"));
            AddStep("close showcase", () => songBar.SetRulesetSource(null));
            AddAssert("restore bracket stats", () => songBar.FirstStat, () => Is.EqualTo("圆圈大小"));

            AddStep("show bracket DT with a different external DT speed", () =>
            {
                Ladder.CurrentMatch.Value!.Round.Value!.Beatmaps.Add(new RoundBeatmap { ID = ladderBeatmap.OnlineID, Mods = "DT" });
                songBar.Mods = [new APIMod { Acronym = "DT", Settings = { ["speed_change"] = 1.2 } }];
            });
            AddAssert("bracket DT sets BPM", () => songBar.BpmAndLength.Bpm, () => Is.EqualTo(133 * 1.5).Within(0.01));

            AddStep("set null beatmap", () => songBar.Beatmap = null);

            AddStep("set ruleset to osu", () => Ruleset.Value = new OsuRuleset().RulesetInfo);
            AddStep("set ruleset to taiko", () => Ruleset.Value = new TaikoRuleset().RulesetInfo);
            AddStep("set ruleset to catch", () => Ruleset.Value = new CatchRuleset().RulesetInfo);
            AddStep("set ruleset to mania", () => Ruleset.Value = new ManiaRuleset().RulesetInfo);
        }

        private partial class InspectableSongBar : SongBar
        {
            public string FirstStat
            {
                get
                {
                    GetBeatmapInformation(out _, out _, out var stats);
                    return stats[0].heading;
                }
            }

            public (double Bpm, double Length) BpmAndLength
            {
                get
                {
                    GetBeatmapInformation(out double bpm, out double length, out _);
                    return (bpm, length);
                }
            }
        }
    }
}

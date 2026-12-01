// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Testing;
using osu.Game.Overlays.Mods;
using osu.Game.Tournament.Screens.Editors;

namespace osu.Game.Tournament.Tests.Screens
{
    public partial class TestSceneRoundEditorScreen : TournamentScreenTestScene
    {
        [Test]
        public void TestSavePreviewCombinations()
        {
            var model = Ladder.Rounds.First().Beatmaps.First();
            TourneyButton button(string text) => this.ChildrenOfType<TourneyButton>().First(b => b.Text.ToString() == text);
            var selector = this.ChildrenOfType<UserModSelectOverlay>().Single();

            AddStep("open mod selection", () => button("Add combination").TriggerClick());
            AddStep("select HD and HR", () => selector.SelectedMods.Value = selector.AllAvailableMods
                .Select(state => state.Mod).Where(mod => mod.Acronym is "HD" or "HR").ToArray());
            AddStep("save combination", () => button("Save combination").TriggerClick());
            AddStep("add NM preview", () =>
            {
                button("Add combination").TriggerClick();
                button("Save combination").TriggerClick();
            });
            AddAssert("saved HDHR and NM separately", () => model.FreeModPreviews.Count == 2
                && model.FreeModPreviews[0].Select(mod => mod.Acronym).Order().SequenceEqual(new[] { "HD", "HR" })
                && model.FreeModPreviews[1].Length == 0);
            AddStep("edit first combination", () => button("Edit").TriggerClick());
            AddAssert("selector opens with saved mods", () => selector.SelectedMods.Value.Select(mod => mod.Acronym).Order().SequenceEqual(new[] { "HD", "HR" }));
            AddStep("close selector", selector.Hide);
            AddStep("remove first combination", () => button("Remove").TriggerClick());
            AddAssert("NM preview remains", () => model.FreeModPreviews.Single().Length == 0);
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            Add(new RoundEditorScreen
            {
                Width = 0.85f // create room for control panel
            });
        }
    }
}

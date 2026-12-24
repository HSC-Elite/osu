// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Game.Online.API;
using osu.Game.Overlays.Mods;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Scoring;
using osuTK;

namespace osu.Game.Tournament.Screens.Editors.Components
{
    public partial class TournamentModSelectOverlay : UserModSelectOverlay
    {
        public bool SingleMod { get; init; }

        private Action<APIMod[]>? save;

        protected override IReadOnlyList<Mod> ComputeNewModsFromSelection(IReadOnlyList<Mod> oldSelection, IReadOnlyList<Mod> newSelection)
        {
            if (SingleMod && newSelection.Count > 1)
                return newSelection.Except(oldSelection).Take(1).ToArray();

            return base.ComputeNewModsFromSelection(oldSelection, newSelection);
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            var button = new TourneyButton
            {
                Anchor = Anchor.BottomLeft,
                Origin = Anchor.BottomLeft,
                Margin = new MarginPadding { Left = 16, Bottom = 12 },
                RelativeSizeAxes = Axes.None,
                Size = new Vector2(400, 48),
                Text = SingleMod ? "Save mod" : "Save combination",
                Action = () =>
                {
                    save?.Invoke(SelectedMods.Value.Select(mod => new APIMod(mod)).ToArray());
                    Hide();
                },
            };
            TopLevelContent.Add(button);
            if (SingleMod)
                SelectedMods.BindValueChanged(m => button.Enabled.Value = m.NewValue.Count == 1, true);
        }

        public void Edit(RulesetInfo ruleset, APIMod[] mods, Action<APIMod[]> onSave)
        {
            save = onSave;
            Ruleset.Value = ruleset;
            var instance = ruleset.CreateInstance();
            SelectedMods.Value = mods.Select(mod => mod.ToMod(instance)).ToArray();
            Show();
        }

        public override void Hide()
        {
            save = null;
            base.Hide();
        }
    }
}

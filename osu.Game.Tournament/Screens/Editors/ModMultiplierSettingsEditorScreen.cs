// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Graphics;
using osu.Game.Rulesets;
using osu.Game.Scoring;
using osu.Game.Screens.Play.HUD;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Tournament.Models;
using osu.Game.Tournament.Screens.Editors.Components;
using osuTK;

namespace osu.Game.Tournament.Screens.Editors
{
    public partial class ModMultiplierSettingsEditorScreen : TournamentEditorScreen<ModMultiplierSettingsEditorScreen.ModMultiplierSettingsRow, ModMultiplierSetting>
    {
        protected override BindableList<ModMultiplierSetting> Storage => LadderInfo.ModMultiplierSettings;

        [Cached]
        private readonly TournamentModSelectOverlay selector = new TournamentModSelectOverlay { SingleMod = true, Depth = float.MinValue };

        [BackgroundDependencyLoader]
        private void load() => AddInternal(selector);

        protected override ModMultiplierSettingsRow CreateDrawable(ModMultiplierSetting model) => new ModMultiplierSettingsRow(model);

        public partial class ModMultiplierSettingsRow : CompositeDrawable, IModelBacked<ModMultiplierSetting>
        {
            [Resolved]
            private LadderInfo ladderInfo { get; set; } = null!;

            [Resolved]
            private IDialogOverlay? dialogOverlay { get; set; }

            [Resolved]
            private TournamentModSelectOverlay selector { get; set; } = null!;

            private readonly ModDisplay display = new ModDisplay();
            private readonly Bindable<RulesetInfo?> ruleset = new Bindable<RulesetInfo?>();

            public ModMultiplierSetting Model { get; }

            public ModMultiplierSettingsRow(ModMultiplierSetting model)
            {
                Model = model;
                AutoSizeAxes = Axes.Y;
                RelativeSizeAxes = Axes.X;
                Masking = true;
                CornerRadius = 10;

                InternalChildren = new Drawable[]
                {
                    new Box
                    {
                        RelativeSizeAxes = Axes.Both,
                        Colour = OsuColour.Gray(0.1f),
                    },
                    new FillFlowContainer
                    {
                        Margin = new MarginPadding(5),
                        Padding = new MarginPadding { Right = 160 },
                        Spacing = new Vector2(5),
                        Direction = FillDirection.Full,
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Children = new Drawable[]
                        {
                            new Container
                            {
                                Size = new Vector2(100, 40),
                                Child = display,
                            },
                            new TourneyButton
                            {
                                RelativeSizeAxes = Axes.None,
                                Width = 120,
                                Text = "Select mod",
                                Action = () =>
                                {
                                    if (ruleset.Value == null)
                                        return;

                                    selector.Edit(ruleset.Value, Model.Mod == null ? [] : [Model.Mod], mods =>
                                    {
                                        Model.Mod = mods[0];
                                        updateDisplay();
                                    });
                                },
                            },
                            new SettingsSlider<double>
                            {
                                Width = 0.5f,
                                Current = Model.Multiplier,
                                LabelText = "Multiplier",
                                KeyboardStep = 0.1f,
                            },
                        }
                    },
                    new DangerousSettingsButton
                    {
                        Anchor = Anchor.CentreRight,
                        Origin = Anchor.CentreRight,
                        RelativeSizeAxes = Axes.None,
                        Width = 200,
                        Text = "Delete Mod Multiplier",
                        Action = () => dialogOverlay?.Push(new DeleteModMultiplierDialog(() =>
                        {
                            Expire();
                            ladderInfo.ModMultiplierSettings.Remove(Model);
                        }))
                    }
                };
            }

            [BackgroundDependencyLoader]
            private void load()
            {
                ruleset.BindTo(ladderInfo.Ruleset);
                ruleset.BindValueChanged(_ => updateDisplay(), true);
            }

            private void updateDisplay() => display.Current.Value = Model.Mod != null && ruleset.Value != null
                ? [Model.Mod.ToMod(ruleset.Value.CreateInstance())]
                : [];
        }
    }
}

// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Online.API;
using osu.Game.Online.API.Requests;
using osu.Game.Online.API.Requests.Responses;
using osu.Game.Overlays;
using osu.Game.Overlays.Mods;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Screens.Play.HUD;
using osu.Game.Screens.Select;
using osu.Game.Tournament.Components;
using osu.Game.Tournament.Models;
using osu.Game.Tournament.Screens.Editors.Components;
using osuTK;

namespace osu.Game.Tournament.Screens.Editors
{
    public partial class RoundEditorScreen : TournamentEditorScreen<RoundEditorScreen.RoundRow, TournamentRound>
    {
        protected override BindableList<TournamentRound> Storage => LadderInfo.Rounds;

        [Cached]
        private readonly PreviewModSelectOverlay previewSelector = new PreviewModSelectOverlay { Depth = float.MinValue };

        [BackgroundDependencyLoader]
        private void load() => AddInternal(previewSelector);

        private partial class PreviewModSelectOverlay : UserModSelectOverlay
        {
            private Action<APIMod[]>? save;

            [BackgroundDependencyLoader]
            private void load()
            {
                TopLevelContent.Add(new TourneyButton
                {
                    Anchor = Anchor.BottomLeft,
                    Origin = Anchor.BottomLeft,
                    Margin = new MarginPadding { Left = 16, Bottom = 12 },
                    RelativeSizeAxes = Axes.None,
                    Size = new Vector2(400, 48),
                    Text = "Save combination",
                    Action = () =>
                    {
                        save?.Invoke(SelectedMods.Value.Select(mod => new APIMod(mod)).ToArray());
                        Hide();
                    },
                });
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

        public partial class RoundRow : CompositeDrawable, IModelBacked<TournamentRound>
        {
            private readonly TournamentScreen parent;
            public TournamentRound Model { get; }

            [Resolved]
            private LadderInfo ladderInfo { get; set; } = null!;

            [Resolved]
            private IDialogOverlay? dialogOverlay { get; set; }

            [Resolved]
            private TournamentSceneManager? sceneManager { get; set; }

            public RoundRow(TournamentRound round, TournamentScreen parent)
            {
                this.parent = parent;
                Model = round;

                Masking = true;
                CornerRadius = 10;

                RoundBeatmapEditor beatmapEditor = new RoundBeatmapEditor(round)
                {
                    Width = 0.95f
                };

                InternalChildren = new Drawable[]
                {
                    new Box
                    {
                        Colour = OsuColour.Gray(0.1f),
                        RelativeSizeAxes = Axes.Both,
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
                            new SettingsTextBox
                            {
                                LabelText = "Name",
                                Width = 0.33f,
                                Current = Model.Name
                            },
                            new SettingsTextBox
                            {
                                LabelText = "Description",
                                Width = 0.33f,
                                Current = Model.Description
                            },
                            new DateTextBox
                            {
                                LabelText = "Start Time",
                                Width = 0.33f,
                                Current = Model.StartDate
                            },
                            new SettingsSlider<int>
                            {
                                LabelText = "# of Bans",
                                Width = 0.33f,
                                Current = Model.BanCount
                            },
                            new SettingsSlider<int>
                            {
                                LabelText = "Best of",
                                Width = 0.33f,
                                Current = Model.BestOf
                            },
                            new SettingsButton
                            {
                                Width = 0.2f,
                                Margin = new MarginPadding(10),
                                Text = "Add beatmap",
                                Action = beatmapEditor.CreateNew
                            },
                            new SettingsButton
                            {
                                Width = 0.2f,
                                Margin = new MarginPadding(10),
                                Text = "Edit ban pick flow",
                                Action = () =>
                                {
                                    sceneManager?.SetScreen(new BanPickGroupFlowEditor(round, parent));
                                }
                            },
                            beatmapEditor
                        }
                    },
                    new DangerousSettingsButton
                    {
                        Anchor = Anchor.CentreRight,
                        Origin = Anchor.CentreRight,
                        RelativeSizeAxes = Axes.None,
                        Width = 150,
                        Text = "Delete Round",
                        Action = () => dialogOverlay?.Push(new DeleteRoundDialog(Model, () =>
                        {
                            Expire();
                            ladderInfo.Rounds.Remove(Model);
                        }))
                    }
                };

                RelativeSizeAxes = Axes.X;
                AutoSizeAxes = Axes.Y;
            }

            public partial class RoundBeatmapEditor : CompositeDrawable
            {
                private readonly TournamentRound round;
                private readonly FillFlowContainer flow;

                public RoundBeatmapEditor(TournamentRound round)
                {
                    this.round = round;

                    RelativeSizeAxes = Axes.X;
                    AutoSizeAxes = Axes.Y;

                    InternalChild = flow = new FillFlowContainer
                    {
                        RelativeSizeAxes = Axes.X,
                        AutoSizeAxes = Axes.Y,
                        Direction = FillDirection.Vertical,
                        ChildrenEnumerable = round.Beatmaps.Select(p => new RoundBeatmapRow(round, p))
                    };
                }

                public void CreateNew()
                {
                    var b = new RoundBeatmap();

                    round.Beatmaps.Add(b);

                    flow.Add(new RoundBeatmapRow(round, b));
                }

                public partial class RoundBeatmapRow : CompositeDrawable
                {
                    public RoundBeatmap Model { get; }

                    [Resolved]
                    protected IAPIProvider API { get; private set; } = null!;

                    private readonly Bindable<int?> beatmapId = new Bindable<int?>();

                    private readonly Bindable<string> mods = new Bindable<string>(string.Empty);

                    private readonly Bindable<string> note = new Bindable<string>();

                    [Resolved]
                    private PreviewModSelectOverlay previewSelector { get; set; } = null!;

                    [Resolved]
                    private LadderInfo ladder { get; set; } = null!;

                    private readonly FillFlowContainer previewRows;
                    private readonly Bindable<RulesetInfo?> previewRuleset = new Bindable<RulesetInfo?>();

                    private readonly Bindable<TournamentScoringMode> scoringMode = new Bindable<TournamentScoringMode>();

                    private readonly Container drawableContainer;

                    public RoundBeatmapRow(TournamentRound team, RoundBeatmap beatmap)
                    {
                        Model = beatmap;

                        Margin = new MarginPadding(10);

                        RelativeSizeAxes = Axes.X;
                        AutoSizeAxes = Axes.Y;

                        Masking = true;
                        CornerRadius = 5;

                        InternalChildren = new Drawable[]
                        {
                            new Box
                            {
                                Colour = OsuColour.Gray(0.2f),
                                RelativeSizeAxes = Axes.Both,
                            },
                            new FillFlowContainer
                            {
                                Margin = new MarginPadding(5),
                                Padding = new MarginPadding { Right = 160 },
                                Spacing = new Vector2(1),
                                Direction = FillDirection.Full,
                                RelativeSizeAxes = Axes.X,
                                AutoSizeAxes = Axes.Y,
                                Children = new Drawable[]
                                {
                                    new SettingsNumberBox
                                    {
                                        LabelText = "Beatmap ID",
                                        RelativeSizeAxes = Axes.None,
                                        Width = 200,
                                        Current = beatmapId,
                                    },
                                    new SettingsTextBox
                                    {
                                        LabelText = "Mods",
                                        RelativeSizeAxes = Axes.None,
                                        Width = 200,
                                        Current = mods,
                                    },
                                    drawableContainer = new Container
                                    {
                                        Size = new Vector2(100, 70),
                                    },
                                    new LabelledTextBox
                                    {
                                        Label = "Note",
                                        RelativeSizeAxes = Axes.X,
                                        Margin = new MarginPadding { Horizontal = 5 },
                                        Current = note,
                                    },
                                    new LabelledEnumDropdown<TournamentScoringMode>(padded: false)
                                    {
                                        Label = "Scoring mode",
                                        RelativeSizeAxes = Axes.None,
                                        Width = 300,
                                        Current = scoringMode,
                                    },
                                    new FillFlowContainer
                                    {
                                        RelativeSizeAxes = Axes.X,
                                        AutoSizeAxes = Axes.Y,
                                        Direction = FillDirection.Vertical,
                                        Spacing = new Vector2(0, 8),
                                        Children = new Drawable[]
                                        {
                                            new OsuSpriteText { Text = "SongBar FM previews" },
                                            previewRows = new FillFlowContainer
                                            {
                                                AutoSizeAxes = Axes.Both,
                                                Direction = FillDirection.Vertical,
                                                Spacing = new Vector2(0, 6),
                                            },
                                            new TourneyButton
                                            {
                                                RelativeSizeAxes = Axes.None,
                                                Width = 200,
                                                Margin = new MarginPadding(),
                                                Text = "Add combination",
                                                Action = () => editPreview(null),
                                            },
                                        },
                                    }
                                }
                            },
                            new DangerousSettingsButton
                            {
                                Anchor = Anchor.CentreRight,
                                Origin = Anchor.CentreRight,
                                RelativeSizeAxes = Axes.None,
                                Width = 150,
                                Text = "Delete Beatmap",
                                Action = () =>
                                {
                                    Expire();
                                    team.Beatmaps.Remove(beatmap);
                                },
                            }
                        };
                    }

                    [BackgroundDependencyLoader]
                    private void load()
                    {
                        beatmapId.Value = Model.ID;
                        beatmapId.BindValueChanged(id =>
                        {
                            Model.ID = id.NewValue ?? 0;

                            if (id.NewValue != id.OldValue)
                                Model.Beatmap = null;

                            if (Model.Beatmap != null)
                            {
                                updatePanel();
                                return;
                            }

                            var req = new GetBeatmapRequest(new APIBeatmap { OnlineID = Model.ID });

                            req.Success += res =>
                            {
                                Model.Beatmap = new TournamentBeatmap(res);

                                updatePanel();
                            };

                            req.Failure += _ =>
                            {
                                Model.Beatmap = null;
                                updatePanel();
                            };

                            API.Queue(req);
                        }, true);

                        mods.Value = Model.Mods;
                        mods.BindValueChanged(modString =>
                        {
                            Model.Mods = modString.NewValue;

                            if (modString.NewValue == "FM" && Model.FreeModPreviews.Count == 0)
                            {
                                Model.FreeModPreviews = RoundBeatmap.CreateDefaultFreeModPreviews();
                                refreshPreviews();
                            }
                        });

                        note.Value = Model.Note;
                        note.BindValueChanged(n =>
                        {
                            Model.Note = n.NewValue;
                        });

                        scoringMode.Value = Model.ScoringMode;
                        scoringMode.BindValueChanged(mode => Model.ScoringMode = mode.NewValue);

                        previewRuleset.BindTo(ladder.Ruleset);
                        previewRuleset.BindValueChanged(_ => refreshPreviews(), true);
                    }

                    private void editPreview(int? index)
                    {
                        if (ladder.Ruleset.Value == null)
                            return;

                        previewSelector.Edit(ladder.Ruleset.Value, index.HasValue ? Model.FreeModPreviews[index.Value] : Array.Empty<APIMod>(), mods =>
                        {
                            if (index.HasValue)
                                Model.FreeModPreviews[index.Value] = mods;
                            else
                                Model.FreeModPreviews.Add(mods);

                            refreshPreviews();
                        });
                    }

                    private void refreshPreviews()
                    {
                        previewRows.Clear();
                        var ruleset = previewRuleset.Value?.CreateInstance();
                        if (ruleset == null)
                            return;

                        for (int i = 0; i < Model.FreeModPreviews.Count; i++)
                        {
                            int index = i;
                            var combination = Model.FreeModPreviews[index];
                            previewRows.Add(new FillFlowContainer
                            {
                                AutoSizeAxes = Axes.Both,
                                Direction = FillDirection.Horizontal,
                                Spacing = new Vector2(8, 0),
                                Children = new Drawable[]
                                {
                                    new PreviewModDisplay(combination.Length == 0 ? [new ModNoMod()] : combination.Select(mod => mod.ToMod(ruleset)).ToArray()),
                                    new TourneyButton
                                    {
                                        RelativeSizeAxes = Axes.None,
                                        Width = 100,
                                        Margin = new MarginPadding(),
                                        Text = "Edit",
                                        Action = () => editPreview(index),
                                    },
                                    new TourneyButton
                                    {
                                        RelativeSizeAxes = Axes.None,
                                        Width = 100,
                                        Margin = new MarginPadding(),
                                        Text = "Remove",
                                        Action = () =>
                                        {
                                            Model.FreeModPreviews.RemoveAt(index);
                                            refreshPreviews();
                                        },
                                    },
                                },
                            });
                        }
                    }

                    private partial class PreviewModDisplay : Container
                    {
                        private readonly ModDisplay icons;
                        private readonly FooterButtonMods.ModCountText overflow;

                        public PreviewModDisplay(Mod[] mods)
                        {
                            Size = new Vector2(300, 40);
                            Masking = true;
                            Children = new Drawable[]
                            {
                                icons = new ModDisplay
                                {
                                    Anchor = Anchor.CentreLeft,
                                    Origin = Anchor.CentreLeft,
                                    Current = { Value = mods },
                                },
                                overflow = new FooterButtonMods.ModCountText { Mods = { Value = mods } },
                            };
                        }

                        protected override void Update()
                        {
                            base.Update();
                            if (icons.DrawWidth > DrawWidth)
                                overflow.Show();
                            else
                                overflow.Hide();
                        }
                    }

                    private void updatePanel() => Schedule(() =>
                    {
                        drawableContainer.Clear();

                        if (Model.Beatmap != null)
                        {
                            drawableContainer.Child = new TournamentBeatmapPanel(Model.Beatmap, Model.Mods)
                            {
                                Anchor = Anchor.CentreLeft,
                                Origin = Anchor.CentreLeft,
                                Width = 300
                            };
                        }
                    });
                }
            }
        }

        protected override RoundRow CreateDrawable(TournamentRound model) => new RoundRow(model, this);
    }
}

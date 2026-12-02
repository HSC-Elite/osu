// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Bindables;
using osu.Framework.Extensions;
using osu.Framework.Extensions.ObjectExtensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Logging;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Online.API.Requests.Responses;
using osu.Game.Online.Metadata;
using osu.Game.Online.Spectator;
using osu.Game.Replays;
using osu.Game.Rulesets;
using osu.Game.Scoring;
using osu.Game.Screens.OnlinePlay.Multiplayer.Spectate;
using osu.Game.Screens.Play;
using osu.Game.Screens.Spectate;
using osu.Game.Tournament.IPC;
using osu.Game.Tournament.Configuration;
using Realms;

namespace osu.Game.Tournament.Screens.Gameplay.GameplayPlayerArea
{
    internal partial class TournamentSpectatorManager : CompositeDrawable
    {
        public bool HasActiveGameplay => slots.Any(s => s.HasGameplay);

        public bool AllGameplaySlotsLoaded => slots.Where(s => s.HasGameplay).All(s => s.PlayerLoaded);

        [Resolved]
        private ISpectatorDataSource spectatorDataSource { get; set; } = null!;

        [Resolved]
        private MetadataClient metadataClient { get; set; } = null!;

        [Resolved]
        private UserLookupCache userLookupCache { get; set; } = null!;

        [Resolved]
        private BeatmapManager beatmaps { get; set; } = null!;

        [Resolved]
        private RulesetStore rulesets { get; set; } = null!;

        [Resolved]
        private RealmAccess realm { get; set; } = null!;

        [Resolved]
        private MatchIPCInfo ipc { get; set; } = null!;

        [Resolved]
        private ITournamentPlayerPresentationFactory playerPresentationFactory { get; set; } = null!;

        [Resolved]
        private TournamentConfigManager config { get; set; } = null!;

        private readonly List<TournamentPlayerSlot> slots = new List<TournamentPlayerSlot>();
        private readonly Dictionary<int, TournamentPlayerSlot> slotsByUserId = new Dictionary<int, TournamentPlayerSlot>();
        private readonly Dictionary<int, APIUser> userMap = new Dictionary<int, APIUser>();
        private readonly Dictionary<int, SpectatorGameplayState> gameplayStates = new Dictionary<int, SpectatorGameplayState>();
        private readonly Dictionary<int, SpectatorPlayerClock> clocksByUserId = new Dictionary<int, SpectatorPlayerClock>();
        private readonly Dictionary<int, double> lastClockTimes = new Dictionary<int, double>();
        private double stalledAfterResults;
        private bool localGameplayCompleted;
        private bool allLocalGameplayCompleted;
        private const double results_stall_timeout = 10000;
        private const double idle_slot_log_delay = 3000;
        private readonly Dictionary<(TournamentPlayerSlot Slot, int UserId), (double Since, bool Logged)> idleSlots = new();
        private double nextIdleSlotCheck;

        private readonly HashSet<int> watchedUsers = new HashSet<int>();
        private readonly IBindableDictionary<int, SpectatorState> watchedUserStates = new BindableDictionary<int, SpectatorState>();

        private TournamentLiveLeaderboardProvider? leaderboardProvider;

        private MasterGameplayClockContainer? masterClockContainer;
        private SpectatorSyncManager? syncManager;
        private TournamentPlayerPresentation? currentAudioSource;
        private TournamentPlayerPresentation? preferredAudioSource;
        private IAggregateAudioAdjustment? boundAdjustments;
        private IDisposable? realmSubscription;
        private IDisposable? userWatchToken;
        private bool readyForSpectatorStateUpdates;

        public TournamentSpectatorManager()
        {
            RelativeSizeAxes = Axes.Both;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            userWatchToken = metadataClient.BeginWatchingUserPresence();
            watchedUserStates.BindTo(spectatorDataSource.WatchedUserStates);
            watchedUserStates.BindCollectionChanged(onUserStatesChanged, true);
            realmSubscription = realm.RegisterForNotifications(
                realm => realm.All<BeatmapSetInfo>().Where(s => !s.DeletePending), beatmapsChanged);
        }

        public void BeginSpectating(WorkingBeatmap beatmap, IEnumerable<TournamentPlayerSlot> newSlots)
        {
            var newSlotArray = newSlots.ToArray();

            if (!IsLoaded)
            {
                Schedule(() => BeginSpectating(beatmap, newSlotArray));
                return;
            }

            resetSpectatorComponents();

            foreach (var slot in newSlotArray)
                slot.ResetToIdle("spectator session restarted");

            masterClockContainer = new MasterGameplayClockContainer(beatmap, 0);
            syncManager = new SpectatorSyncManager(masterClockContainer)
            {
                ReadyToStart = performInitialSeek,
                FollowSlowest = true,
                MinimumBufferDuration = config.Get<int>(StorageConfig.SpectatorMinimumBuffer),
                BufferDuration = config.Get<int>(StorageConfig.SpectatorBuffer),
                BufferTimeout = config.Get<int>(StorageConfig.SpectatorBufferTimeout),
            };

            AddInternal(masterClockContainer);
            AddInternal(syncManager);

            RefreshRoster(newSlotArray);
        }

        public void RefreshRoster(IEnumerable<TournamentPlayerSlot> newSlots)
        {
            var newSlotArray = newSlots.ToArray();

            if (!IsLoaded)
            {
                Schedule(() => RefreshRoster(newSlotArray));
                return;
            }

            foreach (var slot in slots)
                slot.Clicked -= selectAudioSource;

            slots.Clear();
            slots.AddRange(newSlotArray);

            foreach (var slot in slots)
                slot.Clicked += selectAudioSource;

            var assignedSlots = slots.Where(s => s.UserId != null).ToArray();
            var desiredUserIds = assignedSlots.Select(s => s.UserId!.Value).ToHashSet();
            var oldSlotsByUserId = slotsByUserId.ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

            foreach (int removedUserId in watchedUsers.Except(desiredUserIds).ToArray())
                removeUser(removedUserId, true);

            slotsByUserId.Clear();

            foreach (var slot in assignedSlots)
            {
                int userId = slot.UserId!.Value;

                if (oldSlotsByUserId.TryGetValue(userId, out var oldSlot) && oldSlot != slot)
                    cleanupGameplay(userId);

                slotsByUserId[userId] = slot;
            }

            if (leaderboardProvider != null)
            {
                foreach (var slot in assignedSlots)
                {
                    int userId = slot.UserId!.Value;
                    leaderboardProvider.AddPlayer(findRoomPlayer(userId) ?? new MatchRoomPlayerInfo(userId, userMap.GetValueOrDefault(userId)?.Username, slot.TeamColour, slot.Index));
                }
            }

            foreach (int userId in desiredUserIds.Except(watchedUsers).ToArray())
                addUser(userId);

            readyForSpectatorStateUpdates = true;

            foreach (int userId in desiredUserIds)
            {
                if (watchedUserStates.TryGetValue(userId, out var state))
                    onUserStateChanged(userId, state);
            }
        }

        public void ForceSpectate()
        {
            if (!IsLoaded)
                return;

            if (ipc.State.Value == TourneyState.Playing)
                Logger.Log($"Tournament spectator: re-spectate requested; {ipc.SpectatorLogContext}");

            ResetAllSlots("re-spectate requested");

            foreach (int userId in watchedUsers.ToArray())
            {
                spectatorDataSource.StopWatchingUser(userId);
                spectatorDataSource.WatchUser(userId);

                if (watchedUserStates.TryGetValue(userId, out var state) && state.State == SpectatedUserState.Playing)
                    startGameplay(userId, allowWhileIdle: true);
            }
        }

        public void ResetAllSlots(string reason = "tournament returned to Idle")
        {
            cleanupAllGameplay();

            foreach (var slot in slots)
                slot.ResetToIdle(reason);
        }

        public void ResetSlot(int userId)
        {
            cleanupGameplay(userId);

            if (slotsByUserId.TryGetValue(userId, out var slot))
                slot.ResetToIdle("player slot reset requested");
        }

        public void PanicToIdle()
        {
            ResetAllSlots("operator reset tournament to Idle");
            ipc.State.Value = TourneyState.Idle;
        }

        public void OnRanking()
        {
            Logger.Log("go ranking");

            var presentations = activePlayerPresentations.ToArray();
            Scheduler.AddDelayed(() =>
            {
                if (ipc.State.Value != TourneyState.Ranking)
                    return;

                foreach (var presentation in presentations.Where(p => activePlayerPresentations.Contains(p)))
                    presentation.ForceToResult();
            }, 5 * 1000);
        }

        protected override void Update()
        {
            base.Update();

            checkAudioSource();

            if (ipc.State.Value == TourneyState.WaitingForClients && HasActiveGameplay && AllGameplaySlotsLoaded)
                ipc.State.Value = TourneyState.Playing;

            if (localGameplayCompleted && !allLocalGameplayCompleted && clocksByUserId.Count == 0)
                notifyGameplayCompleted(allPlayersCompleted: true);

            updateResultsStall();
            checkIdleSlots();
        }

        private void checkIdleSlots()
        {
            if (ipc.State.Value != TourneyState.Playing)
            {
                idleSlots.Clear();
                nextIdleSlotCheck = 0;
                return;
            }

            double now = Time.Current;
            if (now < nextIdleSlotCheck)
                return;

            nextIdleSlotCheck = now + 1000;

            foreach (var key in idleSlots.Keys.ToArray())
            {
                if (!slotsByUserId.TryGetValue(key.UserId, out var slot) || slot != key.Slot)
                    idleSlots.Remove(key);
            }

            foreach (var (userId, slot) in slotsByUserId)
            {
                var key = (slot, userId);
                if (slot.HasGameplay)
                {
                    if (idleSlots.Remove(key, out var idle) && idle.Logged)
                        logSlotEvent(slot, userId, $"gameplay presentation restored after {now - idle.Since:0}ms");

                    continue;
                }

                if (!idleSlots.TryGetValue(key, out var missing))
                    idleSlots.Add(key, (now, false));
                else if (!missing.Logged && now - missing.Since >= idle_slot_log_delay)
                {
                    idleSlots[key] = (missing.Since, true);
                    logSlotEvent(slot, userId, $"occupied slot has no gameplay presentation for {now - missing.Since:0}ms");
                }
            }
        }

        private void logSlotEvent(TournamentPlayerSlot slot, int userId, string description)
        {
            watchedUserStates.TryGetValue(userId, out var state);
            Logger.Log($"Tournament spectator: {description}; user={userId} slot={slot.TeamColour}/{slot.Index + 1} " +
                       $"roomUserState={findRoomPlayer(userId)?.PlayerStatus} watchRequested={watchedUsers.Contains(userId)} " +
                       $"streamState={state?.State} streamBeatmap={state?.BeatmapID} streamRuleset={state?.RulesetID} " +
                       $"hasGameplay={slot.HasGameplay} playerLoaded={slot.PlayerLoaded}; {ipc.SpectatorLogContext}");
        }

        private void updateResultsStall()
        {
            if (allLocalGameplayCompleted || !ipc.UsesLocalGameplayCompletion || !ipc.RoundEndReported
                                                 || ipc.State.Value is not (TourneyState.WaitingForClients or TourneyState.Playing))
            {
                stalledAfterResults = 0;
                lastClockTimes.Clear();
                return;
            }

            bool advanced = false;

            foreach ((int userId, var clock) in clocksByUserId)
            {
                if (!lastClockTimes.TryGetValue(userId, out double previousTime) || clock.CurrentTime > previousTime)
                    advanced = true;

                lastClockTimes[userId] = clock.CurrentTime;
            }

            foreach (int userId in lastClockTimes.Keys.Except(clocksByUserId.Keys).ToArray())
                lastClockTimes.Remove(userId);

            stalledAfterResults = advanced ? 0 : stalledAfterResults + Time.Elapsed;
            if (stalledAfterResults < results_stall_timeout)
                return;

            Logger.Log("Spectator clocks stalled after the room reported the round ended; forcing local playback completion.");
            notifyGameplayCompleted(allPlayersCompleted: true);
            foreach (var presentation in activePlayerPresentations.ToArray())
                presentation.ForceToResult();
        }

        private void notifyGameplayCompleted(bool allPlayersCompleted)
        {
            if (allLocalGameplayCompleted || (localGameplayCompleted && !allPlayersCompleted))
                return;

            localGameplayCompleted = true;
            allLocalGameplayCompleted = allPlayersCompleted;
            ipc.NotifyGameplayCompleted(allPlayersCompleted);
        }

        private void addUser(int userId)
        {
            watchedUsers.Add(userId);

            if (!userMap.ContainsKey(userId))
            {
                userMap[userId] = new APIUser
                {
                    Id = userId,
                    Username = findRoomPlayer(userId)?.Username ?? $"User {userId}",
                };
            }

            spectatorDataSource.WatchUser(userId);

            userLookupCache.GetUsersAsync(new[] { userId }).ContinueWith(task => Schedule(() =>
            {
                if (!watchedUsers.Contains(userId))
                    return;

                var users = task.GetResultSafely();

                if (users.Length > 0 && users[0] != null)
                    userMap[userId] = users[0]!;

                readyForSpectatorStateUpdates = true;

                if (watchedUserStates.TryGetValue(userId, out var state))
                    onUserStateChanged(userId, state);
            }));
        }

        private void removeUser(int userId, bool stopWatching)
        {
            cleanupGameplay(userId);

            if (slotsByUserId.Remove(userId, out var slot) && slots.Contains(slot))
                slot.ResetToIdle("player removed from spectator roster");

            userMap.Remove(userId);
            watchedUsers.Remove(userId);
            leaderboardProvider?.RemovePlayer(userId);

            if (stopWatching)
                spectatorDataSource.StopWatchingUser(userId);
        }

        private TournamentLiveLeaderboardProvider? ensureLeaderboardProvider()
        {
            if (leaderboardProvider != null)
                return leaderboardProvider;

            var players = slotsByUserId.Keys
                                       .Select(id => findRoomPlayer(id) ?? new MatchRoomPlayerInfo(id, userMap.GetValueOrDefault(id)?.Username, null, null))
                                       .ToArray();

            if (players.Length == 0)
                return null;

            var provider = leaderboardProvider = new TournamentLiveLeaderboardProvider(players);

            ipc.SetLiveLeaderboardProvider(provider);

            LoadComponentAsync(provider, loadedProvider =>
            {
                if (leaderboardProvider != loadedProvider)
                {
                    loadedProvider.Expire();
                    return;
                }

                AddInternal(loadedProvider);

                foreach ((int userId, var clock) in clocksByUserId)
                {
                    if (loadedProvider.GetPlayerCombo(userId) != null)
                        loadedProvider.AddClock(userId, clock);
                }

                ipc.SetLiveLeaderboardProvider(loadedProvider);
            });

            return provider;
        }

        private void disposeLeaderboardProvider()
        {
            ipc.SetLiveLeaderboardProvider(null);

            leaderboardProvider?.Expire();
            leaderboardProvider = null;
        }

        private MatchRoomPlayerInfo? findRoomPlayer(int userId)
            => ipc.RoomPlayers.Where(p => p.UserId == userId).Select(p => (MatchRoomPlayerInfo?)p).FirstOrDefault();

        private void beatmapsChanged(IRealmCollection<BeatmapSetInfo> items, ChangeSet? changes)
        {
            if (changes?.InsertedIndices == null) return;

            foreach (int c in changes.InsertedIndices)
                beatmapUpdated(items[c]);
        }

        private void beatmapUpdated(BeatmapSetInfo beatmapSet)
        {
            foreach (int userId in watchedUsers)
            {
                if (!watchedUserStates.TryGetValue(userId, out var userState))
                    continue;

                if (beatmapSet.Beatmaps.Any(b => b.OnlineID == userState.BeatmapID))
                    startGameplay(userId);
            }
        }

        private void onUserStatesChanged(object? sender, NotifyDictionaryChangedEventArgs<int, SpectatorState> e)
        {
            switch (e.Action)
            {
                case NotifyDictionaryChangedAction.Add:
                case NotifyDictionaryChangedAction.Replace:
                    foreach ((int userId, SpectatorState state) in e.NewItems.AsNonNull())
                    {
                        if (ipc.State.Value == TourneyState.Playing
                            && state.State is SpectatedUserState.Idle or SpectatedUserState.Quit
                            && slotsByUserId.TryGetValue(userId, out var slot))
                            logSlotEvent(slot, userId, $"spectator stream reported {state.State}");

                        onUserStateChanged(userId, state);
                    }
                    break;
            }
        }

        private void onUserStateChanged(int userId, SpectatorState newState)
        {
            if (!readyForSpectatorStateUpdates)
                return;

            if (newState.RulesetID == null || newState.BeatmapID == null)
                return;

            if (!slotsByUserId.ContainsKey(userId))
                return;

            switch (newState.State)
            {
                case SpectatedUserState.Playing:
                    startGameplay(userId);
                    break;

                case SpectatedUserState.Passed:
                    markReceivedAllFrames(userId);
                    onGameplayPassed(userId);
                    break;

                case SpectatedUserState.Failed:
                    failGameplay(userId);
                    break;

                case SpectatedUserState.Quit:
                    quitGameplay(userId);
                    break;
            }
        }

        private void startGameplay(int userId, bool allowWhileIdle = false)
        {
            if (!allowWhileIdle && ipc.State.Value is not (TourneyState.WaitingForClients or TourneyState.Playing))
                return;

            if (syncManager == null)
                return;

            if (!userMap.TryGetValue(userId, out var user))
                return;

            if (!slotsByUserId.TryGetValue(userId, out var slot))
                return;

            if (slot.HasGameplay)
                return;

            if (!watchedUserStates.TryGetValue(userId, out var spectatorState))
                return;

            Debug.Assert(userMap.ContainsKey(userId));

            var resolvedRuleset = rulesets.AvailableRulesets.FirstOrDefault(r => r.OnlineID == spectatorState.RulesetID)?.CreateInstance();
            if (resolvedRuleset == null)
                return;

            var resolvedBeatmap = beatmaps.QueryBeatmap(b => b.OnlineID == spectatorState.BeatmapID);
            if (resolvedBeatmap == null)
                return;

            var score = new Score
            {
                ScoreInfo = new ScoreInfo
                {
                    BeatmapInfo = resolvedBeatmap,
                    User = user,
                    Mods = spectatorState.Mods.Select(m => m.ToMod(resolvedRuleset)).ToArray(),
                    Ruleset = resolvedRuleset.RulesetInfo,
                },
                Replay = new Replay { HasReceivedAllFrames = false },
            };

            var gameplayState = new SpectatorGameplayState(score, resolvedRuleset, beatmaps.GetWorkingBeatmap(resolvedBeatmap));
            gameplayStates[userId] = gameplayState;
            startSlotGameplay(userId, gameplayState);
        }

        private void startSlotGameplay(int userId, SpectatorGameplayState gameplayState)
        {
            if (syncManager == null)
                return;

            var provider = ensureLeaderboardProvider();

            if (provider == null)
                return;

            if (!slotsByUserId.TryGetValue(userId, out var slot))
                return;

            if (slot.HasGameplay)
                return;

            var clock = syncManager.CreateManagedClock(() =>
            {
                var replay = gameplayState.Score.Replay;
                return replay.HasReceivedAllFrames ? double.PositiveInfinity : replay.Frames.LastOrDefault()?.Time ?? double.NegativeInfinity;
            });

            if (syncManager.HasStarted)
                clock.Seek(syncManager.CurrentMasterTime);

            clocksByUserId[userId] = clock;
            var presentation = playerPresentationFactory.Create(slot, gameplayState.Score, clock, provider);
            if (presentation is TournamentPlayerGameplayScreen gameplayScreen)
                gameplayScreen.PlayerArea.FrameBuffer = new SpectatorFrameBuffer(spectatorDataSource, userId);

            presentation.GameplayEnded += () => Schedule(() =>
            {
                if (slotsByUserId.TryGetValue(userId, out var currentSlot) && currentSlot.GameplayPresentation == presentation)
                {
                    removeManagedClock(userId);

                    notifyGameplayCompleted(clocksByUserId.Count == 0);
                }
            });

            slot.StartGameplay(presentation);

            if (provider.IsLoaded)
                provider.AddClock(userId, clock);
        }

        private void markReceivedAllFrames(int userId)
        {
            if (gameplayStates.TryGetValue(userId, out var gameplayState))
                gameplayState.Score.Replay.HasReceivedAllFrames = true;
        }

        private void failGameplay(int userId)
        {
            if (!gameplayStates.ContainsKey(userId))
                return;

            markReceivedAllFrames(userId);
            gameplayStates.Remove(userId);
            onGameplayFailed(userId);
        }

        private void quitGameplay(int userId)
        {
            if (!gameplayStates.ContainsKey(userId))
                return;

            markReceivedAllFrames(userId);
            gameplayStates.Remove(userId);
            onGameplayQuit(userId);
        }

        private void onGameplayPassed(int userId)
        {
            // Local playback completion must consume buffered frames before entering results.
            if (ipc.UsesLocalGameplayCompletion)
                return;

            if (slotsByUserId.TryGetValue(userId, out var slot))
            {
                Scheduler.AddDelayed(() => slot.ForceToResult(), 5 * 1000);
            }
        }

        private void onGameplayFailed(int userId)
        {
            if (removeManagedClock(userId) && clocksByUserId.Count == 0)
                localGameplayCompleted = true;

            if (slotsByUserId.TryGetValue(userId, out var slot))
                slot.MarkFailedOrQuit();
        }

        private void onGameplayQuit(int userId)
        {
            if (removeManagedClock(userId) && clocksByUserId.Count == 0)
                localGameplayCompleted = true;

            if (slotsByUserId.TryGetValue(userId, out var slot))
                slot.MarkFailedOrQuit();
        }

        private void cleanupAllGameplay()
        {
            foreach (int userId in clocksByUserId.Keys.ToArray())
                removeManagedClock(userId);

            preferredAudioSource = null;
            gameplayStates.Clear();
            disposeLeaderboardProvider();
            currentAudioSource = null;
            bindAudioAdjustments(null);
        }

        private void cleanupGameplay(int userId)
        {
            removeManagedClock(userId);
            gameplayStates.Remove(userId);
        }

        private bool removeManagedClock(int userId)
        {
            if (!clocksByUserId.Remove(userId, out var clock))
                return false;

            syncManager?.RemoveManagedClock(clock);
            return true;
        }

        private IEnumerable<TournamentPlayerPresentation> activePlayerPresentations
            => slots.Select(s => s.GameplayPresentation).OfType<TournamentPlayerPresentation>();

        private void selectAudioSource(TournamentPlayerSlot slot)
        {
            preferredAudioSource = slot.GameplayPresentation;
            checkAudioSource();
        }

        private void checkAudioSource()
        {
            if (syncManager == null || masterClockContainer == null)
                return;

            if (preferredAudioSource != null && !activePlayerPresentations.Contains(preferredAudioSource))
                preferredAudioSource = null;

            var candidate = preferredAudioSource?.IsAudioSourceCandidate == true
                ? preferredAudioSource
                : activePlayerPresentations.Where(i => i.IsAudioSourceCandidate)
                                           .MinBy(i => Math.Abs(i.CurrentTime - syncManager.CurrentMasterTime));

            if (candidate == currentAudioSource)
                return;

            currentAudioSource = candidate;

            bindAudioAdjustments(currentAudioSource);

            foreach (var instance in activePlayerPresentations)
                instance.SetMuted(instance != currentAudioSource);
        }

        private void bindAudioAdjustments(TournamentPlayerPresentation? presentation)
        {
            if (masterClockContainer == null)
                return;

            if (boundAdjustments != null)
                masterClockContainer.AdjustmentsFromMods.UnbindAdjustments(boundAdjustments);

            boundAdjustments = null;

            if (presentation == null)
                return;

            boundAdjustments = presentation.ClockAdjustmentsFromMods;
            masterClockContainer.AdjustmentsFromMods.BindAdjustments(boundAdjustments);
        }

        private void performInitialSeek()
        {
            if (masterClockContainer == null)
                return;

            var minFrameTimes = new List<double>();

            foreach (var instance in activePlayerPresentations)
            {
                if (instance.ReplayScore is not { } score)
                    continue;

                minFrameTimes.Add(score.Replay.Frames.MinBy(f => f.Time)?.Time ?? 0);
            }

            if (minFrameTimes.Count == 0)
            {
                masterClockContainer.Reset(0, true);
                return;
            }

            double startTime = minFrameTimes.Min() - 100;

            if (startTime < 1000 && startTime > 0)
                startTime = 0;

            masterClockContainer.Reset(startTime, true);
            Logger.Log($"Multiplayer spectator seeking to initial time of {startTime}");
        }

        private void resetSpectatorComponents()
        {
            readyForSpectatorStateUpdates = false;
            localGameplayCompleted = false;
            allLocalGameplayCompleted = false;
            stalledAfterResults = 0;
            lastClockTimes.Clear();
            cleanupAllGameplay();
            currentAudioSource = null;

            masterClockContainer?.Expire();
            syncManager?.Expire();
            masterClockContainer = null;
            syncManager = null;
        }

        protected override void Dispose(bool isDisposing)
        {
            foreach (var slot in slots)
                slot.Clicked -= selectAudioSource;

            bindAudioAdjustments(null);
            disposeLeaderboardProvider();

            base.Dispose(isDisposing);

            if (spectatorDataSource.IsNotNull())
            {
                foreach (int userId in watchedUsers)
                    spectatorDataSource.StopWatchingUser(userId);
            }

            realmSubscription?.Dispose();
            userWatchToken?.Dispose();
        }
    }
}

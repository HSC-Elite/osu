// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Extensions;
using osu.Framework.Graphics;
using osu.Framework.Logging;
using osu.Framework.Threading;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Scoring;
using osu.Game.Tournament.IPC;
using osu.Game.Tournament.Models;

namespace osu.Game.Tournament.Components
{
    public partial class TournamentMatchScoreProcessor : Component
    {
        [Resolved]
        private MatchIPCInfo ipc { get; set; } = null!;

        [Resolved]
        private LadderInfo ladder { get; set; } = null!;

        [Resolved]
        private RulesetStore rulesets { get; set; } = null!;

        [Resolved]
        private TournamentBeatmapDifficultyCache difficultyCache { get; set; } = null!;

        public BindableLong Score1 { get; } = new BindableLong();
        public BindableLong Score2 { get; } = new BindableLong();
        public BindableBool WaitingForAuthoritativeResult { get; } = new BindableBool();
        public BindableBool CurrentlyListening { get; } = new BindableBool();
        public Bindable<string> LastResultRequestStatus { get; } = new Bindable<string>("未请求");

        private IReadOnlyList<TournamentPlayerScoreResult>? authoritativeScores;
        private readonly Dictionary<int, Task<DifficultyAttributes?>> finalDifficultyTasks = new Dictionary<int, Task<DifficultyAttributes?>>();
        private bool scoresBoundToIPC;
        private bool requestedScores;
        private bool localGameplayCompleted;
        private (long Red, long Blue)? finalScores;

        private bool roundInProgress => ipc.State.Value is TourneyState.WaitingForClients or TourneyState.Playing;
        private int requestGeneration;
        private ScheduledDelegate? resultFetchTimeout;
        private ScheduledDelegate? resultRetry;

        [BackgroundDependencyLoader]
        private void load()
        {
            bindScoresToIPC();
            CurrentlyListening.BindTo(ipc.HasActiveMatch);
            ipc.ScoringMode.BindValueChanged(onScoringModeChanged);
            ipc.State.BindValueChanged(onStateChanged);
            ipc.RoundEndReportedBySource += beginResultRequest;
            ipc.AuthoritativeScoresReceived += onAuthoritativeScoresReceived;
            ipc.LocalGameplayCompleted += onLocalGameplayCompleted;

            if (roundInProgress && ipc.RoundEndReported)
                beginResultRequest();
        }

        private void onStateChanged(ValueChangedEvent<TourneyState> state)
        {
            if (state.NewValue is TourneyState.WaitingForClients or TourneyState.Idle)
                clearAuthoritativeScores();
        }

        private void onScoringModeChanged(ValueChangedEvent<TournamentScoringMode> _) => updateScores();

        private void onLocalGameplayCompleted(bool allPlayersCompleted)
        {
            localGameplayCompleted = true;

            if (finalScores is { } scores)
            {
                enterRanking(scores.Red, scores.Blue);
                return;
            }

            if (!ipc.HasActiveMatch.Value)
            {
                enterRanking(ipc.Score1.Value, ipc.Score2.Value);
                return;
            }

            if (!allPlayersCompleted || WaitingForAuthoritativeResult.Value)
                return;

            WaitingForAuthoritativeResult.Value = true;
            resultFetchTimeout = Scheduler.AddDelayed(() =>
            {
                LastResultRequestStatus.Value = "超时";
                Logger.Log("Authoritative match scores were not available before the timeout.");
                enterRanking(ipc.Score1.Value, ipc.Score2.Value);
            }, 10000);

            beginResultRequest();
        }

        private void beginResultRequest()
        {
            if (requestedScores || !roundInProgress || !ipc.HasActiveMatch.Value)
                return;

            requestedScores = true;
            LastResultRequestStatus.Value = "请求中";
            requestAuthoritativeScores(requestGeneration);
        }

        private void requestAuthoritativeScores(int generation)
        {
            ipc.RequestAuthoritativeScores(scores => Schedule(() =>
            {
                if (generation != requestGeneration || authoritativeScores != null || !roundInProgress || !ipc.HasActiveMatch.Value)
                    return;

                if (scores == null || scores.Count == 0)
                {
                    LastResultRequestStatus.Value = scores == null ? "请求失败，重试中" : "暂无结果，重试中";
                    resultRetry = Scheduler.AddDelayed(() =>
                    {
                        resultRetry = null;
                        requestAuthoritativeScores(generation);
                    }, 1000);
                    return;
                }

                onAuthoritativeScoresReceived(scores);
            }));
        }

        private void onAuthoritativeScoresReceived(IReadOnlyList<TournamentPlayerScoreResult> scores)
        {
            if (!roundInProgress || !ipc.HasActiveMatch.Value || authoritativeScores != null)
                return;

            requestedScores = true;
            resultRetry?.Cancel();
            resultRetry = null;
            authoritativeScores = scores;
            updateScores();
        }

        private void cancelResultRequest()
        {
            requestGeneration++;
            resultFetchTimeout?.Cancel();
            resultFetchTimeout = null;
            resultRetry?.Cancel();
            resultRetry = null;
            authoritativeScores = null;
            finalDifficultyTasks.Clear();
            finalScores = null;
        }

        private void clearAuthoritativeScores()
        {
            cancelResultRequest();
            requestedScores = false;
            localGameplayCompleted = false;
            LastResultRequestStatus.Value = "未请求";
            WaitingForAuthoritativeResult.Value = false;
            bindScoresToIPC();
        }

        private void updateScores()
        {
            if (authoritativeScores == null || !roundInProgress)
                return;

            if (!tryCalculateAuthoritativeScores(authoritativeScores, out long score1, out long score2))
            {
                finalScores = null;
                LastResultRequestStatus.Value = "计算结果中";
                return;
            }

            // Keep displaying live scores until local playback is ready for ranking.
            finalScores = (score1, score2);
            LastResultRequestStatus.Value = "成功";

            if (localGameplayCompleted)
                enterRanking(score1, score2);
        }

        private void enterRanking(long score1, long score2)
        {
            if (!roundInProgress)
                return;

            cancelResultRequest();
            unbindScoresFromIPC();
            Score1.Value = score1;
            Score2.Value = score2;
            WaitingForAuthoritativeResult.Value = false;
            ipc.State.Value = TourneyState.Ranking;
        }

        private bool tryCalculateAuthoritativeScores(IReadOnlyList<TournamentPlayerScoreResult> scores, out long score1, out long score2)
        {
            score1 = 0;
            score2 = 0;

            int[] redTeamIds = getTeamIds(TeamColour.Red);
            int[] blueTeamIds = getTeamIds(TeamColour.Blue);

            if (ipc.ScoringMode.Value == TournamentScoringMode.Score)
            {
                score1 = scores.Where(s => redTeamIds.Contains(s.UserId)).Sum(s => calculateLegacyScore(s.ScoreInfo));
                score2 = scores.Where(s => blueTeamIds.Contains(s.UserId)).Sum(s => calculateLegacyScore(s.ScoreInfo));
                return true;
            }

            if (!tryGetTeamPerformanceScore(scores, redTeamIds, out double performanceScore1)
                || !tryGetTeamPerformanceScore(scores, blueTeamIds, out double performanceScore2))
                return false;

            score1 = (long)Math.Round(performanceScore1);
            score2 = (long)Math.Round(performanceScore2);
            return true;
        }

        private bool tryGetTeamPerformanceScore(IReadOnlyList<TournamentPlayerScoreResult> scores, int[] teamIds, out double total)
        {
            total = 0;

            foreach (TournamentPlayerScoreResult player in scores.Where(s => teamIds.Contains(s.UserId)))
            {
                double? performanceScore = getPerformanceScore(player);

                if (!performanceScore.HasValue)
                    return false;

                total += performanceScore.Value;
            }

            return true;
        }

        private double? getPerformanceScore(TournamentPlayerScoreResult player)
        {
            ScoreInfo score = player.ScoreInfo;

            if (score.PP.HasValue)
                return score.PP.Value;

            if (!finalDifficultyTasks.TryGetValue(player.UserId, out Task<DifficultyAttributes?>? difficultyTask))
            {
                int beatmapId = (int)(score.BeatmapInfo?.OnlineID ?? -1);
                TournamentBeatmap? beatmap = beatmapId > 0 ? getBeatmap(beatmapId) : null;
                RulesetInfo? rulesetInfo = rulesets.GetRuleset(score.Ruleset.OnlineID);

                if (beatmap == null || rulesetInfo == null)
                    return null;

                difficultyTask = difficultyCache.GetDifficultyAsync(beatmap, rulesetInfo, score.APIMods, downloadIfMissing: false);
                finalDifficultyTasks[player.UserId] = difficultyTask;

                int generation = requestGeneration;
                difficultyTask.ContinueWith(_ => Schedule(() =>
                {
                    if (generation == requestGeneration && IsAlive)
                        updateScores();
                }));
            }

            if (!difficultyTask.IsCompletedSuccessfully)
                return null;

            DifficultyAttributes? attributes = difficultyTask.GetResultSafely();
            PerformanceCalculator? calculator = rulesets.GetRuleset(score.Ruleset.OnlineID)?.CreateInstance().CreatePerformanceCalculator();

            return attributes != null && calculator != null ? calculator.Calculate(score, attributes).Total : null;
        }

        private TournamentBeatmap? getBeatmap(int beatmapId)
        {
            if (ipc.Beatmap.Value?.OnlineID == beatmapId)
                return ipc.Beatmap.Value;

            return ladder.CurrentMatch.Value?.Round.Value?.Beatmaps.FirstOrDefault(b => b.Beatmap?.OnlineID == beatmapId)?.Beatmap;
        }

        private long calculateLegacyScore(ScoreInfo score) => (long)(score.TotalScore * ladder.GetScoreMultiplier(score.Mods));

        private int[] getTeamIds(TeamColour colour)
            => ladder.CurrentMatch.Value?.GetTeamByColor(colour)?.Players.Select(player => player.OnlineID).ToArray() ?? Array.Empty<int>();

        private void bindScoresToIPC()
        {
            if (scoresBoundToIPC)
                return;

            Score1.BindTo(ipc.Score1);
            Score2.BindTo(ipc.Score2);
            scoresBoundToIPC = true;
        }

        private void unbindScoresFromIPC()
        {
            if (!scoresBoundToIPC)
                return;

            Score1.UnbindFrom(ipc.Score1);
            Score2.UnbindFrom(ipc.Score2);
            scoresBoundToIPC = false;
        }

        protected override void Dispose(bool isDisposing)
        {
            cancelResultRequest();
            ipc.ScoringMode.ValueChanged -= onScoringModeChanged;
            ipc.State.ValueChanged -= onStateChanged;
            ipc.RoundEndReportedBySource -= beginResultRequest;
            ipc.AuthoritativeScoresReceived -= onAuthoritativeScoresReceived;
            ipc.LocalGameplayCompleted -= onLocalGameplayCompleted;
            CurrentlyListening.UnbindFrom(ipc.HasActiveMatch);
            unbindScoresFromIPC();
            base.Dispose(isDisposing);
        }
    }
}

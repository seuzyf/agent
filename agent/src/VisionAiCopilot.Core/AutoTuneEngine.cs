using System.Text.Json;

namespace VisionAiCopilot.Core;

public sealed class AutoTuneCoordinator
{
    public delegate Task<IReadOnlyList<SampleEvaluation>> ExecuteConfigAsync(
        RoiConfig config,
        IReadOnlyList<SampleExpectation> samples,
        CancellationToken cancellationToken);

    public delegate Task<ModelTuneDecision> AskModelAsync(
        RoiConfig config,
        IReadOnlyList<SampleEvaluation> evaluations,
        int round,
        CancellationToken cancellationToken);

    public async Task<AutoTuneResult> RunAsync(
        RoiConfig initialConfig,
        IReadOnlyList<SampleExpectation> samples,
        int maxRounds,
        ExecuteConfigAsync executeConfig,
        AskModelAsync askModel,
        Action<TuneRound>? onRound = null,
        CancellationToken cancellationToken = default,
        Func<RoiConfig, Task>? onConfigReady = null)
    {
        if (samples.Count == 0)
        {
            throw new ArgumentException("At least one expected sample is required.", nameof(samples));
        }

        maxRounds = Math.Clamp(maxRounds, 1, 50);
        var rounds = new List<TuneRound>();
        var config = Clone(initialConfig);
        var firstVersion = int.TryParse(config.ConfigVersion.TrimStart('v'), out int n) && n > 0 ? n : 1;
        for (var roundNumber = 1; roundNumber <= maxRounds; roundNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            config.RoiId = initialConfig.RoiId;
            config.ConfigVersion = $"v{firstVersion + roundNumber - 1}";
            if (onConfigReady is not null)
            {
                await onConfigReady(config);
            }

            var evaluations = await executeConfig(config, samples, cancellationToken);
            if (evaluations.Count != samples.Count || evaluations.Any(e => !e.MarkMatched) ||
                samples.Any(s => evaluations.Count(e => e.Expectation == s) != 1))
                throw new InvalidDataException("结果不完整或 Mark 失配，不能参与闭环评分。");
            var decision = await askModel(config, evaluations, roundNumber, cancellationToken);
            var round = new TuneRound
            {
                Round = roundNumber,
                ConfigVersion = config.ConfigVersion,
                Config = Clone(config),
                Evaluations = evaluations,
                ModelConverged = decision.AutoTuneConverged
            };
            rounds.Add(round);
            onRound?.Invoke(round);

            if (round.HardPassed && round.ModelConverged)
            {
                return new AutoTuneResult
                {
                    Converged = true,
                    BestRound = round,
                    Rounds = rounds,
                    Summary = $"{round.ConfigVersion} passed all samples and model visual review."
                };
            }

            if (roundNumber < maxRounds && decision.NextConfig is not null)
            {
                config = Clone(decision.NextConfig);
            }
        }

        var best = rounds.OrderBy(item => item.OkFalsePositives)
            .ThenByDescending(item => item.NgDetectionRate)
            .ThenBy(item => item.NgMisses)
            .ThenByDescending(item => item.Round)
            .First();
        if (best.Config is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await executeConfig(best.Config, samples, cancellationToken);
        }

        return new AutoTuneResult
        {
            Converged = false,
            BestRound = best,
            Rounds = rounds,
            Summary = $"已达轮次上限，已回滚并复测 {best.ConfigVersion}。"
        };
    }

    private static RoiConfig Clone(RoiConfig config)
    {
        var json = JsonSerializer.Serialize(config, JsonDefaults.Options);
        return JsonSerializer.Deserialize<RoiConfig>(json, JsonDefaults.Options) ?? throw new InvalidDataException("Could not clone ROI config.");
    }
}

public sealed class ModelTuneDecision
{
    public RoiConfig? NextConfig { get; init; }
    public bool AutoTuneConverged { get; init; }
    public string Message { get; init; } = string.Empty;
}

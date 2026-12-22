namespace ImagingFlow.Gateway.Delivery;

/// <summary>
/// 投递重试策略：指数退避、抖动与最大尝试次数。
/// </summary>
public sealed class RetryPolicy
{
    private readonly TransferDeliveryOptions _options;
    private readonly Func<double> _randomSource;

    /// <summary>
    /// 创建重试策略。
    /// </summary>
    /// <param name="options">投递配置。</param>
    /// <param name="randomSource">抖动随机源，返回 [0,1] 区间值；为空时使用默认随机源。</param>
    public RetryPolicy(TransferDeliveryOptions options, Func<double>? randomSource = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.MaxAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxAttempts,
                "TransferDeliveryOptions.MaxAttempts must be greater than zero.");
        }

        if (options.BaseRetryDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.BaseRetryDelay,
                "TransferDeliveryOptions.BaseRetryDelay must be greater than zero.");
        }

        if (options.MaxRetryDelay < options.BaseRetryDelay)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxRetryDelay,
                "TransferDeliveryOptions.MaxRetryDelay must not be less than BaseRetryDelay.");
        }

        if (options.JitterRatio < 0 || options.JitterRatio >= 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.JitterRatio,
                "TransferDeliveryOptions.JitterRatio must be in [0, 1).");
        }

        _options = options;
        _randomSource = randomSource ?? (() => Random.Shared.NextDouble());
    }

    /// <summary>
    /// 判断已完成尝试次数是否已达到最大尝试上限。
    /// </summary>
    public bool IsMaxAttemptsReached(int completedAttempts) =>
        completedAttempts >= _options.MaxAttempts;

    /// <summary>
    /// 判断在已完成尝试次数后是否仍允许继续重试。
    /// </summary>
    public bool HasAttemptsRemaining(int completedAttempts) =>
        completedAttempts < _options.MaxAttempts;

    /// <summary>
    /// 计算未叠加抖动的指数退避基础延迟。
    /// </summary>
    public TimeSpan ComputeBaseDelay(int attemptNumber)
    {
        if (attemptNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(attemptNumber),
                attemptNumber,
                "attemptNumber must be greater than zero.");
        }

        var exponent = Math.Min(attemptNumber - 1, 30);
        var computedSeconds = _options.BaseRetryDelay.TotalSeconds * Math.Pow(2, exponent);
        var cappedSeconds = Math.Min(computedSeconds, _options.MaxRetryDelay.TotalSeconds);
        return TimeSpan.FromSeconds(cappedSeconds);
    }

    /// <summary>
    /// 计算第 attempts 次尝试失败后的重试延迟（含抖动）。
    /// </summary>
    public TimeSpan ComputeDelay(int attemptNumber)
    {
        var baseDelay = ComputeBaseDelay(attemptNumber);
        if (_options.JitterRatio == 0)
        {
            return baseDelay;
        }

        var unit = Math.Clamp(_randomSource(), 0d, 1d);
        var factor = 1 + (((unit * 2) - 1) * _options.JitterRatio);
        return TimeSpan.FromSeconds(Math.Max(0, baseDelay.TotalSeconds * factor));
    }
}

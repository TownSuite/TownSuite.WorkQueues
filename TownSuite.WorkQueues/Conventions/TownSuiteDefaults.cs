using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace TownSuite.WorkQueues;

/// <summary>
/// The shared defaults for message bus options, so every consumer applies the same retry,
/// lease, batch and retention values. See the conventions page in the docs.
/// </summary>
public static class TownSuiteDefaults
{
    /// <summary>How long processed messages are kept before <see cref="IMessageBus.PurgeProcessed"/> removes them.</summary>
    public static readonly TimeSpan ProcessedRetention = TimeSpan.FromDays(30);

    /// <summary>
    /// How long a consumer keeps its idempotency records. Longer than <see cref="ProcessedRetention"/>,
    /// so a late replay is still recognised as a repeat.
    /// </summary>
    public static readonly TimeSpan IdempotencyRetention = TimeSpan.FromDays(90);

    /// <summary>The largest message accepted, in bytes (16 MB). A guard against runaway payloads, not a target.</summary>
    public const int MaxMessageSize = 16 * 1024 * 1024;

    /// <summary>
    /// Sets the retry, lease, batch, size and drain defaults for <paramref name="profile"/> and the
    /// default non-retryable exceptions (<see cref="IsRetryableByDefault"/>). Options the profile
    /// does not cover (connection, schema, polling interval, expiry) are left as they are.
    /// </summary>
    /// <remarks>
    /// Call it before <see cref="NonRetryable{TException}(BatchOptions)"/> and before changing any
    /// single value: it replaces <see cref="BatchOptions.IsRetryable"/>.
    /// <see cref="BatchOptions.ClaimLease"/> has no effect on Redis, which uses
    /// <c>RedisOptions.ReclaimIdleTime</c>; set that to the same value there.
    /// </remarks>
    /// <typeparam name="TOptions">The transport's options type.</typeparam>
    /// <param name="options">The options to change.</param>
    /// <param name="profile">Which set of defaults to apply.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    public static TOptions UseTownSuiteDefaults<TOptions>(this TOptions options, QueueProfile profile)
        where TOptions : BatchOptions
    {
        ArgumentNullException.ThrowIfNull(options);

        switch (profile)
        {
            case QueueProfile.Posting:
                options.MaxRetries     = 6;
                options.MaxRetryDelay  = TimeSpan.FromMinutes(10);
                options.ClaimLease     = TimeSpan.FromMinutes(2);
                options.MaxConcurrency = 1;
                break;
            case QueueProfile.CrossSystem:
                options.MaxRetries     = 10;
                options.MaxRetryDelay  = TimeSpan.FromMinutes(30);
                options.ClaimLease     = TimeSpan.FromMinutes(5);
                options.MaxConcurrency = 4;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown queue profile.");
        }

        options.RetryDelay             = TimeSpan.FromSeconds(30);
        options.RetryBackoffMultiplier = 2.0;
        options.MaxBatchSize           = 10;
        options.MaxMessageSize         = MaxMessageSize;
        // Below the Kubernetes default terminationGracePeriodSeconds of 30.
        options.DrainTimeout           = TimeSpan.FromSeconds(25);
        options.IsRetryable            = IsRetryableByDefault;
        return options;
    }

    /// <summary>
    /// Dead-letters a message on its first failure when the consumer throws
    /// <typeparamref name="TException"/> (or a type derived from it). Adds to the rules already
    /// set; it does not replace them.
    /// </summary>
    /// <typeparam name="TException">The exception type that must not be retried.</typeparam>
    /// <param name="options">The options to change.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    public static BatchOptions NonRetryable<TException>(this BatchOptions options)
        where TException : Exception =>
        options.NonRetryable<TException>(_ => true);

    /// <summary>
    /// Dead-letters a message on its first failure when the consumer throws
    /// <typeparamref name="TException"/> and <paramref name="predicate"/> returns
    /// <see langword="true"/> for it. Use the predicate when only some values of an exception are
    /// final, for example a conflict that is retryable while another claim is in progress.
    /// </summary>
    /// <typeparam name="TException">The exception type to test.</typeparam>
    /// <param name="options">The options to change.</param>
    /// <param name="predicate">Returns <see langword="true"/> when the exception must not be retried.</param>
    /// <returns><paramref name="options"/>, for chaining.</returns>
    public static BatchOptions NonRetryable<TException>(this BatchOptions options, Func<TException, bool> predicate)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(predicate);

        var previous = options.IsRetryable;
        options.IsRetryable = ex =>
            !(ex is TException typed && predicate(typed)) && (previous?.Invoke(ex) ?? true);
        return options;
    }

    /// <summary>
    /// The default retry decision. Not retried, because a retry cannot succeed: validation and
    /// argument errors (<see cref="ValidationException"/>, <see cref="ArgumentException"/>,
    /// <see cref="FormatException"/>, <see cref="JsonException"/>, <see cref="NotSupportedException"/>)
    /// and an HTTP 4xx response other than 408 and 429. Everything else is retried, including
    /// timeouts, database errors, <see cref="HttpRequestException"/> without a status code, and
    /// HTTP 5xx: <see cref="BatchOptions.MaxRetries"/> bounds it.
    /// </summary>
    /// <param name="exception">The exception a consumer threw.</param>
    /// <returns><see langword="true"/> to retry the message.</returns>
    public static bool IsRetryableByDefault(Exception exception) => exception switch
    {
        ValidationException or ArgumentException or FormatException or JsonException or NotSupportedException => false,
        HttpRequestException { StatusCode: { } status } => !IsFinalClientError((int)status),
        _ => true
    };

    private static bool IsFinalClientError(int status) =>
        status is >= 400 and < 500 and not 408 and not 429;
}

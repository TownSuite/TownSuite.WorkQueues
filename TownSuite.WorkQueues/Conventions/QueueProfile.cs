namespace TownSuite.WorkQueues;

/// <summary>
/// The two sets of retry, lease and batch defaults applied by
/// <see cref="TownSuiteDefaults.UseTownSuiteDefaults{TOptions}"/>.
/// </summary>
public enum QueueProfile
{
    /// <summary>
    /// Work done in the consumer's own database, such as posting a transaction. A failing message
    /// is dead-lettered about 15 minutes after its first failure, and messages are processed one
    /// at a time so they run in order.
    /// </summary>
    Posting,

    /// <summary>
    /// Calls to another service, and notifications. A failing message is dead-lettered about two
    /// hours after its first failure, so a longer outage of the other side does not dead-letter
    /// every message.
    /// </summary>
    CrossSystem
}

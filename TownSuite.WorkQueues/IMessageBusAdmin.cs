namespace TownSuite.WorkQueues;

/// <summary>
/// Administration of a message bus by channel name, for dashboards and support tools that do not
/// have the message types. Every built-in bus implements it; the typed calls on
/// <see cref="IMessageBus"/> (<c>GetDeadLettered&lt;T&gt;</c>, <c>ReplayDeadLettered&lt;T&gt;</c>,
/// <c>GetQueueStatistics&lt;T&gt;</c>) do the same work for a known type.
/// </summary>
/// <remarks>
/// A channel is the full name of the message type (<c>typeof(T).FullName</c>).
/// </remarks>
public interface IMessageBusAdmin
{
    /// <summary>
    /// Lists the channels worth showing: those with waiting or dead-lettered messages in the store,
    /// and those this bus has consumers for. On Redis, every channel ever published to is listed.
    /// Sorted by name.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the query.</param>
    Task<IReadOnlyList<string>> GetChannels(CancellationToken cancellationToken = default);

    /// <summary>Returns pending and dead-letter counts and the age of the oldest waiting message for a channel.</summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="cancellationToken">Token to cancel the query.</param>
    Task<QueueStatistics> GetQueueStatistics(string channel, CancellationToken cancellationToken = default);

    /// <summary>Lists a channel's dead-lettered messages, newest first.</summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="skip">Number of messages to skip, for paging.</param>
    /// <param name="take">Maximum number of messages to return.</param>
    /// <param name="cancellationToken">Token to cancel the query.</param>
    Task<IReadOnlyList<DeadLetteredMessage>> GetDeadLettered(string channel, int skip = 0, int take = 100,
        CancellationToken cancellationToken = default);

    /// <summary>Returns one dead-lettered message, or <see langword="null"/> when it is not dead-lettered (any more).</summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="messageId">The message identifier.</param>
    /// <param name="cancellationToken">Token to cancel the query.</param>
    Task<DeadLetteredMessage?> FindDeadLettered(string channel, Guid messageId, CancellationToken cancellationToken = default);

    /// <summary>Resets every dead-lettered message on a channel so it is delivered again.</summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The number of messages replayed.</returns>
    Task<int> ReplayDeadLettered(string channel, CancellationToken cancellationToken = default);

    /// <summary>Resets one dead-lettered message so it is delivered again.</summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="messageId">The message identifier.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns><see langword="true"/> if a dead-lettered message was found and replayed.</returns>
    Task<bool> ReplayDeadLettered(string channel, Guid messageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one dead-lettered message for good, with any fault not yet delivered for it.
    /// It cannot be replayed afterwards. Record who discarded it and why before calling this.
    /// </summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="messageId">The message identifier.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns><see langword="true"/> if a dead-lettered message was found and deleted.</returns>
    Task<bool> DiscardDeadLettered(string channel, Guid messageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes every dead-lettered message on a channel that was dead-lettered because it expired
    /// (<see cref="DeadLetteredMessage.Expired"/>). Replaying those would deliver work that is no
    /// longer wanted.
    /// </summary>
    /// <param name="channel">The channel name.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The identifiers of the messages deleted.</returns>
    Task<IReadOnlyList<Guid>> DiscardExpiredDeadLettered(string channel, CancellationToken cancellationToken = default);
}

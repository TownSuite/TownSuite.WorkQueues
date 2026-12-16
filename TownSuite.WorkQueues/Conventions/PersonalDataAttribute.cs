namespace TownSuite.WorkQueues;

/// <summary>
/// Marks a message property that holds personal data (a name, a postal or email address, a phone
/// number, a date of birth). Tools that show payloads, such as the dashboard, mask these
/// properties unless the viewer is allowed to see personal data.
/// </summary>
/// <remarks>
/// Prefer sending an id and letting the consumer look the record up. Card numbers, bank account
/// numbers, passwords, tokens and similar secrets never go in a payload, marked or not.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class PersonalDataAttribute : Attribute
{
}

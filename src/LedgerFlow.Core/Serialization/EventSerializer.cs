using System.Text.Json;
using System.Text.Json.Serialization;
using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;

namespace LedgerFlow.Core.Serialization;

public static class EventSerializer
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    public static string Serialize(DomainEvent domainEvent) =>
        JsonSerializer.Serialize(domainEvent, domainEvent.GetType(), Options);

    public static DomainEvent Deserialize(string eventType, string payload) =>
        eventType switch
        {
            nameof(AccountOpened) => JsonSerializer.Deserialize<AccountOpened>(payload, Options)
                ?? throw new InvalidOperationException("Failed to deserialize AccountOpened."),
            nameof(AccountFrozen) => JsonSerializer.Deserialize<AccountFrozen>(payload, Options)
                ?? throw new InvalidOperationException("Failed to deserialize AccountFrozen."),
            nameof(AccountUnfrozen) => JsonSerializer.Deserialize<AccountUnfrozen>(payload, Options)
                ?? throw new InvalidOperationException("Failed to deserialize AccountUnfrozen."),
            nameof(JournalEntryPosted) => JsonSerializer.Deserialize<JournalEntryPosted>(payload, Options)
                ?? throw new InvalidOperationException("Failed to deserialize JournalEntryPosted."),
            nameof(JournalEntryReversed) => JsonSerializer.Deserialize<JournalEntryReversed>(payload, Options)
                ?? throw new InvalidOperationException("Failed to deserialize JournalEntryReversed."),
            _ => throw new InvalidOperationException($"Unknown event type '{eventType}'.")
        };

    public static string SerializeSnapshot(AccountSnapshotDto snapshot) =>
        JsonSerializer.Serialize(snapshot, Options);

    public static AccountSnapshotDto DeserializeSnapshot(string payload) =>
        JsonSerializer.Deserialize<AccountSnapshotDto>(payload, Options)
        ?? throw new InvalidOperationException("Failed to deserialize account snapshot.");

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new MoneyJsonConverter());
        return options;
    }
}

public sealed record AccountSnapshotDto(
    Guid AccountId,
    int Version,
    string Name,
    string Currency,
    AccountType Type,
    AccountStatus Status,
    bool AllowOverdraft,
    long DebitTotalMinor,
    long CreditTotalMinor,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastEventAt,
    DateTimeOffset TakenAt);

public sealed class MoneyJsonConverter : JsonConverter<Money>
{
    public override Money Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Money must be a JSON object.");
        }

        long? amount = null;
        string? currency = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("Expected property name in Money object.");
            }

            var property = reader.GetString();
            reader.Read();
            if (string.Equals(property, "amountMinor", StringComparison.OrdinalIgnoreCase))
            {
                amount = reader.GetInt64();
            }
            else if (string.Equals(property, "currency", StringComparison.OrdinalIgnoreCase))
            {
                currency = reader.GetString();
            }
            else
            {
                reader.Skip();
            }
        }

        if (amount is null || currency is null)
        {
            throw new JsonException("Money requires amountMinor and currency.");
        }

        return new Money(amount.Value, currency);
    }

    public override void Write(Utf8JsonWriter writer, Money value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("amountMinor", value.AmountMinor);
        writer.WriteString("currency", value.Currency);
        writer.WriteEndObject();
    }
}

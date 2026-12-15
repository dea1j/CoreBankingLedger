using Serilog.Core;
using Serilog.Events;

namespace CoreBankingLedger.API.Observability;

public sealed class SensitiveDataRedactionEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        List<LogEventProperty>? updates = null;

        foreach (var property in logEvent.Properties)
        {
            if (SensitiveDataRedactor.IsSensitiveKey(property.Key))
            {
                updates ??= [];
                updates.Add(new LogEventProperty(property.Key, new ScalarValue(SensitiveDataRedactor.RedactedValue)));
                continue;
            }

            var sanitizedValue = SensitiveDataRedactor.Sanitize(property.Value);
            if (!ReferenceEquals(sanitizedValue, property.Value))
            {
                updates ??= [];
                updates.Add(new LogEventProperty(property.Key, sanitizedValue));
            }
        }

        if (updates is null)
        {
            return;
        }

        foreach (var updatedProperty in updates)
        {
            logEvent.AddOrUpdateProperty(updatedProperty);
        }
    }
}

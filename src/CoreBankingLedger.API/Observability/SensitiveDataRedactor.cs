using Serilog.Events;

namespace CoreBankingLedger.API.Observability;

public static class SensitiveDataRedactor
{
    public const string RedactedValue = "[REDACTED]";

    private const int MaxSanitizationDepth = 16;

    private static readonly string[] SensitiveKeyFragments =
    [
        "password",
        "secret",
        "token",
        "apikey",
        "api_key",
        "api-key",
        "authorization",
        "connectionstring",
        "connection_string",
        "connection-string",
        "credential",
        "privatekey",
        "private_key",
        "private-key"
    ];

    public static bool IsSensitiveKey(string? propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return false;
        }

        foreach (var fragment in SensitiveKeyFragments)
        {
            if (propertyName.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static LogEventPropertyValue Sanitize(LogEventPropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return SanitizeInternal(value, depth: 0);
    }

    private static LogEventPropertyValue SanitizeInternal(LogEventPropertyValue value, int depth)
    {
        if (depth >= MaxSanitizationDepth)
        {
            return value;
        }

        return value switch
        {
            StructureValue structure => SanitizeStructure(structure, depth + 1),
            DictionaryValue dictionary => SanitizeDictionary(dictionary, depth + 1),
            SequenceValue sequence => SanitizeSequence(sequence, depth + 1),
            _ => value
        };
    }

    private static StructureValue SanitizeStructure(StructureValue structure, int nextDepth)
    {
        var changed = false;
        var sanitizedProperties = new List<LogEventProperty>(structure.Properties.Count);

        foreach (var property in structure.Properties)
        {
            if (IsSensitiveKey(property.Name))
            {
                sanitizedProperties.Add(new LogEventProperty(property.Name, new ScalarValue(RedactedValue)));
                changed = true;
            }
            else
            {
                var sanitizedValue = SanitizeInternal(property.Value, nextDepth);
                if (!ReferenceEquals(sanitizedValue, property.Value))
                {
                    changed = true;
                }

                sanitizedProperties.Add(new LogEventProperty(property.Name, sanitizedValue));
            }
        }

        return changed
            ? new StructureValue(sanitizedProperties, structure.TypeTag)
            : structure;
    }

    private static DictionaryValue SanitizeDictionary(DictionaryValue dictionary, int nextDepth)
    {
        var changed = false;
        var sanitizedElements = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(dictionary.Elements.Count);

        foreach (var element in dictionary.Elements)
        {
            var keyText = element.Key.Value?.ToString();
            if (IsSensitiveKey(keyText))
            {
                sanitizedElements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                    element.Key,
                    new ScalarValue(RedactedValue)));
                changed = true;
            }
            else
            {
                var sanitizedValue = SanitizeInternal(element.Value, nextDepth);
                if (!ReferenceEquals(sanitizedValue, element.Value))
                {
                    changed = true;
                }

                sanitizedElements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                    element.Key,
                    sanitizedValue));
            }
        }

        return changed
            ? new DictionaryValue(sanitizedElements)
            : dictionary;
    }

    private static SequenceValue SanitizeSequence(SequenceValue sequence, int nextDepth)
    {
        var changed = false;
        var sanitizedElements = new List<LogEventPropertyValue>(sequence.Elements.Count);

        foreach (var element in sequence.Elements)
        {
            var sanitizedElement = SanitizeInternal(element, nextDepth);
            if (!ReferenceEquals(sanitizedElement, element))
            {
                changed = true;
            }

            sanitizedElements.Add(sanitizedElement);
        }

        return changed
            ? new SequenceValue(sanitizedElements)
            : sequence;
    }
}

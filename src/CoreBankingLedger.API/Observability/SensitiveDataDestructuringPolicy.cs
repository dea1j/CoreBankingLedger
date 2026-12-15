using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Serilog.Core;
using Serilog.Events;

namespace CoreBankingLedger.API.Observability;

public sealed class SensitiveDataDestructuringPolicy : IDestructuringPolicy
{
    private static readonly ConcurrentDictionary<Type, TypePropertyMetadata> TypeMetadataCache = new();

    public bool TryDestructure(
        object value,
        ILogEventPropertyValueFactory propertyValueFactory,
        [NotNullWhen(true)] out LogEventPropertyValue? result)
    {
        ArgumentNullException.ThrowIfNull(propertyValueFactory);

        if (value is null)
        {
            result = null;
            return false;
        }

        if (value is IDictionary dictionary)
        {
            return TryDestructureDictionary(dictionary, propertyValueFactory, out result);
        }

        var type = value.GetType();
        if (IsScalarOrIgnoredType(type))
        {
            result = null;
            return false;
        }

        var metadata = TypeMetadataCache.GetOrAdd(type, BuildTypeMetadata);
        if (!metadata.HasSensitiveProperty)
        {
            result = null;
            return false;
        }

        var logProperties = new List<LogEventProperty>(metadata.Properties.Length);

        foreach (var property in metadata.Properties)
        {
            if (SensitiveDataRedactor.IsSensitiveKey(property.Name))
            {
                logProperties.Add(new LogEventProperty(
                    property.Name,
                    new ScalarValue(SensitiveDataRedactor.RedactedValue)));
                continue;
            }

            object? propertyValue;
            try
            {
                propertyValue = property.GetValue(value);
            }
            catch (TargetInvocationException)
            {
                propertyValue = null;
            }

            var createdValue = propertyValueFactory.CreatePropertyValue(propertyValue, destructureObjects: true);
            logProperties.Add(new LogEventProperty(
                property.Name,
                SensitiveDataRedactor.Sanitize(createdValue)));
        }

        result = new StructureValue(logProperties, type.Name);
        return true;
    }

    private static bool TryDestructureDictionary(
        IDictionary dictionary,
        ILogEventPropertyValueFactory propertyValueFactory,
        [NotNullWhen(true)] out LogEventPropertyValue? result)
    {
        var hasSensitiveKey = false;
        var entries = new List<DictionaryEntry>(dictionary.Count);

        foreach (DictionaryEntry entry in dictionary)
        {
            entries.Add(entry);
            if (SensitiveDataRedactor.IsSensitiveKey(entry.Key?.ToString()))
            {
                hasSensitiveKey = true;
            }
        }

        if (!hasSensitiveKey)
        {
            result = null;
            return false;
        }

        var elements = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(entries.Count);

        foreach (var entry in entries)
        {
            var keyText = entry.Key?.ToString() ?? string.Empty;
            var scalarKey = new ScalarValue(keyText);

            if (SensitiveDataRedactor.IsSensitiveKey(keyText))
            {
                elements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                    scalarKey,
                    new ScalarValue(SensitiveDataRedactor.RedactedValue)));
            }
            else
            {
                var createdValue = propertyValueFactory.CreatePropertyValue(entry.Value, destructureObjects: true);
                elements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(
                    scalarKey,
                    SensitiveDataRedactor.Sanitize(createdValue)));
            }
        }

        result = new DictionaryValue(elements);
        return true;
    }

    private static bool IsScalarOrIgnoredType(Type type)
    {
        if (type.IsPrimitive
            || type.IsEnum
            || type == typeof(string)
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly)
            || type == typeof(TimeSpan)
            || type == typeof(Guid)
            || type == typeof(Uri))
        {
            return true;
        }

        return typeof(Delegate).IsAssignableFrom(type)
            || typeof(Type).IsAssignableFrom(type)
            || typeof(Exception).IsAssignableFrom(type)
            || typeof(IEnumerable).IsAssignableFrom(type);
    }

    private static TypePropertyMetadata BuildTypeMetadata(Type type)
    {
        var properties = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .ToArray();

        var hasSensitiveProperty = properties.Any(p => SensitiveDataRedactor.IsSensitiveKey(p.Name));
        return new TypePropertyMetadata(hasSensitiveProperty, properties);
    }

    private sealed record TypePropertyMetadata(bool HasSensitiveProperty, PropertyInfo[] Properties);
}

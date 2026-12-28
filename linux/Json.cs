using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FuzzyMacroLauncher
{
    // JSON as plain dictionaries, arrays, strings, numbers and booleans, the way the Windows launcher reads it.
    static class Json
    {
        public static object Read(string text)
        {
            using (var document = JsonDocument.Parse(text)) return Value(document.RootElement);
        }

        public static string Write(object value)
        {
            return JsonSerializer.Serialize(value);
        }

        static object Value(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var values = new Dictionary<string, object>();
                    foreach (var property in element.EnumerateObject()) values[property.Name] = Value(property.Value);
                    return values;
                case JsonValueKind.Array: return element.EnumerateArray().Select(Value).ToArray();
                case JsonValueKind.String: return element.GetString();
                case JsonValueKind.Number:
                    long whole;
                    return element.TryGetInt64(out whole) ? whole : (object)element.GetDouble();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                default: return null;
            }
        }
    }
}

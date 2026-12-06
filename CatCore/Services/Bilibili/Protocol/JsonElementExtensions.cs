using System.Globalization;
using System.Text.Json;

namespace CatCore.Services.Bilibili.Protocol
{
	/// <summary>
	/// Lenient accessors for Bilibili payloads. Field types are not stable (numbers sometimes arrive as strings and vice versa),
	/// so every accessor tolerates missing properties and both representations.
	/// </summary>
	internal static class JsonElementExtensions
	{
		public static JsonElement? Prop(this JsonElement element, string name)
		{
			return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
		}

		public static JsonElement? At(this JsonElement element, int index)
		{
			return element.ValueKind == JsonValueKind.Array && index < element.GetArrayLength() ? element[index] : null;
		}

		public static JsonElement? Prop(this JsonElement? element, string name) => element?.Prop(name);

		public static JsonElement? At(this JsonElement? element, int index) => element?.At(index);

		public static string? Str(this JsonElement? element)
		{
			if (element == null)
			{
				return null;
			}

			var value = element.Value;
			return value.ValueKind switch
			{
				JsonValueKind.String => value.GetString(),
				JsonValueKind.Number => value.GetRawText(),
				JsonValueKind.True => "true",
				JsonValueKind.False => "false",
				_ => null
			};
		}

		public static string Str(this JsonElement? element, string fallback) => element.Str() ?? fallback;

		public static long Long(this JsonElement? element, long fallback = 0)
		{
			if (element == null)
			{
				return fallback;
			}

			var value = element.Value;
			switch (value.ValueKind)
			{
				case JsonValueKind.Number when value.TryGetInt64(out var number):
					return number;
				case JsonValueKind.Number when value.TryGetDouble(out var floating):
					return (long) floating;
				case JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
					return parsed;
				case JsonValueKind.True:
					return 1;
				default:
					return fallback;
			}
		}

		public static int Int(this JsonElement? element, int fallback = 0) => (int) element.Long(fallback);

		public static double Double(this JsonElement? element, double fallback = 0)
		{
			if (element == null)
			{
				return fallback;
			}

			var value = element.Value;
			return value.ValueKind switch
			{
				JsonValueKind.Number => value.GetDouble(),
				JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
				_ => fallback
			};
		}

		public static bool Bool(this JsonElement? element, bool fallback = false)
		{
			if (element == null)
			{
				return fallback;
			}

			var value = element.Value;
			return value.ValueKind switch
			{
				JsonValueKind.True => true,
				JsonValueKind.False => false,
				JsonValueKind.Number => value.TryGetInt64(out var number) && number != 0,
				JsonValueKind.String => value.GetString() is "1" or "true",
				_ => fallback
			};
		}
	}
}

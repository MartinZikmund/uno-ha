using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace MZikmund.HomeAssistant.Uno;

internal static class JsonHelpers
{
	private static readonly JsonSerializerOptions Options = CreateOptions();

	[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used for caller types whose properties are preserved through DynamicallyAccessedMembers.")]
	private static JsonSerializerOptions CreateOptions() => new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

	[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "TData's public properties are preserved through DynamicallyAccessedMembers.")]
	[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Plain property serialization of caller types.")]
	public static JsonObject ToObject<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T value) =>
		value switch
		{
			null => new JsonObject(),
			JsonObject obj => (JsonObject)obj.DeepClone(),
			_ => JsonSerializer.SerializeToNode(value, typeof(T) == typeof(object) ? value.GetType() : typeof(T), Options) as JsonObject
				?? throw new ArgumentException("Value must serialize to a JSON object", nameof(value)),
		};

	public static JsonNode? ToNode(object? value) => value switch
	{
		null => null,
		JsonNode node => node.DeepClone(),
		JsonElement element => JsonNode.Parse(element.GetRawText()),
		string s => JsonValue.Create(s),
		bool b => JsonValue.Create(b),
		int i => JsonValue.Create(i),
		long l => JsonValue.Create(l),
		double d => JsonValue.Create(d),
		float f => JsonValue.Create(f),
		decimal m => JsonValue.Create(m),
		IReadOnlyDictionary<string, object?> dict => new JsonObject(dict.Select(kv => KeyValuePair.Create(kv.Key, ToNode(kv.Value)))),
		IEnumerable<object?> list => new JsonArray(list.Select(ToNode).ToArray()),
		_ => JsonValue.Create(value.ToString()),
	};
}

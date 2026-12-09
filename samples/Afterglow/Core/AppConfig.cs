using System.Globalization;
using System.Text.Json;

namespace Afterglow.Core;

/// <summary>
/// Card / panel options from the YAML (<c>area</c>, <c>areas</c>, <c>exclude_areas</c>, <c>hours</c>,
/// <c>timeline</c>, <c>readonly</c>, <c>columns</c>). Bad values fall back to the defaults.
/// </summary>
public sealed record AppConfig
{
	public const int DefaultHours = 24;
	public const int MaxHours = 72;

	public static AppConfig Default { get; } = new();

	/// <summary>One room: the app opens straight into its detail.</summary>
	public string? Area { get; init; }

	/// <summary>Include list (name or area_id, case-insensitive); null = all.</summary>
	public IReadOnlyList<string>? Areas { get; init; }

	public IReadOnlyList<string> ExcludeAreas { get; init; } = [];

	public int Hours { get; init; } = DefaultHours;

	public bool ShowTimeline { get; init; } = true;

	public bool ReadOnly { get; init; }

	/// <summary>Fixed column count (1-6); null = derived from the width.</summary>
	public int? Columns { get; init; }

	public TimeSpan Window => TimeSpan.FromHours(Hours);

	public static AppConfig Parse(JsonElement config)
	{
		if (config.ValueKind != JsonValueKind.Object)
		{
			return Default;
		}

		var area = ReadString(config, "area");
		return new AppConfig
		{
			Area = area,
			Areas = ReadList(config, "areas"),
			ExcludeAreas = ReadList(config, "exclude_areas") ?? [],
			Hours = ReadInt(config, "hours") is { } hours and >= 1 and <= MaxHours ? hours : DefaultHours,
			ShowTimeline = ReadBool(config, "timeline") ?? true,
			ReadOnly = ReadBool(config, "readonly") ?? false,
			Columns = ReadInt(config, "columns") is { } columns and >= 1 and <= 6 ? columns : null,
		};
	}

	/// <summary>Whether an area passes the <c>area</c> / <c>areas</c> / <c>exclude_areas</c> filters.</summary>
	public bool Includes(string areaId, string name)
	{
		bool Matches(string value) =>
			string.Equals(value, areaId, StringComparison.OrdinalIgnoreCase) || string.Equals(value, name, StringComparison.OrdinalIgnoreCase);

		if (ExcludeAreas.Any(Matches))
		{
			return false;
		}

		if (Area is not null)
		{
			return Matches(Area);
		}

		return Areas is null || Areas.Any(Matches);
	}

	private static string? ReadString(JsonElement config, string key) =>
		config.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
			? value.GetString()!.Trim()
			: null;

	private static IReadOnlyList<string>? ReadList(JsonElement config, string key)
	{
		if (!config.TryGetProperty(key, out var value))
		{
			return null;
		}

		return value.ValueKind switch
		{
			JsonValueKind.Array => value.EnumerateArray()
				.Where(v => v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
				.Select(v => v.ToString().Trim())
				.Where(v => v.Length > 0)
				.ToList(),
			JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!
				.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
			_ => null,
		};
	}

	private static int? ReadInt(JsonElement config, string key)
	{
		if (!config.TryGetProperty(key, out var value))
		{
			return null;
		}

		return value.ValueKind switch
		{
			JsonValueKind.Number when value.TryGetDouble(out var d) && d == Math.Floor(d) && Math.Abs(d) < int.MaxValue => (int)d,
			JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
			_ => null,
		};
	}

	private static bool? ReadBool(JsonElement config, string key)
	{
		if (!config.TryGetProperty(key, out var value))
		{
			return null;
		}

		return value.ValueKind switch
		{
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			JsonValueKind.String when bool.TryParse(value.GetString(), out var b) => b,
			_ => null,
		};
	}
}

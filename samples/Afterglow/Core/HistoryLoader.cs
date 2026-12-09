using System.Globalization;
using System.Text.Json.Nodes;
using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

/// <summary>
/// Fills a <see cref="HistoryStore"/> from <c>history/history_during_period</c>: lights and climate
/// with attributes, everything else state-only, in chunks of at most <see cref="ChunkSize"/> ids.
/// </summary>
public sealed class HistoryLoader
{
	public const int ChunkSize = 100;
	public const int MaxTrackedEntities = 400;

	private readonly IHomeAssistant _ha;
	private readonly HistoryStore _store;

	public HistoryLoader(IHomeAssistant ha, HistoryStore store)
	{
		_ha = ha;
		_store = store;
	}

	/// <summary>
	/// The entities worth a timeline, most important first: lights, presence, openings, one
	/// temperature per room, then the rest. Capped at <see cref="MaxTrackedEntities"/>.
	/// </summary>
	public static IReadOnlyList<string> SelectTracked(HomeModel model)
	{
		List<string> ordered = new();
		foreach (var role in new[] { EntityRole.Light, EntityRole.Presence, EntityRole.Opening })
		{
			ordered.AddRange(model.Rooms.SelectMany(r => r.EntitiesWith(role)));
		}

		ordered.AddRange(model.Rooms.SelectMany(r => r.EntitiesWith(EntityRole.Temperature).Take(1)));
		ordered.AddRange(model.Rooms.SelectMany(r => r.Members).Select(m => m.EntityId));
		return ordered.Distinct(StringComparer.Ordinal).Take(MaxTrackedEntities).ToList();
	}

	public static bool NeedsAttributes(string entityId) => entityId.StartsWith("light.", StringComparison.Ordinal) || entityId.StartsWith("climate.", StringComparison.Ordinal);

	public static IReadOnlyList<JsonObject> BuildRequests(IReadOnlyList<string> entityIds, DateTimeOffset start, DateTimeOffset end)
	{
		List<JsonObject> requests = new();
		foreach (var withAttributes in new[] { true, false })
		{
			foreach (var chunk in entityIds.Where(id => NeedsAttributes(id) == withAttributes).Chunk(ChunkSize))
			{
				JsonObject request = new()
				{
					["type"] = "history/history_during_period",
					["start_time"] = start.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
					["end_time"] = end.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
					["entity_ids"] = new JsonArray(chunk.Select(id => (JsonNode)id).ToArray()),
					["minimal_response"] = !withAttributes,
					["no_attributes"] = !withAttributes,
					["significant_changes_only"] = !withAttributes,
				};
				requests.Add(request);
			}
		}

		return requests;
	}

	public async Task LoadAsync(IReadOnlyList<string> entityIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default)
	{
		var results = await Task.WhenAll(BuildRequests(entityIds, start, end).Select(r => _ha.SendMessageAsync(r, cancellationToken)));
		foreach (var result in results)
		{
			foreach (var (entityId, samples) in HistoryStore.ParseCompressed(result))
			{
				_store.Add(entityId, samples);
			}
		}

		_store.MarkCovered(end);
	}

	/// <summary>
	/// After a pause: fetches only what is missing since the store was last complete
	/// (or the whole window when it never was), then drops what fell out of the window.
	/// </summary>
	public async Task FetchGapAsync(IReadOnlyList<string> entityIds, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken = default)
	{
		var windowStart = now - window;
		var start = _store.CoveredUntil is { } covered && covered > windowStart ? covered : windowStart;
		if (start < now)
		{
			await LoadAsync(entityIds, start, now, cancellationToken);
		}

		_store.Trim(windowStart);
	}
}

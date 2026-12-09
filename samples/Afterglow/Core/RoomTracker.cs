using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

/// <summary>
/// Collects which rooms changed between frames and rebuilds only those. The UI calls
/// <see cref="MarkDirty"/> from every <c>StateChanged</c> and <see cref="Flush"/> from a timer.
/// </summary>
public sealed class RoomTracker
{
	private readonly Func<string, EntityState?> _lookup;
	private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
	private readonly Dictionary<string, RoomSnapshot> _snapshots = new(StringComparer.Ordinal);

	public RoomTracker(HomeModel model, Func<string, EntityState?> lookup)
	{
		Model = model;
		_lookup = lookup;
		RebuildAll();
	}

	public HomeModel Model { get; }

	public IReadOnlyDictionary<string, RoomSnapshot> Snapshots => _snapshots;

	public bool HasDirtyRooms => _dirty.Count > 0;

	/// <summary>O(1); false (and nothing to do) for entities no room uses.</summary>
	public bool MarkDirty(string entityId)
	{
		if (!Model.TryGet(entityId, out var room, out _))
		{
			return false;
		}

		_dirty.Add(room.Id);
		return true;
	}

	/// <summary>Rebuilds the dirty rooms and returns the snapshots that actually changed.</summary>
	public IReadOnlyList<RoomSnapshot> Flush()
	{
		if (_dirty.Count == 0)
		{
			return [];
		}

		List<RoomSnapshot> changed = new();
		foreach (var id in _dirty)
		{
			if (Model.FindRoom(id) is { } room && Rebuild(room) is { } snapshot)
			{
				changed.Add(snapshot);
			}
		}

		_dirty.Clear();
		return changed;
	}

	public IReadOnlyList<RoomSnapshot> RebuildAll()
	{
		_dirty.Clear();
		List<RoomSnapshot> changed = new();
		foreach (var room in Model.Rooms)
		{
			if (Rebuild(room) is { } snapshot)
			{
				changed.Add(snapshot);
			}
		}

		return changed;
	}

	private RoomSnapshot? Rebuild(Room room)
	{
		var snapshot = SnapshotBuilder.Build(room, _lookup);
		if (_snapshots.TryGetValue(room.Id, out var previous) && previous == snapshot)
		{
			return null;
		}

		_snapshots[room.Id] = snapshot;
		return snapshot;
	}
}

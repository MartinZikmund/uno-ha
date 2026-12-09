using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

public sealed record RoomMember(string EntityId, EntityRole Role);

public sealed class Room
{
	public Room(string id, string name, IReadOnlyList<RoomMember> members)
	{
		Id = id;
		Name = name;
		Members = members;
	}

	public string Id { get; }

	public string Name { get; }

	public IReadOnlyList<RoomMember> Members { get; }

	public IEnumerable<string> EntitiesWith(EntityRole role) => Members.Where(m => m.Role == role).Select(m => m.EntityId);

	public bool Has(EntityRole role) => Members.Any(m => m.Role == role);

	public override string ToString() => Name;
}

/// <summary>
/// Rooms and the entity → (room, role) index used by every live update.
/// </summary>
public sealed class HomeModel
{
	public const string OtherId = "__other";
	public const string HomeId = "__home";

	private readonly Dictionary<string, (Room Room, EntityRole Role)> _index;

	private HomeModel(IReadOnlyList<Room> rooms, bool isFallback)
	{
		Rooms = rooms;
		IsFallback = isFallback;
		_index = new(StringComparer.Ordinal);
		foreach (var room in rooms)
		{
			foreach (var member in room.Members)
			{
				_index[member.EntityId] = (room, member.Role);
			}
		}
	}

	public static HomeModel Empty { get; } = new([], false);

	public IReadOnlyList<Room> Rooms { get; }

	/// <summary>True when the registries were unavailable and everything sits in one "Home" room.</summary>
	public bool IsFallback { get; }

	public bool TryGet(string entityId, out Room room, out EntityRole role)
	{
		if (_index.TryGetValue(entityId, out var entry))
		{
			(room, role) = entry;
			return true;
		}

		room = null!;
		role = default;
		return false;
	}

	public Room? FindRoom(string id) => Rooms.FirstOrDefault(r => r.Id == id);

	/// <summary>
	/// Groups classified entities into areas (entity area, else device area, else "Other").
	/// A null <paramref name="registry"/> puts everything into a single "Home" room.
	/// </summary>
	public static HomeModel Build(RegistrySnapshot? registry, IReadOnlyDictionary<string, EntityState> states, AppConfig config)
	{
		var classified = states.Values
			.Select(s => (State: s, Role: EntityClassifier.Classify(s)))
			.Where(x => x.Role is not null)
			.ToList();

		if (registry is null)
		{
			var everything = Members(classified.Select(x => (x.State, x.Role!.Value)));
			return new HomeModel(everything.Count > 0 ? [new Room(HomeId, "Home", everything)] : [], isFallback: true);
		}

		var areaNames = registry.Areas.ToDictionary(a => a.Id, a => a.Name, StringComparer.Ordinal);
		Dictionary<string, List<(EntityState, EntityRole)>> byArea = new(StringComparer.Ordinal);
		foreach (var (state, role) in classified)
		{
			if (registry.IsExcluded(state.EntityId))
			{
				continue;
			}

			var area = registry.ResolveArea(state.EntityId);
			var key = area is not null && areaNames.ContainsKey(area) ? area : OtherId;
			if (!byArea.TryGetValue(key, out var list))
			{
				byArea[key] = list = new();
			}

			list.Add((state, role!.Value));
		}

		List<Room> rooms = registry.Areas
			.Where(a => byArea.ContainsKey(a.Id) && config.Includes(a.Id, a.Name))
			.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
			.Select(a => new Room(a.Id, a.Name, Members(byArea[a.Id])))
			.ToList();

		if (byArea.TryGetValue(OtherId, out var other)
			&& other.Any(x => EntityClassifier.IsControllable(x.Item2))
			&& config.Includes(OtherId, "Other"))
		{
			rooms.Add(new Room(OtherId, "Other", Members(other)));
		}

		return new HomeModel(rooms, isFallback: false);
	}

	private static List<RoomMember> Members(IEnumerable<(EntityState State, EntityRole Role)> entities) =>
		entities
			.OrderBy(x => x.Role)
			.ThenBy(x => x.State.FriendlyName ?? x.State.EntityId, StringComparer.CurrentCultureIgnoreCase)
			.Select(x => new RoomMember(x.State.EntityId, x.Role))
			.ToList();
}

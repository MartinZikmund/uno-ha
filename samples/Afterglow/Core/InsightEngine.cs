using MZikmund.HomeAssistant.Uno;

namespace Afterglow.Core;

public enum InsightKind
{
	/// <summary>Something open while the room is being heated or cooled.</summary>
	OpenWhileConditioning,

	/// <summary>A light left on (long, or in an empty room).</summary>
	LightLeftOn,

	/// <summary>Smoke, gas, water or a reported problem.</summary>
	Safety,
}

/// <param name="EntityId">The entity a one-tap fix applies to (only <see cref="InsightKind.LightLeftOn"/> offers one).</param>
public sealed record Insight(InsightKind Kind, string RoomId, string Text, string EntityId)
{
	public bool CanTurnOff => Kind == InsightKind.LightLeftOn;
}

/// <summary>
/// Cross-entity "needs attention" rules, evaluated per room.
/// </summary>
public static class InsightEngine
{
	public static readonly TimeSpan LongOn = TimeSpan.FromHours(4);
	public static readonly TimeSpan EmptyRoomOn = TimeSpan.FromMinutes(30);

	public static IReadOnlyList<Insight> Evaluate(HomeModel model, Func<string, EntityState?> lookup, DateTimeOffset now)
	{
		List<Insight> insights = new();
		foreach (var room in model.Rooms)
		{
			List<EntityState> States(EntityRole role) =>
				room.EntitiesWith(role).Select(lookup).OfType<EntityState>().Where(s => !s.IsUnavailable).ToList();

			foreach (var alert in States(EntityRole.Alert).Where(s => s.IsOn))
			{
				insights.Add(new Insight(InsightKind.Safety, room.Id, $"{Name(alert)} in {room.Name}", alert.EntityId));
			}

			var conditioning = States(EntityRole.Climate)
				.Select(c => c.GetAttribute<string>("hvac_action"))
				.FirstOrDefault(a => a is "heating" or "cooling");
			if (conditioning is not null)
			{
				foreach (var open in States(EntityRole.Opening).Where(EntityClassifier.IsOpen))
				{
					insights.Add(new Insight(InsightKind.OpenWhileConditioning, room.Id, $"{Name(open)} open while {conditioning}", open.EntityId));
				}
			}

			var presence = States(EntityRole.Presence);
			var roomEmpty = presence.Count > 0 && presence.All(p => !p.IsOn);
			foreach (var light in States(EntityRole.Light).Where(l => l.IsOn))
			{
				var onFor = now - light.LastChanged;
				if (onFor > LongOn || (roomEmpty && onFor > EmptyRoomOn))
				{
					insights.Add(new Insight(InsightKind.LightLeftOn, room.Id, $"{Name(light)} on for {Duration(onFor)}", light.EntityId));
				}
			}
		}

		return insights;
	}

	private static string Name(EntityState state) => state.FriendlyName ?? state.EntityId;

	private static string Duration(TimeSpan span) => span.TotalHours >= 1 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalMinutes} min";
}

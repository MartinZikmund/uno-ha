namespace Afterglow.Core;

/// <summary>
/// The one-line header, e.g. "4 lights on in 2 rooms · Kitchen window open · Living Room playing".
/// </summary>
public static class SummaryBuilder
{
	public static string Build(IEnumerable<(Room Room, RoomSnapshot Snapshot)> rooms)
	{
		var list = rooms.ToList();
		var lit = list.Where(r => r.Snapshot.LightsOn > 0).ToList();
		var lights = lit.Sum(r => r.Snapshot.LightsOn);
		List<string> parts = new()
		{
			lights switch
			{
				0 => "0 lights on",
				1 => $"1 light on in {lit[0].Room.Name}",
				_ when lit.Count == 1 => $"{lights} lights on in {lit[0].Room.Name}",
				_ => $"{lights} lights on in {lit.Count} rooms",
			},
		};

		var open = list.Where(r => r.Snapshot.OpenCount > 0).ToList();
		if (open.Count == 1)
		{
			var only = open[0].Snapshot;
			parts.Add(only.OpenCount == 1 && only.FirstOpenName is { } name ? $"{name} open" : $"{only.OpenCount} open in {open[0].Room.Name}");
		}
		else if (open.Count > 1)
		{
			parts.Add($"{open.Sum(r => r.Snapshot.OpenCount)} open in {open.Count} rooms");
		}

		var playing = list.Where(r => r.Snapshot.Playing).ToList();
		if (playing.Count == 1)
		{
			parts.Add($"{playing[0].Room.Name} playing");
		}
		else if (playing.Count > 1)
		{
			parts.Add($"{playing.Count} rooms playing");
		}

		return string.Join(" · ", parts);
	}
}

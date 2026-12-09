using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Afterglow.Controls;

/// <summary>
/// Draws the timeline lanes (cached in an <see cref="SKPicture"/>) and the playhead on top, so
/// scrubbing only redraws the picture plus one line.
/// </summary>
public sealed class RibbonCanvas : SKCanvasElement
{
	private SKPicture? _picture;
	private (Size Size, object? Lanes, bool Dark, bool Compact, DateTimeOffset Start)? _pictureKey;

	public IReadOnlyList<TimelineLane> Lanes { get; private set; } = [];

	public DateTimeOffset Start { get; private set; }

	public DateTimeOffset End { get; private set; }

	public DateTimeOffset? Playhead { get; private set; }

	public DateTimeOffset? HistoryStart { get; private set; }

	public bool IsDark { get; set; } = true;

	public bool IsCompact { get; set; }

	public float LanePitch { get; private set; }

	public void SetLanes(IReadOnlyList<TimelineLane> lanes, DateTimeOffset start, DateTimeOffset end, DateTimeOffset? historyStart)
	{
		Lanes = lanes;
		Start = start;
		End = end;
		HistoryStart = historyStart;
		Invalidate();
	}

	public void SetPlayhead(DateTimeOffset? playhead)
	{
		Playhead = playhead;
		Invalidate();
	}

	public void Refresh()
	{
		_pictureKey = null;
		Invalidate();
	}

	public double XFor(DateTimeOffset time, double width) =>
		End > Start ? Math.Clamp((time - Start) / (End - Start), 0, 1) * width : width;

	public DateTimeOffset TimeAt(double x, double width) =>
		Start + (End - Start) * Math.Clamp(width > 0 ? x / width : 1, 0, 1);

	public static float PitchFor(double height, int lanes, bool compact) =>
		lanes == 0 ? 0 : (float)Math.Clamp(height / lanes, compact ? 3 : 8, compact ? 12 : 24);

	protected override void RenderOverride(SKCanvas canvas, Size area)
	{
		var w = (float)area.Width;
		var h = (float)area.Height;
		if (w <= 0 || h <= 0)
		{
			return;
		}

		var key = (area, (object?)Lanes, IsDark, IsCompact, Start);
		if (_picture is null || _pictureKey != key)
		{
			_picture?.Dispose();
			_picture = Record(w, h);
			_pictureKey = key;
		}

		canvas.DrawPicture(_picture);
		DrawPlayhead(canvas, w, h);
	}

	private SKPicture Record(float w, float h)
	{
		using SKPictureRecorder recorder = new();
		var canvas = recorder.BeginRecording(new SKRect(0, 0, w, h));
		LanePitch = PitchFor(h, Lanes.Count, IsCompact);
		var ink = IsDark ? SKColors.White : SKColors.Black;

		// Hour gridlines, stronger every 6 h and at midnight.
		using SKPaint grid = new() { StrokeWidth = 1 };
		var firstHour = new DateTimeOffset(Start.Year, Start.Month, Start.Day, Start.Hour, 0, 0, Start.Offset).AddHours(1);
		for (var t = firstHour; t < End; t = t.AddHours(1))
		{
			var local = t.ToLocalTime();
			grid.Color = ink.WithAlpha((byte)(local.Hour == 0 ? 46 : local.Hour % 6 == 0 ? 24 : 10));
			var x = (float)Math.Round(XFor(t, w)) + 0.5f;
			canvas.DrawLine(x, 0, x, h, grid);
		}

		var laneHeight = Math.Max(2, LanePitch - (IsCompact ? 1 : 5));
		var total = LanePitch * Lanes.Count;
		var top = IsCompact ? (h - total) / 2 : 0;
		for (var i = 0; i < Lanes.Count; i++)
		{
			DrawLane(canvas, Lanes[i], w, top + i * LanePitch, laneHeight, ink);
		}

		if (HistoryStart is { } historyStart)
		{
			var x = (float)XFor(historyStart, w);
			using SKPaint veil = new() { Color = (IsDark ? new SKColor(0x11, 0x12, 0x15) : new SKColor(0xF4, 0xF2, 0xEE)).WithAlpha(190) };
			canvas.DrawRect(new SKRect(0, 0, x, h), veil);
			using SKPaint hatch = new() { Color = ink.WithAlpha(18), StrokeWidth = 1, IsAntialias = true };
			canvas.Save();
			canvas.ClipRect(new SKRect(0, 0, x, h));
			for (var d = -h; d < x; d += 6)
			{
				canvas.DrawLine(d, h, d + h, 0, hatch);
			}

			canvas.Restore();

			using SKPaint edge = new()
			{
				Color = ink.WithAlpha(110),
				StrokeWidth = 1,
				PathEffect = SKPathEffect.CreateDash([3, 3], 0),
			};
			canvas.DrawLine(x + 0.5f, 0, x + 0.5f, h, edge);
		}

		return recorder.EndRecording();
	}

	private void DrawLane(SKCanvas canvas, TimelineLane lane, float w, float y, float height, SKColor ink)
	{
		var radius = Math.Min(height / 2, 4);
		using SKPaint track = new() { IsAntialias = true, Color = ink.WithAlpha((byte)(IsDark ? 12 : 10)) };
		canvas.DrawRoundRect(new SKRect(0, y, w, y + height), radius, radius, track);

		using SKPaint bloom = new() { IsAntialias = true, MaskFilter = IsCompact ? null : SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3) };
		using SKPaint bar = new() { IsAntialias = true };
		foreach (var segment in lane.Glow)
		{
			var x1 = (float)XFor(segment.Start, w);
			var x2 = Math.Max(x1 + 2, (float)XFor(segment.End, w));
			var color = new SKColor(segment.Color.R, segment.Color.G, segment.Color.B);
			var alpha = 0.4 + 0.6 * segment.Intensity;
			var rect = new SKRect(x1, y, x2, y + height);
			if (IsDark && !IsCompact)
			{
				bloom.Color = color.WithAlpha((byte)(90 * alpha));
				canvas.DrawRoundRect(rect, radius, radius, bloom);
			}

			bar.Color = color.WithAlpha((byte)(255 * alpha));
			canvas.DrawRoundRect(rect, radius, radius, bar);
		}

		if (IsCompact)
		{
			return;
		}

		if (lane.Temperature.Count > 1)
		{
			var min = lane.Temperature.Min(p => p.Value);
			var max = lane.Temperature.Max(p => p.Value);
			var range = Math.Max(1, max - min);
			using SKPathBuilder builder = new();
			var lastY = 0f;
			for (var i = 0; i < lane.Temperature.Count; i++)
			{
				var (time, value) = lane.Temperature[i];
				var px = (float)XFor(time, w);
				var py = y + height - 1.5f - (float)((value - min) / range) * (height - 3);
				if (i == 0)
				{
					builder.MoveTo(px, py);
				}
				else
				{
					builder.LineTo(px, lastY);
					builder.LineTo(px, py);
				}

				lastY = py;
			}

			builder.LineTo(w, lastY);
			using var path = builder.Detach();
			using SKPaint line = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = ink.WithAlpha(55) };
			canvas.DrawPath(path, line);
		}

		using SKPaint motion = new() { IsAntialias = true, Color = ink.WithAlpha((byte)(IsDark ? 150 : 120)) };
		foreach (var tick in lane.MotionTicks)
		{
			canvas.DrawCircle((float)XFor(tick, w), y + height / 2, Math.Min(1.8f, height / 4), motion);
		}

		using SKPaint open = new() { IsAntialias = true, StrokeWidth = 1.5f, StrokeCap = SKStrokeCap.Round, Color = new SKColor(0x7F, 0xB2, 0xFF, 220) };
		foreach (var tick in lane.OpenTicks)
		{
			var x = (float)XFor(tick, w);
			canvas.DrawLine(x, y + 1, x, y + height - 1, open);
		}
	}

	private void DrawPlayhead(SKCanvas canvas, float w, float h)
	{
		if (Playhead is not { } playhead)
		{
			using SKPaint live = new() { IsAntialias = true, Color = new SKColor(0x3D, 0xD6, 0x8C) };
			canvas.DrawRect(new SKRect(w - 2, 0, w, h), live);
			return;
		}

		var x = (float)XFor(playhead, w);
		using SKPaint future = new() { Color = (IsDark ? new SKColor(0x11, 0x12, 0x15) : new SKColor(0xF4, 0xF2, 0xEE)).WithAlpha(150) };
		canvas.DrawRect(new SKRect(x, 0, w, h), future);

		var amber = new SKColor(0xF5, 0xA5, 0x24);
		using SKPaint glow = new() { IsAntialias = true, Color = amber.WithAlpha(90), StrokeWidth = 6, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3) };
		canvas.DrawLine(x, 0, x, h, glow);
		using SKPaint line = new() { IsAntialias = true, Color = amber, StrokeWidth = 2 };
		canvas.DrawLine(x, 0, x, h, line);
		if (!IsCompact)
		{
			using SKPaint knob = new() { IsAntialias = true, Color = amber };
			canvas.DrawCircle(x, 4, 4, knob);
		}
	}
}

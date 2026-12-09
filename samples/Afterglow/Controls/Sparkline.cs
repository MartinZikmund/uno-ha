using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Afterglow.Controls;

/// <summary>
/// A small smoothed line with a fading fill; points are (0-1 position in time, value).
/// </summary>
public sealed class Sparkline : SKCanvasElement
{
	public static readonly DependencyProperty PointsProperty =
		DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<Point>), typeof(Sparkline), new PropertyMetadata(null, (d, _) => ((Sparkline)d).Invalidate()));

	public IReadOnlyList<Point>? Points
	{
		get => (IReadOnlyList<Point>?)GetValue(PointsProperty);
		set => SetValue(PointsProperty, value);
	}

	public Windows.UI.Color LineColor { get; set; } = Windows.UI.Color.FromArgb(255, 255, 170, 80);

	protected override void RenderOverride(SKCanvas canvas, Size area)
	{
		var points = Points;
		var w = (float)area.Width;
		var h = (float)area.Height;
		if (points is null || points.Count < 2 || w <= 0 || h <= 0)
		{
			return;
		}

		var min = points.Min(p => p.Y);
		var max = points.Max(p => p.Y);
		if (max - min < 0.5)
		{
			var mid = (max + min) / 2;
			min = mid - 0.25;
			max = mid + 0.25;
		}

		const float pad = 3;
		SKPoint Map(Point p) => new((float)(p.X * w), (float)(pad + (1 - (p.Y - min) / (max - min)) * (h - 2 * pad)));

		using SKPathBuilder builder = new();
		var previous = Map(points[0]);
		builder.MoveTo(previous);
		for (var i = 1; i < points.Count; i++)
		{
			var next = Map(points[i]);
			var midX = (previous.X + next.X) / 2;
			builder.CubicTo(midX, previous.Y, midX, next.Y, next.X, next.Y);
			previous = next;
		}

		using var line = builder.Snapshot();
		builder.LineTo(w, h);
		builder.LineTo(Map(points[0]).X, h);
		builder.Close();
		using var fill = builder.Detach();
		var color = new SKColor(LineColor.R, LineColor.G, LineColor.B);
		using SKPaint fillPaint = new()
		{
			IsAntialias = true,
			Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h), [color.WithAlpha(70), color.WithAlpha(0)], SKShaderTileMode.Clamp),
		};
		canvas.DrawPath(fill, fillPaint);

		using SKPaint stroke = new()
		{
			IsAntialias = true,
			Style = SKPaintStyle.Stroke,
			StrokeWidth = 1.5f,
			StrokeJoin = SKStrokeJoin.Round,
			Color = color,
		};
		canvas.DrawPath(line, stroke);

		using SKPaint dot = new() { IsAntialias = true, Color = color };
		canvas.DrawCircle(Map(points[^1]), 2.5f, dot);
	}
}

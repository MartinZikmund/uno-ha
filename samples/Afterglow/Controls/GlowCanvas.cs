using System.Diagnostics;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;

namespace Afterglow.Controls;

/// <summary>
/// The lit background of a room tile: a radial glow in the room's blended light color whose size and
/// strength follow the brightness. Cross-fades on change and draws a one-shot ripple on motion;
/// it only renders frames while one of those is running.
/// </summary>
public sealed class GlowCanvas : SKCanvasElement
{
	private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(300);
	private static readonly TimeSpan RippleDuration = TimeSpan.FromMilliseconds(1600);

	private readonly Stopwatch _clock = Stopwatch.StartNew();
	private Rgb _fromColor, _toColor;
	private double _fromIntensity, _toIntensity;
	private TimeSpan _fadeStart = TimeSpan.MinValue;
	private TimeSpan _rippleStart = TimeSpan.MinValue;
	private bool _rendering;
	private bool _isDark = true;

	public GlowCanvas()
	{
		Unloaded += (_, _) => StopFrames();
	}

	public bool IsDark
	{
		get => _isDark;
		set
		{
			_isDark = value;
			Invalidate();
		}
	}

	public float TileRadius { get; set; } = 16;

	public void SetGlow(Rgb color, double intensity, bool animate)
	{
		var (currentColor, currentIntensity) = Current(_clock.Elapsed);
		if (color == _toColor && intensity == _toIntensity)
		{
			return;
		}

		// Fading in from dark keeps the target hue; fading out keeps the old one.
		_fromColor = currentIntensity < 0.01 ? color : currentColor;
		_fromIntensity = currentIntensity;
		_toColor = intensity < 0.01 ? currentColor : color;
		_toIntensity = intensity;
		_fadeStart = animate ? _clock.Elapsed : TimeSpan.MinValue;
		if (animate)
		{
			StartFrames();
		}

		Invalidate();
	}

	public void Ripple()
	{
		_rippleStart = _clock.Elapsed;
		StartFrames();
	}

	protected override void RenderOverride(SKCanvas canvas, Size area)
	{
		var now = _clock.Elapsed;
		var w = (float)area.Width;
		var h = (float)area.Height;
		if (w <= 0 || h <= 0)
		{
			return;
		}

		var bounds = new SKRect(0, 0, w, h);
		using SKRoundRect shape = new(bounds, TileRadius);
		canvas.Save();
		canvas.ClipRoundRect(shape, SKClipOperation.Intersect, antialias: true);

		canvas.DrawColor(_isDark ? new SKColor(0x1A, 0x1B, 0x1F) : new SKColor(0xFF, 0xFF, 0xFF));

		var (color, intensity) = Current(now);
		if (intensity > 0.005)
		{
			DrawGlow(canvas, w, h, color, intensity);
		}

		if (_isDark)
		{
			// Keeps the bottom text readable over bright glows.
			using SKPaint shade = new()
			{
				Shader = SKShader.CreateLinearGradient(new SKPoint(0, h * 0.45f), new SKPoint(0, h), [new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 60)], SKShaderTileMode.Clamp),
			};
			canvas.DrawRect(bounds, shade);
		}

		DrawRipple(canvas, w, h, now, color, intensity);
		canvas.Restore();

		using SKPaint stroke = new()
		{
			IsAntialias = true,
			Style = SKPaintStyle.Stroke,
			StrokeWidth = 1,
			Color = Stroke(color, intensity),
		};
		canvas.DrawRoundRect(new SKRoundRect(new SKRect(0.5f, 0.5f, w - 0.5f, h - 0.5f), TileRadius - 0.5f), stroke);
	}

	private void DrawGlow(SKCanvas canvas, float w, float h, Rgb color, double intensity)
	{
		var strength = (float)(0.35 + 0.65 * intensity);
		var c = new SKColor(color.R, color.G, color.B);
		var center = new SKPoint(w * 0.3f, h * 0.32f);
		var reach = Math.Max(w, h) * (0.55f + 0.55f * (float)intensity);
		var alpha = _isDark ? 0.8f : 0.6f;

		// Screen on dark surfaces reads as light rather than paint.
		var blend = _isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver;

		// The whole room takes on a little of the light's color...
		using SKPaint ambient = new() { BlendMode = blend, Color = c.WithAlpha(A((_isDark ? 0.16f : 0.12f) * strength)) };
		canvas.DrawRect(new SKRect(0, 0, w, h), ambient);

		using SKPaint pool = new()
		{
			IsAntialias = true,
			BlendMode = blend,
			Shader = SKShader.CreateRadialGradient(
				center,
				reach,
				[c.WithAlpha(A(alpha * strength)), c.WithAlpha(A(alpha * 0.5f * strength)), c.WithAlpha(A(alpha * 0.16f * strength)), c.WithAlpha(0)],
				[0f, 0.35f, 0.72f, 1f],
				SKShaderTileMode.Clamp),
		};
		canvas.DrawRect(new SKRect(0, 0, w, h), pool);

		// ...with a hot, whiter core for bright rooms.
		var core = color.Lerp(new Rgb(255, 255, 255), _isDark ? 0.3 : 0.2);
		using SKPaint hot = new()
		{
			IsAntialias = true,
			BlendMode = blend,
			Shader = SKShader.CreateRadialGradient(
				center,
				Math.Min(w, h) * (0.35f + 0.35f * (float)intensity),
				[new SKColor(core.R, core.G, core.B, A((_isDark ? 0.45f : 0.35f) * (float)intensity)), new SKColor(core.R, core.G, core.B, 0)],
				SKShaderTileMode.Clamp),
		};
		canvas.DrawRect(new SKRect(0, 0, w, h), hot);
	}

	private void DrawRipple(SKCanvas canvas, float w, float h, TimeSpan now, Rgb color, double intensity)
	{
		if (_rippleStart == TimeSpan.MinValue)
		{
			return;
		}

		var t = (now - _rippleStart) / RippleDuration;
		if (t >= 1)
		{
			return;
		}

		var tint = intensity > 0.05 ? color.Lerp(new Rgb(255, 255, 255), 0.4) : _isDark ? new Rgb(220, 225, 255) : new Rgb(60, 70, 110);
		var center = new SKPoint(w * 0.5f, h * 0.5f);
		var max = MathF.Sqrt(w * w + h * h) * 0.6f;
		foreach (var delay in new[] { 0.0, 0.28 })
		{
			var p = Math.Clamp((t - delay) / (1 - 0.28), 0, 1);
			if (p is <= 0 or >= 1)
			{
				continue;
			}

			var eased = 1 - Math.Pow(1 - p, 3);
			using SKPaint ring = new()
			{
				IsAntialias = true,
				Style = SKPaintStyle.Stroke,
				StrokeWidth = (float)(2.5 * (1 - p) + 0.5),
				Color = new SKColor(tint.R, tint.G, tint.B, A((float)(0.55 * (1 - p)))),
			};
			canvas.DrawCircle(center, (float)(max * eased), ring);
		}
	}

	private SKColor Stroke(Rgb color, double intensity)
	{
		var neutral = _isDark ? new SKColor(255, 255, 255, 20) : new SKColor(0, 0, 0, 22);
		if (intensity < 0.01)
		{
			return neutral;
		}

		var a = (byte)Math.Round((_isDark ? 90 : 70) * intensity);
		return new SKColor(color.R, color.G, color.B, Math.Max(neutral.Alpha, a));
	}

	private (Rgb Color, double Intensity) Current(TimeSpan now)
	{
		if (_fadeStart == TimeSpan.MinValue)
		{
			return (_toColor, _toIntensity);
		}

		var t = Math.Clamp((now - _fadeStart) / FadeDuration, 0, 1);
		var eased = 1 - Math.Pow(1 - t, 3);
		return (_fromColor.Lerp(_toColor, eased), _fromIntensity + (_toIntensity - _fromIntensity) * eased);
	}

	private bool IsAnimating(TimeSpan now) =>
		(_fadeStart != TimeSpan.MinValue && now - _fadeStart < FadeDuration)
		|| (_rippleStart != TimeSpan.MinValue && now - _rippleStart < RippleDuration);

	private void StartFrames()
	{
		if (!_rendering)
		{
			_rendering = true;
			CompositionTarget.Rendering += OnRendering;
		}
	}

	private void StopFrames()
	{
		if (_rendering)
		{
			_rendering = false;
			CompositionTarget.Rendering -= OnRendering;
		}
	}

	private void OnRendering(object? sender, object e)
	{
		Invalidate();
		if (!IsAnimating(_clock.Elapsed))
		{
			StopFrames();
		}
	}

	private static byte A(float alpha) => (byte)Math.Clamp(Math.Round(alpha * 255), 0, 255);
}

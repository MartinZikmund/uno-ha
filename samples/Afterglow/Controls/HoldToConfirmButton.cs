using System.Diagnostics;
using System.Windows.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using Uno.WinUI.Graphics2DSK;
using Windows.Foundation;
using Windows.System;

namespace Afterglow.Controls;

/// <summary>
/// A button that only acts after being held for <see cref="HoldDuration"/>: a ring fills around it
/// while held and drains when released early. Clicks and taps do nothing.
/// </summary>
public sealed class HoldToConfirmButton : Button
{
	public static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(800);
	private static readonly TimeSpan DrainDuration = TimeSpan.FromMilliseconds(220);

	public static readonly DependencyProperty ConfirmCommandProperty =
		DependencyProperty.Register(nameof(ConfirmCommand), typeof(ICommand), typeof(HoldToConfirmButton), new PropertyMetadata(null));

	private readonly Stopwatch _clock = new();
	private HoldRing? _ring;
	private bool _holding;
	private bool _rendering;
	private double _progress;
	private double _progressAtStart;
	private TimeSpan _lastFrame;

	public HoldToConfirmButton()
	{
		AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => Begin()), handledEventsToo: true);
		AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => Release()), handledEventsToo: true);
		AddHandler(PointerCanceledEvent, new PointerEventHandler((_, _) => Release()), handledEventsToo: true);
		AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => Release()), handledEventsToo: true);
		AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);
		AddHandler(KeyUpEvent, new KeyEventHandler(OnKeyUp), handledEventsToo: true);
		IsEnabledChanged += (_, _) =>
		{
			if (!IsEnabled)
			{
				Release();
			}
		};
		Unloaded += (_, _) => StopFrames();
	}

	public ICommand? ConfirmCommand
	{
		get => (ICommand?)GetValue(ConfirmCommandProperty);
		set => SetValue(ConfirmCommandProperty, value);
	}

	/// <summary>Raised once the hold completes.</summary>
	public event EventHandler? Confirmed;

	protected override void OnApplyTemplate()
	{
		base.OnApplyTemplate();
		_ring = GetTemplateChild("PART_Ring") as HoldRing;
	}

	private void OnKeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is VirtualKey.Space or VirtualKey.Enter && !e.KeyStatus.WasKeyDown)
		{
			Begin();
		}
	}

	private void OnKeyUp(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is VirtualKey.Space or VirtualKey.Enter)
		{
			Release();
		}
	}

	private void Begin()
	{
		if (!IsEnabled || _holding)
		{
			return;
		}

		_holding = true;
		_progressAtStart = _progress;
		_clock.Restart();
		_lastFrame = TimeSpan.Zero;
		_ring?.Flash(0);
		StartFrames();
	}

	private void Release() => _holding = false;

	private void OnRendering(object? sender, object e)
	{
		var now = _clock.Elapsed;
		var delta = now - _lastFrame;
		_lastFrame = now;

		if (_holding)
		{
			_progress = Math.Min(1, _progressAtStart + now / HoldDuration);
			if (_progress >= 1)
			{
				_holding = false;
				_progress = 0;
				_ring?.Flash(1);
				Confirm();
			}
		}
		else
		{
			_progress = Math.Max(0, _progress - delta / DrainDuration);
		}

		if (_ring is not null)
		{
			_ring.Progress = _progress;
			if (_ring.IsFlashing)
			{
				_ring.Invalidate();
			}
		}

		if (!_holding && _progress <= 0 && _ring is not { IsFlashing: true })
		{
			StopFrames();
		}
	}

	private void Confirm()
	{
		if (ConfirmCommand is { } command && command.CanExecute(null))
		{
			command.Execute(null);
		}

		Confirmed?.Invoke(this, EventArgs.Empty);
	}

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
}

/// <summary>
/// The progress ring around <see cref="HoldToConfirmButton"/>: a stroke that travels clockwise along
/// the pill's outline, plus a soft fill and a flash on completion.
/// </summary>
public sealed class HoldRing : SKCanvasElement
{
	private static readonly TimeSpan FlashDuration = TimeSpan.FromMilliseconds(500);
	private readonly Stopwatch _flash = new();
	private double _progress;

	public double Progress
	{
		get => _progress;
		set
		{
			if (_progress != value)
			{
				_progress = value;
				Invalidate();
			}
		}
	}

	public Windows.UI.Color Color { get; set; } = Windows.UI.Color.FromArgb(255, 255, 170, 80);

	public bool IsFlashing => _flash.IsRunning && _flash.Elapsed < FlashDuration;

	/// <summary>Strength 1 starts the completion flash, 0 cancels it.</summary>
	public void Flash(double strength)
	{
		if (strength > 0)
		{
			_flash.Restart();
		}
		else
		{
			_flash.Reset();
		}

		Invalidate();
	}

	protected override void RenderOverride(SKCanvas canvas, Size area)
	{
		var w = (float)area.Width;
		var h = (float)area.Height;
		if (w <= 4 || h <= 4)
		{
			return;
		}

		var color = new SKColor(Color.R, Color.G, Color.B);
		var radius = h / 2;
		var flash = IsFlashing ? 1 - _flash.Elapsed / FlashDuration : 0;

		if (_progress > 0 || flash > 0)
		{
			using SKPaint fill = new()
			{
				IsAntialias = true,
				Color = color.WithAlpha((byte)Math.Round(255 * Math.Max(0.16 * _progress, 0.4 * flash))),
			};
			canvas.DrawRoundRect(new SKRect(0, 0, w, h), radius, radius, fill);
		}

		if (_progress <= 0)
		{
			return;
		}

		const float inset = 1.5f;
		using SKPathBuilder builder = new();
		// Start at the top center so the ring fills clockwise from there.
		var r = radius - inset;
		builder.MoveTo(w / 2, inset);
		builder.LineTo(w - radius, inset);
		builder.ArcTo(new SKRect(w - inset - 2 * r, inset, w - inset, h - inset), -90, 180, false);
		builder.LineTo(radius, h - inset);
		builder.ArcTo(new SKRect(inset, inset, inset + 2 * r, h - inset), 90, 180, false);
		builder.Close();
		using var outline = builder.Detach();

		using SKPathMeasure measure = new(outline, false);
		using var segment = measure.GetSegment(0, (float)(measure.Length * _progress), true);
		using SKPaint glow = new()
		{
			IsAntialias = true,
			Style = SKPaintStyle.Stroke,
			StrokeWidth = 6,
			StrokeCap = SKStrokeCap.Round,
			Color = color.WithAlpha(70),
			MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3),
		};
		canvas.DrawPath(segment, glow);
		using SKPaint stroke = new()
		{
			IsAntialias = true,
			Style = SKPaintStyle.Stroke,
			StrokeWidth = 3,
			StrokeCap = SKStrokeCap.Round,
			Color = color,
		};
		canvas.DrawPath(segment, stroke);
	}
}

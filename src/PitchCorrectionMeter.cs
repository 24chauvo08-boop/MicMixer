using System;
using System.Windows;
using System.Windows.Media;

namespace MicMixer
{
	internal sealed class PitchCorrectionMeter : FrameworkElement
	{
		private double _cents;
		private bool _active;

		private static readonly Brush TroughBrush = Freeze(new SolidColorBrush(Color.FromRgb(14, 14, 16)));
		private static readonly Pen TroughPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)), 1.0));
		private static readonly Brush CenterTickBrush = Freeze(new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)));
		private static readonly Brush GreenBarBrush = Freeze(new SolidColorBrush(Color.FromRgb(76, 195, 138)));
		private static readonly Brush AmberBarBrush = Freeze(new SolidColorBrush(Color.FromRgb(224, 163, 58)));
		private static readonly Brush IdleDotBrush = Freeze(new SolidColorBrush(Color.FromRgb(52, 52, 58)));

		private static T Freeze<T>(T obj) where T : Freezable
		{
			if (obj.CanFreeze)
			{
				obj.Freeze();
			}
			return obj;
		}

		public PitchCorrectionMeter()
		{
			base.Height = 14.0;
			base.MinWidth = 96.0;
			base.SnapsToDevicePixels = true;
			base.UseLayoutRounding = true;
		}

		public void SetCorrection(float cents, bool active)
		{
			double clamped = Math.Max(-100.0, Math.Min(100.0, (double)cents));
			if (!active)
			{
				clamped = 0.0;
			}
			if (Math.Abs(clamped - _cents) > 0.4 || active != _active)
			{
				_cents = clamped;
				_active = active;
				InvalidateVisual();
			}
		}

		public void Reset()
		{
			if (_active || Math.Abs(_cents) > 0.1)
			{
				_cents = 0.0;
				_active = false;
				InvalidateVisual();
			}
		}

		protected override void OnRender(DrawingContext dc)
		{
			double w = base.ActualWidth;
			double h = base.ActualHeight;
			if (w <= 12.0 || h <= 6.0)
			{
				return;
			}

			dc.DrawRoundedRectangle(TroughBrush, TroughPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0), 3.0, 3.0);

			double padX = 4.0;
			double padY = 3.0;
			double innerW = w - padX * 2.0;
			double innerH = h - padY * 2.0;
			double centerX = padX + innerW * 0.5;

			// Center 0-cent hairline
			dc.DrawRectangle(CenterTickBrush, null, new Rect(Math.Round(centerX) - 0.5, 2.0, 1.0, h - 4.0));

			if (!_active)
			{
				dc.DrawRoundedRectangle(IdleDotBrush, null, new Rect(centerX - 2.0, padY + 1.0, 4.0, Math.Max(2.0, innerH - 2.0)), 1.5, 1.5);
				return;
			}

			double norm = _cents / 100.0; // -1..+1
			double maxBarW = (innerW * 0.5) - 2.0;
			double barW = Math.Abs(norm) * maxBarW;
			Brush barBrush = (Math.Abs(_cents) > 38.0) ? AmberBarBrush : GreenBarBrush;

			if (barW < 3.0)
			{
				// Locked closely onto pitch -> crisp centered green indicator
				dc.DrawRoundedRectangle(GreenBarBrush, null, new Rect(centerX - 2.5, padY, 5.0, innerH), 1.5, 1.5);
			}
			else if (norm > 0.0)
			{
				dc.DrawRoundedRectangle(barBrush, null, new Rect(centerX + 1.0, padY, barW, innerH), 1.5, 1.5);
			}
			else
			{
				dc.DrawRoundedRectangle(barBrush, null, new Rect(centerX - 1.0 - barW, padY, barW, innerH), 1.5, 1.5);
			}
		}
	}
}

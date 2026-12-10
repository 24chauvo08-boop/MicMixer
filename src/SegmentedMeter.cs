using System;
using System.Windows;
using System.Windows.Media;

namespace MicMixer
{
    /// <summary>
    /// Precision hardware-style segmented LED level meter with calibrated dB scale and peak-hold gravity decay.
    /// Supports both single-bar channel strips and dual-bar L/R stereo master bus display.
    /// </summary>
    internal sealed class SegmentedMeter : FrameworkElement
    {
        private readonly bool _isStereo;
        private readonly int _segmentCount;

        private double _normL;
        private double _normR;
        private double _peakL;
        private double _peakR;
        private int _peakHoldTicksL;
        private int _peakHoldTicksR;

        private static readonly Brush TroughBrush = Freeze(new SolidColorBrush(Color.FromRgb(14, 14, 16)));
        private static readonly Pen TroughPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)), 1.0));
        private static readonly Brush OffLedBrush = Freeze(new SolidColorBrush(Color.FromRgb(31, 31, 35)));

        private static readonly Brush GreenLedBrush = Freeze(new SolidColorBrush(Color.FromRgb(64, 174, 122)));
        private static readonly Brush AmberLedBrush = Freeze(new SolidColorBrush(Color.FromRgb(219, 158, 48)));
        private static readonly Brush RedLedBrush = Freeze(new SolidColorBrush(Color.FromRgb(224, 76, 76)));

        private static readonly Brush PeakGreenBrush = Freeze(new SolidColorBrush(Color.FromRgb(124, 212, 168)));
        private static readonly Brush PeakAmberBrush = Freeze(new SolidColorBrush(Color.FromRgb(240, 192, 98)));
        private static readonly Brush PeakRedBrush = Freeze(new SolidColorBrush(Color.FromRgb(242, 118, 118)));

        private static T Freeze<T>(T obj) where T : Freezable
        {
            if (obj.CanFreeze) obj.Freeze();
            return obj;
        }

        public SegmentedMeter(bool isStereo = false, int segmentCount = 40)
        {
            _isStereo = isStereo;
            _segmentCount = Math.Max(16, segmentCount);
            Height = isStereo ? 20 : 12;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
        }

        public static double LinearToDb(float linear)
        {
            if (linear <= 0.0005f) return -60.0;
            return 20.0 * Math.Log10(Math.Min(1.0, linear));
        }

        public static double LinearToNormalized(float linear)
        {
            if (linear <= 0.0005f) return 0.0;
            double db = 20.0 * Math.Log10(Math.Min(1.0, linear));
            double norm = (db + 48.0) / 48.0;
            return Math.Max(0.0, Math.Min(1.0, norm));
        }

        public void SetLevel(float linear)
        {
            SetStereoLevels(linear, linear);
        }

        public void SetStereoLevels(float linearL, float linearR)
        {
            double nL = LinearToNormalized(linearL);
            double nR = LinearToNormalized(linearR);

            UpdatePeak(nL, ref _peakL, ref _peakHoldTicksL);
            UpdatePeak(nR, ref _peakR, ref _peakHoldTicksR);

            if (Math.Abs(nL - _normL) > 0.002 || Math.Abs(nR - _normR) > 0.002 || _peakL > 0.002 || _peakR > 0.002)
            {
                _normL = nL;
                _normR = nR;
                InvalidateVisual();
            }
            else if (_normL != 0 || _normR != 0)
            {
                _normL = 0;
                _normR = 0;
                InvalidateVisual();
            }
        }

        public void Reset()
        {
            _normL = 0;
            _normR = 0;
            _peakL = 0;
            _peakR = 0;
            _peakHoldTicksL = 0;
            _peakHoldTicksR = 0;
            InvalidateVisual();
        }

        private static void UpdatePeak(double current, ref double peak, ref int holdTicks)
        {
            if (current >= peak)
            {
                peak = current;
                holdTicks = 18;
            }
            else if (holdTicks > 0)
            {
                holdTicks--;
            }
            else if (peak > 0)
            {
                peak = Math.Max(current, peak - 0.032);
                if (peak < 0.01) peak = 0;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 8 || h <= 4) return;

            dc.DrawRoundedRectangle(TroughBrush, TroughPen, new Rect(0.5, 0.5, w - 1, h - 1), 3, 3);

            double padX = 3;
            double padY = 3;
            double innerW = w - padX * 2;
            double innerH = h - padY * 2;
            if (innerW <= 8 || innerH <= 2) return;

            double gap = 2.0;
            double segW = (innerW - gap * (_segmentCount - 1)) / _segmentCount;
            if (segW < 1.5) segW = 1.5;

            if (_isStereo)
            {
                double rowGap = 2.0;
                double rowH = Math.Floor((innerH - rowGap) / 2.0);
                if (rowH < 2) rowH = 2;
                DrawRow(dc, padX, padY, segW, gap, rowH, _normL, _peakL);
                DrawRow(dc, padX, padY + rowH + rowGap, segW, gap, rowH, _normR, _peakR);
            }
            else
            {
                DrawRow(dc, padX, padY, segW, gap, innerH, _normL, _peakL);
            }
        }

        private void DrawRow(DrawingContext dc, double startX, double y, double segW, double gap, double rowH, double norm, double peak)
        {
            int litCount = (int)Math.Round(norm * _segmentCount);
            int peakIdx = peak > 0.015 ? Math.Min(_segmentCount - 1, (int)Math.Floor(peak * _segmentCount)) : -1;

            int amberStart = (int)Math.Floor(_segmentCount * 0.75);
            int redStart = (int)Math.Floor(_segmentCount * 0.92);

            for (int i = 0; i < _segmentCount; i++)
            {
                double x = startX + i * (segW + gap);
                Brush b;
                if (i < litCount)
                {
                    b = (i >= redStart) ? RedLedBrush : (i >= amberStart ? AmberLedBrush : GreenLedBrush);
                }
                else if (i == peakIdx)
                {
                    b = (i >= redStart) ? PeakRedBrush : (i >= amberStart ? PeakAmberBrush : PeakGreenBrush);
                }
                else
                {
                    b = OffLedBrush;
                }

                dc.DrawRoundedRectangle(b, null, new Rect(x, y, segW, rowH), 1, 1);
            }
        }
    }
}

using System;

namespace MicMixer
{
	internal sealed class AutoTuneProcessor
	{
		public static readonly string[] KeyNames = new string[]
		{
			"C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"
		};

		public static readonly string[] ScaleNames = new string[]
		{
			"Tự do (Chromatic)",
			"Trưởng (Major)",
			"Thứ (Minor)",
			"Thứ hòa âm (Harmonic Minor)",
			"Ngũ cung trưởng (Pentatonic Maj)",
			"Ngũ cung thứ (Pentatonic Min)",
			"Blues"
		};

		private static readonly int[][] ScaleIntervals = new int[][]
		{
			new int[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 },
			new int[] { 0, 2, 4, 5, 7, 9, 11 },
			new int[] { 0, 2, 3, 5, 7, 8, 10 },
			new int[] { 0, 2, 3, 5, 7, 8, 11 },
			new int[] { 0, 2, 4, 7, 9 },
			new int[] { 0, 3, 5, 7, 10 },
			new int[] { 0, 3, 5, 6, 7, 10 }
		};

		private struct Grain
		{
			public bool Active;
			public double ReadPos;
			public double ReadStep;
			public int Age;
			public int Duration;
		}

		private struct Biquad
		{
			public float B0, B1, B2, A1, A2;
			public float Z1L, Z2L, Z1R, Z2R;

			public void Process(ref float l, ref float r)
			{
				float outL = B0 * l + Z1L;
				Z1L = B1 * l - A1 * outL + Z2L;
				Z2L = B2 * l - A2 * outL;
				l = outL;

				float outR = B0 * r + Z1R;
				Z1R = B1 * r - A1 * outR + Z2R;
				Z2R = B2 * r - A2 * outR;
				r = outR;
			}

			public void ResetState()
			{
				Z1L = Z2L = Z1R = Z2R = 0f;
			}
		}

		// Real-time parameters (written from UI thread, read from audio thread)
		public volatile bool Enabled;
		public volatile int Key;                  // 0..11 (C..B)
		public volatile int ScaleIndex;           // 0..6
		public volatile float RetuneMs = 15f;     // 0..100 ms
		public volatile float Amount = 0.95f;     // 0..1 correction strength
		public volatile float Humanize = 0.20f;   // 0..1 vibrato / sustain preservation
		public volatile int TransposeSemitones;   // -12..+12
		public volatile float FormantShift = 0f;  // -0.30..+0.35 (-30% deep male .. +35% bright female)
		public volatile float Mix = 1.0f;         // 0..1 wet/dry

		// Live telemetry (written from audio thread, read from UI thread)
		public volatile bool IsVoiced;
		public volatile int DetectedMidiNote = -1;
		public volatile int TargetMidiNote = -1;
		public volatile float DetuneCents;
		public volatile float CorrectionCents;

		private readonly int _sampleRate;

		// Pitch detection (YIN) buffers & state
		private readonly int _tauMin;
		private readonly int _tauMax;
		private readonly int _yinWindow;
		private readonly int _analysisSize;
		private readonly int _hopSize;
		private readonly float[] _analysisRing;
		private readonly float[] _analysisFrame;
		private readonly float[] _yinDiff;
		private int _analysisWritePos;
		private int _hopCounter;

		// Sidechain bandpass filter state (for pitch detection & epoch peak picking)
		private float _hpPrevIn;
		private float _hpPrevOut;
		private readonly float _hpAlpha;
		private float _lpZ1;
		private float _lpZ2;
		private readonly float _lpB0;
		private readonly float _lpB1;
		private readonly float _lpB2;
		private readonly float _lpA1;
		private readonly float _lpA2;

		// Pitch tracking smoothing / anti-octave-jump state
		private readonly double[] _midiHistory = new double[3];
		private int _voicedStreak;
		private int _unvoicedFrames;
		private int _lastQuantizedMidi = -1;
		private int _sustainedNoteFrames;
		private float _detectedPeriod;
		private float _targetRatio = 1f;
		private float _currentRatio = 1f;
		private float _smoothedFormantRatio = 1f;
		private float _effectiveRetuneMs = 15f;
		private bool _isCurrentlyVoiced;

		// Circular input buffers (audio L/R + sidechain BP for phase-coherent epoch detection)
		private const int DelayBufSize = 8192;
		private const int DelayBufMask = DelayBufSize - 1;
		private readonly float[] _bufL = new float[DelayBufSize];
		private readonly float[] _bufR = new float[DelayBufSize];
		private readonly float[] _bufBp = new float[DelayBufSize];
		private int _writeIdx;

		// Pitch-Synchronous Overlap-Add (TD-PSOLA) grain pool for independent pitch + formant shifting
		private const int MaxGrains = 10;
		private readonly Grain[] _grains = new Grain[MaxGrains];
		private double _samplesUntilNextGrain;
		private long _lastEpochAbsIdx = -1L;
		private long _totalSamplesWritten;
		private uint _rngState = 0x12345678u;

		// Vocal tract timbre sculpting EQ (Chest Low-Shelf + Presence Peak + Air High-Shelf)
		private Biquad _eqLowShelf;
		private Biquad _eqPresence;
		private Biquad _eqAirShelf;
		private float _lastEqFormant = -999f;

		// Smooth click-free bypass envelope
		private float _enableFade;
		private readonly float _enableFadeStep;

		public AutoTuneProcessor(int sampleRate)
		{
			if (sampleRate < 8000 || sampleRate > 192000)
			{
				sampleRate = 48000;
			}
			_sampleRate = sampleRate;

			// Vocal pitch range: ~65 Hz (C2) to ~900 Hz (A5+)
			_tauMin = Math.Max(16, (int)(sampleRate / 900.0));
			_tauMax = Math.Max(_tauMin + 64, (int)(sampleRate / 65.0));
			_yinWindow = Math.Max(256, Math.Min(768, (int)(sampleRate * 0.011)));
			_analysisSize = _yinWindow + _tauMax + 4;
			_hopSize = Math.Max(128, (int)(sampleRate * 0.0053));

			_analysisRing = new float[_analysisSize];
			_analysisFrame = new float[_analysisSize];
			_yinDiff = new float[_tauMax + 2];

			// 1st-order HPF at ~65 Hz for sidechain DC/rumble rejection
			double rcHp = 1.0 / (2.0 * Math.PI * 65.0);
			double dt = 1.0 / sampleRate;
			_hpAlpha = (float)(rcHp / (rcHp + dt));

			// 2nd-order Butterworth LPF at ~1100 Hz for sidechain sibilance rejection
			double fc = Math.Min(1100.0, sampleRate * 0.22);
			double k = Math.Tan(Math.PI * fc / sampleRate);
			double norm = 1.0 / (1.0 + Math.Sqrt(2.0) * k + k * k);
			_lpB0 = (float)(k * k * norm);
			_lpB1 = (float)(2.0 * _lpB0);
			_lpB2 = _lpB0;
			_lpA1 = (float)(2.0 * (k * k - 1.0) * norm);
			_lpA2 = (float)((1.0 - Math.Sqrt(2.0) * k + k * k) * norm);

			_detectedPeriod = sampleRate / 180.0f;
			_enableFadeStep = 1.0f / Math.Max(1f, sampleRate * 0.012f);

			UpdateVocalEq(0f);
		}

		public void Reset()
		{
			Array.Clear(_analysisRing, 0, _analysisRing.Length);
			Array.Clear(_bufL, 0, _bufL.Length);
			Array.Clear(_bufR, 0, _bufR.Length);
			Array.Clear(_bufBp, 0, _bufBp.Length);
			for (int i = 0; i < MaxGrains; i++)
			{
				_grains[i].Active = false;
			}
			_analysisWritePos = 0;
			_hopCounter = 0;
			_hpPrevIn = 0f;
			_hpPrevOut = 0f;
			_lpZ1 = 0f;
			_lpZ2 = 0f;
			_voicedStreak = 0;
			_unvoicedFrames = 0;
			_lastQuantizedMidi = -1;
			_sustainedNoteFrames = 0;
			_detectedPeriod = _sampleRate / 180.0f;
			_targetRatio = 1f;
			_currentRatio = 1f;
			_smoothedFormantRatio = 1f;
			_isCurrentlyVoiced = false;
			_samplesUntilNextGrain = 0.0;
			_lastEpochAbsIdx = -1L;
			_eqLowShelf.ResetState();
			_eqPresence.ResetState();
			_eqAirShelf.ResetState();
			IsVoiced = false;
			DetectedMidiNote = -1;
			TargetMidiNote = -1;
			DetuneCents = 0f;
			CorrectionCents = 0f;
		}

		public static string FormatMidiNote(int midi)
		{
			if (midi < 0 || midi > 127)
			{
				return "--";
			}
			int note = midi % 12;
			int octave = (midi / 12) - 1;
			return KeyNames[note] + octave;
		}

		public void ProcessSample(ref float left, ref float right)
		{
			bool enabled = Enabled;
			float inL = left;
			float inR = right;

			// Always keep circular input & sidechain buffers warm for glitch-free toggling
			float mono = (inL + inR) * 0.5f;
			float hp = _hpAlpha * (_hpPrevOut + mono - _hpPrevIn);
			_hpPrevIn = mono;
			_hpPrevOut = hp;

			float bp = _lpB0 * hp + _lpZ1;
			_lpZ1 = _lpB1 * hp - _lpA1 * bp + _lpZ2;
			_lpZ2 = _lpB2 * hp - _lpA2 * bp;

			_bufL[_writeIdx] = inL;
			_bufR[_writeIdx] = inR;
			_bufBp[_writeIdx] = bp;
			_writeIdx = (_writeIdx + 1) & DelayBufMask;
			_totalSamplesWritten++;

			_analysisRing[_analysisWritePos] = bp;
			_analysisWritePos++;
			if (_analysisWritePos >= _analysisSize)
			{
				_analysisWritePos = 0;
			}

			if (enabled)
			{
				if (_enableFade < 1f)
				{
					_enableFade = Math.Min(1f, _enableFade + _enableFadeStep);
				}
			}
			else
			{
				if (_enableFade > 0f)
				{
					_enableFade = Math.Max(0f, _enableFade - _enableFadeStep);
				}
				else
				{
					IsVoiced = false;
					DetectedMidiNote = -1;
					TargetMidiNote = -1;
					DetuneCents = 0f;
					CorrectionCents = 0f;
					return;
				}
			}

			// 1. Periodic YIN pitch detection
			_hopCounter++;
			if (_hopCounter >= _hopSize)
			{
				_hopCounter = 0;
				AnalyzePitchFrame();
			}

			// 2. Smooth pitch ratio and independent formant ratio
			float retuneSec = Math.Max(0.0015f, _effectiveRetuneMs * 0.001f);
			float ratioCoeff = 1f - (float)Math.Exp(-1.0 / (_sampleRate * retuneSec));
			_currentRatio += (_targetRatio - _currentRatio) * ratioCoeff;
			if (_currentRatio < 0.5f) _currentRatio = 0.5f;
			if (_currentRatio > 2.25f) _currentRatio = 2.25f;

			float targetFormantShift = FormantShift;
			if (targetFormantShift < -0.30f) targetFormantShift = -0.30f;
			if (targetFormantShift > 0.35f) targetFormantShift = 0.35f;
			float targetFormantRatio = 1.0f + targetFormantShift;
			_smoothedFormantRatio += (targetFormantRatio - _smoothedFormantRatio) * 0.0025f;

			if (Math.Abs(targetFormantShift - _lastEqFormant) > 0.005f)
			{
				UpdateVocalEq(targetFormantShift);
			}

			// 3. Spawn pitch-synchronous TD-PSOLA grains spaced at output period P_out = P_0 / R_p
			_samplesUntilNextGrain -= 1.0;
			if (_samplesUntilNextGrain <= 0.0)
			{
				SpawnGrain();
			}

			// 4. Overlap-add active grains with exact Hann window normalization
			float sumL = 0f;
			float sumR = 0f;
			float sumW = 0f;

			for (int i = 0; i < MaxGrains; i++)
			{
				if (!_grains[i].Active)
				{
					continue;
				}
				int age = _grains[i].Age;
				int dur = _grains[i].Duration;
				if (age >= dur)
				{
					_grains[i].Active = false;
					continue;
				}

				double phase = (age + 0.5) / dur;
				float w = 0.5f - 0.5f * (float)Math.Cos(2.0 * Math.PI * phase);
				double rpos = _grains[i].ReadPos;
				float sL = ReadHermiteAt(_bufL, rpos);
				float sR = ReadHermiteAt(_bufR, rpos);

				sumL += sL * w;
				sumR += sR * w;
				sumW += w;

				_grains[i].ReadPos = rpos + _grains[i].ReadStep;
				_grains[i].Age = age + 1;
				if (_grains[i].Age >= dur)
				{
					_grains[i].Active = false;
				}
			}

			float wetL;
			float wetR;
			if (sumW > 0.05f)
			{
				float invW = 1.0f / sumW;
				wetL = sumL * invW;
				wetR = sumR * invW;
			}
			else
			{
				wetL = inL;
				wetR = inR;
			}

			// 5. Apply vocal-tract timbre EQ when formant shifting (e.g., female chest-trim + airy presence)
			if (Math.Abs(_lastEqFormant) > 0.01f)
			{
				_eqLowShelf.Process(ref wetL, ref wetR);
				_eqPresence.Process(ref wetL, ref wetR);
				_eqAirShelf.Process(ref wetL, ref wetR);
			}

			if (float.IsNaN(wetL) || float.IsInfinity(wetL)) wetL = inL;
			if (float.IsNaN(wetR) || float.IsInfinity(wetR)) wetR = inR;

			// 6. Dry/Wet + smooth bypass blend
			float mix = Mix;
			if (mix < 0f) mix = 0f;
			if (mix > 1f) mix = 1f;
			float wetGain = _enableFade * mix;
			float dryGain = 1.0f - wetGain;

			left = inL * dryGain + wetL * wetGain;
			right = inR * dryGain + wetR * wetGain;
		}

		private void SpawnGrain()
		{
			float period = _detectedPeriod;
			if (period < _tauMin || period > _tauMax)
			{
				period = _sampleRate / 180.0f;
			}

			double pitchRatio = _currentRatio;
			double formantRatio = _smoothedFormantRatio;

			double tOut;
			double readStep;
			if (_isCurrentlyVoiced)
			{
				// Voiced speech/singing: space grains at exact target pitch period P_0 / R_p,
				// read inside each grain at independent formant ratio R_f!
				tOut = period / pitchRatio;
				readStep = formantRatio;
			}
			else
			{
				// Unvoiced consonants/breath: slight jitter avoids metallic buzzing, gentle formant tilt
				double baseUnvoiced = _sampleRate / 170.0;
				double jitter = 0.88 + 0.24 * NextRandom01();
				tOut = baseUnvoiced * jitter;
				readStep = 1.0 + (formantRatio - 1.0) * 0.45;
			}

			if (tOut < 24.0) tOut = 24.0;
			if (tOut > 1200.0) tOut = 1200.0;

			// Grain output duration: natural 2 * P_0 / R_f, guaranteed >= 2.05 * tOut so at least 2 grains always overlap
			double naturalDur = (2.0 * period) / readStep;
			double minOverlapDur = 2.05 * tOut;
			double dur = Math.Max(naturalDur, minOverlapDur);
			if (dur < 64.0) dur = 64.0;
			if (dur > 2400.0) dur = 2400.0;

			int durInt = (int)Math.Round(dur);
			double halfInSpan = 0.5 * durInt * readStep;

			// Minimum causal lookback so the grain never reads past _writeIdx even at the end of its lifetime!
			// At age = durInt, readPos reaches center + halfInSpan while _writeIdx advances by durInt.
			// Therefore: center + halfInSpan <= writeIdx_now + durInt - 8  =>  lookback >= max(halfInSpan - durInt, 0) + 12.
			// Also center >= halfInSpan in history so start of grain is valid; and for clean epoch search we look back >= period + 12.
			double futureAdvanceNeeded = Math.Max(0.0, halfInSpan - durInt) + 16.0;
			double baseLookback = Math.Max(period + 16.0, futureAdvanceNeeded);
			if (baseLookback > DelayBufSize - halfInSpan - 64.0)
			{
				baseLookback = Math.Max(32.0, DelayBufSize - halfInSpan - 64.0);
			}

			int centerIdx;
			if (_isCurrentlyVoiced)
			{
				centerIdx = FindPhaseLockedEpoch(period, baseLookback);
			}
			else
			{
				centerIdx = (_writeIdx - 1 - (int)Math.Round(baseLookback)) & DelayBufMask;
			}

			double startPos = centerIdx - halfInSpan;
			while (startPos < 0.0) startPos += DelayBufSize;
			while (startPos >= DelayBufSize) startPos -= DelayBufSize;

			// Allocate a free grain slot (or recycle oldest if pool is full)
			int slot = -1;
			int oldestAge = -1;
			int oldestSlot = 0;
			for (int i = 0; i < MaxGrains; i++)
			{
				if (!_grains[i].Active)
				{
					slot = i;
					break;
				}
				if (_grains[i].Age > oldestAge)
				{
					oldestAge = _grains[i].Age;
					oldestSlot = i;
				}
			}
			if (slot < 0)
			{
				slot = oldestSlot;
			}

			_grains[slot].Active = true;
			_grains[slot].ReadPos = startPos;
			_grains[slot].ReadStep = readStep;
			_grains[slot].Age = 0;
			_grains[slot].Duration = durInt;

			_samplesUntilNextGrain += tOut;
			if (_samplesUntilNextGrain < 1.0)
			{
				_samplesUntilNextGrain = tOut;
			}
		}

		private int FindPhaseLockedEpoch(float period, double baseLookback)
		{
			int pInt = Math.Max(16, (int)Math.Round(period));
			int latestOffset = (int)Math.Round(baseLookback);
			int earliestOffset = latestOffset + pInt;

			// Prefer a peak coherent with the previous glottal epoch (separated by integer * period)
			long latestAbs = _totalSamplesWritten - 1 - latestOffset;
			long earliestAbs = _totalSamplesWritten - 1 - earliestOffset;

			if (_lastEpochAbsIdx > 0 && latestAbs - _lastEpochAbsIdx < pInt * 6)
			{
				// Project forward by integer multiples of period into [earliestAbs, latestAbs]
				double steps = Math.Round((latestAbs - 0.5 * pInt - _lastEpochAbsIdx) / period);
				long predicted = _lastEpochAbsIdx + (long)Math.Round(steps * period);
				if (predicted >= earliestAbs && predicted <= latestAbs)
				{
					// Refine peak within +-20% of period around predicted epoch
					int radius = Math.Max(6, (int)(period * 0.20f));
					long bestAbs = predicted;
					float bestVal = -1e9f;
					for (long pos = predicted - radius; pos <= predicted + radius; pos++)
					{
						if (pos < earliestAbs || pos > latestAbs) continue;
						int bufIdx = (int)(pos & DelayBufMask);
						float v = _bufBp[bufIdx];
						if (v > bestVal)
						{
							bestVal = v;
							bestAbs = pos;
						}
					}
					_lastEpochAbsIdx = bestAbs;
					return (int)(bestAbs & DelayBufMask);
				}
			}

			// Initial epoch acquisition: strongest positive peak in one full pitch period
			long bestAbsInit = latestAbs;
			float bestInitVal = -1e9f;
			for (long pos = earliestAbs; pos <= latestAbs; pos++)
			{
				int bufIdx = (int)(pos & DelayBufMask);
				float v = _bufBp[bufIdx];
				if (v > bestInitVal)
				{
					bestInitVal = v;
					bestAbsInit = pos;
				}
			}
			_lastEpochAbsIdx = bestAbsInit;
			return (int)(bestAbsInit & DelayBufMask);
		}

		private double NextRandom01()
		{
			uint x = _rngState;
			x ^= x << 13;
			x ^= x >> 17;
			x ^= x << 5;
			_rngState = x;
			return (x & 0xFFFFFFu) / 16777216.0;
		}

		private static float ReadHermiteAt(float[] buf, double pos)
		{
			int i0 = ((int)Math.Floor(pos)) & DelayBufMask;
			float frac = (float)(pos - Math.Floor(pos));

			float ym1 = buf[(i0 - 1) & DelayBufMask];
			float y0 = buf[i0];
			float y1 = buf[(i0 + 1) & DelayBufMask];
			float y2 = buf[(i0 + 2) & DelayBufMask];

			float c0 = y0;
			float c1 = 0.5f * (y1 - ym1);
			float c2 = ym1 - 2.5f * y0 + 2.0f * y1 - 0.5f * y2;
			float c3 = 0.5f * (y2 - ym1) + 1.5f * (y0 - y1);

			return ((c3 * frac + c2) * frac + c1) * frac + c0;
		}

		private void UpdateVocalEq(float formantShift)
		{
			_lastEqFormant = formantShift;

			// Scale EQ smoothly with formant shift:
			// Positive formant (female +0.20): trim boomy male chest (-4.2 dB @ 230 Hz), lift silky clarity (+2.4 dB @ 3.2 kHz, +2.4 dB @ 7.5 kHz)
			// Negative formant (deep male -0.15): warm chest (+3.0 dB @ 180 Hz), soften harsh treble (-1.8 dB @ 7 kHz)
			double norm = formantShift / 0.20;
			if (norm > 1.5) norm = 1.5;
			if (norm < -1.5) norm = -1.5;

			double lowGainDb = (norm >= 0.0) ? (-4.2 * norm) : (-3.5 * norm);
			double presGainDb = (norm >= 0.0) ? (2.2 * norm) : (1.0 * norm);
			double airGainDb = (norm >= 0.0) ? (2.4 * norm) : (2.0 * norm);

			SetLowShelf(ref _eqLowShelf, 230.0, lowGainDb, 0.707);
			SetPeaking(ref _eqPresence, 3200.0, presGainDb, 1.1);
			SetHighShelf(ref _eqAirShelf, 7500.0, airGainDb, 0.707);
		}

		private void SetLowShelf(ref Biquad q, double freq, double gainDb, double slopeQ)
		{
			double a = Math.Pow(10.0, gainDb / 40.0);
			double w0 = 2.0 * Math.PI * Math.Min(freq, _sampleRate * 0.42) / _sampleRate;
			double cosW = Math.Cos(w0);
			double sinW = Math.Sin(w0);
			double alpha = sinW / (2.0 * slopeQ);
			double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

			double b0 = a * ((a + 1.0) - (a - 1.0) * cosW + twoSqrtAAlpha);
			double b1 = 2.0 * a * ((a - 1.0) - (a + 1.0) * cosW);
			double b2 = a * ((a + 1.0) - (a - 1.0) * cosW - twoSqrtAAlpha);
			double a0 = (a + 1.0) + (a - 1.0) * cosW + twoSqrtAAlpha;
			double a1 = -2.0 * ((a - 1.0) + (a + 1.0) * cosW);
			double a2 = (a + 1.0) + (a - 1.0) * cosW - twoSqrtAAlpha;

			q.B0 = (float)(b0 / a0);
			q.B1 = (float)(b1 / a0);
			q.B2 = (float)(b2 / a0);
			q.A1 = (float)(a1 / a0);
			q.A2 = (float)(a2 / a0);
		}

		private void SetHighShelf(ref Biquad q, double freq, double gainDb, double slopeQ)
		{
			double a = Math.Pow(10.0, gainDb / 40.0);
			double w0 = 2.0 * Math.PI * Math.Min(freq, _sampleRate * 0.42) / _sampleRate;
			double cosW = Math.Cos(w0);
			double sinW = Math.Sin(w0);
			double alpha = sinW / (2.0 * slopeQ);
			double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

			double b0 = a * ((a + 1.0) + (a - 1.0) * cosW + twoSqrtAAlpha);
			double b1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cosW);
			double b2 = a * ((a + 1.0) + (a - 1.0) * cosW - twoSqrtAAlpha);
			double a0 = (a + 1.0) - (a - 1.0) * cosW + twoSqrtAAlpha;
			double a1 = 2.0 * ((a - 1.0) - (a + 1.0) * cosW);
			double a2 = (a + 1.0) - (a - 1.0) * cosW - twoSqrtAAlpha;

			q.B0 = (float)(b0 / a0);
			q.B1 = (float)(b1 / a0);
			q.B2 = (float)(b2 / a0);
			q.A1 = (float)(a1 / a0);
			q.A2 = (float)(a2 / a0);
		}

		private void SetPeaking(ref Biquad q, double freq, double gainDb, double qVal)
		{
			double a = Math.Pow(10.0, gainDb / 40.0);
			double w0 = 2.0 * Math.PI * Math.Min(freq, _sampleRate * 0.42) / _sampleRate;
			double cosW = Math.Cos(w0);
			double sinW = Math.Sin(w0);
			double alpha = sinW / (2.0 * qVal);

			double b0 = 1.0 + alpha * a;
			double b1 = -2.0 * cosW;
			double b2 = 1.0 - alpha * a;
			double a0 = 1.0 + alpha / a;
			double a1 = -2.0 * cosW;
			double a2 = 1.0 - alpha / a;

			q.B0 = (float)(b0 / a0);
			q.B1 = (float)(b1 / a0);
			q.B2 = (float)(b2 / a0);
			q.A1 = (float)(a1 / a0);
			q.A2 = (float)(a2 / a0);
		}

		private void AnalyzePitchFrame()
		{
			int firstLen = _analysisSize - _analysisWritePos;
			Array.Copy(_analysisRing, _analysisWritePos, _analysisFrame, 0, firstLen);
			if (_analysisWritePos > 0)
			{
				Array.Copy(_analysisRing, 0, _analysisFrame, firstLen, _analysisWritePos);
			}

			int startIdx = _analysisSize - _yinWindow - _tauMax;
			if (startIdx < 0) startIdx = 0;

			double sumSq = 0.0;
			for (int i = 0; i < _yinWindow; i++)
			{
				float s = _analysisFrame[startIdx + i];
				sumSq += s * s;
			}
			float rms = (float)Math.Sqrt(sumSq / _yinWindow);

			float transposeRatio = (float)Math.Pow(2.0, TransposeSemitones / 12.0);

			if (rms < 0.0055f)
			{
				HandleUnvoiced(transposeRatio);
				return;
			}

			_yinDiff[0] = 1.0f;
			double runningSum = 0.0;
			int bestTau = -1;
			float bestVal = 1.0f;
			int globalMinTau = _tauMin;
			float globalMinVal = 1.0f;

			int innerStep = (_sampleRate >= 44100) ? 2 : 1;

			for (int tau = 1; tau <= _tauMax; tau++)
			{
				double diff = 0.0;
				for (int j = 0; j < _yinWindow; j += innerStep)
				{
					float d = _analysisFrame[startIdx + j] - _analysisFrame[startIdx + j + tau];
					diff += d * d;
				}
				runningSum += diff;
				float cmndf = (runningSum > 1e-12) ? (float)(diff * tau / runningSum) : 1.0f;
				_yinDiff[tau] = cmndf;

				if (tau >= _tauMin && cmndf < globalMinVal)
				{
					globalMinVal = cmndf;
					globalMinTau = tau;
				}
			}

			const float strictThreshold = 0.16f;
			for (int tau = _tauMin; tau < _tauMax; tau++)
			{
				if (_yinDiff[tau] < strictThreshold)
				{
					while (tau + 1 < _tauMax && _yinDiff[tau + 1] < _yinDiff[tau])
					{
						tau++;
					}
					bestTau = tau;
					bestVal = _yinDiff[tau];
					break;
				}
			}

			if (bestTau < 0 && globalMinVal < 0.26f)
			{
				bestTau = globalMinTau;
				bestVal = globalMinVal;
			}

			if (bestTau < _tauMin || bestTau >= _tauMax || bestVal > 0.26f)
			{
				HandleUnvoiced(transposeRatio);
				return;
			}

			float refinedTau = bestTau;
			if (bestTau > 1 && bestTau < _tauMax)
			{
				float s0 = _yinDiff[bestTau - 1];
				float s1 = _yinDiff[bestTau];
				float s2 = _yinDiff[bestTau + 1];
				float denom = 2.0f * (2.0f * s1 - s2 - s0);
				if (Math.Abs(denom) > 1e-7f)
				{
					float delta = (s2 - s0) / denom;
					if (delta > -0.5f && delta < 0.5f)
					{
						refinedTau = bestTau + delta;
					}
				}
			}

			double detectedFreq = _sampleRate / refinedTau;
			if (detectedFreq < 65.0 || detectedFreq > 900.0)
			{
				HandleUnvoiced(transposeRatio);
				return;
			}

			double rawMidi = 69.0 + 12.0 * (Math.Log(detectedFreq / 440.0) / Math.Log(2.0));

			_midiHistory[0] = _midiHistory[1];
			_midiHistory[1] = _midiHistory[2];
			_midiHistory[2] = rawMidi;
			_voicedStreak++;
			_unvoicedFrames = 0;
			_isCurrentlyVoiced = true;

			double stableMidi = (_voicedStreak >= 3)
				? Median3(_midiHistory[0], _midiHistory[1], _midiHistory[2])
				: rawMidi;

			float stablePeriod = (float)(_sampleRate / (440.0 * Math.Pow(2.0, (stableMidi - 69.0) / 12.0)));
			_detectedPeriod = _detectedPeriod * 0.65f + stablePeriod * 0.35f;

			int key = Key % 12;
			if (key < 0) key += 12;
			int scaleIdx = ScaleIndex;
			if (scaleIdx < 0 || scaleIdx >= ScaleIntervals.Length) scaleIdx = 0;

			int quantizedMidi = QuantizeMidiToScale(stableMidi, key, scaleIdx, _lastQuantizedMidi);
			if (quantizedMidi == _lastQuantizedMidi)
			{
				_sustainedNoteFrames++;
			}
			else
			{
				_lastQuantizedMidi = quantizedMidi;
				_sustainedNoteFrames = 0;
			}

			float amount = Amount;
			if (amount < 0f) amount = 0f;
			if (amount > 1f) amount = 1f;

			float humanize = Humanize;
			if (humanize < 0f) humanize = 0f;
			if (humanize > 1f) humanize = 1f;

			double sustainSeconds = _sustainedNoteFrames * ((double)_hopSize / _sampleRate);
			double sustainFactor = 0.0;
			if (sustainSeconds > 0.14)
			{
				sustainFactor = Math.Min(1.0, (sustainSeconds - 0.14) / 0.25);
			}

			float baseRetune = Math.Max(0f, Math.Min(100f, RetuneMs));
			float mappedRetune = (baseRetune <= 1f) ? 1.5f : (1.5f + baseRetune * 1.48f);
			_effectiveRetuneMs = mappedRetune + (float)(humanize * sustainFactor * 95.0);

			double pitchDiffSemitones = (quantizedMidi - stableMidi) * amount;
			if (humanize > 0.01f && sustainFactor > 0.01 && Math.Abs(quantizedMidi - stableMidi) < 0.45)
			{
				pitchDiffSemitones *= (1.0 - humanize * sustainFactor * 0.45);
			}

			double totalShiftSemitones = pitchDiffSemitones + TransposeSemitones;
			float ratio = (float)Math.Pow(2.0, totalShiftSemitones / 12.0);
			if (ratio < 0.5f) ratio = 0.5f;
			if (ratio > 2.25f) ratio = 2.25f;
			_targetRatio = ratio;

			int nearestChromatic = (int)Math.Round(stableMidi);
			int targetDisplayMidi = (amount > 0.05f)
				? (quantizedMidi + TransposeSemitones)
				: (nearestChromatic + TransposeSemitones);

			IsVoiced = true;
			DetectedMidiNote = nearestChromatic;
			TargetMidiNote = Math.Max(0, Math.Min(127, targetDisplayMidi));
			DetuneCents = (float)((stableMidi - nearestChromatic) * 100.0);
			CorrectionCents = (float)(pitchDiffSemitones * 100.0);
		}

		private void HandleUnvoiced(float transposeRatio)
		{
			_unvoicedFrames++;
			_voicedStreak = 0;
			_sustainedNoteFrames = 0;

			if (_unvoicedFrames > 8)
			{
				_isCurrentlyVoiced = false;
				_targetRatio = Math.Max(0.5f, Math.Min(2.25f, transposeRatio));
				_effectiveRetuneMs = 35f;
				_lastQuantizedMidi = -1;
				IsVoiced = false;
				DetectedMidiNote = -1;
				TargetMidiNote = -1;
				DetuneCents = 0f;
				CorrectionCents = 0f;
			}
		}

		private static int QuantizeMidiToScale(double midi, int key, int scaleIndex, int prevMidi)
		{
			int[] intervals = ScaleIntervals[scaleIndex];
			int center = (int)Math.Round(midi);
			int bestNote = center;
			double bestDist = double.MaxValue;

			for (int candidate = center - 6; candidate <= center + 6; candidate++)
			{
				int rel = (candidate - key) % 12;
				if (rel < 0) rel += 12;

				bool inScale = false;
				for (int i = 0; i < intervals.Length; i++)
				{
					if (intervals[i] == rel)
					{
						inScale = true;
						break;
					}
				}
				if (!inScale) continue;

				double dist = Math.Abs(midi - candidate);
				if (candidate == prevMidi)
				{
					dist -= 0.15;
				}
				if (dist < bestDist)
				{
					bestDist = dist;
					bestNote = candidate;
				}
			}

			return bestNote;
		}

		private static double Median3(double a, double b, double c)
		{
			if (a > b) { double t = a; a = b; b = t; }
			if (b > c) { double t = b; b = c; c = t; }
			if (a > b) { double t = a; a = b; b = t; }
			return b;
		}
	}
}

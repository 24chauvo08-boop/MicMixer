using System;

namespace MicMixer
{
    /// <summary>
    /// Thread-safe stereo float32 ring buffer with clock-drift clamping and smooth fade-out on underrun.
    /// Keeps latency tightly bounded (~25-45ms) even across unsynchronized hardware/virtual audio clocks.
    /// </summary>
    internal sealed class StereoFloatRingBuffer
    {
        private readonly float[] _buffer;
        private readonly int _capacitySamples;
        private readonly int _maxBufferedSamples;
        private readonly int _targetBufferedSamples;
        private readonly object _sync = new object();

        private int _readPos;
        private int _writePos;
        private int _count;

        private float _lastL;
        private float _lastR;

        public StereoFloatRingBuffer(int sampleRate, int capacityMs = 240, int maxBufferedMs = 75, int targetBufferedMs = 30)
        {
            int capFrames = Math.Max(1024, (sampleRate * capacityMs) / 1000);
            _capacitySamples = capFrames * 2;
            _maxBufferedSamples = Math.Max(512, (sampleRate * maxBufferedMs) / 1000) * 2;
            _targetBufferedSamples = Math.Max(256, (sampleRate * targetBufferedMs) / 1000) * 2;
            _buffer = new float[_capacitySamples];
        }

        public int BufferedFrames
        {
            get { lock (_sync) return _count / 2; }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _readPos = 0;
                _writePos = 0;
                _count = 0;
                _lastL = 0f;
                _lastR = 0f;
            }
        }

        public void WriteStereo(float[] samples, int offset, int stereoSampleCount)
        {
            if (stereoSampleCount <= 0) return;

            lock (_sync)
            {
                if (stereoSampleCount >= _capacitySamples)
                {
                    offset += (stereoSampleCount - _capacitySamples);
                    stereoSampleCount = _capacitySamples;
                    _readPos = 0;
                    _writePos = 0;
                    _count = 0;
                }

                int overflow = (_count + stereoSampleCount) - _capacitySamples;
                if (overflow > 0)
                {
                    _readPos = (_readPos + overflow) % _capacitySamples;
                    _count -= overflow;
                }

                int firstPart = Math.Min(stereoSampleCount, _capacitySamples - _writePos);
                Array.Copy(samples, offset, _buffer, _writePos, firstPart);
                int remaining = stereoSampleCount - firstPart;
                if (remaining > 0)
                {
                    Array.Copy(samples, offset + firstPart, _buffer, 0, remaining);
                }

                _writePos = (_writePos + stereoSampleCount) % _capacitySamples;
                _count += stereoSampleCount;

                if (_count > _maxBufferedSamples)
                {
                    int drop = (_count - _targetBufferedSamples) & ~1;
                    if (drop > 0)
                    {
                        _readPos = (_readPos + drop) % _capacitySamples;
                        _count -= drop;
                    }
                }
            }
        }

        public int ReadStereo(float[] dst, int stereoSampleCount)
        {
            if (stereoSampleCount <= 0) return 0;

            int read;
            lock (_sync)
            {
                read = Math.Min(stereoSampleCount, _count) & ~1;
                if (read > 0)
                {
                    int firstPart = Math.Min(read, _capacitySamples - _readPos);
                    Array.Copy(_buffer, _readPos, dst, 0, firstPart);
                    int remaining = read - firstPart;
                    if (remaining > 0)
                    {
                        Array.Copy(_buffer, 0, dst, firstPart, remaining);
                    }
                    _readPos = (_readPos + read) % _capacitySamples;
                    _count -= read;

                    _lastL = dst[read - 2];
                    _lastR = dst[read - 1];
                }
            }

            if (read < stereoSampleCount)
            {
                int tailFrames = (stereoSampleCount - read) / 2;
                int rampFrames = Math.Min(tailFrames, 48);
                int idx = read;
                for (int f = 0; f < rampFrames; f++)
                {
                    float t = 1.0f - ((float)(f + 1) / rampFrames);
                    dst[idx++] = _lastL * t;
                    dst[idx++] = _lastR * t;
                }
                _lastL = 0f;
                _lastR = 0f;
                if (idx < stereoSampleCount)
                {
                    Array.Clear(dst, idx, stereoSampleCount - idx);
                }
            }

            return read / 2;
        }
    }
}

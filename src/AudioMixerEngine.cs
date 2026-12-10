using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace MicMixer
{
    internal sealed class MixerConfig
    {
        public string VirtualMicRenderDeviceId { get; set; }
        public string RealMicCaptureDeviceId { get; set; }
        public bool CaptureAllSystemAudio { get; set; }
        public List<uint> TargetAppPids { get; set; } = new List<uint>();
    }

    internal sealed class MixerStatusSnapshot
    {
        public bool IsRunning { get; set; }
        public int SampleRate { get; set; }
        public float AppMeter { get; set; }
        public float MicMeter { get; set; }
        public float OutputMeter { get; set; }
        public float OutputMeterL { get; set; }
        public float OutputMeterR { get; set; }
        public bool IsDuckingActive { get; set; }
        public bool IsClipping { get; set; }
        public int ActiveAppStreamCount { get; set; }
    }

    internal sealed class AudioMixerEngine : IDisposable
    {
        private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public int HResult;
            public IAudioClient Client;

            public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
            {
                try
                {
                    int hrRes;
                    object obj;
                    int hr = activateOperation.GetActivateResult(out hrRes, out obj);
                    HResult = (hr != 0) ? hr : hrRes;
                    Client = obj as IAudioClient;
                }
                catch (Exception ex)
                {
                    HResult = Marshal.GetHRForException(ex);
                }
                finally
                {
                    Done.Set();
                }
                return 0;
            }
        }

        private sealed class AppLoopbackStream : IDisposable
        {
            public readonly uint TargetPid;
            public readonly bool ExcludeMode;
            public readonly StereoFloatRingBuffer Ring;

            private readonly int _sampleRate;
            private readonly Action<string> _onError;
            private readonly Action<uint> _onProcessExited;
            private volatile bool _stopRequested;
            private Thread _thread;

            public AppLoopbackStream(uint targetPid, bool excludeMode, int sampleRate, Action<string> onError, Action<uint> onProcessExited)
            {
                TargetPid = targetPid;
                ExcludeMode = excludeMode;
                _sampleRate = sampleRate;
                _onError = onError;
                _onProcessExited = onProcessExited;
                Ring = new StereoFloatRingBuffer(sampleRate, capacityMs: 240, maxBufferedMs: 75, targetBufferedMs: 28);
            }

            public void Start()
            {
                _stopRequested = false;
                _thread = new Thread(RunLoop)
                {
                    Name = ExcludeMode ? "SystemLoopback" : ("AppLoopback_" + TargetPid),
                    IsBackground = true
                };
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Start();
            }

            public void Stop()
            {
                _stopRequested = true;
                var t = _thread;
                if (t != null && t.IsAlive)
                {
                    t.Join(1200);
                }
            }

            private void RunLoop()
            {
                uint taskIdx = 0;
                IntPtr avrtHandle = NativeMethods.AvSetMmThreadCharacteristicsW("Pro Audio", out taskIdx);
                IntPtr hEvent = IntPtr.Zero;
                IAudioClient client = null;
                IAudioCaptureClient capture = null;

                try
                {
                    client = ActivateProcessLoopbackClient(TargetPid, ExcludeMode, out int hrAct);
                    if (client == null || hrAct != 0)
                    {
                        _onError?.Invoke("Không thể thu âm ứng dụng (PID " + TargetPid + ", mã 0x" + hrAct.ToString("X8") + "). Hãy thử làm mới danh sách ứng dụng.");
                        return;
                    }

                    var wfx = new WAVEFORMATEX
                    {
                        wFormatTag = WasapiConstants.WAVE_FORMAT_IEEE_FLOAT,
                        nChannels = 2,
                        nSamplesPerSec = (uint)_sampleRate,
                        wBitsPerSample = 32,
                        nBlockAlign = 8,
                        nAvgBytesPerSec = (uint)(_sampleRate * 8),
                        cbSize = 0
                    };

                    IntPtr pWfx = Marshal.AllocCoTaskMem(Marshal.SizeOf(wfx));
                    int hrInit;
                    try
                    {
                        Marshal.StructureToPtr(wfx, pWfx, false);
                        uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK | WasapiConstants.AUDCLNT_STREAMFLAGS_EVENTCALLBACK;
                        hrInit = client.Initialize(AUDCLNT_SHAREMODE.SHARED, flags, 200000, 0, pWfx, IntPtr.Zero);
                        if (hrInit != 0)
                        {
                            hrInit = client.Initialize(AUDCLNT_SHAREMODE.SHARED, WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK, 200000, 0, pWfx, IntPtr.Zero);
                        }
                        else
                        {
                            hEvent = NativeMethods.CreateEvent(IntPtr.Zero, false, false, null);
                            if (hEvent != IntPtr.Zero)
                                client.SetEventHandle(hEvent);
                        }
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(pWfx);
                    }

                    if (hrInit != 0)
                    {
                        _onError?.Invoke("Khởi tạo thu âm ứng dụng thất bại (0x" + hrInit.ToString("X8") + ").");
                        return;
                    }

                    Guid iidCap = typeof(IAudioCaptureClient).GUID;
                    object capObj;
                    int hrSvc = client.GetService(ref iidCap, out capObj);
                    if (hrSvc != 0 || capObj == null)
                    {
                        _onError?.Invoke("Không lấy được dịch vụ thu âm ứng dụng (0x" + hrSvc.ToString("X8") + ").");
                        return;
                    }
                    capture = (IAudioCaptureClient)capObj;

                    int hrStart = client.Start();
                    if (hrStart != 0)
                    {
                        _onError?.Invoke("Không thể bắt đầu thu âm ứng dụng (0x" + hrStart.ToString("X8") + ").");
                        return;
                    }

                    float[] tempBuf = new float[4096];
                    var procCheckWatch = Stopwatch.StartNew();

                    while (!_stopRequested)
                    {
                        if (hEvent != IntPtr.Zero)
                            NativeMethods.WaitForSingleObject(hEvent, 20);
                        else
                            Thread.Sleep(8);

                        if (_stopRequested) break;

                        uint packetFrames;
                        while (!_stopRequested && capture.GetNextPacketSize(out packetFrames) == 0 && packetFrames > 0)
                        {
                            IntPtr dataPtr;
                            uint numFrames;
                            uint flags;
                            ulong devPos, qpc;
                            int hrGet = capture.GetBuffer(out dataPtr, out numFrames, out flags, out devPos, out qpc);
                            if (hrGet != 0) break;

                            try
                            {
                                int sampleCount = (int)numFrames * 2;
                                if (sampleCount > 0)
                                {
                                    if (tempBuf.Length < sampleCount)
                                        tempBuf = new float[sampleCount];

                                    if ((flags & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                                    {
                                        Array.Clear(tempBuf, 0, sampleCount);
                                    }
                                    else
                                    {
                                        Marshal.Copy(dataPtr, tempBuf, 0, sampleCount);
                                    }
                                    Ring.WriteStereo(tempBuf, 0, sampleCount);
                                }
                            }
                            finally
                            {
                                capture.ReleaseBuffer(numFrames);
                            }
                        }

                        if (!ExcludeMode && procCheckWatch.ElapsedMilliseconds > 1500)
                        {
                            procCheckWatch.Restart();
                            if (!IsProcessAlive(TargetPid))
                            {
                                _onProcessExited?.Invoke(TargetPid);
                                break;
                            }
                        }
                    }

                    client.Stop();
                }
                catch (Exception ex)
                {
                    if (!_stopRequested)
                        _onError?.Invoke("Lỗi luồng thu ứng dụng: " + ex.Message);
                }
                finally
                {
                    if (capture != null) try { Marshal.ReleaseComObject(capture); } catch { }
                    if (client != null) try { Marshal.ReleaseComObject(client); } catch { }
                    if (hEvent != IntPtr.Zero) NativeMethods.CloseHandle(hEvent);
                    if (avrtHandle != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(avrtHandle);
                }
            }

            private static bool IsProcessAlive(uint pid)
            {
                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                        return !p.HasExited;
                }
                catch
                {
                    return false;
                }
            }

            private static IAudioClient ActivateProcessLoopbackClient(uint targetPid, bool excludeMode, out int hresult)
            {
                var actParams = new AUDIOCLIENT_ACTIVATION_PARAMS
                {
                    ActivationType = WasapiConstants.AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
                    ProcessLoopbackParams = new AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
                    {
                        TargetProcessId = targetPid,
                        ProcessLoopbackMode = excludeMode
                            ? WasapiConstants.PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE
                            : WasapiConstants.PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
                    }
                };

                IntPtr pParams = Marshal.AllocCoTaskMem(Marshal.SizeOf(actParams));
                IntPtr pPv = IntPtr.Zero;
                IActivateAudioInterfaceAsyncOperation op = null;
                try
                {
                    Marshal.StructureToPtr(actParams, pParams, false);
                    var pv = new PROPVARIANT
                    {
                        vt = 65,
                        blobSize = (uint)Marshal.SizeOf(actParams),
                        blobData = pParams
                    };
                    pPv = Marshal.AllocCoTaskMem(Marshal.SizeOf(pv));
                    Marshal.StructureToPtr(pv, pPv, false);

                    var handler = new ActivationHandler();
                    Guid iidAC = typeof(IAudioClient).GUID;
                    int hr = NativeMethods.ActivateAudioInterfaceAsync(
                        WasapiConstants.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
                        ref iidAC,
                        pPv,
                        handler,
                        out op);
                    if (hr != 0)
                    {
                        hresult = hr;
                        return null;
                    }
                    if (!handler.Done.Wait(3000))
                    {
                        hresult = unchecked((int)0x800705B4);
                        return null;
                    }
                    hresult = handler.HResult;
                    return handler.Client;
                }
                finally
                {
                    if (op != null) try { Marshal.ReleaseComObject(op); } catch { }
                    if (pPv != IntPtr.Zero) Marshal.FreeCoTaskMem(pPv);
                    Marshal.FreeCoTaskMem(pParams);
                }
            }

            public void Dispose() => Stop();
        }

        public volatile float AppVolume = 0.85f;
        public volatile float MicVolume = 1.00f;
        public volatile bool AppMuted = false;
        public volatile bool MicMuted = false;
        public volatile bool AutoDuckEnabled = false;
        public volatile bool NoiseGateEnabled = false;
        public volatile bool ForceMonoMic = true;

        public event Action<string> StatusError;
        public event Action<uint> TargetAppExited;

        private volatile bool _isRunning;
        private volatile bool _stopRequested;
        private int _sampleRate = 48000;

        private volatile float _appMeter;
        private volatile float _micMeter;
        private volatile float _outMeter;
        private volatile float _outMeterL;
        private volatile float _outMeterR;
        private volatile bool _isDuckingActive;
        private volatile bool _isClipping;

        private Thread _renderThread;
        private Thread _micThread;
        private StereoFloatRingBuffer _micRing;

        private readonly object _appStreamsLock = new object();
        private readonly List<AppLoopbackStream> _appStreams = new List<AppLoopbackStream>();
        private MixerConfig _activeConfig;

        public bool IsRunning => _isRunning;
        public int SampleRate => _sampleRate;

        public MixerStatusSnapshot GetStatus()
        {
            int appCount;
            lock (_appStreamsLock) appCount = _appStreams.Count;
            return new MixerStatusSnapshot
            {
                IsRunning = _isRunning,
                SampleRate = _sampleRate,
                AppMeter = _appMeter,
                MicMeter = _micMeter,
                OutputMeter = _outMeter,
                OutputMeterL = _outMeterL,
                OutputMeterR = _outMeterR,
                IsDuckingActive = _isDuckingActive,
                IsClipping = _isClipping,
                ActiveAppStreamCount = appCount
            };
        }

        public void Start(MixerConfig config)
        {
            if (_isRunning) Stop();
            if (config == null || string.IsNullOrEmpty(config.VirtualMicRenderDeviceId))
                throw new InvalidOperationException("Chưa chọn thiết bị đầu ra Mic ảo.");

            _activeConfig = new MixerConfig
            {
                VirtualMicRenderDeviceId = config.VirtualMicRenderDeviceId,
                RealMicCaptureDeviceId = config.RealMicCaptureDeviceId,
                CaptureAllSystemAudio = config.CaptureAllSystemAudio,
                TargetAppPids = new List<uint>(config.TargetAppPids ?? new List<uint>())
            };

            _stopRequested = false;
            _appMeter = 0;
            _micMeter = 0;
            _outMeter = 0;
            _outMeterL = 0;
            _outMeterR = 0;
            _isDuckingActive = false;
            _isClipping = false;

            var readyEvent = new ManualResetEventSlim(false);
            string startupError = null;

            _renderThread = new Thread(() => RenderLoop(_activeConfig, readyEvent, err => startupError = err))
            {
                Name = "VirtualMicRender",
                IsBackground = true
            };
            _renderThread.SetApartmentState(ApartmentState.MTA);
            _renderThread.Start();

            if (!readyEvent.Wait(4000))
            {
                Stop();
                throw new TimeoutException("Hết thời gian chờ khởi động thiết bị Mic ảo.");
            }
            readyEvent.Dispose();

            if (!string.IsNullOrEmpty(startupError))
            {
                Stop();
                throw new InvalidOperationException(startupError);
            }

            _isRunning = true;
        }

        public void UpdateTargetApps(bool captureAllSystem, IEnumerable<uint> targetPids)
        {
            if (!_isRunning) return;
            var desiredPids = captureAllSystem
                ? new HashSet<uint>()
                : new HashSet<uint>(targetPids ?? Enumerable.Empty<uint>());

            lock (_appStreamsLock)
            {
                if (_activeConfig != null)
                {
                    _activeConfig.CaptureAllSystemAudio = captureAllSystem;
                    _activeConfig.TargetAppPids = desiredPids.ToList();
                }

                for (int i = _appStreams.Count - 1; i >= 0; i--)
                {
                    var s = _appStreams[i];
                    bool keep = captureAllSystem
                        ? s.ExcludeMode
                        : (!s.ExcludeMode && desiredPids.Contains(s.TargetPid));
                    if (!keep)
                    {
                        _appStreams.RemoveAt(i);
                        s.Stop();
                    }
                }

                if (captureAllSystem)
                {
                    if (!_appStreams.Any(s => s.ExcludeMode))
                    {
                        var sysStream = new AppLoopbackStream(
                            (uint)Process.GetCurrentProcess().Id,
                            excludeMode: true,
                            sampleRate: _sampleRate,
                            onError: msg => StatusError?.Invoke(msg),
                            onProcessExited: null);
                        _appStreams.Add(sysStream);
                        sysStream.Start();
                    }
                }
                else
                {
                    foreach (uint pid in desiredPids)
                    {
                        if (!_appStreams.Any(s => !s.ExcludeMode && s.TargetPid == pid))
                        {
                            var appStream = new AppLoopbackStream(
                                pid,
                                excludeMode: false,
                                sampleRate: _sampleRate,
                                onError: msg => StatusError?.Invoke(msg),
                                onProcessExited: exitedPid => HandleAppExited(exitedPid));
                            _appStreams.Add(appStream);
                            appStream.Start();
                        }
                    }
                }
            }
        }

        private void HandleAppExited(uint exitedPid)
        {
            lock (_appStreamsLock)
            {
                for (int i = _appStreams.Count - 1; i >= 0; i--)
                {
                    if (!_appStreams[i].ExcludeMode && _appStreams[i].TargetPid == exitedPid)
                    {
                        _appStreams.RemoveAt(i);
                    }
                }
            }
            TargetAppExited?.Invoke(exitedPid);
        }

        public void Stop()
        {
            _stopRequested = true;
            _isRunning = false;

            List<AppLoopbackStream> streamsToStop;
            lock (_appStreamsLock)
            {
                streamsToStop = new List<AppLoopbackStream>(_appStreams);
                _appStreams.Clear();
            }
            foreach (var s in streamsToStop)
            {
                try { s.Stop(); } catch { }
            }

            var mt = _micThread;
            if (mt != null && mt.IsAlive && mt != Thread.CurrentThread)
                mt.Join(1200);
            _micThread = null;

            var rt = _renderThread;
            if (rt != null && rt.IsAlive && rt != Thread.CurrentThread)
                rt.Join(1500);
            _renderThread = null;

            _appMeter = 0;
            _micMeter = 0;
            _outMeter = 0;
            _outMeterL = 0;
            _outMeterR = 0;
            _isDuckingActive = false;
            _isClipping = false;
        }

        private void RenderLoop(MixerConfig config, ManualResetEventSlim readyEvent, Action<string> reportStartupError)
        {
            NativeMethods.timeBeginPeriod(1);
            uint taskIdx = 0;
            IntPtr avrtHandle = NativeMethods.AvSetMmThreadCharacteristicsW("Pro Audio", out taskIdx);

            IMMDeviceEnumerator enumerator = null;
            IMMDevice renderDev = null;
            IAudioClient renderClient = null;
            IAudioRenderClient renderSvc = null;
            IntPtr hRenderEvent = IntPtr.Zero;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hrDev = enumerator.GetDevice(config.VirtualMicRenderDeviceId, out renderDev);
                if (hrDev != 0 || renderDev == null)
                {
                    reportStartupError("Không tìm thấy thiết bị Mic ảo đã chọn.");
                    readyEvent.Set();
                    return;
                }

                Guid iidAC = typeof(IAudioClient).GUID;
                object acObj;
                int hrAct = renderDev.Activate(ref iidAC, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out acObj);
                if (hrAct != 0 || acObj == null)
                {
                    reportStartupError("Không thể kích hoạt thiết bị đầu ra (0x" + hrAct.ToString("X8") + ").");
                    readyEvent.Set();
                    return;
                }
                renderClient = (IAudioClient)acObj;

                IntPtr pMixFmt;
                int hrFmt = renderClient.GetMixFormat(out pMixFmt);
                if (hrFmt != 0 || pMixFmt == IntPtr.Zero)
                {
                    reportStartupError("Không đọc được định dạng âm thanh đầu ra.");
                    readyEvent.Set();
                    return;
                }
                var nativeWfx = Marshal.PtrToStructure<WAVEFORMATEX>(pMixFmt);
                Marshal.FreeCoTaskMem(pMixFmt);

                int rate = (int)nativeWfx.nSamplesPerSec;
                if (rate < 8000 || rate > 192000) rate = 48000;
                _sampleRate = rate;

                var outWfx = new WAVEFORMATEX
                {
                    wFormatTag = WasapiConstants.WAVE_FORMAT_IEEE_FLOAT,
                    nChannels = 2,
                    nSamplesPerSec = (uint)rate,
                    wBitsPerSample = 32,
                    nBlockAlign = 8,
                    nAvgBytesPerSec = (uint)(rate * 8),
                    cbSize = 0
                };

                IntPtr pOutWfx = Marshal.AllocCoTaskMem(Marshal.SizeOf(outWfx));
                int hrInit;
                bool useEvent = false;
                try
                {
                    Marshal.StructureToPtr(outWfx, pOutWfx, false);
                    uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                                 WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                 WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                    hrInit = renderClient.Initialize(AUDCLNT_SHAREMODE.SHARED, flags, 400000, 0, pOutWfx, IntPtr.Zero);
                    if (hrInit == 0)
                    {
                        hRenderEvent = NativeMethods.CreateEvent(IntPtr.Zero, false, false, null);
                        if (hRenderEvent != IntPtr.Zero && renderClient.SetEventHandle(hRenderEvent) == 0)
                            useEvent = true;
                    }
                    else
                    {
                        uint fallbackFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                             WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                        hrInit = renderClient.Initialize(AUDCLNT_SHAREMODE.SHARED, fallbackFlags, 400000, 0, pOutWfx, IntPtr.Zero);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pOutWfx);
                }

                if (hrInit != 0)
                {
                    reportStartupError("Không thể khởi tạo thiết bị Mic ảo (0x" + hrInit.ToString("X8") + "). Hãy kiểm tra xem thiết bị có đang bị chế độ Exclusive chiếm dụng không.");
                    readyEvent.Set();
                    return;
                }

                Guid iidRC = typeof(IAudioRenderClient).GUID;
                object rcObj;
                int hrSvc = renderClient.GetService(ref iidRC, out rcObj);
                if (hrSvc != 0 || rcObj == null)
                {
                    reportStartupError("Không lấy được dịch vụ phát âm thanh (0x" + hrSvc.ToString("X8") + ").");
                    readyEvent.Set();
                    return;
                }
                renderSvc = (IAudioRenderClient)rcObj;

                uint bufferFrames;
                renderClient.GetBufferSize(out bufferFrames);

                IntPtr initPtr;
                if (renderSvc.GetBuffer(bufferFrames, out initPtr) == 0)
                {
                    renderSvc.ReleaseBuffer(bufferFrames, WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT);
                }

                _micRing = new StereoFloatRingBuffer(rate, capacityMs: 220, maxBufferedMs: 70, targetBufferedMs: 25);
                if (!string.IsNullOrEmpty(config.RealMicCaptureDeviceId))
                {
                    string micId = config.RealMicCaptureDeviceId;
                    _micThread = new Thread(() => MicCaptureLoop(micId, rate))
                    {
                        Name = "RealMicCapture",
                        IsBackground = true
                    };
                    _micThread.SetApartmentState(ApartmentState.MTA);
                    _micThread.Start();
                }

                lock (_appStreamsLock)
                {
                    if (config.CaptureAllSystemAudio)
                    {
                        var sysStream = new AppLoopbackStream(
                            (uint)Process.GetCurrentProcess().Id,
                            excludeMode: true,
                            sampleRate: rate,
                            onError: msg => StatusError?.Invoke(msg),
                            onProcessExited: null);
                        _appStreams.Add(sysStream);
                        sysStream.Start();
                    }
                    else
                    {
                        foreach (uint pid in config.TargetAppPids)
                        {
                            var appStream = new AppLoopbackStream(
                                pid,
                                excludeMode: false,
                                sampleRate: rate,
                                onError: msg => StatusError?.Invoke(msg),
                                onProcessExited: exitedPid => HandleAppExited(exitedPid));
                            _appStreams.Add(appStream);
                            appStream.Start();
                        }
                    }
                }

                int hrStart = renderClient.Start();
                if (hrStart != 0)
                {
                    reportStartupError("Không thể bắt đầu phát vào Mic ảo (0x" + hrStart.ToString("X8") + ").");
                    readyEvent.Set();
                    return;
                }

                readyEvent.Set();

                float[] appSumBuf = new float[bufferFrames * 2];
                float[] appTempBuf = new float[bufferFrames * 2];
                float[] micBuf = new float[bufferFrames * 2];
                float[] outBuf = new float[bufferFrames * 2];

                float curAppGain = AppMuted ? 0f : AppVolume;
                float curMicGain = MicMuted ? 0f : MicVolume;
                float gainSmoothCoeff = 1f - (float)Math.Exp(-1.0 / (rate * 0.010));

                bool gateOpen = false;
                int gateHoldSamples = 0;
                int gateHoldMax = (int)(rate * 0.22);
                float gateGain = 1f;
                float gateAttack = 1f - (float)Math.Exp(-1.0 / (rate * 0.004));
                float gateRelease = 1f - (float)Math.Exp(-1.0 / (rate * 0.120));

                float duckMult = 1f;
                int duckHoldSamples = 0;
                int duckHoldMax = (int)(rate * 0.45);
                float duckAttack = 1f - (float)Math.Exp(-1.0 / (rate * 0.025));
                float duckRelease = 1f - (float)Math.Exp(-1.0 / (rate * 0.500));

                float smoothAppPeak = 0f;
                float smoothMicPeak = 0f;
                float smoothOutPeakL = 0f;
                float smoothOutPeakR = 0f;

                while (!_stopRequested)
                {
                    if (useEvent)
                        NativeMethods.WaitForSingleObject(hRenderEvent, 15);
                    else
                        Thread.Sleep(6);

                    if (_stopRequested) break;

                    uint padding;
                    int hrPad = renderClient.GetCurrentPadding(out padding);
                    if (hrPad != 0)
                    {
                        if (hrPad == WasapiConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                            StatusError?.Invoke("Thiết bị Mic ảo đã bị ngắt kết nối hoặc thay đổi.");
                        break;
                    }

                    uint availFrames = bufferFrames - padding;
                    if (availFrames == 0) continue;

                    int sampleCount = (int)availFrames * 2;
                    if (outBuf.Length < sampleCount)
                    {
                        appSumBuf = new float[sampleCount];
                        appTempBuf = new float[sampleCount];
                        micBuf = new float[sampleCount];
                        outBuf = new float[sampleCount];
                    }

                    Array.Clear(appSumBuf, 0, sampleCount);
                    List<AppLoopbackStream> snapshotStreams;
                    lock (_appStreamsLock)
                    {
                        snapshotStreams = new List<AppLoopbackStream>(_appStreams);
                    }
                    for (int s = 0; s < snapshotStreams.Count; s++)
                    {
                        snapshotStreams[s].Ring.ReadStereo(appTempBuf, sampleCount);
                        for (int i = 0; i < sampleCount; i++)
                            appSumBuf[i] += appTempBuf[i];
                    }

                    if (_micRing != null)
                        _micRing.ReadStereo(micBuf, sampleCount);
                    else
                        Array.Clear(micBuf, 0, sampleCount);

                    float baseAppTarget = AppMuted ? 0f : Math.Max(0f, Math.Min(2.0f, AppVolume));
                    float baseMicTarget = MicMuted ? 0f : Math.Max(0f, Math.Min(2.0f, MicVolume));
                    bool useGate = NoiseGateEnabled;
                    bool useDuck = AutoDuckEnabled && !MicMuted;

                    float blockAppPeak = 0f;
                    float blockMicPeak = 0f;
                    float blockOutPeakL = 0f;
                    float blockOutPeakR = 0f;
                    bool clipped = false;

                    for (int f = 0; f < availFrames; f++)
                    {
                        int iL = f * 2;
                        int iR = iL + 1;

                        float mL = micBuf[iL];
                        float mR = micBuf[iR];
                        float mAbs = Math.Max(Math.Abs(mL), Math.Abs(mR));

                        if (useGate)
                        {
                            if (mAbs >= 0.014f)
                            {
                                gateOpen = true;
                                gateHoldSamples = gateHoldMax;
                            }
                            else if (gateOpen)
                            {
                                if (mAbs >= 0.008f)
                                {
                                    gateHoldSamples = gateHoldMax;
                                }
                                else if (gateHoldSamples > 0)
                                {
                                    gateHoldSamples--;
                                }
                                else
                                {
                                    gateOpen = false;
                                }
                            }
                            float gateTarget = gateOpen ? 1f : 0f;
                            gateGain += (gateTarget - gateGain) * (gateOpen ? gateAttack : gateRelease);
                            mL *= gateGain;
                            mR *= gateGain;
                        }
                        else
                        {
                            gateGain = 1f;
                        }

                        curMicGain += (baseMicTarget - curMicGain) * gainSmoothCoeff;
                        float micOutL = mL * curMicGain;
                        float micOutR = mR * curMicGain;
                        float micOutAbs = Math.Max(Math.Abs(micOutL), Math.Abs(micOutR));
                        if (micOutAbs > blockMicPeak) blockMicPeak = micOutAbs;

                        if (useDuck)
                        {
                            if (micOutAbs > 0.028f)
                            {
                                duckHoldSamples = duckHoldMax;
                            }
                            else if (duckHoldSamples > 0)
                            {
                                duckHoldSamples--;
                            }
                            float duckTarget = (duckHoldSamples > 0) ? 0.28f : 1.0f;
                            duckMult += (duckTarget - duckMult) * (duckTarget < duckMult ? duckAttack : duckRelease);
                        }
                        else
                        {
                            duckHoldSamples = 0;
                            duckMult += (1.0f - duckMult) * duckRelease;
                        }

                        float appTargetWithDuck = baseAppTarget * duckMult;
                        curAppGain += (appTargetWithDuck - curAppGain) * gainSmoothCoeff;
                        float appOutL = appSumBuf[iL] * curAppGain;
                        float appOutR = appSumBuf[iR] * curAppGain;
                        float appOutAbs = Math.Max(Math.Abs(appOutL), Math.Abs(appOutR));
                        if (appOutAbs > blockAppPeak) blockAppPeak = appOutAbs;

                        float rawL = appOutL + micOutL;
                        float rawR = appOutR + micOutR;
                        if (Math.Abs(rawL) > 0.96f || Math.Abs(rawR) > 0.96f) clipped = true;

                        float finL = SoftClip(rawL);
                        float finR = SoftClip(rawR);
                        outBuf[iL] = finL;
                        outBuf[iR] = finR;

                        float aL = Math.Abs(finL);
                        float aR = Math.Abs(finR);
                        if (aL > blockOutPeakL) blockOutPeakL = aL;
                        if (aR > blockOutPeakR) blockOutPeakR = aR;
                    }

                    IntPtr dstPtr;
                    int hrBuf = renderSvc.GetBuffer(availFrames, out dstPtr);
                    if (hrBuf == 0)
                    {
                        Marshal.Copy(outBuf, 0, dstPtr, sampleCount);
                        renderSvc.ReleaseBuffer(availFrames, 0);
                    }
                    else if (hrBuf == WasapiConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        StatusError?.Invoke("Thiết bị Mic ảo đã bị ngắt kết nối.");
                        break;
                    }

                    smoothAppPeak = blockAppPeak > smoothAppPeak ? blockAppPeak : (smoothAppPeak * 0.84f + blockAppPeak * 0.16f);
                    smoothMicPeak = blockMicPeak > smoothMicPeak ? blockMicPeak : (smoothMicPeak * 0.84f + blockMicPeak * 0.16f);
                    smoothOutPeakL = blockOutPeakL > smoothOutPeakL ? blockOutPeakL : (smoothOutPeakL * 0.84f + blockOutPeakL * 0.16f);
                    smoothOutPeakR = blockOutPeakR > smoothOutPeakR ? blockOutPeakR : (smoothOutPeakR * 0.84f + blockOutPeakR * 0.16f);

                    _appMeter = Math.Min(1f, smoothAppPeak);
                    _micMeter = Math.Min(1f, smoothMicPeak);
                    _outMeterL = Math.Min(1f, smoothOutPeakL);
                    _outMeterR = Math.Min(1f, smoothOutPeakR);
                    _outMeter = Math.Max(_outMeterL, _outMeterR);
                    _isDuckingActive = useDuck && duckMult < 0.85f;
                    _isClipping = clipped;
                }

                renderClient.Stop();
            }
            catch (Exception ex)
            {
                if (!readyEvent.IsSet)
                {
                    reportStartupError("Lỗi khởi động bộ trộn: " + ex.Message);
                    readyEvent.Set();
                }
                else if (!_stopRequested)
                {
                    StatusError?.Invoke("Lỗi bộ trộn âm thanh: " + ex.Message);
                }
            }
            finally
            {
                if (renderSvc != null) try { Marshal.ReleaseComObject(renderSvc); } catch { }
                if (renderClient != null) try { Marshal.ReleaseComObject(renderClient); } catch { }
                if (renderDev != null) try { Marshal.ReleaseComObject(renderDev); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
                if (hRenderEvent != IntPtr.Zero) NativeMethods.CloseHandle(hRenderEvent);
                if (avrtHandle != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(avrtHandle);
                NativeMethods.timeEndPeriod(1);
            }
        }

        private void MicCaptureLoop(string captureDeviceId, int targetSampleRate)
        {
            uint taskIdx = 0;
            IntPtr avrtHandle = NativeMethods.AvSetMmThreadCharacteristicsW("Pro Audio", out taskIdx);

            IMMDeviceEnumerator enumerator = null;
            IMMDevice capDev = null;
            IAudioClient capClient = null;
            IAudioCaptureClient capSvc = null;
            IntPtr hCapEvent = IntPtr.Zero;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDevice(captureDeviceId, out capDev) != 0 || capDev == null)
                {
                    StatusError?.Invoke("Không mở được Micro đã chọn.");
                    return;
                }

                Guid iidAC = typeof(IAudioClient).GUID;
                object acObj;
                if (capDev.Activate(ref iidAC, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out acObj) != 0 || acObj == null)
                {
                    StatusError?.Invoke("Không thể kích hoạt Micro đầu vào.");
                    return;
                }
                capClient = (IAudioClient)acObj;

                ushort nativeChannels = 1;
                IntPtr pNativeFmt;
                if (capClient.GetMixFormat(out pNativeFmt) == 0 && pNativeFmt != IntPtr.Zero)
                {
                    var nw = Marshal.PtrToStructure<WAVEFORMATEX>(pNativeFmt);
                    nativeChannels = nw.nChannels;
                    Marshal.FreeCoTaskMem(pNativeFmt);
                }

                ushort reqChannels = (nativeChannels == 1) ? (ushort)1 : (ushort)2;
                var reqWfx = new WAVEFORMATEX
                {
                    wFormatTag = WasapiConstants.WAVE_FORMAT_IEEE_FLOAT,
                    nChannels = reqChannels,
                    nSamplesPerSec = (uint)targetSampleRate,
                    wBitsPerSample = 32,
                    nBlockAlign = (ushort)(reqChannels * 4),
                    nAvgBytesPerSec = (uint)(targetSampleRate * reqChannels * 4),
                    cbSize = 0
                };

                IntPtr pReq = Marshal.AllocCoTaskMem(Marshal.SizeOf(reqWfx));
                int hrInit;
                bool useEvent = false;
                try
                {
                    Marshal.StructureToPtr(reqWfx, pReq, false);
                    uint flags = WasapiConstants.AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                                 WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                 WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                    hrInit = capClient.Initialize(AUDCLNT_SHAREMODE.SHARED, flags, 300000, 0, pReq, IntPtr.Zero);
                    if (hrInit == 0)
                    {
                        hCapEvent = NativeMethods.CreateEvent(IntPtr.Zero, false, false, null);
                        if (hCapEvent != IntPtr.Zero && capClient.SetEventHandle(hCapEvent) == 0)
                            useEvent = true;
                    }
                    else
                    {
                        uint fallbackFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                             WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                        hrInit = capClient.Initialize(AUDCLNT_SHAREMODE.SHARED, fallbackFlags, 300000, 0, pReq, IntPtr.Zero);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pReq);
                }

                if (hrInit != 0)
                {
                    StatusError?.Invoke("Không thể khởi tạo Micro đầu vào (0x" + hrInit.ToString("X8") + "). Hãy kiểm tra quyền truy cập Micro trong Windows Privacy.");
                    return;
                }

                Guid iidCC = typeof(IAudioCaptureClient).GUID;
                object ccObj;
                if (capClient.GetService(ref iidCC, out ccObj) != 0 || ccObj == null)
                {
                    StatusError?.Invoke("Không lấy được dịch vụ thu âm Micro.");
                    return;
                }
                capSvc = (IAudioCaptureClient)ccObj;

                if (capClient.Start() != 0)
                {
                    StatusError?.Invoke("Không thể bắt đầu thu Micro.");
                    return;
                }

                float[] rawBuf = new float[4096];
                float[] stereoBuf = new float[4096];
                float avgEnergyL = 0f;
                float avgEnergyR = 0f;

                while (!_stopRequested)
                {
                    if (useEvent)
                        NativeMethods.WaitForSingleObject(hCapEvent, 20);
                    else
                        Thread.Sleep(8);

                    if (_stopRequested) break;

                    uint pktFrames;
                    while (!_stopRequested && capSvc.GetNextPacketSize(out pktFrames) == 0 && pktFrames > 0)
                    {
                        IntPtr dataPtr;
                        uint numFrames, flags;
                        ulong devPos, qpc;
                        int hrGet = capSvc.GetBuffer(out dataPtr, out numFrames, out flags, out devPos, out qpc);
                        if (hrGet != 0)
                        {
                            if (hrGet == WasapiConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                            {
                                StatusError?.Invoke("Micro đầu vào đã bị ngắt kết nối.");
                                return;
                            }
                            break;
                        }

                        try
                        {
                            int stereoSamples = (int)numFrames * 2;
                            if (stereoSamples > 0)
                            {
                                int rawSamples = (int)numFrames * reqChannels;
                                if (rawBuf.Length < rawSamples) rawBuf = new float[rawSamples];
                                if (stereoBuf.Length < stereoSamples) stereoBuf = new float[stereoSamples];

                                if ((flags & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                                {
                                    Array.Clear(stereoBuf, 0, stereoSamples);
                                }
                                else
                                {
                                    Marshal.Copy(dataPtr, rawBuf, 0, rawSamples);
                                    if (reqChannels == 1)
                                    {
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            float s = rawBuf[f];
                                            stereoBuf[f * 2] = s;
                                            stereoBuf[f * 2 + 1] = s;
                                        }
                                    }
                                    else if (ForceMonoMic)
                                    {
                                        float pL = 0f, pR = 0f;
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            float aL = Math.Abs(rawBuf[f * 2]);
                                            float aR = Math.Abs(rawBuf[f * 2 + 1]);
                                            if (aL > pL) pL = aL;
                                            if (aR > pR) pR = aR;
                                        }
                                        avgEnergyL = avgEnergyL * 0.9f + pL * 0.1f;
                                        avgEnergyR = avgEnergyR * 0.9f + pR * 0.1f;
                                        bool singleSided = (avgEnergyL > 0.005f && avgEnergyR < avgEnergyL * 0.15f) ||
                                                           (avgEnergyR > 0.005f && avgEnergyL < avgEnergyR * 0.15f);
                                        float scale = singleSided ? 1.0f : 0.5f;
                                        for (int f = 0; f < numFrames; f++)
                                        {
                                            float mono = (rawBuf[f * 2] + rawBuf[f * 2 + 1]) * scale;
                                            stereoBuf[f * 2] = mono;
                                            stereoBuf[f * 2 + 1] = mono;
                                        }
                                    }
                                    else
                                    {
                                        Array.Copy(rawBuf, 0, stereoBuf, 0, stereoSamples);
                                    }
                                }
                                _micRing.WriteStereo(stereoBuf, 0, stereoSamples);
                            }
                        }
                        finally
                        {
                            capSvc.ReleaseBuffer(numFrames);
                        }
                    }
                }

                capClient.Stop();
            }
            catch (Exception ex)
            {
                if (!_stopRequested)
                    StatusError?.Invoke("Lỗi luồng Micro: " + ex.Message);
            }
            finally
            {
                if (capSvc != null) try { Marshal.ReleaseComObject(capSvc); } catch { }
                if (capClient != null) try { Marshal.ReleaseComObject(capClient); } catch { }
                if (capDev != null) try { Marshal.ReleaseComObject(capDev); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
                if (hCapEvent != IntPtr.Zero) NativeMethods.CloseHandle(hCapEvent);
                if (avrtHandle != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(avrtHandle);
            }
        }

        private static float SoftClip(float x)
        {
            float ax = Math.Abs(x);
            if (ax <= 0.85f) return x;
            float limited = 0.85f + 0.14f * (float)Math.Tanh((ax - 0.85f) / 0.14f);
            return x >= 0f ? limited : -limited;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}

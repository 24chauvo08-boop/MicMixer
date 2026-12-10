using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MicMixer
{
    internal sealed class AudioEndpointInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public EDataFlow Flow { get; set; }
        public bool IsDefault { get; set; }
        public bool IsVirtualCable { get; set; }
        public string PairedCaptureId { get; set; }
        public string PairedCaptureName { get; set; }
        public int PriorityScore { get; set; }

        public string DisplayLabel
        {
            get
            {
                if (IsVirtualCable)
                    return Name + " (Mic ảo)";
                return Name;
            }
        }

        public override string ToString() => DisplayLabel;
    }

    internal sealed class AppSourceItem : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _isSelected;

        public uint RootPid { get; set; }
        public string ProcessName { get; set; }
        public string WindowTitle { get; set; }
        public string ExePath { get; set; }
        public bool HasAudioSession { get; set; }
        public bool IsPlayingAudio { get; set; }
        public ImageSource Icon { get; set; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public string PrimaryTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(WindowTitle))
                    return WindowTitle;
                return FriendlyProcessName;
            }
        }

        public string FriendlyProcessName
        {
            get
            {
                string p = ProcessName ?? "";
                switch (p.ToLowerInvariant())
                {
                    case "chrome": return "Google Chrome";
                    case "msedge": return "Microsoft Edge";
                    case "firefox": return "Mozilla Firefox";
                    case "brave": return "Brave Browser";
                    case "browser":
                    case "coccoc": return "Cốc Cốc";
                    case "opera": return "Opera";
                    case "spotify": return "Spotify";
                    case "vlc": return "VLC Media Player";
                    case "discord": return "Discord";
                    case "zalo": return "Zalo";
                    case "telegram": return "Telegram";
                    default:
                        return p.Length > 0 ? char.ToUpper(p[0]) + p.Substring(1) : "Ứng dụng";
                }
            }
        }

        public string Subtitle
        {
            get
            {
                return (ProcessName ?? "app") + ".exe";
            }
        }

        public string StatusBadge => IsPlayingAudio ? "Đang phát" : (HasAudioSession ? "Có âm thanh" : "");
        public bool ShowPlayingBadge => IsPlayingAudio;
        public bool ShowSessionBadge => !IsPlayingAudio && HasAudioSession;

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class LoopbackTestResult
    {
        public bool Success { get; set; }
        public string MatchedCaptureName { get; set; }
        public float PeakDetected { get; set; }
        public string Message { get; set; }
    }

    internal static class AudioDeviceManager
    {
        private static readonly Dictionary<string, ImageSource> _iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static string GetDeviceFriendlyName(IMMDevice device)
        {
            if (device == null) return "(Không xác định)";
            IPropertyStore store;
            if (device.OpenPropertyStore(WasapiConstants.STGM_READ, out store) != 0 || store == null)
                return "(Không xác định)";

            try
            {
                PROPERTYKEY key = WasapiConstants.PKEY_Device_FriendlyName;
                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) == 0)
                {
                    try
                    {
                        if (pv.vt == 31 && pv.ptrVal != IntPtr.Zero)
                            return Marshal.PtrToStringUni(pv.ptrVal) ?? "(Không xác định)";
                    }
                    finally
                    {
                        NativeMethods.PropVariantClear(ref pv);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
            return "(Không xác định)";
        }

        public static void EnumerateDevices(out List<AudioEndpointInfo> renderDevices, out List<AudioEndpointInfo> captureDevices)
        {
            renderDevices = new List<AudioEndpointInfo>();
            captureDevices = new List<AudioEndpointInfo>();

            IMMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

                string defaultRenderId = GetDefaultDeviceId(enumerator, EDataFlow.eRender);
                string defaultCaptureId = GetDefaultDeviceId(enumerator, EDataFlow.eCapture);

                captureDevices = EnumerateFlow(enumerator, EDataFlow.eCapture, defaultCaptureId);
                renderDevices = EnumerateFlow(enumerator, EDataFlow.eRender, defaultRenderId);

                foreach (var r in renderDevices)
                {
                    ClassifyAndPairVirtualCable(r, captureDevices);
                }

                foreach (var c in captureDevices)
                {
                    if (LooksLikeVirtualCapture(c.Name) || renderDevices.Any(r => r.PairedCaptureId == c.Id))
                    {
                        c.IsVirtualCable = true;
                    }
                }

                renderDevices = renderDevices
                    .OrderByDescending(d => d.IsVirtualCable)
                    .ThenByDescending(d => d.PriorityScore)
                    .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                captureDevices = captureDevices
                    .OrderBy(d => d.IsVirtualCable)
                    .ThenByDescending(d => d.IsDefault && !d.IsVirtualCable)
                    .ThenByDescending(d => d.Name.IndexOf("Headset", StringComparison.OrdinalIgnoreCase) >= 0)
                    .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            finally
            {
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private static string GetDefaultDeviceId(IMMDeviceEnumerator enumerator, EDataFlow flow)
        {
            IMMDevice dev;
            if (enumerator.GetDefaultAudioEndpoint(flow, ERole.eMultimedia, out dev) == 0 && dev != null)
            {
                try
                {
                    string id;
                    if (dev.GetId(out id) == 0) return id;
                }
                finally
                {
                    Marshal.ReleaseComObject(dev);
                }
            }
            return null;
        }

        private static List<AudioEndpointInfo> EnumerateFlow(IMMDeviceEnumerator enumerator, EDataFlow flow, string defaultId)
        {
            var list = new List<AudioEndpointInfo>();
            IMMDeviceCollection col;
            if (enumerator.EnumAudioEndpoints(flow, WasapiConstants.DEVICE_STATE_ACTIVE, out col) != 0 || col == null)
                return list;

            try
            {
                uint count;
                col.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev;
                    if (col.Item(i, out dev) == 0 && dev != null)
                    {
                        try
                        {
                            string id;
                            dev.GetId(out id);
                            string name = GetDeviceFriendlyName(dev);
                            list.Add(new AudioEndpointInfo
                            {
                                Id = id,
                                Name = name,
                                Flow = flow,
                                IsDefault = (id == defaultId)
                            });
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(dev);
                        }
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(col);
            }
            return list;
        }

        private static bool LooksLikeVirtualCapture(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            return n.Contains("vb-audio") ||
                   n.Contains("cable output") ||
                   n.Contains("cable-a output") ||
                   n.Contains("cable-b output") ||
                   n.Contains("voicemeeter") ||
                   n.Contains("virtual audio cable") ||
                   n.Contains("steelseries sonar - microphone") ||
                   n.Contains("virtual cable");
        }

        private static void ClassifyAndPairVirtualCable(AudioEndpointInfo render, List<AudioEndpointInfo> captures)
        {
            string n = (render.Name ?? "").ToLowerInvariant();

            if (n.Contains("cable input") && n.Contains("vb-audio"))
            {
                render.IsVirtualCable = true;
                render.PriorityScore = 100;
                var match = captures.FirstOrDefault(c =>
                    c.Name.IndexOf("cable output", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    c.Name.IndexOf("vb-audio", StringComparison.OrdinalIgnoreCase) >= 0);
                if (match != null) { render.PairedCaptureId = match.Id; render.PairedCaptureName = match.Name; }
                return;
            }

            foreach (string letter in new[] { "a", "b", "c", "d" })
            {
                if (n.Contains("cable-" + letter + " input"))
                {
                    render.IsVirtualCable = true;
                    render.PriorityScore = 95;
                    var match = captures.FirstOrDefault(c =>
                        c.Name.IndexOf("cable-" + letter + " output", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (match != null) { render.PairedCaptureId = match.Id; render.PairedCaptureName = match.Name; }
                    return;
                }
            }

            if (n.Contains("voicemeeter") && n.Contains("input"))
            {
                render.IsVirtualCable = true;
                render.PriorityScore = 90;
                bool isAux = n.Contains("aux");
                var match = captures.FirstOrDefault(c =>
                    c.Name.IndexOf("voicemeeter", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    c.Name.IndexOf("out", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (isAux == (c.Name.IndexOf("aux", StringComparison.OrdinalIgnoreCase) >= 0)));
                if (match != null) { render.PairedCaptureId = match.Id; render.PairedCaptureName = match.Name; }
                return;
            }

            if (n.Contains("steelseries sonar - microphone"))
            {
                render.IsVirtualCable = true;
                render.PriorityScore = 88;
                var match = captures.FirstOrDefault(c =>
                    c.Name.IndexOf("steelseries sonar - microphone", StringComparison.OrdinalIgnoreCase) >= 0);
                if (match != null) { render.PairedCaptureId = match.Id; render.PairedCaptureName = match.Name; }
                return;
            }

            if (n.Contains("virtual audio cable") || n.Contains("vb-audio") || n.Contains("virtual cable"))
            {
                render.IsVirtualCable = true;
                render.PriorityScore = 80;
                var match = captures.FirstOrDefault(c =>
                    c.Name.Equals(render.Name, StringComparison.OrdinalIgnoreCase) ||
                    c.Name.IndexOf("virtual audio cable", StringComparison.OrdinalIgnoreCase) >= 0);
                if (match != null) { render.PairedCaptureId = match.Id; render.PairedCaptureName = match.Name; }
            }
        }

        public static string CheckActiveConflictOnRenderDevice(string renderDeviceId)
        {
            if (string.IsNullOrEmpty(renderDeviceId)) return null;
            int myPid = Process.GetCurrentProcess().Id;
            IMMDeviceEnumerator enumerator = null;
            IMMDevice dev = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDevice(renderDeviceId, out dev) != 0 || dev == null) return null;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                object mgrObj;
                if (dev.Activate(ref iid, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null)
                    return null;
                var mgr = (IAudioSessionManager2)mgrObj;
                try
                {
                    IAudioSessionEnumerator se;
                    if (mgr.GetSessionEnumerator(out se) != 0 || se == null) return null;
                    try
                    {
                        int count;
                        se.GetCount(out count);
                        for (int i = 0; i < count; i++)
                        {
                            IAudioSessionControl2 s;
                            if (se.GetSession(i, out s) == 0 && s != null)
                            {
                                try
                                {
                                    AudioSessionState state;
                                    uint pid;
                                    s.GetState(out state);
                                    s.GetProcessId(out pid);
                                    if (state == AudioSessionState.Active && pid != 0 && pid != (uint)myPid)
                                    {
                                        try { return Process.GetProcessById((int)pid).ProcessName; }
                                        catch { return "PID " + pid; }
                                    }
                                }
                                finally { Marshal.ReleaseComObject(s); }
                            }
                        }
                    }
                    finally { Marshal.ReleaseComObject(se); }
                }
                finally { Marshal.ReleaseComObject(mgr); }
            }
            catch { }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
            return null;
        }

        public static Task<LoopbackTestResult> TestVirtualMicLoopbackAsync(string renderDeviceId, string renderName)
        {
            return Task.Run(() =>
            {
                var res = new LoopbackTestResult();
                var thread = new Thread(() =>
                {
                    IMMDeviceEnumerator enumerator = null;
                    IMMDevice renderDev = null;
                    IAudioClient renderClient = null;
                    var capClients = new List<Tuple<string, IAudioClient, IAudioCaptureClient, int>>();
                    try
                    {
                        enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                        if (enumerator.GetDevice(renderDeviceId, out renderDev) != 0 || renderDev == null)
                        {
                            res.Message = "Không tìm thấy thiết bị đầu ra đã chọn.";
                            return;
                        }

                        Guid iidAC = typeof(IAudioClient).GUID;
                        object rObj;
                        if (renderDev.Activate(ref iidAC, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out rObj) != 0)
                        {
                            res.Message = "Không thể mở thiết bị đầu ra để kiểm tra.";
                            return;
                        }
                        renderClient = (IAudioClient)rObj;
                        IntPtr pRFmt;
                        renderClient.GetMixFormat(out pRFmt);
                        var rWfx = Marshal.PtrToStructure<WAVEFORMATEX>(pRFmt);
                        uint rRate = rWfx.nSamplesPerSec;
                        ushort rCh = rWfx.nChannels;
                        int hrInitR = renderClient.Initialize(AUDCLNT_SHAREMODE.SHARED, 0, 500000, 0, pRFmt, IntPtr.Zero);
                        Marshal.FreeCoTaskMem(pRFmt);
                        if (hrInitR != 0)
                        {
                            res.Message = "Không thể khởi tạo thiết bị đầu ra (mã lỗi 0x" + hrInitR.ToString("X8") + ").";
                            return;
                        }

                        IMMDeviceCollection caps;
                        enumerator.EnumAudioEndpoints(EDataFlow.eCapture, WasapiConstants.DEVICE_STATE_ACTIVE, out caps);
                        uint cCount = 0;
                        if (caps != null) caps.GetCount(out cCount);
                        Guid iidCC = typeof(IAudioCaptureClient).GUID;

                        for (uint i = 0; i < cCount; i++)
                        {
                            IMMDevice cDev;
                            if (caps.Item(i, out cDev) != 0 || cDev == null) continue;
                            string cName = GetDeviceFriendlyName(cDev);
                            try
                            {
                                object cObj;
                                if (cDev.Activate(ref iidAC, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out cObj) == 0)
                                {
                                    var cClient = (IAudioClient)cObj;
                                    var req = new WAVEFORMATEX
                                    {
                                        wFormatTag = WasapiConstants.WAVE_FORMAT_IEEE_FLOAT,
                                        nChannels = 2,
                                        nSamplesPerSec = rRate,
                                        wBitsPerSample = 32,
                                        nBlockAlign = 8,
                                        nAvgBytesPerSec = rRate * 8,
                                        cbSize = 0
                                    };
                                    IntPtr pReq = Marshal.AllocCoTaskMem(Marshal.SizeOf(req));
                                    Marshal.StructureToPtr(req, pReq, false);
                                    uint cFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                                    int hrC = cClient.Initialize(AUDCLNT_SHAREMODE.SHARED, cFlags, 500000, 0, pReq, IntPtr.Zero);
                                    Marshal.FreeCoTaskMem(pReq);
                                    if (hrC == 0)
                                    {
                                        object ccObj;
                                        if (cClient.GetService(ref iidCC, out ccObj) == 0)
                                        {
                                            cClient.Start();
                                            capClients.Add(Tuple.Create(cName, cClient, (IAudioCaptureClient)ccObj, (int)rRate));
                                        }
                                        else Marshal.ReleaseComObject(cClient);
                                    }
                                    else Marshal.ReleaseComObject(cClient);
                                }
                            }
                            finally { Marshal.ReleaseComObject(cDev); }
                        }
                        if (caps != null) Marshal.ReleaseComObject(caps);

                        Guid iidRC = typeof(IAudioRenderClient).GUID;
                        object rcObj;
                        renderClient.GetService(ref iidRC, out rcObj);
                        var renderSvc = (IAudioRenderClient)rcObj;
                        uint bufFrames;
                        renderClient.GetBufferSize(out bufFrames);

                        Thread.Sleep(60);
                        foreach (var cap in capClients)
                        {
                            uint pkt;
                            while (cap.Item3.GetNextPacketSize(out pkt) == 0 && pkt > 0)
                            {
                                IntPtr d; uint nf, fl; ulong dp, qp;
                                if (cap.Item3.GetBuffer(out d, out nf, out fl, out dp, out qp) == 0)
                                    cap.Item3.ReleaseBuffer(nf);
                                else break;
                            }
                        }

                        double testFreq = 1850.0;
                        double phase = 0;
                        double phaseInc = 2.0 * Math.PI * testFreq / rRate;
                        int totalToSend = (int)(rRate * 0.22);
                        int sent = 0;

                        var peakValues = new float[capClients.Count];
                        var sampleLists = new List<float>[capClients.Count];
                        for (int k = 0; k < capClients.Count; k++) sampleLists[k] = new List<float>();

                        renderClient.Start();
                        var sw = Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 360)
                        {
                            uint pad;
                            renderClient.GetCurrentPadding(out pad);
                            uint avail = bufFrames - pad;
                            if (avail > 0)
                            {
                                IntPtr ptr;
                                if (renderSvc.GetBuffer(avail, out ptr) == 0)
                                {
                                    float[] outBuf = new float[avail * rCh];
                                    for (int f = 0; f < avail; f++)
                                    {
                                        float v = 0f;
                                        if (sent < totalToSend)
                                        {
                                            double env = Math.Sin(Math.PI * sent / totalToSend);
                                            v = (float)(0.20 * env * Math.Sin(phase));
                                            phase += phaseInc;
                                            sent++;
                                        }
                                        for (int ch = 0; ch < rCh; ch++)
                                            outBuf[f * rCh + ch] = v;
                                    }
                                    Marshal.Copy(outBuf, 0, ptr, outBuf.Length);
                                    renderSvc.ReleaseBuffer(avail, 0);
                                }
                            }

                            for (int k = 0; k < capClients.Count; k++)
                            {
                                var capSvc = capClients[k].Item3;
                                uint pkt;
                                while (capSvc.GetNextPacketSize(out pkt) == 0 && pkt > 0)
                                {
                                    IntPtr cData; uint nf, fl; ulong dp, qp;
                                    if (capSvc.GetBuffer(out cData, out nf, out fl, out dp, out qp) == 0)
                                    {
                                        if ((fl & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) == 0 && nf > 0)
                                        {
                                            float[] buf = new float[nf * 2];
                                            Marshal.Copy(cData, buf, 0, buf.Length);
                                            for (int f = 0; f < nf; f++)
                                            {
                                                float mono = 0.5f * (buf[f * 2] + buf[f * 2 + 1]);
                                                sampleLists[k].Add(mono);
                                                float a = Math.Abs(mono);
                                                if (a > peakValues[k]) peakValues[k] = a;
                                            }
                                        }
                                        capSvc.ReleaseBuffer(nf);
                                    }
                                    else break;
                                }
                            }
                            Thread.Sleep(10);
                        }

                        renderClient.Stop();
                        Marshal.ReleaseComObject(renderSvc);

                        int bestIdx = -1;
                        double bestScore = 0;
                        for (int k = 0; k < capClients.Count; k++)
                        {
                            var samples = sampleLists[k];
                            if (samples.Count < 256) continue;
                            double w = 2.0 * Math.PI * testFreq / rRate;
                            double coeff = 2.0 * Math.Cos(w);
                            double s1 = 0, s2 = 0, totalEnergy = 0;
                            for (int i = 0; i < samples.Count; i++)
                            {
                                double x = samples[i];
                                totalEnergy += x * x;
                                double s0 = x + coeff * s1 - s2;
                                s2 = s1;
                                s1 = s0;
                            }
                            double toneMag = Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - coeff * s1 * s2)) / (samples.Count * 0.5);
                            double rms = Math.Sqrt(totalEnergy / samples.Count);
                            double purity = rms > 1e-5 ? (toneMag / (rms * Math.Sqrt(2))) : 0;
                            if (toneMag > 0.02 && purity > 0.45 && toneMag > bestScore)
                            {
                                bestScore = toneMag;
                                bestIdx = k;
                            }
                        }

                        if (bestIdx >= 0)
                        {
                            res.Success = true;
                            res.MatchedCaptureName = capClients[bestIdx].Item1;
                            res.PeakDetected = peakValues[bestIdx];
                            res.Message = "Kiểm tra thành công.\n\n" +
                                          "Âm thanh phát vào \"" + renderName + "\" đã đi trực tiếp sang Micro ảo:\n" +
                                          res.MatchedCaptureName + "\n\n" +
                                          "Trong Discord / Zalo / Messenger / Meet / Zoom, bạn chọn Micro là thiết bị trên để người đối thoại nghe được cả nhạc ứng dụng lẫn giọng nói của bạn.";
                        }
                        else
                        {
                            res.Success = false;
                            res.Message = "Thiết bị \"" + renderName + "\" không nối vòng sang Micro ảo nào.\n\n" +
                                          "Hãy chọn thiết bị có ghi (Mic ảo) như CABLE Input (VB-Audio Virtual Cable) hoặc SteelSeries Sonar - Microphone.";
                        }
                    }
                    catch (Exception ex)
                    {
                        res.Success = false;
                        res.Message = "Lỗi khi kiểm tra Mic ảo: " + ex.Message;
                    }
                    finally
                    {
                        foreach (var cap in capClients)
                        {
                            try { cap.Item2.Stop(); } catch { }
                            try { Marshal.ReleaseComObject(cap.Item3); } catch { }
                            try { Marshal.ReleaseComObject(cap.Item2); } catch { }
                        }
                        if (renderClient != null) try { Marshal.ReleaseComObject(renderClient); } catch { }
                        if (renderDev != null) try { Marshal.ReleaseComObject(renderDev); } catch { }
                        if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
                    }
                });
                thread.SetApartmentState(ApartmentState.MTA);
                thread.IsBackground = true;
                thread.Start();
                thread.Join(4000);
                return res;
            });
        }

        private struct ProcNode
        {
            public uint Pid;
            public uint ParentPid;
            public string ExeName;
        }

        private static Dictionary<uint, ProcNode> SnapshotProcessTree()
        {
            var map = new Dictionary<uint, ProcNode>();
            IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
            try
            {
                var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (NativeMethods.Process32FirstW(snap, ref pe))
                {
                    do
                    {
                        map[pe.th32ProcessID] = new ProcNode
                        {
                            Pid = pe.th32ProcessID,
                            ParentPid = pe.th32ParentProcessID,
                            ExeName = pe.szExeFile ?? ""
                        };
                    } while (NativeMethods.Process32NextW(snap, ref pe));
                }
            }
            finally
            {
                NativeMethods.CloseHandle(snap);
            }
            return map;
        }

        private static uint ResolveRootProcessPid(uint pid, Dictionary<uint, ProcNode> tree)
        {
            if (!tree.TryGetValue(pid, out ProcNode current))
                return pid;

            string targetExe = current.ExeName;
            uint root = pid;
            var visited = new HashSet<uint> { pid };

            while (current.ParentPid != 0 && !visited.Contains(current.ParentPid))
            {
                if (!tree.TryGetValue(current.ParentPid, out ProcNode parent))
                    break;
                if (!string.Equals(parent.ExeName, targetExe, StringComparison.OrdinalIgnoreCase))
                    break;
                root = parent.Pid;
                visited.Add(root);
                current = parent;
            }
            return root;
        }

        private static readonly HashSet<string> _ignoredSystemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "applicationframehost", "textinputhost", "shellexperiencehost",
            "searchhost", "startmenuexperiencehost", "lockapp", "systemsettings",
            "audiodg", "svchost", "dwm", "csrss", "winlogon", "idle", "system",
            "nvidia overlay", "rtkauduservice64", "steelseriessonar"
        };

        public static List<AppSourceItem> GetApplications(HashSet<uint> previouslySelectedPids)
        {
            uint myPid = (uint)Process.GetCurrentProcess().Id;
            var tree = SnapshotProcessTree();
            var byRootPid = new Dictionary<uint, AppSourceItem>();

            IMMDeviceEnumerator enumerator = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                IMMDeviceCollection renders;
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, WasapiConstants.DEVICE_STATE_ACTIVE, out renders) == 0 && renders != null)
                {
                    try
                    {
                        uint rc;
                        renders.GetCount(out rc);
                        Guid iidMgr = typeof(IAudioSessionManager2).GUID;
                        for (uint i = 0; i < rc; i++)
                        {
                            IMMDevice dev;
                            if (renders.Item(i, out dev) != 0 || dev == null) continue;
                            try
                            {
                                object mgrObj;
                                if (dev.Activate(ref iidMgr, WasapiConstants.CLSCTX_ALL, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null)
                                    continue;
                                var mgr = (IAudioSessionManager2)mgrObj;
                                try
                                {
                                    IAudioSessionEnumerator se;
                                    if (mgr.GetSessionEnumerator(out se) != 0 || se == null) continue;
                                    try
                                    {
                                        int sc;
                                        se.GetCount(out sc);
                                        for (int j = 0; j < sc; j++)
                                        {
                                            IAudioSessionControl2 s;
                                            if (se.GetSession(j, out s) != 0 || s == null) continue;
                                            try
                                            {
                                                uint pid;
                                                s.GetProcessId(out pid);
                                                if (pid == 0 || pid == myPid) continue;
                                                if (s.IsSystemSoundsSession() == 0) continue;

                                                AudioSessionState state;
                                                s.GetState(out state);
                                                if (state == AudioSessionState.Expired) continue;

                                                float peak = 0f;
                                                var meter = s as IAudioMeterInformation;
                                                if (meter != null) meter.GetPeakValue(out peak);

                                                uint rootPid = ResolveRootProcessPid(pid, tree);
                                                if (rootPid == myPid) continue;

                                                string procName = tree.TryGetValue(rootPid, out ProcNode rn)
                                                    ? Path.GetFileNameWithoutExtension(rn.ExeName)
                                                    : "";
                                                if (string.IsNullOrEmpty(procName) || _ignoredSystemProcesses.Contains(procName))
                                                    continue;

                                                if (!byRootPid.TryGetValue(rootPid, out AppSourceItem item))
                                                {
                                                    item = new AppSourceItem
                                                    {
                                                        RootPid = rootPid,
                                                        ProcessName = procName,
                                                        ExePath = NativeMethods.GetProcessImagePath(rootPid),
                                                        IsSelected = previouslySelectedPids != null && previouslySelectedPids.Contains(rootPid)
                                                    };
                                                    byRootPid[rootPid] = item;
                                                }
                                                item.HasAudioSession = true;
                                                if (state == AudioSessionState.Active || peak > 0.001f)
                                                    item.IsPlayingAudio = true;
                                            }
                                            finally { Marshal.ReleaseComObject(s); }
                                        }
                                    }
                                    finally { Marshal.ReleaseComObject(se); }
                                }
                                finally { Marshal.ReleaseComObject(mgr); }
                            }
                            finally { Marshal.ReleaseComObject(dev); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(renders); }
                }
            }
            catch { }
            finally
            {
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }

            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    uint pid = (uint)proc.Id;
                    if (pid == myPid) continue;
                    string title = proc.MainWindowTitle;
                    bool hasWindow = proc.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(title);

                    uint rootPid = ResolveRootProcessPid(pid, tree);
                    if (rootPid == myPid) continue;

                    string pname = proc.ProcessName;
                    if (_ignoredSystemProcesses.Contains(pname)) continue;

                    if (byRootPid.TryGetValue(rootPid, out AppSourceItem existing))
                    {
                        if (hasWindow && (string.IsNullOrWhiteSpace(existing.WindowTitle) || title.Length > existing.WindowTitle.Length))
                            existing.WindowTitle = title;
                    }
                    else if (hasWindow)
                    {
                        var item = new AppSourceItem
                        {
                            RootPid = rootPid,
                            ProcessName = pname,
                            WindowTitle = title,
                            ExePath = NativeMethods.GetProcessImagePath(rootPid),
                            IsSelected = previouslySelectedPids != null && previouslySelectedPids.Contains(rootPid)
                        };
                        byRootPid[rootPid] = item;
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }

            var results = byRootPid.Values
                .OrderByDescending(a => a.IsPlayingAudio)
                .ThenByDescending(a => a.HasAudioSession)
                .ThenBy(a => a.PrimaryTitle, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var item in results)
            {
                item.Icon = GetCachedAppIcon(item.ExePath);
            }

            return results;
        }

        private static ImageSource GetCachedAppIcon(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return null;
            lock (_iconCache)
            {
                if (_iconCache.TryGetValue(exePath, out ImageSource cached))
                    return cached;
            }

            ImageSource img = null;
            try
            {
                var shfi = new SHFILEINFO();
                IntPtr res = NativeMethods.SHGetFileInfoW(exePath, 0, ref shfi, (uint)Marshal.SizeOf(shfi),
                    NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        var bmp = Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                        bmp.Freeze();
                        img = bmp;
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(shfi.hIcon);
                    }
                }
            }
            catch { }

            lock (_iconCache)
            {
                _iconCache[exePath] = img;
            }
            return img;
        }
    }
}

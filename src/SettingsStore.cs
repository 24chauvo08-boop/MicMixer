using System;
using Microsoft.Win32;

namespace MicMixer
{
    internal sealed class UserSettings
    {
        public string LastRealMicId { get; set; }
        public string LastVirtualMicId { get; set; }
        public int AppVolumePercent { get; set; } = 85;
        public int MicVolumePercent { get; set; } = 100;
        public bool AutoDuck { get; set; } = false;
        public bool NoiseGate { get; set; } = false;
        public bool ForceMonoMic { get; set; } = true;
        public bool AutoTuneEnabled { get; set; } = false;
        public int AutoTuneKey { get; set; } = 0;
        public int AutoTuneScale { get; set; } = 0;
        public int AutoTuneRetuneMs { get; set; } = 15;
        public int AutoTuneAmountPercent { get; set; } = 95;
        public int AutoTuneHumanizePercent { get; set; } = 20;
        public int AutoTuneTransposeSemitones { get; set; } = 0;
        public int AutoTuneFormantPercent { get; set; } = 0;
        public int AutoTuneMixPercent { get; set; } = 100;
        public string LastMonitorDeviceId { get; set; }
        public int MonitorVolumePercent { get; set; } = 100;
    }

    /// <summary>
    /// Stores user preferences in HKCU\Software\MicMixer so the .exe never creates config/junk files on disk.
    /// </summary>
    internal static class SettingsStore
    {
        private const string RegPath = @"Software\MicMixer";

        public static UserSettings Load()
        {
            var s = new UserSettings();
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegPath, false))
                {
                    if (key == null) return s;
                    s.LastRealMicId = key.GetValue("LastRealMicId") as string;
                    s.LastVirtualMicId = key.GetValue("LastVirtualMicId") as string;
                    s.LastMonitorDeviceId = key.GetValue("LastMonitorDeviceId") as string;
                    if (key.GetValue("AppVolumePercent") is int av) s.AppVolumePercent = Math.Max(0, Math.Min(200, av));
                    if (key.GetValue("MicVolumePercent") is int mv) s.MicVolumePercent = Math.Max(0, Math.Min(200, mv));
                    if (key.GetValue("AutoDuck") is int ad) s.AutoDuck = ad != 0;
                    if (key.GetValue("NoiseGate") is int ng) s.NoiseGate = ng != 0;
                    if (key.GetValue("ForceMonoMic") is int fm) s.ForceMonoMic = fm != 0;
                    if (key.GetValue("AutoTuneEnabled") is int ate) s.AutoTuneEnabled = ate != 0;
                    if (key.GetValue("AutoTuneKey") is int atk) s.AutoTuneKey = Math.Max(0, Math.Min(11, atk));
                    if (key.GetValue("AutoTuneScale") is int ats) s.AutoTuneScale = Math.Max(0, Math.Min(AutoTuneProcessor.ScaleNames.Length - 1, ats));
                    if (key.GetValue("AutoTuneRetuneMs") is int atr) s.AutoTuneRetuneMs = Math.Max(0, Math.Min(100, atr));
                    if (key.GetValue("AutoTuneAmountPercent") is int ata) s.AutoTuneAmountPercent = Math.Max(0, Math.Min(100, ata));
                    if (key.GetValue("AutoTuneHumanizePercent") is int ath) s.AutoTuneHumanizePercent = Math.Max(0, Math.Min(100, ath));
                    if (key.GetValue("AutoTuneTransposeSemitones") is int att) s.AutoTuneTransposeSemitones = Math.Max(-12, Math.Min(12, att));
                    if (key.GetValue("AutoTuneFormantPercent") is int atf) s.AutoTuneFormantPercent = Math.Max(-30, Math.Min(35, atf));
                    if (key.GetValue("AutoTuneMixPercent") is int atm) s.AutoTuneMixPercent = Math.Max(0, Math.Min(100, atm));
                    if (key.GetValue("MonitorVolumePercent") is int monv) s.MonitorVolumePercent = Math.Max(0, Math.Min(150, monv));
                }
            }
            catch { }
            return s;
        }

        public static void Save(UserSettings s)
        {
            if (s == null) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RegPath))
                {
                    if (key == null) return;
                    if (s.LastRealMicId != null) key.SetValue("LastRealMicId", s.LastRealMicId, RegistryValueKind.String);
                    if (s.LastVirtualMicId != null) key.SetValue("LastVirtualMicId", s.LastVirtualMicId, RegistryValueKind.String);
                    if (s.LastMonitorDeviceId != null) key.SetValue("LastMonitorDeviceId", s.LastMonitorDeviceId, RegistryValueKind.String);
                    key.SetValue("AppVolumePercent", s.AppVolumePercent, RegistryValueKind.DWord);
                    key.SetValue("MicVolumePercent", s.MicVolumePercent, RegistryValueKind.DWord);
                    key.SetValue("AutoDuck", s.AutoDuck ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("NoiseGate", s.NoiseGate ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("ForceMonoMic", s.ForceMonoMic ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneEnabled", s.AutoTuneEnabled ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneKey", s.AutoTuneKey, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneScale", s.AutoTuneScale, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneRetuneMs", s.AutoTuneRetuneMs, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneAmountPercent", s.AutoTuneAmountPercent, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneHumanizePercent", s.AutoTuneHumanizePercent, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneTransposeSemitones", s.AutoTuneTransposeSemitones, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneFormantPercent", s.AutoTuneFormantPercent, RegistryValueKind.DWord);
                    key.SetValue("AutoTuneMixPercent", s.AutoTuneMixPercent, RegistryValueKind.DWord);
                    key.SetValue("MonitorVolumePercent", s.MonitorVolumePercent, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}

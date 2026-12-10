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
                    if (key.GetValue("AppVolumePercent") is int av) s.AppVolumePercent = Math.Max(0, Math.Min(200, av));
                    if (key.GetValue("MicVolumePercent") is int mv) s.MicVolumePercent = Math.Max(0, Math.Min(200, mv));
                    if (key.GetValue("AutoDuck") is int ad) s.AutoDuck = ad != 0;
                    if (key.GetValue("NoiseGate") is int ng) s.NoiseGate = ng != 0;
                    if (key.GetValue("ForceMonoMic") is int fm) s.ForceMonoMic = fm != 0;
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
                    key.SetValue("AppVolumePercent", s.AppVolumePercent, RegistryValueKind.DWord);
                    key.SetValue("MicVolumePercent", s.MicVolumePercent, RegistryValueKind.DWord);
                    key.SetValue("AutoDuck", s.AutoDuck ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("NoiseGate", s.NoiseGate ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("ForceMonoMic", s.ForceMonoMic ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using VortexMR.Shared;

namespace VortexMR.App.Engine
{
    public enum VrRuntimeKind
    {
        MetaLink = 0,       // Meta Quest Link / Air Link (OpenXR / Oculus — ZERO SteamVR!)
        VirtualDesktop = 1, // Virtual Desktop VDXR (OpenXR — ZERO SteamVR!)
        SteamVr = 2         // SteamVR (OpenXR / OpenVR)
    }

    public sealed class VrRuntimeStatus
    {
        public VrRuntimeKind Kind { get; set; }
        public string DisplayName { get; set; }
        public string OpenXrJsonPath { get; set; }
        public bool IsInstalled => !string.IsNullOrEmpty(OpenXrJsonPath) && File.Exists(OpenXrJsonPath);
        public bool IsSystemActive { get; set; }
        public bool IsServiceRunning { get; set; }
        public bool RequiresSteamVr => Kind == VrRuntimeKind.SteamVr;
    }

    /// <summary>
    /// Detects, configures, and launches PCVR games directly on Meta Quest Link,
    /// Virtual Desktop (VDXR), or SteamVR — allowing VortexMR to run 100% WITHOUT SteamVR!
    /// Uses the official Khronos XR_RUNTIME_JSON environment variable on launch (zero UAC needed)
    /// and optionally updates HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime for BSManager/Steam launches.
    /// </summary>
    public static class VrRuntimeManager
    {
        private const string OpenXrRegKey = @"SOFTWARE\Khronos\OpenXR\1";
        private const string AvailableRuntimesRegKey = @"SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes";

        public static string GetSystemActiveOpenXrJson()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(OpenXrRegKey);
                return k?.GetValue("ActiveRuntime") as string ?? "";
            }
            catch
            {
                return "";
            }
        }

        public static VrRuntimeKind? ParseRuntimeKindFromPath(string jsonPath)
        {
            if (string.IsNullOrWhiteSpace(jsonPath)) return null;
            string l = jsonPath.ToLowerInvariant();
            if (l.Contains("virtualdesktop") || l.Contains("vdxr")) return VrRuntimeKind.VirtualDesktop;
            if (l.Contains("oculus") || l.Contains("meta horizon")) return VrRuntimeKind.MetaLink;
            if (l.Contains("steamxr") || l.Contains("steamvr")) return VrRuntimeKind.SteamVr;
            return null;
        }

        public static List<VrRuntimeStatus> DetectRuntimes()
        {
            string activeJson = GetSystemActiveOpenXrJson();
            var availablePaths = ReadAvailableOpenXrPaths();

            string metaPath = FindRuntimeJson(availablePaths,
                p => p.IndexOf("oculus_openxr_64.json", StringComparison.OrdinalIgnoreCase) >= 0,
                new[]
                {
                    @"C:\Program Files\Meta Horizon\Support\oculus-runtime\oculus_openxr_64.json",
                    @"C:\Program Files\Oculus\Support\oculus-runtime\oculus_openxr_64.json"
                });

            string vdPath = FindRuntimeJson(availablePaths,
                p => p.IndexOf("virtualdesktop-openxr.json", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     p.IndexOf("vdxr", StringComparison.OrdinalIgnoreCase) >= 0,
                new[]
                {
                    @"C:\Program Files\Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json",
                    @"D:\Program Files\Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json"
                });

            string steamPath = FindRuntimeJson(availablePaths,
                p => p.IndexOf("steamxr_win64.json", StringComparison.OrdinalIgnoreCase) >= 0,
                new[]
                {
                    @"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json",
                    @"D:\Steam\steamapps\common\SteamVR\steamxr_win64.json",
                    @"D:\steam\steamapps\common\SteamVR\steamxr_win64.json"
                });

            bool metaRunning = IsAnyProcessRunning("OVRServer_x64", "OculusClient", "MetaHorizonLink");
            bool vdRunning = IsAnyProcessRunning("VirtualDesktop.Streamer");
            bool steamRunning = IsAnyProcessRunning("vrserver", "vrmonitor");

            return new List<VrRuntimeStatus>
            {
                new VrRuntimeStatus
                {
                    Kind = VrRuntimeKind.MetaLink,
                    DisplayName = "Meta Quest Link / Air Link (Sans SteamVR)",
                    OpenXrJsonPath = metaPath,
                    IsSystemActive = PathsMatch(activeJson, metaPath),
                    IsServiceRunning = metaRunning
                },
                new VrRuntimeStatus
                {
                    Kind = VrRuntimeKind.VirtualDesktop,
                    DisplayName = "Virtual Desktop — VDXR (Sans SteamVR)",
                    OpenXrJsonPath = vdPath,
                    IsSystemActive = PathsMatch(activeJson, vdPath),
                    IsServiceRunning = vdRunning
                },
                new VrRuntimeStatus
                {
                    Kind = VrRuntimeKind.SteamVr,
                    DisplayName = "SteamVR (OpenXR / OpenVR)",
                    OpenXrJsonPath = steamPath,
                    IsSystemActive = PathsMatch(activeJson, steamPath),
                    IsServiceRunning = steamRunning
                }
            };
        }

        /// <summary>
        /// Launches the chosen VR game directly using the selected runtime (Meta Link, Virtual Desktop VDXR, or SteamVR)
        /// via the official Khronos XR_RUNTIME_JSON variable — zero UAC prompt and ZERO SteamVR launched when
        /// Meta Link or Virtual Desktop is selected!
        /// </summary>
        public static (bool ok, string message) LaunchGameWithRuntime(VrGameInstallInfo game, VrRuntimeKind runtime)
        {
            if (game == null || string.IsNullOrWhiteSpace(game.FolderPath) || string.IsNullOrWhiteSpace(game.ExeName))
                return (false, "Sélectionne d'abord un jeu VR dans la liste.");

            string exePath = Path.Combine(game.FolderPath, game.ExeName);
            if (!File.Exists(exePath))
            {
                string hlvr = Path.Combine(game.FolderPath, "game", "bin", "win64", game.ExeName);
                if (File.Exists(hlvr)) exePath = hlvr;
                else return (false, $"Exécutable introuvable : {exePath}");
            }

            var statuses = DetectRuntimes();
            var target = statuses.FirstOrDefault(s => s.Kind == runtime);

            if (target == null || !target.IsInstalled)
            {
                return (false, $"{GetShortName(runtime)} n'est pas détecté sur ce PC. Vérifie qu'il est installé.");
            }

            try
            {
                // Detect whether game uses modern OpenXR (openxr_loader.dll) or legacy Oculus/OpenVR SDK
                bool hasOpenXr = Directory.GetFiles(game.FolderPath, "openxr_loader.dll", SearchOption.AllDirectories).Length > 0;
                string args = "";
                if (runtime == VrRuntimeKind.MetaLink && !hasOpenXr)
                {
                    // Legacy pre-OpenXR Unity games (e.g. Beat Saber 1.0 -> 1.34) run natively on Meta Link without SteamVR using -vrmode oculus!
                    args = "-vrmode oculus";
                }

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = game.FolderPath,
                    Arguments = args,
                    UseShellExecute = false
                };

                // Official Khronos OpenXR override: forces this game process onto Meta Link, VDXR, or SteamVR with zero admin prompt!
                psi.EnvironmentVariables["XR_RUNTIME_JSON"] = target.OpenXrJsonPath;

                Process.Start(psi);

                string modeNote = runtime == VrRuntimeKind.SteamVr
                    ? "via SteamVR"
                    : $"via {GetShortName(runtime)} (sans SteamVR !)";
                return (true, $"{game.Name} lancé {modeNote}");
            }
            catch (Exception ex)
            {
                return (false, $"Impossible de lancer {game.Name} : {ex.Message}");
            }
        }

        /// <summary>
        /// Sets the system-wide active OpenXR runtime (HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime)
        /// using an elevated reg.exe call so games launched from BSManager or Steam also run without SteamVR!
        /// </summary>
        public static (bool ok, string message) SetSystemActiveRuntime(VrRuntimeKind runtime)
        {
            var target = DetectRuntimes().FirstOrDefault(r => r.Kind == runtime);
            if (target == null || !target.IsInstalled)
                return (false, $"{GetShortName(runtime)} introuvable sur ce PC.");

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "reg.exe",
                    Arguments = $"add \"HKLM\\{OpenXrRegKey}\" /v ActiveRuntime /t REG_SZ /d \"{target.OpenXrJsonPath}\" /f",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit(8000);
                if (proc != null && proc.ExitCode == 0)
                    return (true, $"Runtime OpenXR système défini sur {GetShortName(runtime)} !");
                return (false, "Changement annulé ou refusé (droits administrateur requis pour HKLM).");
            }
            catch (Exception ex)
            {
                return (false, $"Changement annulé : {ex.Message}");
            }
        }

        public static string GetShortName(VrRuntimeKind kind) => kind switch
        {
            VrRuntimeKind.MetaLink => "Meta Link",
            VrRuntimeKind.VirtualDesktop => "Virtual Desktop (VDXR)",
            _ => "SteamVR"
        };

        private static List<string> ReadAvailableOpenXrPaths()
        {
            var list = new List<string>();
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(AvailableRuntimesRegKey);
                if (k != null)
                {
                    foreach (string valName in k.GetValueNames())
                    {
                        if (!string.IsNullOrWhiteSpace(valName))
                            list.Add(valName);
                    }
                }
            }
            catch { }
            return list;
        }

        private static string FindRuntimeJson(List<string> regPaths, Func<string, bool> matcher, string[] fallbacks)
        {
            string hit = regPaths.FirstOrDefault(p => matcher(p) && File.Exists(p));
            if (!string.IsNullOrEmpty(hit)) return hit;
            return fallbacks.FirstOrDefault(File.Exists) ?? "";
        }

        private static bool PathsMatch(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAnyProcessRunning(params string[] names)
        {
            foreach (var n in names)
            {
                try
                {
                    if (Process.GetProcessesByName(n).Length > 0) return true;
                }
                catch { }
            }
            return false;
        }
    }
}

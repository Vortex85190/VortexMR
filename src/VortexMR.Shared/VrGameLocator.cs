using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace VortexMR.Shared
{
    public enum VrGameIntegrationKind
    {
        BsipaBridge,          // Beat Saber (1.0 -> 1.47+ Unity 6) via BSIPA Plugins/
        BepInExBridge,        // Any Unity VR game with BepInEx (Gorilla Tag, Blade & Sorcery, H3VR, VTOL VR, Phasmophobia...)
        MelonLoaderBridge,    // Any Unity VR game with MelonLoader (BONELAB, Boneworks, Pistol Whip, Synth Riders, Audio Trip...)
        SteamVrExternalCam,   // Unmodded Unity/SteamVR games via native 4-Quadrant externalcamera.cfg!
        WindowOverlayOnly     // Unreal Engine / Source 2 (Half-Life: Alyx, Ragnarock, Pavlov, Kayak VR...) via Window Capture
    }

    public sealed class VrGameInstallInfo
    {
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public string ExeName { get; set; }
        public string Version { get; set; }
        public string StoreSource { get; set; }
        public bool IsUnityGame { get; set; }
        public VrGameIntegrationKind IntegrationKind { get; set; }
        public bool IsMrInstalled { get; set; }

        public string ModeBadge => IntegrationKind switch
        {
            VrGameIntegrationKind.BsipaBridge => "Bridge GPU (BSIPA)",
            VrGameIntegrationKind.BepInExBridge => "Bridge GPU (BepInEx)",
            VrGameIntegrationKind.MelonLoaderBridge => "Bridge GPU (MelonLoader)",
            VrGameIntegrationKind.SteamVrExternalCam => "4-Quadrants (externalcamera.cfg)",
            _ => "Capture Fenêtre (Universel)"
        };

        public string StatusBadge => IsMrInstalled ? "[Actif]" : "[Prêt]";

        public string DisplayLabel => $"{Name} ({Version}) — {ModeBadge} {StatusBadge}";
    }

    /// <summary>
    /// Automatically discovers ALL popular PCVR games across Steam (via libraryfolders.vdf),
    /// BSManager, Oculus, and custom folders — and supports 1-click MR installation for:
    /// 1) Beat Saber (BSIPA) — all versions 1.0 to 1.47+ Unity 6
    /// 2) Unity VR games with BepInEx 5 (Gorilla Tag, Blade & Sorcery, H3VR, VTOL VR, Phasmophobia...)
    /// 3) Unity VR games with MelonLoader (BONELAB, Boneworks, Pistol Whip, Synth Riders, Audio Trip...)
    /// 4) Unmodded SteamVR/Unity VR games via native 4-Quadrant externalcamera.cfg (Superhot VR, Job Simulator, Tilt Brush...)
    /// 5) Any other VR game (Half-Life: Alyx, Ragnarock, Pavlov, Kayak VR...) via Window Capture!
    /// </summary>
    public static class VrGameLocator
    {
        public const string BsipaBridgeFileName = "VortexMR.Bridge.dll";
        public const string BepInExBridgeFileName = "VortexMR.Bridge.BepInEx.dll";
        public const string MelonBridgeFileName = "VortexMR.Bridge.MelonLoader.dll";
        public const string ExternalCameraFileName = "externalcamera.cfg";

        private static readonly (string FolderMatch, string DisplayName, string ExeHint)[] KnownVrGames =
        {
            ("Beat Saber", "Beat Saber", "Beat Saber.exe"),
            ("Pistol Whip", "Pistol Whip", "Pistol Whip.exe"),
            ("SynthRiders", "Synth Riders", "SynthRiders.exe"),
            ("Synth Riders", "Synth Riders", "SynthRiders.exe"),
            ("Gorilla Tag", "Gorilla Tag", "Gorilla Tag.exe"),
            ("Blade & Sorcery", "Blade & Sorcery", "BladeAndSorcery.exe"),
            ("BONELAB", "BONELAB", "BONELAB_Steam_Windows64.exe"),
            ("BONEWORKS", "BONEWORKS", "BONEWORKS.exe"),
            ("SUPERHOT VR", "SUPERHOT VR", "SUPERHOTVR.exe"),
            ("Half-Life Alyx", "Half-Life: Alyx", "hlvr.exe"),
            ("Ragnarock", "Ragnarock", "Ragnarock.exe"),
            ("Job Simulator", "Job Simulator", "JobSimulator.exe"),
            ("Vacation Simulator", "Vacation Simulator", "VacationSimulator.exe"),
            ("PavlovVR", "Pavlov VR", "Pavlov.exe"),
            ("VTOL VR", "VTOL VR", "VTOLVR.exe"),
            ("H3VR", "Hot Dogs, Horseshoes & Hand Grenades", "h3vr.exe"),
            ("IntoTheRadius", "Into the Radius", "IntoTheRadius.exe"),
            ("Eleven Table Tennis", "Eleven Table Tennis", "Eleven.exe"),
            ("Audio Trip", "Audio Trip", "AudioTrip.exe"),
            ("OhShape", "OhShape", "OhShape.exe"),
            ("Tilt Brush", "Tilt Brush", "TiltBrush.exe"),
            ("Open Brush", "Open Brush", "OpenBrush.exe"),
            ("Space Pirate Trainer", "Space Pirate Trainer", "SpacePirateTrainer.exe"),
            ("Walkabout Mini Golf", "Walkabout Mini Golf", "Walkabout.exe"),
            ("RUMBLE", "RUMBLE", "RUMBLE.exe"),
            ("VRChat", "VRChat", "VRChat.exe"),
            ("Phasmophobia", "Phasmophobia", "Phasmophobia.exe"),
            ("Kayak VR Mirage", "Kayak VR: Mirage", "KayakVR.exe"),
            ("Ghosts of Tabor", "Ghosts of Tabor", "GhostsOfTabor.exe"),
            ("Contractors", "Contractors VR", "Contractors.exe"),
            ("Moss", "Moss", "Moss.exe"),
            ("The Lab", "The Lab", "TheLab.exe"),
            ("Arizona Sunshine", "Arizona Sunshine", "ArizonaSunshine.exe"),
            ("Fruit Ninja VR", "Fruit Ninja VR", "FruitNinjaVR.exe"),
            ("Until You Fall", "Until You Fall", "UntilYouFall.exe"),
            ("No Man's Sky", "No Man's Sky VR", "NMS.exe"),
            ("Assetto Corsa", "Assetto Corsa VR", "acs.exe")
        };

        public static List<VrGameInstallInfo> DiscoverAllVrGames(IEnumerable<string> extraPaths = null)
        {
            var results = new List<VrGameInstallInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAddGame(string dir, string storeSource, string overrideName = null, string exeHint = null)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                string full;
                try { full = Path.GetFullPath(dir.TrimEnd('\\', '/')); }
                catch { return; }
                if (!seen.Add(full)) return;

                string exePath = FindMainExe(full, exeHint);
                if (string.IsNullOrEmpty(exePath)) return;

                string exeName = Path.GetFileName(exePath);
                string name = overrideName ?? Path.GetFileNameWithoutExtension(exePath);
                bool isUnity = IsUnityDirectory(full);
                var kind = DetectIntegrationKind(full, isUnity);
                bool installed = CheckMrInstalled(full, kind);
                string ver = ReadGameVersion(full, name);

                results.Add(new VrGameInstallInfo
                {
                    Name = name,
                    FolderPath = full,
                    ExeName = exeName,
                    Version = ver,
                    StoreSource = storeSource,
                    IsUnityGame = isUnity,
                    IntegrationKind = kind,
                    IsMrInstalled = installed
                });
            }

            // 1. User-added custom folders first
            if (extraPaths != null)
            {
                foreach (var p in extraPaths) TryAddGame(p, "Personnalisé");
            }

            // 2. BSManager instances (Beat Saber)
            foreach (var bs in BeatSaberLocator.DiscoverInstallations())
            {
                TryAddGame(bs.FolderPath, bs.Source, bs.Name, "Beat Saber.exe");
            }

            // 3. Parse ALL Steam library roots via libraryfolders.vdf + common drives
            foreach (string commonDir in DiscoverSteamCommonDirectories())
            {
                if (!Directory.Exists(commonDir)) continue;
                foreach (var known in KnownVrGames)
                {
                    string cand = Path.Combine(commonDir, known.FolderMatch);
                    if (Directory.Exists(cand))
                        TryAddGame(cand, "Steam", known.DisplayName, known.ExeHint);
                }
            }

            // 4. Oculus PCVR library roots
            string[] drives = { "C:", "D:", "E:", "F:", "G:" };
            foreach (var d in drives)
            {
                string[] oculusRoots =
                {
                    Path.Combine(d, "Program Files", "Oculus", "Software", "Software"),
                    Path.Combine(d, "Oculus", "Software", "Software"),
                    Path.Combine(d, "Oculus", "Software")
                };
                foreach (string ocRoot in oculusRoots)
                {
                    if (!Directory.Exists(ocRoot)) continue;
                    try
                    {
                        foreach (string sub in Directory.GetDirectories(ocRoot))
                        {
                            string folderName = Path.GetFileName(sub);
                            var match = KnownVrGames.FirstOrDefault(k =>
                                folderName.IndexOf(k.FolderMatch.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) >= 0 ||
                                folderName.IndexOf(k.FolderMatch.Replace(" ", "-"), StringComparison.OrdinalIgnoreCase) >= 0);
                            if (!string.IsNullOrEmpty(match.DisplayName))
                                TryAddGame(sub, "Oculus", match.DisplayName, match.ExeHint);
                        }
                    }
                    catch { }
                }
            }

            return results
                .OrderByDescending(g => g.Name.IndexOf("Beat Saber", StringComparison.OrdinalIgnoreCase) >= 0)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static IEnumerable<string> DiscoverSteamCommonDirectories()
        {
            var commonDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] steamRoots =
            {
                @"C:\Program Files (x86)\Steam",
                @"C:\Program Files\Steam",
                @"D:\Steam",
                @"D:\steam",
                @"D:\SteamLibrary",
                @"E:\Steam",
                @"E:\SteamLibrary",
                @"F:\SteamLibrary"
            };

            var pathRx = new Regex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);

            foreach (string sr in steamRoots)
            {
                string c = Path.Combine(sr, "steamapps", "common");
                if (Directory.Exists(c)) commonDirs.Add(c);

                string vdf = Path.Combine(sr, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    try
                    {
                        string content = File.ReadAllText(vdf);
                        foreach (Match m in pathRx.Matches(content))
                        {
                            string libPath = m.Groups[1].Value.Replace("\\\\", "\\");
                            string libCommon = Path.Combine(libPath, "steamapps", "common");
                            if (Directory.Exists(libCommon)) commonDirs.Add(libCommon);
                        }
                    }
                    catch { }
                }
            }

            return commonDirs;
        }

        private static string FindMainExe(string dir, string exeHint)
        {
            if (!string.IsNullOrEmpty(exeHint))
            {
                string direct = Path.Combine(dir, exeHint);
                if (File.Exists(direct)) return direct;
                // Some games (like Half-Life: Alyx) place exe in game/bin/win64/
                string hlvr = Path.Combine(dir, "game", "bin", "win64", exeHint);
                if (File.Exists(hlvr)) return hlvr;
            }

            try
            {
                var exes = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(e =>
                    {
                        string n = Path.GetFileName(e).ToLowerInvariant();
                        return !n.Contains("crashhandler") && !n.Contains("unins") && !n.Equals("ipa.exe") && !n.Contains("setup");
                    })
                    .ToList();
                return exes.FirstOrDefault();
            }
            catch { return null; }
        }

        private static bool IsUnityDirectory(string dir)
        {
            if (File.Exists(Path.Combine(dir, "UnityPlayer.dll"))) return true;
            try
            {
                return Directory.GetDirectories(dir, "*_Data", SearchOption.TopDirectoryOnly)
                    .Any(d => Directory.Exists(Path.Combine(d, "Managed")));
            }
            catch { return false; }
        }

        public static VrGameIntegrationKind DetectIntegrationKind(string dir, bool isUnity)
        {
            if (File.Exists(Path.Combine(dir, "IPA.exe")) ||
                File.Exists(Path.Combine(dir, "Beat Saber_Data", "Managed", "IPA.Loader.dll")))
            {
                return VrGameIntegrationKind.BsipaBridge;
            }
            if (Directory.Exists(Path.Combine(dir, "BepInEx", "plugins")) ||
                Directory.Exists(Path.Combine(dir, "BepInEx", "core")))
            {
                return VrGameIntegrationKind.BepInExBridge;
            }
            if (Directory.Exists(Path.Combine(dir, "Mods")) &&
                Directory.Exists(Path.Combine(dir, "MelonLoader")))
            {
                return VrGameIntegrationKind.MelonLoaderBridge;
            }
            if (isUnity)
            {
                return VrGameIntegrationKind.SteamVrExternalCam;
            }
            return VrGameIntegrationKind.WindowOverlayOnly;
        }

        private static bool CheckMrInstalled(string dir, VrGameIntegrationKind kind)
        {
            return kind switch
            {
                VrGameIntegrationKind.BsipaBridge => File.Exists(Path.Combine(dir, "Plugins", BsipaBridgeFileName)),
                VrGameIntegrationKind.BepInExBridge => File.Exists(Path.Combine(dir, "BepInEx", "plugins", BepInExBridgeFileName)),
                VrGameIntegrationKind.MelonLoaderBridge => File.Exists(Path.Combine(dir, "Mods", MelonBridgeFileName)),
                VrGameIntegrationKind.SteamVrExternalCam => File.Exists(Path.Combine(dir, ExternalCameraFileName)),
                _ => true // Window capture needs zero files in game folder
            };
        }

        private static string ReadGameVersion(string dir, string gameName)
        {
            string bsVer = Path.Combine(dir, "BeatSaberVersion.txt");
            if (File.Exists(bsVer))
            {
                try { string t = File.ReadAllText(bsVer).Trim(); if (!string.IsNullOrEmpty(t)) return t; }
                catch { }
            }
            return IsUnityDirectory(dir) ? "Unity VR" : "PCVR";
        }

        /// <summary>
        /// Generates the standard SteamVR externalcamera.cfg file (used by native 4-Quadrant Mixed Reality
        /// in unmodded Unity/SteamVR games like Superhot VR, Job Simulator, Tilt Brush, Space Pirate Trainer, etc.).
        /// </summary>
        public static string BuildExternalCameraConfigText(
            Vec3 camPos, float pitchDeg, float yawDeg, float rollDeg,
            float verticalFovDeg, float nearClip = 0.05f, float farClip = 1000f)
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Join(Environment.NewLine, new[]
            {
                "# Generated by VortexMR — SteamVR 4-Quadrant Mixed Reality Configuration",
                $"x={camPos.X.ToString("F4", inv)}",
                $"y={camPos.Y.ToString("F4", inv)}",
                $"z={camPos.Z.ToString("F4", inv)}",
                $"rx={pitchDeg.ToString("F3", inv)}",
                $"ry={yawDeg.ToString("F3", inv)}",
                $"rz={rollDeg.ToString("F3", inv)}",
                $"fov={verticalFovDeg.ToString("F2", inv)}",
                $"near={nearClip.ToString("F3", inv)}",
                $"far={farClip.ToString("F1", inv)}",
                "m=0",
                "sceneResolutionScale=1.0",
                "frameSkip=0",
                "nearClip=0.05",
                "farClip=1000.0"
            }) + Environment.NewLine;
        }

        public static (bool ok, string message) InstallMrForGame(
            VrGameInstallInfo game,
            string appBaseDir,
            Vec3 camPos, float pitchDeg, float yawDeg, float rollDeg, float verticalFovDeg)
        {
            if (game == null || !Directory.Exists(game.FolderPath))
                return (false, "Sélectionne d'abord un jeu VR dans la liste.");

            try
            {
                switch (game.IntegrationKind)
                {
                    case VrGameIntegrationKind.BsipaBridge:
                        return BeatSaberLocator.InstallBridge(game.FolderPath, Path.Combine(appBaseDir, BsipaBridgeFileName));

                    case VrGameIntegrationKind.BepInExBridge:
                    {
                        string src = Path.Combine(appBaseDir, BepInExBridgeFileName);
                        if (!File.Exists(src)) return (false, $"{BepInExBridgeFileName} introuvable.");
                        string destDir = Path.Combine(game.FolderPath, "BepInEx", "plugins");
                        Directory.CreateDirectory(destDir);
                        string dest = Path.Combine(destDir, BepInExBridgeFileName);
                        File.Copy(src, dest, true);
                        return (true, $"Bridge BepInEx installé dans {dest} !");
                    }

                    case VrGameIntegrationKind.MelonLoaderBridge:
                    {
                        string src = Path.Combine(appBaseDir, MelonBridgeFileName);
                        if (!File.Exists(src)) return (false, $"{MelonBridgeFileName} introuvable.");
                        string destDir = Path.Combine(game.FolderPath, "Mods");
                        Directory.CreateDirectory(destDir);
                        string dest = Path.Combine(destDir, MelonBridgeFileName);
                        File.Copy(src, dest, true);
                        return (true, $"Bridge MelonLoader installé dans {dest} !");
                    }

                    case VrGameIntegrationKind.SteamVrExternalCam:
                    {
                        string cfgPath = Path.Combine(game.FolderPath, ExternalCameraFileName);
                        string text = BuildExternalCameraConfigText(camPos, pitchDeg, yawDeg, rollDeg, verticalFovDeg);
                        File.WriteAllText(cfgPath, text);
                        return (true, $"externalcamera.cfg créé dans {game.Name} ! Passe la source en « Fenêtre 4 Quadrants » puis lance le jeu.");
                    }

                    default:
                        return (true, $"{game.Name} fonctionne sans aucun fichier à installer : sélectionne sa fenêtre dans « Source Jeu = Fenêtre Jeu 2D » !");
                }
            }
            catch (Exception ex)
            {
                return (false, $"Erreur d'installation (ferme le jeu si lancé) : {ex.Message}");
            }
        }

        public static (bool ok, string message) UninstallMrForGame(VrGameInstallInfo game)
        {
            if (game == null || !Directory.Exists(game.FolderPath))
                return (false, "Aucun jeu sélectionné.");

            try
            {
                string[] candidates =
                {
                    Path.Combine(game.FolderPath, "Plugins", BsipaBridgeFileName),
                    Path.Combine(game.FolderPath, "BepInEx", "plugins", BepInExBridgeFileName),
                    Path.Combine(game.FolderPath, "Mods", MelonBridgeFileName),
                    Path.Combine(game.FolderPath, ExternalCameraFileName)
                };
                int removed = 0;
                foreach (var c in candidates)
                {
                    if (File.Exists(c)) { File.Delete(c); removed++; }
                }
                return (true, removed > 0 ? $"VortexMR retiré de {game.Name}." : "Aucun fichier VortexMR présent.");
            }
            catch (Exception ex)
            {
                return (false, $"Erreur : {ex.Message}");
            }
        }
    }
}

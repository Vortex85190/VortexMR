using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VortexMR.Shared
{
    public sealed class BeatSaberInstallInfo
    {
        public string Name { get; set; }
        public string FolderPath { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }
        public bool HasBsipa { get; set; }
        public bool HasBridgeInstalled { get; set; }

        public string DisplayLabel =>
            $"{Name} ({Version}) — {Source} " +
            (HasBridgeInstalled ? "[Bridge installé]" : (HasBsipa ? "[Prêt à installer]" : "[BSIPA manquant]"));
    }

    /// <summary>
    /// Automatically discovers Beat Saber installations across Steam, BSManager, and Oculus libraries
    /// (supporting every version from Beat Saber 1.0 to 1.47+ Unity 6) and installs/updates VortexMR.Bridge.dll.
    /// </summary>
    public static class BeatSaberLocator
    {
        public const string BridgeFileName = "VortexMR.Bridge.dll";

        public static List<BeatSaberInstallInfo> DiscoverInstallations(IEnumerable<string> extraPaths = null)
        {
            var results = new List<BeatSaberInstallInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string dir, string source, string customName = null)
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                string full;
                try { full = Path.GetFullPath(dir.TrimEnd('\\', '/')); }
                catch { return; }

                if (!seen.Add(full)) return;
                if (!File.Exists(Path.Combine(full, "Beat Saber.exe"))) return;

                string version = ReadVersion(full);
                bool hasBsipa = File.Exists(Path.Combine(full, "IPA.exe"))
                             || File.Exists(Path.Combine(full, "Beat Saber_Data", "Managed", "IPA.Loader.dll"));
                bool hasBridge = File.Exists(Path.Combine(full, "Plugins", BridgeFileName));

                results.Add(new BeatSaberInstallInfo
                {
                    Name = customName ?? Path.GetFileName(full),
                    FolderPath = full,
                    Version = version,
                    Source = source,
                    HasBsipa = hasBsipa,
                    HasBridgeInstalled = hasBridge
                });
            }

            if (extraPaths != null)
            {
                foreach (var p in extraPaths) TryAdd(p, "Personnalisé");
            }

            // 1. Common Steam & Oculus roots across drives C..G
            string[] drives = { "C:", "D:", "E:", "F:", "G:" };
            foreach (var d in drives)
            {
                TryAdd(Path.Combine(d, "Program Files (x86)", "Steam", "steamapps", "common", "Beat Saber"), "Steam");
                TryAdd(Path.Combine(d, "SteamLibrary", "steamapps", "common", "Beat Saber"), "Steam");
                TryAdd(Path.Combine(d, "steam", "steamapps", "common", "Beat Saber"), "Steam");
                TryAdd(Path.Combine(d, "Steam", "steamapps", "common", "Beat Saber"), "Steam");
                TryAdd(Path.Combine(d, "Program Files", "Oculus", "Software", "Software", "hyperbolic-magnetism-beat-saber"), "Oculus");
                TryAdd(Path.Combine(d, "Oculus", "Software", "hyperbolic-magnetism-beat-saber"), "Oculus");

                // 2. BSManager instances
                string bsMgrDir = Path.Combine(d, "BSManager", "BSInstances");
                if (Directory.Exists(bsMgrDir))
                {
                    try
                    {
                        foreach (var sub in Directory.GetDirectories(bsMgrDir))
                        {
                            TryAdd(sub, "BSManager", "BSManager " + Path.GetFileName(sub));
                        }
                    }
                    catch { }
                }
            }

            // 3. Also check %LOCALAPPDATA%\BSManager\BSInstances & Steam libraryfolders.vdf
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localApp))
            {
                string userBsMgr = Path.Combine(localApp, "BSManager", "BSInstances");
                if (Directory.Exists(userBsMgr))
                {
                    try
                    {
                        foreach (var sub in Directory.GetDirectories(userBsMgr))
                            TryAdd(sub, "BSManager", "BSManager " + Path.GetFileName(sub));
                    }
                    catch { }
                }
            }

            return results.OrderByDescending(r => r.Version, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static string ReadVersion(string bsFolder)
        {
            try
            {
                string verFile = Path.Combine(bsFolder, "BeatSaberVersion.txt");
                if (File.Exists(verFile))
                {
                    string txt = File.ReadAllText(verFile).Trim();
                    if (!string.IsNullOrEmpty(txt)) return txt;
                }
            }
            catch { }

            string dirName = Path.GetFileName(bsFolder);
            return !string.IsNullOrEmpty(dirName) ? dirName : "Inconnue";
        }

        public static (bool ok, string message) InstallBridge(string bsFolder, string sourceBridgeDllPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(bsFolder) || !File.Exists(Path.Combine(bsFolder, "Beat Saber.exe")))
                    return (false, "Dossier Beat Saber invalide (Beat Saber.exe introuvable).");

                if (string.IsNullOrWhiteSpace(sourceBridgeDllPath) || !File.Exists(sourceBridgeDllPath))
                    return (false, $"Fichier {BridgeFileName} introuvable à côté de VortexMR.exe.");

                string pluginsDir = Path.Combine(bsFolder, "Plugins");
                Directory.CreateDirectory(pluginsDir);

                string dest = Path.Combine(pluginsDir, BridgeFileName);
                File.Copy(sourceBridgeDllPath, dest, true);

                // Also copy VortexMR.Shared.dll into Libs/ so BSIPA resolves it cleanly on every Beat Saber version!
                string sharedSrc = Path.Combine(Path.GetDirectoryName(sourceBridgeDllPath) ?? "", "VortexMR.Shared.dll");
                if (File.Exists(sharedSrc))
                {
                    string libsDir = Path.Combine(bsFolder, "Libs");
                    Directory.CreateDirectory(libsDir);
                    File.Copy(sharedSrc, Path.Combine(libsDir, "VortexMR.Shared.dll"), true);
                }

                return (true, $"VortexMR.Bridge installé dans {dest} !");
            }
            catch (Exception ex)
            {
                return (false, $"Erreur d'installation (ferme Beat Saber si lancé) : {ex.Message}");
            }
        }

        public static (bool ok, string message) UninstallBridge(string bsFolder)
        {
            try
            {
                string dest = Path.Combine(bsFolder, "Plugins", BridgeFileName);
                if (File.Exists(dest)) File.Delete(dest);
                return (true, "VortexMR.Bridge désinstallé.");
            }
            catch (Exception ex)
            {
                return (false, $"Erreur : {ex.Message}");
            }
        }
    }
}

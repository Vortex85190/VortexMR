using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using VortexMR.App.Engine;
using VortexMR.Shared;

namespace VortexMR.App
{
    public partial class MainWindow : Window
    {
        private const long GameTimeoutTicks = TimeSpan.TicksPerSecond * 3;

        private readonly VortexMrSettings _settings;
        private readonly VortexMrIpcChannel _ipc;
        private readonly Direct3DCompositor _compositor;
        private readonly WebcamCaptureService _webcam;
        private readonly AiBackgroundRemover _aiRemover;
        private readonly Spout2Sender _spout;
        private readonly UnityCaptureSender _virtualCam;
        private readonly GameWindowCaptureService _gameWindowCapture;
        private readonly DispatcherTimer _renderTimer;

        private WriteableBitmap _previewBitmap;
        private OutputWindow _outputWindow;
        private byte[] _compositeBgra;
        private byte[] _gameWinBgra;
        private byte[] _aiMatteR8;
        private int _aiMatteW, _aiMatteH;
        private long _lastProcessedWebcamFrame = -1;

        private PreviewViewMode _viewMode = PreviewViewMode.Composite;
        private VortexMrIpcState _lastGameState;
        private bool _gameConnected;
        private bool _isLoadingUi = true;

        // Interactive modes
        private bool _eyedropperActive;
        private bool _calibrationActive;
        private readonly List<CalibrationSample> _calibSamples = new List<CalibrationSample>();

        // FPS counter
        private readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
        private int _fpsFrameCount;

        public MainWindow()
        {
            InitializeComponent();

            _settings = VortexMrSettings.Load();
            _ipc = new VortexMrIpcChannel(initializeDefaults: true);
            _compositor = new Direct3DCompositor();
            _webcam = new WebcamCaptureService();
            _aiRemover = new AiBackgroundRemover();
            _spout = new Spout2Sender();
            _virtualCam = new UnityCaptureSender();
            _gameWindowCapture = new GameWindowCaptureService();

            if (!_compositor.Initialize(_settings.OutputWidth, _settings.OutputHeight))
            {
                MessageBox.Show("Impossible d'initialiser Direct3D 11 sur ce GPU.", "VortexMR", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            _aiRemover.TryLoadExistingModel();

            ApplySettingsToUi();
            RefreshVrRuntimes();
            RefreshBeatSaberList();
            RefreshGameWindowList();
            RefreshWebcamList();
            UpdateVirtualCamStatus();

            _isLoadingUi = false;

            _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16) // ~60 FPS
            };
            _renderTimer.Tick += RenderTick;
            _renderTimer.Start();
        }

        private void ApplySettingsToUi()
        {
            ChkEnableBridgeCapture.IsChecked = _settings.EnableBridgeCapture;
            VrRuntimeCombo.SelectedIndex = (int)_settings.PreferredVrRuntime;
            GameCaptureModeCombo.SelectedIndex = (int)_settings.GameCaptureMode;
            GameWindowPanel.Visibility = _settings.GameCaptureMode != GameCaptureSourceMode.AutoBridge ? Visibility.Visible : Visibility.Collapsed;
            SliderFgLuma.Value = _settings.FgLumaCutoff;

            // Resolution
            string resTag = $"{_settings.OutputWidth}x{_settings.OutputHeight}";
            for (int i = 0; i < ResolutionCombo.Items.Count; i++)
            {
                if (ResolutionCombo.Items[i] is ComboBoxItem ci && (ci.Tag as string) == resTag)
                {
                    ResolutionCombo.SelectedIndex = i;
                    break;
                }
            }

            ChkMirrorWebcam.IsChecked = _settings.MirrorWebcam;
            SliderWebcamDelay.Value = _settings.WebcamDelayMs;
            _webcam.DelayMs = _settings.WebcamDelayMs;
            LblWebcamDelay.Text = $"{_settings.WebcamDelayMs} ms";

            KeyingModeCombo.SelectedIndex = (int)_settings.KeyingMode;
            UpdateKeyingPanels();

            SliderChromaSim.Value = _settings.ChromaSimilarity;
            SliderChromaSmooth.Value = _settings.ChromaSmoothness;
            SliderChromaDespill.Value = _settings.ChromaDespill;
            SliderAiThreshold.Value = _settings.AiThreshold;
            SliderAiSoftness.Value = _settings.AiSoftness;
            SliderCropL.Value = _settings.CropLeft;
            SliderCropR.Value = _settings.CropRight;
            SliderCropT.Value = _settings.CropTop;
            SliderCropB.Value = _settings.CropBottom;
            UpdateKeyColorSwatch();
            AiStatusText.Text = _aiRemover.StatusText;

            CalibHandCombo.SelectedIndex = _settings.CalibrationControllerHand == 0 ? 0 : 1;
            ApplyCameraPoseToSliders();
            RefreshProfilesCombo();

            ChkEnableSpout.IsChecked = _settings.EnableSpout2;
            TxtSpoutName.Text = string.IsNullOrWhiteSpace(_settings.SpoutSenderName) ? "VortexMR" : _settings.SpoutSenderName;
            ChkEnableVirtualCam.IsChecked = _settings.EnableVirtualCamera;
        }

        private void ApplyCameraPoseToSliders()
        {
            bool prev = _isLoadingUi;
            _isLoadingUi = true;
            var c = _settings.ActiveCamera;
            SliderCamX.Value = Math.Clamp(c.PosX, -5f, 5f);
            SliderCamY.Value = Math.Clamp(c.PosY, 0.2f, 3.5f);
            SliderCamZ.Value = Math.Clamp(c.PosZ, -5f, 5f);
            SliderCamPitch.Value = Math.Clamp(c.PitchDeg, -60f, 60f);
            SliderCamYaw.Value = Math.Clamp(c.YawDeg, -180f, 180f);
            SliderCamRoll.Value = Math.Clamp(c.RollDeg, -30f, 30f);
            SliderCamFov.Value = Math.Clamp(c.VerticalFovDeg, 28f, 95f);
            SliderDepthOffset.Value = Math.Clamp(c.DepthOffset, -1f, 1f);
            UpdateCameraLabels();
            _isLoadingUi = prev;
        }

        private void UpdateCameraLabels()
        {
            var c = _settings.ActiveCamera;
            LblCamX.Text = $"{c.PosX:F2} m";
            LblCamY.Text = $"{c.PosY:F2} m";
            LblCamZ.Text = $"{c.PosZ:F2} m";
            LblCamPitch.Text = $"{c.PitchDeg:F1}°";
            LblCamYaw.Text = $"{c.YawDeg:F1}°";
            LblCamRoll.Text = $"{c.RollDeg:F1}°";
            LblCamFov.Text = $"{c.VerticalFovDeg:F1}°";
            LblDepthOff.Text = $"{c.DepthOffset:+0.00;-0.00;0.00} m";
        }

        private void UpdateKeyColorSwatch()
        {
            byte r = (byte)Math.Clamp((int)(_settings.KeyColorR * 255f), 0, 255);
            byte g = (byte)Math.Clamp((int)(_settings.KeyColorG * 255f), 0, 255);
            byte b = (byte)Math.Clamp((int)(_settings.KeyColorB * 255f), 0, 255);
            KeyColorSwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        private void UpdateKeyingPanels()
        {
            ChromaPanel.Visibility = _settings.KeyingMode == KeyingMode.ChromaKey ? Visibility.Visible : Visibility.Collapsed;
            AiPanel.Visibility = _settings.KeyingMode == KeyingMode.AiBackgroundRemoval ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderTick(object sender, EventArgs e)
        {
            long nowTicks = DateTime.UtcNow.Ticks;

            // 1. Push App -> Beat Saber Bridge IPC state
            _ipc.WriteAppSection(
                heartbeatTicks: nowTicks,
                desiredWidth: _settings.OutputWidth,
                desiredHeight: _settings.OutputHeight,
                enableCapture: _settings.EnableBridgeCapture,
                camPos: _settings.GetCameraPos(),
                camRot: _settings.GetCameraRot(),
                verticalFov: _settings.ActiveCamera.VerticalFovDeg,
                depthOffset: _settings.ActiveCamera.DepthOffset);

            // 2. Read Bridge -> App state OR capture VR game window (4-Quadrant SteamVR / 2D Overlay)
            _ipc.Read(out _lastGameState);
            _gameConnected = _lastGameState.Magic == VortexMrIpcState.MagicValue
                          && _lastGameState.GameHeartbeatTicks > 0
                          && (nowTicks - _lastGameState.GameHeartbeatTicks) < GameTimeoutTicks;

            bool hasGameWindow = false;
            if (_settings.GameCaptureMode != GameCaptureSourceMode.AutoBridge)
            {
                if (GameWindowCombo.SelectedItem is CapturableWindowInfo winInfo &&
                    _gameWindowCapture.TryCaptureWindowBgra(winInfo.Hwnd, ref _gameWinBgra, out int gw, out int gh))
                {
                    _compositor.UploadGameWindowBgra(_gameWinBgra, gw, gh);
                    hasGameWindow = true;
                    string modeLbl = _settings.GameCaptureMode == GameCaptureSourceMode.WindowQuadrant4 ? "4-Quadrants" : "Fenêtre 2D";
                    GameStatusText.Text = $"Capture ({modeLbl}) : {winInfo.ProcessName}";
                    GameStatusPill.Background = new SolidColorBrush(Color.FromRgb(20, 83, 45));
                    TelemetryText.Text = $"Fenêtre capturée : {winInfo.Title} ({gw}x{gh})";
                }
                else
                {
                    GameStatusText.Text = "Sélectionne la fenêtre du jeu VR...";
                    GameStatusPill.Background = new SolidColorBrush(Color.FromRgb(39, 39, 42));
                    TelemetryText.Text = "Onglet 1 → Choisis la fenêtre ouverte de ton jeu VR (ou clique Actualiser les fenêtres).";
                }
            }
            else if (_gameConnected)
            {
                _compositor.UpdateGameSharedHandles(_lastGameState.BgSharedHandle, _lastGameState.FgSharedHandle);
                string ver = VortexMrIpcChannel.DecodeGameVersion(in _lastGameState);
                GameStatusText.Text = $"Connecté : {ver}";
                GameStatusPill.Background = new SolidColorBrush(Color.FromRgb(20, 83, 45));
                TelemetryText.Text =
                    $"HMD ({_lastGameState.HmdPosition.X:F2}, {_lastGameState.HmdPosition.Y:F2}, {_lastGameState.HmdPosition.Z:F2})  |  " +
                    $"G: {(_lastGameState.LeftControllerValid != 0 ? "OK" : "--")}  |  " +
                    $"D: {(_lastGameState.RightControllerValid != 0 ? "OK" : "--")}  |  " +
                    $"Plan coupe: {_lastGameState.CurrentPlayerDepth:F2}m";
            }
            else
            {
                _compositor.UpdateGameSharedHandles(0, 0);
                GameStatusText.Text = "En attente d'un jeu VR...";
                GameStatusPill.Background = new SolidColorBrush(Color.FromRgb(39, 39, 42));
                TelemetryText.Text = "Lance un jeu VR avec Bridge installé, ou passe en mode Fenêtre 4-Quadrants / 2D dans l'onglet 1.";
            }

            // 3. Fetch latest latency-synced webcam frame & run optional AI/Diff matte
            bool hasWebcam = _webcam.TryGetFrame(out byte[] camBgra, out int camW, out int camH);
            bool hasAiMatte = false;
            WebcamShortText.Text = $"Source : {_webcam.StatusMessage}";
            ActiveSourceInfoText.Text = _webcam.IsRunning ? $"En cours : {_webcam.StatusMessage}" : "Aucune source active — clique « Démarrer la source »";

            if (hasWebcam)
            {
                long curCamFrame = _webcam.FrameCounter;
                if (curCamFrame != _lastProcessedWebcamFrame)
                {
                    _lastProcessedWebcamFrame = curCamFrame;
                    _compositor.UploadWebcamBgra(camBgra, camW, camH);

                    if (_settings.KeyingMode == KeyingMode.AiBackgroundRemoval)
                    {
                        if (_aiRemover.IsModelLoaded &&
                            _aiRemover.TryRunSegmentation(camBgra, camW, camH, ref _aiMatteR8, out _aiMatteW, out _aiMatteH))
                        {
                            _compositor.UploadAiMatteR8(_aiMatteR8, _aiMatteW, _aiMatteH);
                            hasAiMatte = true;
                        }
                        else if (_webcam.HasBackgroundSnapshot &&
                                 _webcam.TryComputeBackgroundDiffMatte(camBgra, camW, camH, 1.0f - _settings.AiThreshold, ref _aiMatteR8))
                        {
                            _aiMatteW = camW;
                            _aiMatteH = camH;
                            _compositor.UploadAiMatteR8(_aiMatteR8, _aiMatteW, _aiMatteH);
                            hasAiMatte = true;
                        }
                    }
                }
                else
                {
                    hasAiMatte = _settings.KeyingMode == KeyingMode.AiBackgroundRemoval && _aiMatteR8 != null;
                }
            }

            // 4. GPU Composite + Spout2 + WPF WriteableBitmap + Pop-Out Window + VirtualCam
            _compositor.EnsureOutputTarget(_settings.OutputWidth, _settings.OutputHeight);
            if (_compositor.RenderComposite(_settings, _viewMode, _gameConnected, hasWebcam, hasAiMatte, ref _compositeBgra, hasGameWindow))
            {
                int w = _compositor.OutputWidth;
                int h = _compositor.OutputHeight;

                if (_previewBitmap == null || _previewBitmap.PixelWidth != w || _previewBitmap.PixelHeight != h)
                {
                    _previewBitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                    PreviewImage.Source = _previewBitmap;
                }

                _previewBitmap.WritePixels(new Int32Rect(0, 0, w, h), _compositeBgra, w * 4, 0);
                _outputWindow?.SetSource(_previewBitmap);

                // Native Spout2 zero-copy GPU share
                if (_settings.EnableSpout2 && _compositor.OutputSharedHandle != IntPtr.Zero)
                {
                    string spoutName = string.IsNullOrWhiteSpace(_settings.SpoutSenderName) ? "VortexMR" : _settings.SpoutSenderName;
                    _spout.UpdateSender(spoutName, _compositor.OutputSharedHandle, (uint)w, (uint)h, 87);
                    SpoutStatusShort.Text = $"Spout2 : {spoutName}";
                    SpoutStatusShort.Foreground = (Brush)FindResource("AccentGreen");
                }
                else
                {
                    if (_spout.IsActive) _spout.Unregister();
                    SpoutStatusShort.Text = "Spout2 : OFF";
                    SpoutStatusShort.Foreground = (Brush)FindResource("TextMuted");
                }

                // Virtual Camera feed
                if (_settings.EnableVirtualCamera)
                {
                    _virtualCam.SendFrameBgra(_compositeBgra, w, h);
                }
            }

            // 5. Update Calibration Overlay & FPS
            if (_calibrationActive)
                RedrawCalibrationOverlay();

            _fpsFrameCount++;
            if (_fpsWatch.ElapsedMilliseconds >= 500)
            {
                double fps = _fpsFrameCount * 1000.0 / _fpsWatch.ElapsedMilliseconds;
                FpsText.Text = $"{fps:F0} FPS";
                _fpsFrameCount = 0;
                _fpsWatch.Restart();
            }
        }

        // --- TAB 1 : RUNTIME VR (META LINK / VIRTUAL DESKTOP VDXR / STEAMVR) ---
        private void RefreshVrRuntimes()
        {
            var runtimes = VrRuntimeManager.DetectRuntimes();
            var selected = runtimes.FirstOrDefault(r => r.Kind == _settings.PreferredVrRuntime) ?? runtimes[0];
            var sysActive = runtimes.FirstOrDefault(r => r.IsSystemActive);

            string badge = selected.Kind switch
            {
                VrRuntimeKind.MetaLink => "Meta Link (Sans SteamVR)",
                VrRuntimeKind.VirtualDesktop => "VDXR (Sans SteamVR)",
                _ => "SteamVR"
            };
            RuntimePillText.Text = badge;

            string instTxt = selected.IsInstalled ? "Installé" : "Non détecté";
            string srvTxt = selected.IsServiceRunning ? "Service actif" : "Service en veille";
            string sysTxt = sysActive != null ? VrRuntimeManager.GetShortName(sysActive.Kind) : "Inconnu";

            RuntimeStatusDetail.Text =
                $"{VrRuntimeManager.GetShortName(selected.Kind)} : {instTxt} ({srvTxt})  |  OpenXR Windows actuel : {sysTxt}";

            if (selected.Kind != VrRuntimeKind.SteamVr && _settings.GameCaptureMode == GameCaptureSourceMode.WindowQuadrant4)
            {
                BridgeInstallFeedback.Text = "Info : en mode Meta Link / Virtual Desktop (sans SteamVR), utilise « Bridge GPU Zéro-Copie » (recommandé) ou « Fenêtre Jeu 2D ».";
            }
        }

        private void VrRuntimeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.PreferredVrRuntime = (VrRuntimeKind)Math.Clamp(VrRuntimeCombo.SelectedIndex, 0, 2);
            _settings.Save();
            RefreshVrRuntimes();
        }

        private void RefreshRuntimes_Click(object sender, RoutedEventArgs e) => RefreshVrRuntimes();

        private void LaunchSelectedGame_Click(object sender, RoutedEventArgs e)
        {
            if (BsInstallList.SelectedItem is not VrGameInstallInfo info)
            {
                BridgeInstallFeedback.Foreground = (Brush)FindResource("AccentPink");
                BridgeInstallFeedback.Text = "Sélectionne d'abord un jeu VR dans la liste ci-dessous.";
                return;
            }

            var (ok, msg) = VrRuntimeManager.LaunchGameWithRuntime(info, _settings.PreferredVrRuntime);
            BridgeInstallFeedback.Foreground = (Brush)FindResource(ok ? "AccentGreen" : "AccentPink");
            BridgeInstallFeedback.Text = msg;
            RefreshVrRuntimes();
        }

        private void SetSystemOpenXr_Click(object sender, RoutedEventArgs e)
        {
            var (ok, msg) = VrRuntimeManager.SetSystemActiveRuntime(_settings.PreferredVrRuntime);
            BridgeInstallFeedback.Foreground = (Brush)FindResource(ok ? "AccentGreen" : "AccentPink");
            BridgeInstallFeedback.Text = msg;
            RefreshVrRuntimes();
        }

        // --- TAB 1 : JEUX VR UNIVERSEL ---
        private void RefreshBeatSaberList()
        {
            var installs = VrGameLocator.DiscoverAllVrGames(_settings.ExtraBeatSaberPaths);
            BsInstallList.ItemsSource = installs;
            if (installs.Count > 0 && BsInstallList.SelectedIndex < 0)
                BsInstallList.SelectedIndex = 0;
        }

        private void RefreshGameWindowList()
        {
            var wins = GameWindowCaptureService.EnumerateGameWindows();
            GameWindowCombo.ItemsSource = wins;
            if (wins.Count > 0 && GameWindowCombo.SelectedIndex < 0)
                GameWindowCombo.SelectedIndex = 0;
        }

        private void RefreshGameWindows_Click(object sender, RoutedEventArgs e) => RefreshGameWindowList();

        private void GameCaptureModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.GameCaptureMode = (GameCaptureSourceMode)Math.Clamp(GameCaptureModeCombo.SelectedIndex, 0, 2);
            GameWindowPanel.Visibility = _settings.GameCaptureMode != GameCaptureSourceMode.AutoBridge ? Visibility.Visible : Visibility.Collapsed;
            if (_settings.GameCaptureMode != GameCaptureSourceMode.AutoBridge) RefreshGameWindowList();
            _settings.Save();
        }

        private void RefreshBsInstalls_Click(object sender, RoutedEventArgs e) => RefreshBeatSaberList();

        private void AddCustomBsFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Sélectionne le fichier .exe de n'importe quel jeu VR",
                Filter = "Jeu VR (*.exe)|*.exe"
            };
            if (dlg.ShowDialog() == true)
            {
                string dir = System.IO.Path.GetDirectoryName(dlg.FileName);
                if (!string.IsNullOrEmpty(dir) && !_settings.ExtraBeatSaberPaths.Contains(dir, StringComparer.OrdinalIgnoreCase))
                {
                    _settings.ExtraBeatSaberPaths.Add(dir);
                    _settings.Save();
                }
                RefreshBeatSaberList();
            }
        }

        private void InstallBridge_Click(object sender, RoutedEventArgs e)
        {
            if (BsInstallList.SelectedItem is not VrGameInstallInfo info)
            {
                BridgeInstallFeedback.Text = "Sélectionne d'abord un jeu VR dans la liste.";
                return;
            }

            var cam = _settings.ActiveCamera;
            var (ok, msg) = VrGameLocator.InstallMrForGame(
                info, AppContext.BaseDirectory,
                _settings.GetCameraPos(), cam.PitchDeg, cam.YawDeg, cam.RollDeg, cam.VerticalFovDeg);
            BridgeInstallFeedback.Foreground = (Brush)FindResource(ok ? "AccentGreen" : "AccentPink");
            BridgeInstallFeedback.Text = msg;

            if (ok && info.IntegrationKind == VrGameIntegrationKind.SteamVrExternalCam)
                GameCaptureModeCombo.SelectedIndex = (int)GameCaptureSourceMode.WindowQuadrant4;
            else if (ok && info.IntegrationKind == VrGameIntegrationKind.WindowOverlayOnly)
                GameCaptureModeCombo.SelectedIndex = (int)GameCaptureSourceMode.WindowOverlay2D;

            RefreshBeatSaberList();
        }

        private void UninstallBridge_Click(object sender, RoutedEventArgs e)
        {
            if (BsInstallList.SelectedItem is not VrGameInstallInfo info) return;
            var (ok, msg) = VrGameLocator.UninstallMrForGame(info);
            BridgeInstallFeedback.Foreground = (Brush)FindResource(ok ? "AccentCyan" : "AccentPink");
            BridgeInstallFeedback.Text = msg;
            RefreshBeatSaberList();
        }

        private void ResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (ResolutionCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
            {
                var parts = tag.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                {
                    _settings.OutputWidth = w;
                    _settings.OutputHeight = h;
                    _settings.Save();
                }
            }
        }

        // --- TAB 2 : WEBCAM & KEYING ---
        private void RefreshWebcamList()
        {
            var cams = WebcamCaptureService.EnumerateDevices();
            WebcamCombo.ItemsSource = cams;
            if (cams.Count > 0)
            {
                int found = cams.FindIndex(c => c.Index == _settings.WebcamIndex);
                WebcamCombo.SelectedIndex = found >= 0 ? found : 0;
            }
        }

        private void RefreshWebcams_Click(object sender, RoutedEventArgs e) => RefreshWebcamList();

        private void WebcamCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi || !_webcam.IsRunning) return;
            if (WebcamCombo.SelectedItem is WebcamDeviceInfo info)
            {
                _settings.WebcamIndex = info.Index;
                _settings.Save();
                _webcam.Start(info.Index, _settings.OutputWidth, _settings.OutputHeight, _settings.TargetFps, info.FilePath);
            }
        }

        private void ToggleWebcam_Click(object sender, RoutedEventArgs e)
        {
            if (_webcam.IsRunning)
            {
                _webcam.Stop();
                BtnToggleWebcam.Content = "Démarrer la source";
            }
            else
            {
                var info = WebcamCombo.SelectedItem as WebcamDeviceInfo;
                int devIdx = info != null ? info.Index : WebcamDeviceInfo.TestGreenScreenIndex;
                _settings.WebcamIndex = devIdx;
                _settings.Save();
                _webcam.Start(devIdx, _settings.OutputWidth, _settings.OutputHeight, _settings.TargetFps, info?.FilePath);
                BtnToggleWebcam.Content = "Arrêter la source";
            }
        }

        private void OpenMediaFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Choisis une vidéo ou image de test (ex. personne sur fond vert ou salon)",
                Filter = "Vidéos & Images|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.png;*.jpg;*.jpeg;*.webp|Tous les fichiers|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                _webcam.Start(WebcamDeviceInfo.VideoFileIndex, _settings.OutputWidth, _settings.OutputHeight, _settings.TargetFps, dlg.FileName);
                BtnToggleWebcam.Content = "Arrêter la source";
            }
        }

        private void KeyingModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.KeyingMode = (KeyingMode)Math.Clamp(KeyingModeCombo.SelectedIndex, 0, 2);
            UpdateKeyingPanels();
            _settings.Save();
        }

        private void Eyedropper_Click(object sender, RoutedEventArgs e)
        {
            _calibrationActive = false;
            _eyedropperActive = !_eyedropperActive;
            UpdateInteractiveBanner();
        }

        private async void DownloadAiModel_Click(object sender, RoutedEventArgs e)
        {
            BtnDownloadAi.IsEnabled = false;
            AiStatusText.Text = "Téléchargement du modèle IA en cours...";
            var (ok, msg) = await _aiRemover.DownloadDefaultModelAsync();
            AiStatusText.Text = ok ? _aiRemover.StatusText : msg;
            BtnDownloadAi.IsEnabled = true;
        }

        private void ImportOnnx_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Importer un modèle ONNX de segmentation portrait",
                Filter = "Modèle ONNX (*.onnx)|*.onnx"
            };
            if (dlg.ShowDialog() == true)
            {
                _aiRemover.LoadModel(dlg.FileName);
                AiStatusText.Text = _aiRemover.StatusText;
            }
        }

        private void CaptureEmptyBg_Click(object sender, RoutedEventArgs e)
        {
            if (!_webcam.IsRunning)
            {
                AiStatusText.Text = "Démarre d'abord la webcam (sors du champ 1 seconde) puis clique Capturer fond vide.";
                return;
            }
            _webcam.CaptureEmptyBackgroundSnapshot();
            AiStatusText.Text = "Fond vide capturé ! Reviens devant la caméra pour voir le détourage.";
        }

        // --- TAB 3 : CALIBRATION 3 POINTS ---
        private void StartCalibration_Click(object sender, RoutedEventArgs e)
        {
            _eyedropperActive = false;
            _calibSamples.Clear();
            _calibrationActive = true;
            ViewModeCombo.SelectedIndex = (int)PreviewViewMode.WebcamOnly;
            CalibStatusText.Text = "Point 1/3 : tiens la manette bien visible à GAUCHE devant la webcam et clique sur sa pointe.";
            UpdateInteractiveBanner();
            RedrawCalibrationOverlay();
        }

        private void CancelCalibration_Click(object sender, RoutedEventArgs e)
        {
            _calibrationActive = false;
            _calibSamples.Clear();
            OverlayCanvas.Children.Clear();
            ViewModeCombo.SelectedIndex = (int)PreviewViewMode.Composite;
            CalibStatusText.Text = "Calibration annulée.";
            UpdateInteractiveBanner();
        }

        private void PreviewContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_eyedropperActive && !_calibrationActive) return;
            if (!TryGetNormalizedPreviewUv(e.GetPosition(PreviewContainer), out float u, out float v))
                return;

            if (_eyedropperActive)
            {
                if (_webcam.TrySampleColorRgb(u, v, _settings.MirrorWebcam, out float r, out float g, out float b))
                {
                    _settings.KeyColorR = r;
                    _settings.KeyColorG = g;
                    _settings.KeyColorB = b;
                    _settings.Save();
                    UpdateKeyColorSwatch();
                }
                _eyedropperActive = false;
                UpdateInteractiveBanner();
                return;
            }

            if (_calibrationActive)
            {
                bool useRight = CalibHandCombo.SelectedIndex != 0;
                bool valid = _gameConnected && (useRight ? _lastGameState.RightControllerValid != 0 : _lastGameState.LeftControllerValid != 0);
                Vec3 worldPt = useRight ? _lastGameState.RightControllerPosition : _lastGameState.LeftControllerPosition;

                if (!valid)
                {
                    CalibStatusText.Text = "Manette VR non détectée ! Vérifie que Beat Saber est lancé et que la manette est suivie.";
                    return;
                }

                float clickU = _settings.MirrorWebcam ? (1f - u) : u;
                _calibSamples.Add(new CalibrationSample
                {
                    WorldPoint = worldPt,
                    ScreenU = clickU,
                    ScreenV = v
                });

                int needed = ChkOptimizeFov.IsChecked == true ? 4 : 3;
                if (_calibSamples.Count < needed)
                {
                    CalibStatusText.Text = $"Point {_calibSamples.Count}/{needed} enregistré ! Déplace la manette ailleurs (profondeur/hauteur différente) et clique sur sa pointe.";
                    UpdateInteractiveBanner();
                    RedrawCalibrationOverlay();
                }
                else
                {
                    double aspect = (double)_settings.OutputWidth / Math.Max(1, _settings.OutputHeight);
                    var res = CameraCalibrationSolver.Solve(
                        _calibSamples,
                        aspect: aspect,
                        initialVerticalFovDeg: _settings.ActiveCamera.VerticalFovDeg,
                        optimizeFov: ChkOptimizeFov.IsChecked == true,
                        imageHeightPx: _settings.OutputHeight);

                    _calibrationActive = false;
                    OverlayCanvas.Children.Clear();
                    ViewModeCombo.SelectedIndex = (int)PreviewViewMode.Composite;
                    UpdateInteractiveBanner();

                    if (res.Success)
                    {
                        _settings.ActiveCamera.PosX = res.Position.X;
                        _settings.ActiveCamera.PosY = res.Position.Y;
                        _settings.ActiveCamera.PosZ = res.Position.Z;
                        _settings.ActiveCamera.PitchDeg = res.PitchDeg;
                        _settings.ActiveCamera.YawDeg = res.YawDeg;
                        _settings.ActiveCamera.RollDeg = res.RollDeg;
                        _settings.ActiveCamera.VerticalFovDeg = res.VerticalFovDeg;
                        _settings.Save();
                        ApplyCameraPoseToSliders();
                    }
                    CalibStatusText.Text = res.Message;
                }
            }
        }

        private bool TryGetNormalizedPreviewUv(Point ptInContainer, out float u, out float v)
        {
            u = 0; v = 0;
            if (PreviewImage.ActualWidth <= 1 || PreviewImage.ActualHeight <= 1) return false;
            Point ptInImage = PreviewContainer.TranslatePoint(ptInContainer, PreviewImage);
            u = (float)(ptInImage.X / PreviewImage.ActualWidth);
            v = (float)(ptInImage.Y / PreviewImage.ActualHeight);
            return u >= 0f && u <= 1f && v >= 0f && v <= 1f;
        }

        private void UpdateInteractiveBanner()
        {
            if (_eyedropperActive)
            {
                PreviewContainer.Cursor = Cursors.Cross;
                InteractiveBanner.Visibility = Visibility.Visible;
                InteractiveBannerText.Text = "PIPETTE ACTIVE : clique sur ton fond vert dans l'aperçu pour choisir la couleur exacte.";
            }
            else if (_calibrationActive)
            {
                PreviewContainer.Cursor = Cursors.Cross;
                int needed = ChkOptimizeFov.IsChecked == true ? 4 : 3;
                InteractiveBanner.Visibility = Visibility.Visible;
                InteractiveBannerText.Text = $"CALIBRATION ({_calibSamples.Count}/{needed}) : clique sur la pointe de ta manette VR dans l'image.";
            }
            else
            {
                PreviewContainer.Cursor = Cursors.Arrow;
                InteractiveBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void RedrawCalibrationOverlay()
        {
            OverlayCanvas.Children.Clear();
            if (PreviewImage.ActualWidth <= 1 || PreviewImage.ActualHeight <= 1) return;

            Point imgOrigin = PreviewImage.TranslatePoint(new Point(0, 0), PreviewContainer);
            for (int i = 0; i < _calibSamples.Count; i++)
            {
                var s = _calibSamples[i];
                float dispU = _settings.MirrorWebcam ? (1f - s.ScreenU) : s.ScreenU;
                double px = imgOrigin.X + dispU * PreviewImage.ActualWidth;
                double py = imgOrigin.Y + s.ScreenV * PreviewImage.ActualHeight;

                var ring = new Ellipse
                {
                    Width = 22, Height = 22,
                    Stroke = Brushes.HotPink, StrokeThickness = 2.5,
                    Fill = new SolidColorBrush(Color.FromArgb(70, 236, 72, 153))
                };
                Canvas.SetLeft(ring, px - 11);
                Canvas.SetTop(ring, py - 11);
                OverlayCanvas.Children.Add(ring);

                var lbl = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.Bold,
                    FontSize = 12
                };
                Canvas.SetLeft(lbl, px - 4);
                Canvas.SetTop(lbl, py - 8);
                OverlayCanvas.Children.Add(lbl);
            }
        }

        private void CameraSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isLoadingUi) return;
            var c = _settings.ActiveCamera;
            c.PosX = (float)SliderCamX.Value;
            c.PosY = (float)SliderCamY.Value;
            c.PosZ = (float)SliderCamZ.Value;
            c.PitchDeg = (float)SliderCamPitch.Value;
            c.YawDeg = (float)SliderCamYaw.Value;
            c.RollDeg = (float)SliderCamRoll.Value;
            c.VerticalFovDeg = (float)SliderCamFov.Value;
            c.DepthOffset = (float)SliderDepthOffset.Value;
            UpdateCameraLabels();
            _settings.Save();
        }

        private void ResetCameraPose_Click(object sender, RoutedEventArgs e)
        {
            _settings.ActiveCamera = new CameraProfile();
            _settings.Save();
            ApplyCameraPoseToSliders();
        }

        private void RefreshProfilesCombo()
        {
            ProfilesCombo.ItemsSource = null;
            ProfilesCombo.ItemsSource = _settings.SavedProfiles.Select(p => p.Name).ToList();
            if (_settings.SavedProfiles.Count > 0) ProfilesCombo.SelectedIndex = 0;
        }

        private void SaveProfile_Click(object sender, RoutedEventArgs e)
        {
            string name = (TxtProfileName.Text ?? "").Trim();
            if (string.IsNullOrEmpty(name)) return;

            var c = _settings.ActiveCamera;
            var copy = new CameraProfile
            {
                Name = name,
                PosX = c.PosX, PosY = c.PosY, PosZ = c.PosZ,
                PitchDeg = c.PitchDeg, YawDeg = c.YawDeg, RollDeg = c.RollDeg,
                VerticalFovDeg = c.VerticalFovDeg, DepthOffset = c.DepthOffset
            };

            _settings.SavedProfiles.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            _settings.SavedProfiles.Add(copy);
            _settings.ActiveProfileName = name;
            _settings.Save();
            RefreshProfilesCombo();
            CalibStatusText.Text = $"Profil « {name} » sauvegardé !";
        }

        private void LoadProfile_Click(object sender, RoutedEventArgs e)
        {
            if (ProfilesCombo.SelectedItem is not string name) return;
            var match = _settings.SavedProfiles.FirstOrDefault(p => p.Name == name);
            if (match == null) return;
            _settings.ActiveCamera = new CameraProfile
            {
                Name = match.Name,
                PosX = match.PosX, PosY = match.PosY, PosZ = match.PosZ,
                PitchDeg = match.PitchDeg, YawDeg = match.YawDeg, RollDeg = match.RollDeg,
                VerticalFovDeg = match.VerticalFovDeg, DepthOffset = match.DepthOffset
            };
            _settings.Save();
            ApplyCameraPoseToSliders();
            CalibStatusText.Text = $"Profil « {name} » chargé !";
        }

        private void DeleteProfile_Click(object sender, RoutedEventArgs e)
        {
            if (ProfilesCombo.SelectedItem is not string name) return;
            _settings.SavedProfiles.RemoveAll(p => p.Name == name);
            _settings.Save();
            RefreshProfilesCombo();
        }

        // --- TAB 4 : SORTIE OBS ---
        private void SpoutName_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            string name = (TxtSpoutName.Text ?? "").Trim();
            if (string.IsNullOrEmpty(name)) name = "VortexMR";
            _settings.SpoutSenderName = name;
            _settings.Save();
        }

        private void ToggleOutputWindow_Click(object sender, RoutedEventArgs e)
        {
            if (_outputWindow != null)
            {
                _outputWindow.Close();
                _outputWindow = null;
                BtnPopoutWindow.Content = "Ouvrir la Fenêtre OBS dédiée";
                return;
            }

            _outputWindow = new OutputWindow();
            _outputWindow.Closed += (_, _) =>
            {
                _outputWindow = null;
                BtnPopoutWindow.Content = "Ouvrir la Fenêtre OBS dédiée";
            };
            if (_previewBitmap != null) _outputWindow.SetSource(_previewBitmap);
            _outputWindow.Show();
            BtnPopoutWindow.Content = "Fermer la Fenêtre OBS dédiée";
        }

        private void UpdateVirtualCamStatus()
        {
            bool installed = UnityCaptureSender.IsUnityCaptureFilterInstalled();
            VirtualCamStatusText.Text = installed
                ? "Driver UnityCapture détecté : sélectionne « Unity Video Capture » comme webcam dans OBS ou Discord."
                : "Driver UnityCapture non détecté sur ce PC. Utilise Spout2 ou la Fenêtre dédiée (recommandé pour OBS), ou installe UnityCapture (Install.bat) pour activer la caméra virtuelle DirectShow.";
        }

        // --- COMMON CONTROL HANDLERS ---
        private void ViewModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ViewModeCombo == null) return;
            _viewMode = (PreviewViewMode)Math.Clamp(ViewModeCombo.SelectedIndex, 0, 4);
        }

        private void SettingsControl_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.EnableBridgeCapture = ChkEnableBridgeCapture.IsChecked == true;
            _settings.MirrorWebcam = ChkMirrorWebcam.IsChecked == true;
            _settings.CalibrationControllerHand = CalibHandCombo.SelectedIndex == 0 ? 0 : 1;
            _settings.EnableSpout2 = ChkEnableSpout.IsChecked == true;
            _settings.EnableVirtualCamera = ChkEnableVirtualCam.IsChecked == true;
            _settings.Save();
        }

        private void SettingsSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isLoadingUi) return;
            _settings.FgLumaCutoff = (float)SliderFgLuma.Value;
            _settings.WebcamDelayMs = (int)Math.Round(SliderWebcamDelay.Value);
            _webcam.DelayMs = _settings.WebcamDelayMs;
            LblWebcamDelay.Text = $"{_settings.WebcamDelayMs} ms";

            _settings.ChromaSimilarity = (float)SliderChromaSim.Value;
            _settings.ChromaSmoothness = (float)SliderChromaSmooth.Value;
            _settings.ChromaDespill = (float)SliderChromaDespill.Value;
            LblSim.Text = $"{_settings.ChromaSimilarity:F2}";
            LblSmooth.Text = $"{_settings.ChromaSmoothness:F2}";
            LblDespill.Text = $"{_settings.ChromaDespill:F2}";

            _settings.AiThreshold = (float)SliderAiThreshold.Value;
            _settings.AiSoftness = (float)SliderAiSoftness.Value;
            LblAiThr.Text = $"{_settings.AiThreshold:F2}";
            LblAiSoft.Text = $"{_settings.AiSoftness:F2}";

            _settings.CropLeft = (float)SliderCropL.Value;
            _settings.CropRight = (float)SliderCropR.Value;
            _settings.CropTop = (float)SliderCropT.Value;
            _settings.CropBottom = (float)SliderCropB.Value;

            _settings.Save();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _renderTimer?.Stop();
            _settings.Save();
            try { _outputWindow?.Close(); } catch { }
            _webcam?.Dispose();
            _aiRemover?.Dispose();
            _spout?.Dispose();
            _virtualCam?.Dispose();
            _gameWindowCapture?.Dispose();
            _compositor?.Dispose();
            _ipc?.Dispose();
        }
    }
}

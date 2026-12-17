# VortexMR — Mixed Reality Universelle pour PCVR (Sans SteamVR)

Application Windows autonome de **Réalité Mixte (Mixed Reality)** pour **Beat Saber (`1.0` → `1.47.0+` Unity 6)** et tous les jeux PCVR (Unity, SteamVR, Unreal, Source 2), utilisable **100 % sans SteamVR** avec **Meta Quest Link / Air Link**, **Virtual Desktop (VDXR)** ou **SteamVR**.

---

## Points forts

- **100 % utilisable SANS SteamVR** : choix direct du runtime (**Meta Link**, **Virtual Desktop VDXR**, **SteamVR**) via `XR_RUNTIME_JSON`.
- **Bridges GPU Zéro-Copie DirectX 11** (`VortexMR.Bridge.dll` BSIPA, `VortexMR.Bridge.BepInEx.dll`, `VortexMR.Bridge.MelonLoader.dll`) : transfert VRAM pur (`D3D11_RESOURCE_MISC_SHARED`, `0` `ReadPixels`), 0 % d'impact GPU quand VortexMR est fermé.
- **Calibration Caméra 3D façon LIV — tout seul à la Gâchette VR (0 souris)** :
  1. **Point 1 (CENTRE, proche caméra ~40 cm)** : aligne ta manette VR sur la grande croix `+` à l'écran et **appuie sur la gâchette VR (Trigger)**.
  2. **Point 2 (GAUCHE, loin dans ta zone de jeu)** : recule, aligne sur la croix `+` → **Gâchette VR**.
  3. **Point 3 (DROITE, loin dans ta zone de jeu)** : aligne sur la croix `+` → **Gâchette VR**.
  - Résolution 3D automatique + **vérification live par les 2 manettes virtuelles** (rose & bleu cyan) + **mode Photo gelée** en alternative + **import `externalcamera.cfg` (LIV)** en 1 clic !
- **Détourage GPU avec ou sans fond vert** :
  - **Fond vert / bleu** : Chroma Key YCbCr + anti-reflets (Despill) + Pipette 1 clic.
  - **Sans fond vert — IA Corps Entier RVM (GPU DirectML)** : `RobustVideoMatting` (`rvm_mobilenetv3_fp32.onnx`) à mémoire temporelle récurrente, conçu pour tout le corps + casque VR à 2–3 m.
  - **Sans fond vert — Pièce vide (Fixe 3s)** : mémorisation de la pièce vide avec compte à rebours sonore 3s + filtrage morphologique anti-bruit.
- **3 sorties OBS** : **Spout2 natif (`VortexMR`)**, **Fenêtre OBS dédiée sans bordure (F11)**, et **Caméra Virtuelle (`UnityCapture`)**.

---

## Compilation & Vérification

```powershell
Get-Process VortexMR -ErrorAction SilentlyContinue | Stop-Process -Force
powershell -ExecutionPolicy Bypass -File .\scripts\verify-all.ps1
```

---

## Licence

**Propriétaire — Tous droits réservés.** Voir [LICENSE](LICENSE).  
Toute copie, redistribution ou retransmission du code source sans autorisation écrite explicite est strictement interdite.

# VortexMR — Mixed Reality Universelle pour Jeux VR (Alternative simple à LIV)

**VortexMR** est une alternative ultra-simple, légère et open-source à **LIV** pour filmer tes parties de **VR en Mixed Reality** (toi dans le jeu, avec les objets/sabres qui passent devant ET derrière toi), compatible avec **Beat Saber de la première version à la dernière (`1.0` → `1.47.0+` Unity 6)** ET **tous les grands jeux PCVR** (*Pistol Whip, Synth Riders, Gorilla Tag, Blade & Sorcery, BONELAB, BONEWORKS, Superhot VR, Half-Life: Alyx, Ragnarock, Job Simulator, Pavlov VR, VTOL VR, H3VR, Into the Radius, Eleven Table Tennis, Audio Trip, OhShape, Tilt Brush, Walkabout Mini Golf, RUMBLE, Phasmophobia, VRChat, Kayak VR…*).

---

## Comment VortexMR prend en charge tous les jeux VR ?
VortexMR embarque **3 moteurs de capture complémentaires** sélectionnables en 1 clic dans l'onglet **`1. Jeux VR`** :
1. **Bridges GPU Zéro-Copie DirectX 11 (`BSIPA` + `BepInEx` + `MelonLoader`)** :
   - **`VortexMR.Bridge.dll` (BSIPA)** : Beat Saber de `1.0` jusqu'à `1.47.0+` (Unity 2018 → Unity 6), sans aucune dépendance à `Main.dll`, `SiraUtil` ou `BSML`.
   - **`VortexMR.Bridge.BepInEx.dll` (BepInEx 5)** : Gorilla Tag, Blade & Sorcery, H3VR, VTOL VR, Phasmophobia, etc.
   - **`VortexMR.Bridge.MelonLoader.dll` (MelonLoader)** : BONELAB, BONEWORKS, Synth Riders, Pistol Whip, Audio Trip, RUMBLE, etc.
   - Rend **Arrière-plan (Background)** + **Premier-plan (Foreground)** en zéro-copie VRAM (`D3D11_RESOURCE_MISC_SHARED`) → 0 % d'impact quand VortexMR est fermé.
2. **Mode Natif SteamVR 4-Quadrants (`externalcamera.cfg` — Zéro mod)** :
   - Génère automatiquement `externalcamera.cfg` dans le jeu et découpe sur le GPU la fenêtre 4 quadrants (Foreground + Alpha + Background) des jeux Unity/SteamVR non moddés (*Superhot VR, Job Simulator, Tilt Brush, Space Pirate Trainer, Beat Saber SteamVR…*).
3. **Mode Capture Fenêtre 2D (100 % des jeux PCVR)** :
   - Capture la fenêtre de n'importe quel jeu Unreal / Source 2 (*Half-Life: Alyx, Ragnarock, Pavlov, Kayak VR, Moss…*) pour t'incruster proprement en fond vert ou détourage IA.

---

## Guide de démarrage rapide (4 étapes)

### 1. Onglet `1. Jeux VR` — Choisir ton Runtime VR (Sans SteamVR !) & Installer le Bridge
1. Lance **`VortexMR.exe`** (ou double-clique sur `Launch_VortexMR.bat`).
2. **Choisis ton Runtime VR en haut de l'onglet 1** :
   - **`Meta Quest Link / Air Link (Sans SteamVR)`** — lance tes jeux directement en OpenXR Meta / Oculus (`-vrmode oculus` auto sur les anciennes versions), **sans jamais ouvrir SteamVR** !
   - **`Virtual Desktop — VDXR (Sans SteamVR)`** — utilise le runtime ultra-rapide **VDXR** de Virtual Desktop via `XR_RUNTIME_JSON`, **zéro SteamVR** !
   - **`SteamVR (OpenXR / OpenVR)`** — si tu préfères SteamVR ou le mode 4-Quadrants `externalcamera.cfg`.
   - *(Tu peux cliquer **`Lancer le jeu (ce Runtime)`** pour démarrer directement sans droits admin, ou **`Définir OpenXR système`** si tu lances depuis BSManager / Steam.)*
3. Sélectionne ton jeu VR dans la liste (Beat Saber, BONELAB, VRChat, VTOL VR, Pistol Whip, etc.) et clique sur **`Installer / Activer MR`**.

### 2. Onglet `2. Caméra` — Webcam & Détourage (Fond vert ou Sans fond vert)
1. Choisis ta webcam / carte d'acquisition et clique sur **`Démarrer Webcam`**.
   - **Pas encore de webcam ni de fond vert ?** Utilise directement les sources intégrées **`[TEST] Simulateur Joueur + Fond Vert`**, **`[TEST] Simulateur Salon (Test IA)`**, ou le bouton **`Vidéo / Image...`** pour lire n'importe quelle vidéo `.mp4`/`.png` en boucle ! *(Tu peux aussi utiliser ton téléphone comme webcam via DroidCam / Camo / Iriun.)*
2. Choisis ton mode de détourage :
   - **Fond vert / bleu (Chroma Key GPU)** : clique sur **`Pipette couleur`**, puis clique directement sur ton fond vert dans l'aperçu. Ajuste ensuite **Tolérance**, **Lissage des bords** et **Anti-reflets verts (Despill)**.
   - **Sans fond vert (IA DirectML / Fond vide)** :
     - Clique sur **`Télécharger Modèle IA`** pour activer le détourage IA temps réel sur ton GPU (DirectML — AMD / NVIDIA / Intel), ou importe n'importe quel modèle portrait `.onnx`.
     - *(Option hors-ligne instantanée)* : sors 1 seconde du champ et clique sur **`Capturer fond vide`**.
3. Ajuste **`Synchronisation latence webcam (ms)`** si ta webcam a un léger retard par rapport aux sabres, et **`Recadrage (Crop)`** pour masquer les côtés hors du fond vert.

### 3. Onglet `3. Calibration` — Calibration guidée en 3 points (sans tracker)
1. Choisis la manette que tu tiens (`Manette Droite` ou `Manette Gauche`).
2. Clique sur **`Lancer Calibration 3 Points`** *(coche **`Calculer FOV (4 pts)`** si tu veux aussi calculer automatiquement l'angle FOV de ta webcam avec 4 clics)*.
3. Tiens ta manette bien visible devant la webcam à **3 positions bien espacées** (gauche, droite, haut/bas ou plus près/loin) et clique sur son extrémité sur l'aperçu à chaque fois.
4. VortexMR calcule automatiquement la position 3D (`X, Y, Z`) et l'orientation (`Pitch, Yaw, Roll`) exactes de ta caméra !
5. Tu peux ensuite affiner en direct avec les curseurs (dont **`Plan de coupe joueur`** pour régler exactement où les sabres passent devant/derrière toi) et sauvegarder des **Profils Caméra**.

### 4. Onglet `4. Sortie OBS` — Récupérer le rendu dans OBS Studio
Tu as **3 choix** directement intégrés :
1. **Spout2 (Recommandé — 0 latence GPU)** : laisse **`Activer le flux Spout2 natif`** coché (`VortexMR`). Dans OBS, ajoute une source **`Spout2 Capture`** → sélectionne **`VortexMR`**.
2. **Fenêtre de sortie dédiée (Zéro plugin OBS)** : clique sur **`Ouvrir la Fenêtre OBS dédiée`** (double-clic ou `F11` pour le mode sans bordure), puis ajoute une **`Capture de fenêtre`** dans OBS sur `VortexMR Output (OBS)`.
3. **Caméra Virtuelle Windows** : active l'option si tu as le driver open-source **UnityCapture** installé pour utiliser VortexMR comme webcam dans OBS / Discord.

---

## Compiler & vérifier depuis les sources
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\verify-all.ps1
```
Prérequis : Windows 10/11 x64, GPU DirectX 11, `.NET 9 SDK`.

## Crédits & Licence
- **Direction & tests VR :** **Vortex (`Vortex85190`)**
- **Développement assisté par IA :** Co-conçu et implémenté avec **Google Antigravity** (**Gemini / Google DeepMind**).
- **Licence :** MIT ([LICENSE](LICENSE))

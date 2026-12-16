# VortexMR — Mixed Reality simplifiée pour Beat Saber (Toutes Versions)

**VortexMR** est une alternative ultra-simple, légère et open-source à **LIV** pour filmer tes parties de **Beat Saber en Mixed Reality** (toi dans le jeu, avec les sabres, notes et murs qui passent devant ET derrière toi), compatible **de la première version de Beat Saber jusqu'à la dernière (`1.0` → `1.29.1` → `1.40.8` → `1.47.0+` Unity 6)**.

---

## Pourquoi VortexMR fonctionne sur toutes les versions de Beat Saber ?
Contrairement aux mods classiques qui cassent à chaque mise à jour de Beat Saber :
- Le mini-plugin **`VortexMR.Bridge.dll` (~25 Ko)** ne référence **aucune classe interne de Beat Saber** (zéro dépendance à `Main.dll`, `SiraUtil`, `BSML` ou `Harmony`). Il utilise uniquement `UnityEngine.CoreModule` + `BSIPA` et lit les manettes VR par réflexion compatible de Unity 2018 jusqu'à Unity 6.
- Le rendu **Arrière-plan (Background)** + **Premier-plan (Foreground)** est transféré en **zéro-copie VRAM (DirectX 11 Shared Texture)** vers l'application autonome **`VortexMR.exe`** (0 % d'impact quand VortexMR est fermé, impact quasi nul en jeu).

---

## Guide de démarrage rapide (4 étapes)

### 1. Onglet `1. Beat Saber` — Installer le Bridge en 1 clic
1. Lance **`VortexMR.exe`** (ou double-clique sur `Launch_VortexMR.bat`).
2. Tes installations Beat Saber (Steam, BSManager, Oculus) apparaissent automatiquement (ou ajoute un dossier manuellement avec **`+ Dossier...`**).
3. Sélectionne ton instance Beat Saber (avec **BSIPA** installé) et clique sur **`Installer / MAJ Bridge`**.
4. Lance Beat Saber → le bandeau en haut passe au vert : **`Connecté : Beat Saber ...`**.

### 2. Onglet `2. Caméra` — Webcam & Détourage (Fond vert ou Sans fond vert)
1. Choisis ta webcam / carte d'acquisition et clique sur **`Démarrer Webcam`**.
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

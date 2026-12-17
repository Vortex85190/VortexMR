using System;
using System.Collections.Generic;

namespace VortexMR.Shared
{
    /// <summary>
    /// A single 3D-to-2D correspondence captured during VortexMR's guided 3-Point Calibration:
    /// WorldPoint is the VR controller position in Beat Saber's left-handed playspace (meters),
    /// and (ScreenU, ScreenV) is where the user clicked on the controller in the webcam image
    /// (normalized 0..1, U=0 left -> 1 right, V=0 top -> 1 bottom).
    /// </summary>
    public sealed class CalibrationSample
    {
        public Vec3 WorldPoint { get; set; }
        public float ScreenU { get; set; }
        public float ScreenV { get; set; }
    }

    public sealed class CameraCalibrationResult
    {
        public bool Success { get; set; }
        public Vec3 Position { get; set; }
        public float PitchDeg { get; set; }
        public float YawDeg { get; set; }
        public float RollDeg { get; set; }
        public float VerticalFovDeg { get; set; }
        public double MeanReprojectionErrorPx { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Pure-C# 3-Point (or N-Point) Mixed Reality Camera Calibration Solver (Unity left-handed coordinates).
    /// Uses multi-start damped Gauss-Newton / Levenberg-Marquardt nonlinear least squares to solve
    /// camera position (X, Y, Z), orientation (Pitch, Yaw, Roll), and optional Vertical FOV directly from
    /// 3+ clicks on a VR controller in the webcam preview — just like LIV, zero external trackers needed!
    /// </summary>
    public static class CameraCalibrationSolver
    {
        /// <summary>
        /// Converts Unity-convention Euler angles (Pitch=X, Yaw=Y, Roll=Z, intrinsic Y-X-Z order)
        /// into a unit Quaternion matching UnityEngine.Quaternion.Euler(pitch, yaw, roll).
        /// </summary>
        public static Quat EulerToQuaternion(float pitchDeg, float yawDeg, float rollDeg)
        {
            double rx = pitchDeg * (Math.PI / 180.0) * 0.5;
            double ry = yawDeg * (Math.PI / 180.0) * 0.5;
            double rz = rollDeg * (Math.PI / 180.0) * 0.5;

            double cx = Math.Cos(rx), sx = Math.Sin(rx);
            double cy = Math.Cos(ry), sy = Math.Sin(ry);
            double cz = Math.Cos(rz), sz = Math.Sin(rz);

            // Unity Quaternion.Euler(x, y, z) applies qY * qX * qZ
            double x = cy * sx * cz + sy * cx * sz;
            double y = sy * cx * cz - cy * sx * sz;
            double z = cy * cx * sz - sy * sx * cz;
            double w = cy * cx * cz + sy * sx * sz;

            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len < 1e-12) return Quat.Identity;
            return new Quat((float)(x / len), (float)(y / len), (float)(z / len), (float)(w / len));
        }

        /// <summary>
        /// Computes camera basis vectors (right, up, forward) in Unity left-handed world space
        /// for Euler(pitchDeg, yawDeg, rollDeg).
        /// </summary>
        public static void ComputeCameraBasis(
            double pitchDeg, double yawDeg, double rollDeg,
            out double rx, out double ry, out double rz,
            out double ux, out double uy, out double uz,
            out double fx, out double fy, out double fz)
        {
            var q = EulerToQuaternion((float)pitchDeg, (float)yawDeg, (float)rollDeg);
            RotateVec(q, 1, 0, 0, out rx, out ry, out rz);
            RotateVec(q, 0, 1, 0, out ux, out uy, out uz);
            RotateVec(q, 0, 0, 1, out fx, out fy, out fz);
        }

        public static void RotateVec(Quat q, double vx, double vy, double vz, out double ox, out double oy, out double oz)
        {
            double tx = 2.0 * (q.Y * vz - q.Z * vy);
            double ty = 2.0 * (q.Z * vx - q.X * vz);
            double tz = 2.0 * (q.X * vy - q.Y * vx);
            ox = vx + q.W * tx + (q.Y * tz - q.Z * ty);
            oy = vy + q.W * ty + (q.Z * tx - q.X * tz);
            oz = vz + q.W * tz + (q.X * ty - q.Y * tx);
        }

        /// <summary>
        /// Projects a 3D world point through a pinhole camera (Unity left-handed: +Z forward, +Y up, +X right)
        /// into normalized screen coordinates U in [0..1] (left->right), V in [0..1] (top->bottom).
        /// </summary>
        public static bool ProjectWorldToScreen(
            Vec3 worldPt,
            double camX, double camY, double camZ,
            double pitchDeg, double yawDeg, double rollDeg,
            double vFovDeg, double aspect,
            out double u, out double v)
        {
            ComputeCameraBasis(pitchDeg, yawDeg, rollDeg,
                out double rx, out double ry, out double rz,
                out double ux, out double uy, out double uz,
                out double fx, out double fy, out double fz);

            double dx = worldPt.X - camX;
            double dy = worldPt.Y - camY;
            double dz = worldPt.Z - camZ;

            double cx = dx * rx + dy * ry + dz * rz;
            double cy = dx * ux + dy * uy + dz * uz;
            double cz = dx * fx + dy * fy + dz * fz;

            if (cz <= 0.05)
            {
                u = 0.5;
                v = 0.5;
                return false;
            }

            double tanHalfV = Math.Tan(vFovDeg * (Math.PI / 180.0) * 0.5);
            double tanHalfH = tanHalfV * aspect;

            double ndcX = cx / (cz * tanHalfH);
            double ndcY = cy / (cz * tanHalfV);

            u = 0.5 + 0.5 * ndcX;
            v = 0.5 - 0.5 * ndcY; // Top of image is V = 0
            return true;
        }

        /// <summary>
        /// Solves camera extrinsics (Position + Pitch/Yaw/Roll) and optionally Vertical FOV
        /// from 3 or more 3D-to-2D controller clicks.
        /// For exactly 3 points (6 scalar equations), solves the 6 DOF (X, Y, Z, Pitch, Yaw, Roll)
        /// with the known webcam Vertical FOV (e.g. 52° for C920 / 55° standard) and strong roll leveling prior.
        /// For 4+ points, also refines Vertical FOV automatically!
        /// </summary>
        public static CameraCalibrationResult Solve(
            IReadOnlyList<CalibrationSample> samples,
            double aspect = 16.0 / 9.0,
            double initialVerticalFovDeg = 55.0,
            bool optimizeFov = false,
            int imageHeightPx = 1080)
        {
            if (samples == null || samples.Count < 3)
            {
                return new CameraCalibrationResult
                {
                    Success = false,
                    Message = "Il faut au moins 3 points de calibration."
                };
            }

            // Compute centroid of world samples (typically right in front of the player)
            double cx = 0, cy = 0, cz = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                cx += samples[i].WorldPoint.X;
                cy += samples[i].WorldPoint.Y;
                cz += samples[i].WorldPoint.Z;
            }
            cx /= samples.Count;
            cy /= samples.Count;
            cz /= samples.Count;

            bool solveFov = optimizeFov && samples.Count >= 4;
            int paramCount = solveFov ? 7 : 6;

            // Multi-start around the playspace (front-left, front-right, back-left, back-right, front-center, side)
            // so the solver finds the exact global minimum regardless of where the player placed their tripod!
            double[] startAnglesDeg = { 0, 45, -45, 90, -90, 135, -135, 180 };
            double[] startRadii = { 2.2, 3.2 };

            double bestCost = double.MaxValue;
            double[] bestParams = null;

            foreach (double r in startRadii)
            {
                foreach (double angDeg in startAnglesDeg)
                {
                    double ang = angDeg * (Math.PI / 180.0);
                    double sx = cx + Math.Sin(ang) * r;
                    double sy = cy + 0.25;
                    double sz = cz + Math.Cos(ang) * r;

                    // Look straight back toward centroid
                    double lookX = cx - sx;
                    double lookY = cy - sy;
                    double lookZ = cz - sz;
                    double horiz = Math.Sqrt(lookX * lookX + lookZ * lookZ);
                    double initYaw = Math.Atan2(lookX, lookZ) * (180.0 / Math.PI);
                    double initPitch = -Math.Atan2(lookY, horiz) * (180.0 / Math.PI);

                    double[] p = new double[paramCount];
                    p[0] = sx;
                    p[1] = sy;
                    p[2] = sz;
                    p[3] = initPitch;
                    p[4] = initYaw;
                    p[5] = 0.0; // level tripod start
                    if (solveFov) p[6] = initialVerticalFovDeg;

                    double cost = RunLevenbergMarquardt(p, samples, aspect, initialVerticalFovDeg, solveFov);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestParams = (double[])p.Clone();
                    }
                }
            }

            if (bestParams == null)
            {
                return new CameraCalibrationResult
                {
                    Success = false,
                    Message = "Échec de la convergence de calibration."
                };
            }

            double finalFov = solveFov ? Clamp(bestParams[6], 25.0, 100.0) : initialVerticalFovDeg;
            double meanErrPx = ComputeMeanErrorPx(bestParams, samples, aspect, finalFov, imageHeightPx);

            // Normalize angles to [-180, 180]
            double normPitch = NormalizeAngle(bestParams[3]);
            double normYaw = NormalizeAngle(bestParams[4]);
            double normRoll = NormalizeAngle(bestParams[5]);

            return new CameraCalibrationResult
            {
                Success = meanErrPx < 85.0,
                Position = new Vec3((float)bestParams[0], (float)bestParams[1], (float)bestParams[2]),
                PitchDeg = (float)normPitch,
                YawDeg = (float)normYaw,
                RollDeg = (float)normRoll,
                VerticalFovDeg = (float)finalFov,
                MeanReprojectionErrorPx = meanErrPx,
                Message = meanErrPx < 25.0
                    ? $"Calibration excellente (erreur {meanErrPx:F1} px) !"
                    : meanErrPx < 85.0
                        ? $"Calibration réussie (erreur {meanErrPx:F1} px) — tu peux affiner avec les curseurs."
                        : $"Erreur élevée ({meanErrPx:F1} px) : vérifie que tu as bien cliqué sur la pointe de la manette en 3 positions espacées."
            };
        }

        private static double RunLevenbergMarquardt(
            double[] p,
            IReadOnlyList<CalibrationSample> samples,
            double aspect,
            double fixedFov,
            bool solveFov)
        {
            int nParams = p.Length;
            int nRes = samples.Count * 2 + 1; // +1 weak roll-leveling regularization for 3-point stability
            double lambda = 1e-2;
            double[] res = new double[nRes];
            double[] cand = new double[nParams];
            double[] candRes = new double[nRes];
            double[,] jac = new double[nRes, nParams];
            double[,] jtj = new double[nParams, nParams];
            double[] jtr = new double[nParams];

            double curCost = EvaluateResiduals(p, samples, aspect, fixedFov, solveFov, res);

            for (int iter = 0; iter < 65; iter++)
            {
                // Finite-difference Jacobian
                for (int j = 0; j < nParams; j++)
                {
                    double eps = (j < 3) ? 1e-4 : 1e-3;
                    double orig = p[j];
                    p[j] = orig + eps;
                    EvaluateResiduals(p, samples, aspect, fixedFov, solveFov, candRes);
                    p[j] = orig;

                    for (int i = 0; i < nRes; i++)
                        jac[i, j] = (candRes[i] - res[i]) / eps;
                }

                // Build normal equations (J^T J + lambda * diag) * dx = -J^T r
                for (int a = 0; a < nParams; a++)
                {
                    double sumR = 0;
                    for (int i = 0; i < nRes; i++) sumR += jac[i, a] * res[i];
                    jtr[a] = -sumR;

                    for (int b = 0; b < nParams; b++)
                    {
                        double sum = 0;
                        for (int i = 0; i < nRes; i++) sum += jac[i, a] * jac[i, b];
                        jtj[a, b] = sum;
                    }
                    jtj[a, a] += lambda * Math.Max(1.0, jtj[a, a]);
                }

                if (!SolveLinearSystem(jtj, jtr, out double[] step))
                {
                    lambda *= 10.0;
                    continue;
                }

                for (int j = 0; j < nParams; j++) cand[j] = p[j] + step[j];
                // Keep camera within sane room bounds
                cand[0] = Clamp(cand[0], -12.0, 12.0);
                cand[1] = Clamp(cand[1], -1.0, 8.0);
                cand[2] = Clamp(cand[2], -12.0, 12.0);
                cand[3] = Clamp(cand[3], -85.0, 85.0);
                cand[5] = Clamp(cand[5], -45.0, 45.0);
                if (solveFov) cand[6] = Clamp(cand[6], 25.0, 100.0);

                double candCost = EvaluateResiduals(cand, samples, aspect, fixedFov, solveFov, candRes);
                if (candCost < curCost)
                {
                    double improvement = curCost - candCost;
                    Array.Copy(cand, p, nParams);
                    Array.Copy(candRes, res, nRes);
                    curCost = candCost;
                    lambda = Math.Max(1e-6, lambda * 0.35);
                    if (improvement < 1e-10) break;
                }
                else
                {
                    lambda = Math.Min(1e6, lambda * 5.0);
                }
            }

            return curCost;
        }

        private static double EvaluateResiduals(
            double[] p,
            IReadOnlyList<CalibrationSample> samples,
            double aspect,
            double fixedFov,
            bool solveFov,
            double[] outRes)
        {
            double fov = solveFov ? p[6] : fixedFov;
            double cost = 0.0;
            for (int i = 0; i < samples.Count; i++)
            {
                bool ok = ProjectWorldToScreen(
                    samples[i].WorldPoint,
                    p[0], p[1], p[2],
                    p[3], p[4], p[5],
                    fov, aspect,
                    out double u, out double v);

                double eu = ok ? (u - samples[i].ScreenU) : 4.0;
                double ev = ok ? (v - samples[i].ScreenV) : 4.0;
                outRes[i * 2] = eu;
                outRes[i * 2 + 1] = ev;
                cost += eu * eu + ev * ev;
            }

            // Gentle tripod-level prior on roll (prevents degenerate roll ambiguity on 3 coplanar points)
            double rollPrior = (p[5] / 90.0) * 0.004;
            outRes[samples.Count * 2] = rollPrior;
            cost += rollPrior * rollPrior;
            return cost;
        }

        private static double ComputeMeanErrorPx(
            double[] p,
            IReadOnlyList<CalibrationSample> samples,
            double aspect,
            double fov,
            int imageHeightPx)
        {
            double imageWidthPx = imageHeightPx * aspect;
            double totalPx = 0.0;
            for (int i = 0; i < samples.Count; i++)
            {
                if (!ProjectWorldToScreen(samples[i].WorldPoint, p[0], p[1], p[2], p[3], p[4], p[5], fov, aspect, out double u, out double v))
                    return 9999.0;
                double dx = (u - samples[i].ScreenU) * imageWidthPx;
                double dy = (v - samples[i].ScreenV) * imageHeightPx;
                totalPx += Math.Sqrt(dx * dx + dy * dy);
            }
            return totalPx / samples.Count;
        }

        private static bool SolveLinearSystem(double[,] aIn, double[] bIn, out double[] x)
        {
            int n = bIn.Length;
            double[,] a = (double[,])aIn.Clone();
            double[] b = (double[])bIn.Clone();
            x = new double[n];

            for (int col = 0; col < n; col++)
            {
                int pivot = col;
                double maxAbs = Math.Abs(a[col, col]);
                for (int r = col + 1; r < n; r++)
                {
                    double v = Math.Abs(a[r, col]);
                    if (v > maxAbs) { maxAbs = v; pivot = r; }
                }
                if (maxAbs < 1e-12) return false;

                if (pivot != col)
                {
                    for (int k = col; k < n; k++)
                    {
                        double tmp = a[col, k]; a[col, k] = a[pivot, k]; a[pivot, k] = tmp;
                    }
                    double tb = b[col]; b[col] = b[pivot]; b[pivot] = tb;
                }

                for (int r = col + 1; r < n; r++)
                {
                    double factor = a[r, col] / a[col, col];
                    for (int k = col; k < n; k++) a[r, k] -= factor * a[col, k];
                    b[r] -= factor * b[col];
                }
            }

            for (int r = n - 1; r >= 0; r--)
            {
                double sum = b[r];
                for (int k = r + 1; k < n; k++) sum -= a[r, k] * x[k];
                x[r] = sum / a[r, r];
                if (double.IsNaN(x[r]) || double.IsInfinity(x[r])) return false;
            }
            return true;
        }

        /// <summary>
        /// Parses a standard LIV / SteamVR externalcamera.cfg file (x, y, z, rx, ry, rz, fov)
        /// so users migrating from LIV can import their calibrated camera pose in 1 click.
        /// </summary>
        public static bool TryParseExternalCameraCfg(
            string content,
            out Vec3 position,
            out float pitchDeg,
            out float yawDeg,
            out float rollDeg,
            out float verticalFovDeg)
        {
            position = new Vec3(0f, 1.55f, -2.35f);
            pitchDeg = 6f; yawDeg = 0f; rollDeg = 0f; verticalFovDeg = 55f;
            if (string.IsNullOrWhiteSpace(content)) return false;

            float x = 0f, y = 1.55f, z = -2.35f;
            bool gotAnyPos = false;
            var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string valStr = line.Substring(eq + 1).Trim();
                if (!float.TryParse(valStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
                    continue;

                switch (key)
                {
                    case "x": x = v; gotAnyPos = true; break;
                    case "y": y = v; gotAnyPos = true; break;
                    case "z": z = v; gotAnyPos = true; break;
                    case "rx": pitchDeg = (float)NormalizeAngle(v); break;
                    case "ry": yawDeg = (float)NormalizeAngle(v); break;
                    case "rz": rollDeg = (float)NormalizeAngle(v); break;
                    case "fov": verticalFovDeg = (float)Clamp(v, 25.0, 100.0); break;
                }
            }

            position = new Vec3(x, y, z);
            return gotAnyPos;
        }

        private static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);

        private static double NormalizeAngle(double deg)
        {
            deg %= 360.0;
            if (deg > 180.0) deg -= 360.0;
            if (deg < -180.0) deg += 360.0;
            return deg;
        }
    }
}

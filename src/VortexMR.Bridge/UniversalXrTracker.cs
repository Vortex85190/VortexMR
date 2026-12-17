using System;
using System.Reflection;
using UnityEngine;

namespace VortexMR.Bridge
{
    /// <summary>
    /// Version-agnostic reflection-based VR HMD & Controller pose reader.
    /// Supports Unity 2019 -> Unity 6 (UnityEngine.XR.InputDevices) AND automatically falls back
    /// to legacy Unity 2017/2018 (UnityEngine.XR.InputTracking / UnityEngine.VR.InputTracking)
    /// so Beat Saber from 0.10/1.0 through 1.47.0+ works from a single compiled DLL!
    /// </summary>
    internal sealed class UniversalXrTracker
    {
        private bool _initialized;

        // Modern XR (Unity 2019 -> Unity 6: Meta Link OpenXR, Virtual Desktop VDXR, SteamVR)
        private Type _xrNodeType;
        private MethodInfo _getDeviceAtXrNode;
        private MethodInfo _getDevicesWithChars;
        private System.Collections.IList _charDeviceList;
        private object _charHead;
        private object _charLeft;
        private object _charRight;
        private MethodInfo _tryGetVec3;
        private MethodInfo _tryGetQuat;
        private MethodInfo _tryGetFloat;
        private MethodInfo _tryGetBool;
        private object _usagePos;
        private object _usageRot;
        private object _usageTrigger;
        private object _usageTriggerBtn;
        private object _usageGrip;
        private object _nodeHead;
        private object _nodeLeft;
        private object _nodeRight;

        // Legacy XR (Unity 2017/2018)
        private MethodInfo _legacyGetLocalPos;
        private MethodInfo _legacyGetLocalRot;
        private object _legacyHead;
        private object _legacyLeft;
        private object _legacyRight;

        private readonly object[] _args1 = new object[1];
        private readonly object[] _args2 = new object[2];

        public void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                Type inputDevicesType = FindType("UnityEngine.XR.InputDevices");
                Type commonUsagesType = FindType("UnityEngine.XR.CommonUsages");
                Type xrNodeType = FindType("UnityEngine.XR.XRNode");

                if (inputDevicesType != null && commonUsagesType != null && xrNodeType != null)
                {
                    _xrNodeType = xrNodeType;
                    _getDeviceAtXrNode = inputDevicesType.GetMethod("GetDeviceAtXRNode", BindingFlags.Public | BindingFlags.Static);
                    _nodeHead = Enum.Parse(xrNodeType, "Head");
                    _nodeLeft = Enum.Parse(xrNodeType, "LeftHand");
                    _nodeRight = Enum.Parse(xrNodeType, "RightHand");

                    FieldInfo posField = commonUsagesType.GetField("devicePosition", BindingFlags.Public | BindingFlags.Static);
                    FieldInfo rotField = commonUsagesType.GetField("deviceRotation", BindingFlags.Public | BindingFlags.Static);
                    FieldInfo trigField = commonUsagesType.GetField("trigger", BindingFlags.Public | BindingFlags.Static);
                    FieldInfo trigBtnField = commonUsagesType.GetField("triggerButton", BindingFlags.Public | BindingFlags.Static);
                    FieldInfo gripField = commonUsagesType.GetField("grip", BindingFlags.Public | BindingFlags.Static);
                    _usagePos = posField?.GetValue(null);
                    _usageRot = rotField?.GetValue(null);
                    _usageTrigger = trigField?.GetValue(null);
                    _usageTriggerBtn = trigBtnField?.GetValue(null);
                    _usageGrip = gripField?.GetValue(null);

                    Type deviceType = _getDeviceAtXrNode?.ReturnType;
                    if (deviceType != null && _usagePos != null && _usageRot != null)
                    {
                        foreach (var m in deviceType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                        {
                            if (m.Name != "TryGetFeatureValue") continue;
                            var ps = m.GetParameters();
                            if (ps.Length != 2) continue;
                            if (ps[0].ParameterType == _usagePos.GetType())
                                _tryGetVec3 = m;
                            else if (ps[0].ParameterType == _usageRot.GetType())
                                _tryGetQuat = m;
                            else if (_usageTrigger != null && ps[0].ParameterType == _usageTrigger.GetType())
                                _tryGetFloat = m;
                            else if (_usageTriggerBtn != null && ps[0].ParameterType == _usageTriggerBtn.GetType())
                                _tryGetBool = m;
                        }

                        // Characteristics fallback (extra reliability on Meta Link / Virtual Desktop VDXR OpenXR!)
                        Type charEnum = FindType("UnityEngine.XR.InputDeviceCharacteristics");
                        if (charEnum != null)
                        {
                            var listType = typeof(System.Collections.Generic.List<>).MakeGenericType(deviceType);
                            _getDevicesWithChars = inputDevicesType.GetMethod(
                                "GetDevicesWithCharacteristics",
                                BindingFlags.Public | BindingFlags.Static,
                                null,
                                new[] { charEnum, listType },
                                null);
                            if (_getDevicesWithChars != null)
                            {
                                _charDeviceList = (System.Collections.IList)Activator.CreateInstance(listType);
                                uint hMask = Convert.ToUInt32(Enum.Parse(charEnum, "HeadMounted"));
                                uint cMask = Convert.ToUInt32(Enum.Parse(charEnum, "Controller"));
                                uint lMask = Convert.ToUInt32(Enum.Parse(charEnum, "Left"));
                                uint rMask = Convert.ToUInt32(Enum.Parse(charEnum, "Right"));
                                _charHead = Enum.ToObject(charEnum, hMask);
                                _charLeft = Enum.ToObject(charEnum, cMask | lMask);
                                _charRight = Enum.ToObject(charEnum, cMask | rMask);
                            }
                        }
                    }
                }
            }
            catch { }

            // Legacy Unity 2017/2018 fallback
            if (_tryGetVec3 == null)
            {
                try
                {
                    Type tracking = FindType("UnityEngine.XR.InputTracking") ?? FindType("UnityEngine.VR.InputTracking");
                    Type nodeType = FindType("UnityEngine.XR.XRNode") ?? FindType("UnityEngine.VR.VRNode");
                    if (tracking != null && nodeType != null)
                    {
                        _legacyGetLocalPos = tracking.GetMethod("GetLocalPosition", BindingFlags.Public | BindingFlags.Static);
                        _legacyGetLocalRot = tracking.GetMethod("GetLocalRotation", BindingFlags.Public | BindingFlags.Static);
                        _legacyHead = Enum.Parse(nodeType, "Head");
                        _legacyLeft = Enum.Parse(nodeType, "LeftHand");
                        _legacyRight = Enum.Parse(nodeType, "RightHand");
                    }
                }
                catch { }
            }
        }

        public bool TryGetNodePose(int which, out Vector3 pos, out Quaternion rot)
        {
            return TryGetNodePoseAndTrigger(which, out pos, out rot, out _, out _, out _);
        }

        public bool TryGetNodePoseAndTrigger(
            int which,
            out Vector3 pos,
            out Quaternion rot,
            out float triggerValue,
            out bool triggerPressed,
            out bool gripPressed)
        {
            EnsureInitialized();
            pos = Vector3.zero;
            rot = Quaternion.identity;
            triggerValue = 0f;
            triggerPressed = false;
            gripPressed = false;

            // Modern InputDevices path
            if (_getDeviceAtXrNode != null && _tryGetVec3 != null && _tryGetQuat != null)
            {
                try
                {
                    object node = which == 0 ? _nodeHead : (which == 1 ? _nodeLeft : _nodeRight);
                    _args1[0] = node;
                    object dev = _getDeviceAtXrNode.Invoke(null, _args1);
                    if (dev != null)
                    {
                        _args2[0] = _usagePos;
                        _args2[1] = Vector3.zero;
                        bool okP = (bool)_tryGetVec3.Invoke(dev, _args2);
                        if (okP) pos = (Vector3)_args2[1];

                        _args2[0] = _usageRot;
                        _args2[1] = Quaternion.identity;
                        bool okR = (bool)_tryGetQuat.Invoke(dev, _args2);
                        if (okR) rot = (Quaternion)_args2[1];

                        if (okP && pos.sqrMagnitude > 0.0001f)
                        {
                            if (which != 0) ReadControllerTrigger(dev, out triggerValue, out triggerPressed, out gripPressed);
                            return true;
                        }
                    }

                    // Characteristics fallback for OpenXR / Meta Link / Virtual Desktop VDXR controllers
                    if (_getDevicesWithChars != null && _charDeviceList != null)
                    {
                        _charDeviceList.Clear();
                        _args2[0] = which == 0 ? _charHead : (which == 1 ? _charLeft : _charRight);
                        _args2[1] = _charDeviceList;
                        _getDevicesWithChars.Invoke(null, _args2);
                        for (int i = 0; i < _charDeviceList.Count; i++)
                        {
                            object cDev = _charDeviceList[i];
                            if (cDev == null) continue;
                            _args2[0] = _usagePos;
                            _args2[1] = Vector3.zero;
                            bool okP = (bool)_tryGetVec3.Invoke(cDev, _args2);
                            if (!okP) continue;
                            pos = (Vector3)_args2[1];
                            _args2[0] = _usageRot;
                            _args2[1] = Quaternion.identity;
                            bool okR = (bool)_tryGetQuat.Invoke(cDev, _args2);
                            if (okR) rot = (Quaternion)_args2[1];
                            if (pos.sqrMagnitude > 0.0001f)
                            {
                                if (which != 0) ReadControllerTrigger(cDev, out triggerValue, out triggerPressed, out gripPressed);
                                return true;
                            }
                        }
                    }
                }
                catch { }
            }

            // Legacy InputTracking path
            if (_legacyGetLocalPos != null && _legacyGetLocalRot != null)
            {
                try
                {
                    object node = which == 0 ? _legacyHead : (which == 1 ? _legacyLeft : _legacyRight);
                    _args1[0] = node;
                    pos = (Vector3)_legacyGetLocalPos.Invoke(null, _args1);
                    rot = (Quaternion)_legacyGetLocalRot.Invoke(null, _args1);
                    return pos.sqrMagnitude > 0.0001f;
                }
                catch { }
            }

            return false;
        }

        private void ReadControllerTrigger(object dev, out float triggerVal, out bool triggerPressed, out bool gripPressed)
        {
            triggerVal = 0f;
            triggerPressed = false;
            gripPressed = false;
            try
            {
                if (_tryGetFloat != null && _usageTrigger != null)
                {
                    _args2[0] = _usageTrigger;
                    _args2[1] = 0f;
                    if ((bool)_tryGetFloat.Invoke(dev, _args2))
                        triggerVal = (float)_args2[1];
                }
                if (_tryGetBool != null && _usageTriggerBtn != null)
                {
                    _args2[0] = _usageTriggerBtn;
                    _args2[1] = false;
                    if ((bool)_tryGetBool.Invoke(dev, _args2))
                        triggerPressed = (bool)_args2[1];
                }
                if (triggerVal >= 0.65f) triggerPressed = true;
                else if (triggerPressed && triggerVal < 0.01f) triggerVal = 1.0f;

                if (_tryGetFloat != null && _usageGrip != null)
                {
                    _args2[0] = _usageGrip;
                    _args2[1] = 0f;
                    if ((bool)_tryGetFloat.Invoke(dev, _args2) && (float)_args2[1] >= 0.65f)
                        gripPressed = true;
                }
            }
            catch { }
        }

        private static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace VortexMR.App.Engine
{
    /// <summary>
    /// Enumerates Windows DirectShow video capture devices in the exact 0..N index order
    /// used by OpenCV's VideoCapture(index, VideoCaptureAPIs.DSHOW), returning the real
    /// human-readable FriendlyName (e.g. "Logitech C920", "OBS Virtual Camera", "DroidCam").
    /// Zero external dependencies and <10ms execution (does not open/blink camera LEDs).
    /// </summary>
    public static class DirectShowDeviceEnumerator
    {
        private static readonly Guid CLSID_SystemDeviceEnum = new Guid("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
        private static readonly Guid CLSID_VideoInputDeviceCategory = new Guid("860BB310-5D01-11d0-BD3B-00A0C911CE86");
        private static readonly Guid IID_IPropertyBag = new Guid("55272A00-42CB-11CE-8135-00AA004BB851");

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig]
            int CreateClassEnumerator([In] ref Guid pType, [Out] out IEnumMoniker ppEnumMoniker, [In] int dwFlags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig]
            int Read([In, MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
                     [In, Out, MarshalAs(UnmanagedType.Struct)] ref object pVar,
                     [In] IntPtr pErrorLog);

            [PreserveSig]
            int Write([In, MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
                      [In, MarshalAs(UnmanagedType.Struct)] ref object pVar);
        }

        public static List<(int Index, string FriendlyName)> GetVideoInputDevices()
        {
            var result = new List<(int, string)>();
            object comObj = null;
            IEnumMoniker enumMon = null;

            try
            {
                Type devEnumType = Type.GetTypeFromCLSID(CLSID_SystemDeviceEnum);
                if (devEnumType == null) return result;
                comObj = Activator.CreateInstance(devEnumType);
                if (comObj is not ICreateDevEnum devEnum) return result;

                Guid cat = CLSID_VideoInputDeviceCategory;
                int hr = devEnum.CreateClassEnumerator(ref cat, out enumMon, 0);
                if (hr != 0 || enumMon == null) return result;

                var monikers = new IMoniker[1];
                int idx = 0;
                while (enumMon.Next(1, monikers, IntPtr.Zero) == 0)
                {
                    IMoniker mon = monikers[0];
                    if (mon == null) continue;
                    try
                    {
                        Guid bagId = IID_IPropertyBag;
                        mon.BindToStorage(null, null, ref bagId, out object bagObj);
                        string friendly = $"Caméra #{idx + 1}";
                        if (bagObj is IPropertyBag bag)
                        {
                            try
                            {
                                object val = null;
                                if (bag.Read("FriendlyName", ref val, IntPtr.Zero) == 0 && val is string s && !string.IsNullOrWhiteSpace(s))
                                    friendly = s.Trim();
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(bag);
                            }
                        }
                        result.Add((idx, friendly));
                        idx++;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(mon);
                    }
                }
            }
            catch { }
            finally
            {
                if (enumMon != null) Marshal.ReleaseComObject(enumMon);
                if (comObj != null) Marshal.ReleaseComObject(comObj);
            }

            return result;
        }
    }
}

using System;
using System.IO.MemoryMappedFiles;
using System.Threading;
using Microsoft.Win32;

namespace VortexMR.App.Engine
{
    /// <summary>
    /// Pure-C# Virtual Camera output compatible with the open-source Windows DirectShow
    /// UnityCapture filter (the standard virtual webcam used by OBS, VSeeFace, Discord, etc.).
    /// Automatically detects whether UnityCapture is registered in Windows Registry.
    /// </summary>
    public sealed class UnityCaptureSender : IDisposable
    {
        private const string SharedMemoryName = "UnityCapture_Video0";
        private const string MutexName = "UnityCapture_Video0_Mutex";
        private const string EventName = "UnityCapture_Video0_Event";
        private const int HeaderSize = 32;

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _accessor;
        private Mutex _mutex;
        private EventWaitHandle _wantEvent;
        private int _allocatedBytes;

        public bool IsActive => _mmf != null;

        public static bool IsUnityCaptureFilterInstalled()
        {
            try
            {
                // Standard UnityCapture DirectShow filter CLSID
                using var k = Registry.ClassesRoot.OpenSubKey(@"CLSID\{5C2CD55C-92AD-4999-8666-912BD3E70010}");
                return k != null;
            }
            catch
            {
                return false;
            }
        }

        public bool SendFrameBgra(byte[] bgra, int width, int height)
        {
            if (bgra == null || width <= 0 || height <= 0) return false;
            int dataBytes = width * height * 4;
            if (bgra.Length < dataBytes) return false;

            try
            {
                int totalSize = HeaderSize + dataBytes;
                if (_mmf == null || _allocatedBytes < totalSize)
                {
                    Dispose();
                    _mutex = new Mutex(false, MutexName);
                    _wantEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
                    _mmf = MemoryMappedFile.CreateOrOpen(SharedMemoryName, totalSize);
                    _accessor = _mmf.CreateViewAccessor(0, totalSize, MemoryMappedFileAccess.Write);
                    _allocatedBytes = totalSize;
                }

                bool locked = false;
                try
                {
                    try { locked = _mutex.WaitOne(5); }
                    catch (AbandonedMutexException) { locked = true; }
                    if (!locked) return false;

                    // Standard UnityCapture shared header: maxSize, width, height, stride, format (RGBA/BGRA), resizeMode, mirrorMode, timeout
                    _accessor.Write(0, dataBytes);
                    _accessor.Write(4, width);
                    _accessor.Write(8, height);
                    _accessor.Write(12, width * 4);
                    _accessor.Write(16, 0); // Format 0 = 32-bit BGRA
                    _accessor.Write(20, 0);
                    _accessor.Write(24, 0);
                    _accessor.Write(28, 1000);
                    _accessor.WriteArray(HeaderSize, bgra, 0, dataBytes);
                    _wantEvent.Set();
                    return true;
                }
                finally
                {
                    if (locked)
                    {
                        try { _mutex.ReleaseMutex(); } catch { }
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            try { _accessor?.Dispose(); } catch { }
            try { _mmf?.Dispose(); } catch { }
            try { _wantEvent?.Dispose(); } catch { }
            try { _mutex?.Dispose(); } catch { }
            _accessor = null;
            _mmf = null;
            _wantEvent = null;
            _mutex = null;
            _allocatedBytes = 0;
        }
    }
}

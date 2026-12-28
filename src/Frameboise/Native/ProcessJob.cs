using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Frameboise.Native
{
    /// <summary>Processes that end with this one, and when it is disposed: a job object that closes its processes.</summary>
    internal sealed class ProcessJob : IDisposable
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;
        private readonly JobHandle _handle;

        public ProcessJob()
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            var limits = new ExtendedLimits { Flags = KillOnJobClose };
            if (_handle.IsInvalid || !SetInformationJobObject(_handle, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()))
            {
                throw new Win32Exception();
            }
        }

        public void Add(Process process)
        {
            if (!AssignProcessToJobObject(_handle, process.Handle))
            {
                throw new Win32Exception();
            }
        }

        public void Dispose() => _handle.Dispose();

        private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            private JobHandle()
                : base(true)
            {
            }

            protected override bool ReleaseHandle() => CloseHandle(handle);
        }

        /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION, with the basic limits and the counters written out.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public long ProcessTime;
            public long JobTime;
            public uint Flags;
            public UIntPtr SmallestWorkingSet;
            public UIntPtr LargestWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority;
            public uint Scheduling;
            public NativeMethods.IO_COUNTERS Io;
            public UIntPtr ProcessMemory;
            public UIntPtr JobMemory;
            public UIntPtr PeakProcessMemory;
            public UIntPtr PeakJobMemory;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern JobHandle CreateJobObject(IntPtr security, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(JobHandle job, int kind, ref ExtendedLimits limits, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(JobHandle job, IntPtr process);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}

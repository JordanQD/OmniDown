<#
.SYNOPSIS
    Native Win32 Job Object + Process Tree metric sampler for OmniDown benchmarks.
    Collects Private Working Set (PROCESS_MEMORY_COUNTERS_EX2), Private Bytes (Commit),
    Working Set, normalized CPU %, Page Faults, Disk/Other I/O bytes, Threads, and Handles.
#>

if (-not ('OmniDown.Bench.NativeSampler' -as [type])) {
    $csharp = @'
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OmniDown.Bench
{
    public sealed class ProcessMetricSample
    {
        public int Pid { get; set; }
        public int ParentPid { get; set; }
        public string Name { get; set; } = "";
        public string Role { get; set; } = "other";
        public double PrivateWorkingSetMB { get; set; }
        public double PrivateBytesMB { get; set; }
        public double WorkingSetMB { get; set; }
        public long PageFaultCount { get; set; }
        public long CpuTime100Ns { get; set; }
        public long ReadBytes { get; set; }
        public long WriteBytes { get; set; }
        public int HandleCount { get; set; }
        public int ThreadCount { get; set; }
    }

    public static class NativeSampler
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const int JobObjectBasicProcessIdList = 3;
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS_EX2
        {
            public uint cb;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
            public UIntPtr QuotaPeakPagedPoolUsage;
            public UIntPtr QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage;
            public UIntPtr QuotaNonPagedPoolUsage;
            public UIntPtr PagefileUsage;
            public UIntPtr PeakPagefileUsage;
            public UIntPtr PrivateUsage;
            public UIntPtr PrivateWorkingSetSize;
            public ulong SharedCommitUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS_EX
        {
            public uint cb;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
            public UIntPtr QuotaPeakPagedPoolUsage;
            public UIntPtr QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage;
            public UIntPtr QuotaNonPagedPoolUsage;
            public UIntPtr PagefileUsage;
            public UIntPtr PeakPagefileUsage;
            public UIntPtr PrivateUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
            public long ToInt64() => ((long)dwHighDateTime << 32) | dwLowDateTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool K32GetProcessMemoryInfo(IntPtr Process, out PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);

        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
        private static extern bool K32GetProcessMemoryInfoEx(IntPtr Process, out PROCESS_MEMORY_COUNTERS_EX ppsmemCounters, uint cb);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out FILETIME creation, out FILETIME exit, out FILETIME kernel, out FILETIME user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessHandleCount(IntPtr hProcess, out uint pdwHandleCount);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(IntPtr hJob, int JobObjectInformationClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength, out uint lpReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

        public static IntPtr CreateTrackingJob()
        {
            return CreateJobObjectW(IntPtr.Zero, null);
        }

        public static bool AssignToJob(IntPtr hJob, int pid)
        {
            if (hJob == IntPtr.Zero || pid <= 0) return false;
            IntPtr hProc = OpenProcess(0x001F0FFF, false, pid); // PROCESS_ALL_ACCESS
            if (hProc == IntPtr.Zero) return false;
            try
            {
                return AssignProcessToJobObject(hJob, hProc);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        public static int[] GetJobProcessIds(IntPtr hJob)
        {
            if (hJob == IntPtr.Zero) return Array.Empty<int>();
            const int maxPids = 64;
            int cb = 8 + IntPtr.Size * maxPids;
            IntPtr buf = Marshal.AllocHGlobal(cb);
            try
            {
                if (!QueryInformationJobObject(hJob, JobObjectBasicProcessIdList, buf, (uint)cb, out _))
                {
                    return Array.Empty<int>();
                }
                int assigned = Marshal.ReadInt32(buf, 0);
                int count = Math.Min(Marshal.ReadInt32(buf, 4), maxPids);
                var result = new int[count];
                for (int i = 0; i < count; i++)
                {
                    result[i] = Marshal.ReadIntPtr(buf, 8 + i * IntPtr.Size).ToInt32();
                }
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        public static void CloseTrackingJob(IntPtr hJob, bool terminate = false)
        {
            if (hJob == IntPtr.Zero) return;
            if (terminate)
            {
                TerminateJobObject(hJob, 0);
            }
            CloseHandle(hJob);
        }

        public static ProcessMetricSample[] SampleProcessTree(int rootPid, IntPtr hJob, int knownEnginePid)
        {
            var entries = new Dictionary<int, (int ParentPid, string Name, int Threads)>();
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap != IntPtr.Zero && snap != new IntPtr(-1))
            {
                try
                {
                    var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                    if (Process32FirstW(snap, ref pe))
                    {
                        do
                        {
                            entries[(int)pe.th32ProcessID] = ((int)pe.th32ParentProcessID, pe.szExeFile ?? "", (int)pe.cntThreads);
                        }
                        while (Process32NextW(snap, ref pe));
                    }
                }
                finally
                {
                    CloseHandle(snap);
                }
            }

            var targetPids = new HashSet<int>();
            if (rootPid > 0 && entries.ContainsKey(rootPid))
            {
                targetPids.Add(rootPid);
            }
            if (knownEnginePid > 0 && entries.ContainsKey(knownEnginePid))
            {
                targetPids.Add(knownEnginePid);
            }
            foreach (int jp in GetJobProcessIds(hJob))
            {
                if (entries.ContainsKey(jp))
                {
                    targetPids.Add(jp);
                }
            }

            // BFS descendants from rootPid and any already-discovered PIDs
            bool added;
            do
            {
                added = false;
                foreach (var kv in entries)
                {
                    if (!targetPids.Contains(kv.Key) && targetPids.Contains(kv.Value.ParentPid))
                    {
                        targetPids.Add(kv.Key);
                        added = true;
                    }
                }
            } while (added);

            var samples = new List<ProcessMetricSample>(targetPids.Count);
            foreach (int pid in targetPids)
            {
                var info = entries[pid];
                var sample = SampleSingleProcess(pid, info.ParentPid, info.Name, info.Threads, rootPid, knownEnginePid);
                if (sample != null)
                {
                    samples.Add(sample);
                }
            }

            return samples.ToArray();
        }

        private static ProcessMetricSample? SampleSingleProcess(int pid, int parentPid, string name, int threads, int rootPid, int knownEnginePid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero)
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return null;
            }

            try
            {
                double privWsMb = 0;
                double privBytesMb = 0;
                double wsMb = 0;
                long pageFaults = 0;

                var mem2 = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
                if (K32GetProcessMemoryInfo(hProc, out mem2, mem2.cb) && mem2.PrivateWorkingSetSize.ToUInt64() > 0)
                {
                    privWsMb = mem2.PrivateWorkingSetSize.ToUInt64() / (1024.0 * 1024.0);
                    privBytesMb = mem2.PrivateUsage.ToUInt64() / (1024.0 * 1024.0);
                    wsMb = mem2.WorkingSetSize.ToUInt64() / (1024.0 * 1024.0);
                    pageFaults = mem2.PageFaultCount;
                }
                else
                {
                    var mem1 = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
                    if (K32GetProcessMemoryInfoEx(hProc, out mem1, mem1.cb))
                    {
                        privBytesMb = mem1.PrivateUsage.ToUInt64() / (1024.0 * 1024.0);
                        wsMb = mem1.WorkingSetSize.ToUInt64() / (1024.0 * 1024.0);
                        privWsMb = Math.Min(privBytesMb, wsMb);
                        pageFaults = mem1.PageFaultCount;
                    }
                }

                long cpu100Ns = 0;
                if (GetProcessTimes(hProc, out _, out _, out FILETIME kernel, out FILETIME user))
                {
                    cpu100Ns = kernel.ToInt64() + user.ToInt64();
                }

                long readBytes = 0;
                long writeBytes = 0;
                if (GetProcessIoCounters(hProc, out IO_COUNTERS io))
                {
                    readBytes = (long)io.ReadTransferCount;
                    writeBytes = (long)io.WriteTransferCount;
                }

                uint handles = 0;
                GetProcessHandleCount(hProc, out handles);

                string lower = name.ToLowerInvariant();
                string role = pid == rootPid || lower.StartsWith("omnidown")
                    ? "ui"
                    : (pid == knownEnginePid || lower.Contains("aria2") ? "engine" : "child");

                return new ProcessMetricSample
                {
                    Pid = pid,
                    ParentPid = parentPid,
                    Name = name,
                    Role = role,
                    PrivateWorkingSetMB = Math.Round(privWsMb, 3),
                    PrivateBytesMB = Math.Round(privBytesMb, 3),
                    WorkingSetMB = Math.Round(wsMb, 3),
                    PageFaultCount = pageFaults,
                    CpuTime100Ns = cpu100Ns,
                    ReadBytes = readBytes,
                    WriteBytes = writeBytes,
                    HandleCount = (int)handles,
                    ThreadCount = threads
                };
            }
            finally
            {
                CloseHandle(hProc);
            }
        }
    }
}
'@
    Add-Type -TypeDefinition $csharp -Language CSharp
}

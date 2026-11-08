using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>Starts a hidden supervisor that owns the lifetime of its own Windows job.</summary>
    internal static class WindowsDetachedProcess {
        internal static void Start(string node, string script, string state, string directory) {
            using SafeFileHandle job = WindowsJob.CreateHandle();
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            IntPtr attributes = Marshal.AllocHGlobal(size);
            IntPtr jobList = Marshal.AllocHGlobal(IntPtr.Size);
            bool initialized = false;
            try {
                if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
                initialized = true;
                Marshal.WriteIntPtr(jobList, job.DangerousGetHandle());
                // Assign at creation, so killing the backend cannot leave an unowned suspended process.
                if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)0x0002000D, jobList, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create the persistent npm job.");

                StartupInfoEx startup = new() {
                    StartupInfo = new StartupInfo { Size = Marshal.SizeOf<StartupInfoEx>() },
                    AttributeList = attributes
                };
                // DETACHED_PROCESS | CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT.
                uint flags = 0x00000008 | 0x00000004 | 0x00080000;
                if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out bool inJob)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (inJob) flags |= 0x01000000; // CREATE_BREAKAWAY_FROM_JOB
                StringBuilder command = new(string.Join(" ", new[] { node, script, "serve", state }.Select(Quote)));
                if (!CreateProcess(node, command, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, directory, ref startup, out ProcessInformation info)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(),
                        "Cannot detach the npm supervisor. The IDE or host may forbid breaking away from its Windows Job Object. Disable NpmKeepAlive in that host or launch the backend outside it.");
                }
                using SafeFileHandle process = new(info.Process, ownsHandle: true);
                using SafeFileHandle thread = new(info.Thread, ownsHandle: true);
                try {
                    // This handle belongs to the supervisor, not this process. Windows closes it on exit.
                    // It is NOT inheritable: npm and its descendants must not keep the job alive.
                    if (!DuplicateHandle(GetCurrentProcess(), job, process, out _, 0, false, 2))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot transfer npm job ownership to the supervisor.");
                    if (ResumeThread(thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                catch {
                    TerminateProcess(process, 1);
                    throw;
                }
            }
            finally {
                if (initialized) DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(jobList);
                Marshal.FreeHGlobal(attributes);
            }
        }

        /// <summary>Quotes a single CommandLineToArgvW/CRT argument without invoking a shell.</summary>
        private static string Quote(string argument) {
            StringBuilder result = new("\"");
            int slashes = 0;
            foreach (char character in argument) {
                if (character == '\\') { slashes++; continue; }
                if (character == '"') {
                    result.Append('\\', slashes * 2 + 1).Append('"');
                }
                else result.Append('\\', slashes).Append(character);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public ushort ShowWindow, ReservedSize;
            public IntPtr ReservedBytes, StandardInput, StandardOutput, StandardError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx {
            public StartupInfo StartupInfo;
            public IntPtr AttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation {
            public IntPtr Process, Thread;
            public uint ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnedSize);

        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfoEx startup, out ProcessInformation information);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateHandle(IntPtr sourceProcess, SafeFileHandle source, SafeFileHandle targetProcess,
            out IntPtr target, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(SafeFileHandle thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(SafeFileHandle process, uint code);
    }
}

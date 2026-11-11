using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;


namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// Starts a hidden supervisor that owns the lifetime of its own Windows job.
    /// </summary>
    internal static class WindowsDetachedProcess {

        /// <summary>
        /// Creates a detached supervisor in a kill-on-close job, transfers job ownership to it and resumes execution.
        /// </summary>
        /// <param name="node">Node executable path.</param>
        /// <param name="script">Extracted persistent supervisor script path.</param>
        /// <param name="state">Session metadata file passed to the supervisor.</param>
        /// <param name="directory">Frontend working directory.</param>
        /// <exception cref="Win32Exception">Process creation, job assignment or ownership transfer fails.</exception>
        internal static void Start(string node, string script, string state, string directory) {
            using SafeFileHandle job = WindowsJob.CreateHandle();
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            IntPtr attributes = Marshal.AllocHGlobal(size);
            IntPtr jobList = Marshal.AllocHGlobal(IntPtr.Size);
            bool initialized = false;

            try {
                if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                initialized = true;
                Marshal.WriteIntPtr(jobList, job.DangerousGetHandle());

                // Assign at creation, so killing the backend cannot leave an unowned suspended process.
                if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)0x0002000D, jobList, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create the persistent npm job.");
                }

                StartupInfoEx startup = new() {
                    StartupInfo = new StartupInfo { Size = Marshal.SizeOf<StartupInfoEx>() },
                    AttributeList = attributes
                };

                // DETACHED_PROCESS | CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT.
                uint flags = 0x00000008 | 0x00000004 | 0x00080000;
                if (!IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out bool inJob)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                if (inJob) {
                    flags |= 0x01000000; // CREATE_BREAKAWAY_FROM_JOB
                }
                StringBuilder command = new(string.Join(" ", new[] { node, script, "serve", state }.Select(Quote)));

                if (!CreateProcess(node, command, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, directory, ref startup, out ProcessInformation info)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot detach the npm supervisor. The IDE or host may forbid breaking away from its Windows Job Object. Disable NpmKeepAlive in that host or launch the backend outside it.");
                }

                using SafeFileHandle process = new(info.Process, ownsHandle: true);
                using SafeFileHandle thread = new(info.Thread, ownsHandle: true);
                try {
                    // This handle belongs to the supervisor, not this process. Windows closes it on exit.
                    // It is NOT inheritable: npm and its descendants must not keep the job alive.
                    if (!DuplicateHandle(GetCurrentProcess(), job, process, out _, 0, false, 2)) {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot transfer npm job ownership to the supervisor.");
                    }
                    if (ResumeThread(thread) == uint.MaxValue) {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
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

        /// <summary>
        /// Quotes a single CommandLineToArgvW/CRT argument without invoking a shell.
        /// </summary>
        /// <param name="argument">Argument whose quotes and trailing backslashes must be escaped.</param>
        /// <returns>A quoted argument suitable for the native process command line.</returns>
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

        /// <summary>Queries the required buffer size or initializes a native process attribute list.</summary>
        /// <param name="list">Allocated buffer, or zero when querying its required size.</param>
        /// <param name="count">Number of attributes the list must hold.</param>
        /// <param name="flags">Reserved flags; zero for this caller.</param>
        /// <param name="size">Receives the required size or supplies the allocated buffer size in bytes.</param>
        /// <returns>Whether initialization succeeded; the initial size query reports failure and supplies the size.</returns>
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        /// <summary>Adds a process creation attribute, used here to assign the supervisor's job at creation.</summary>
        /// <param name="list">Initialized native attribute list.</param>
        /// <param name="flags">Update flags; zero for this caller.</param>
        /// <param name="attribute">Native identifier of the attribute to set.</param>
        /// <param name="value">Pointer to the attribute data.</param>
        /// <param name="size">Size of the attribute data in bytes.</param>
        /// <param name="previous">Reserved pointer; zero for this caller.</param>
        /// <param name="returnedSize">Reserved pointer; zero for this caller.</param>
        /// <returns>True on success; otherwise the last Win32 error describes the failure.</returns>
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnedSize);

        /// <summary>Releases native attribute-list resources before the caller frees the backing buffer.</summary>
        /// <param name="list">Successfully initialized attribute list.</param>
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        /// <summary>Creates the supervisor with explicit startup attributes and returns its process and thread handles.</summary>
        /// <param name="application">Executable path.</param>
        /// <param name="command">Writable command line containing the executable and quoted arguments.</param>
        /// <param name="processAttributes">Process security attributes, or zero for defaults.</param>
        /// <param name="threadAttributes">Thread security attributes, or zero for defaults.</param>
        /// <param name="inheritHandles">Whether inheritable handles are passed to the child.</param>
        /// <param name="flags">Process creation flags, including detached and suspended startup.</param>
        /// <param name="environment">Environment block, or zero to inherit the parent's environment.</param>
        /// <param name="directory">Child working directory.</param>
        /// <param name="startup">Extended startup information containing the job attribute.</param>
        /// <param name="information">Receives handles and identifiers for the created process and thread.</param>
        /// <returns>True on success; returned handles must be closed by the caller.</returns>
        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfoEx startup, out ProcessInformation information);

        /// <summary>Gets the native pseudo-handle used to identify this backend when transferring handles.</summary>
        /// <returns>The current process pseudo-handle, which does not require disposal.</returns>
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        /// <summary>Checks whether the backend belongs to a job before requesting breakaway for the supervisor.</summary>
        /// <param name="process">Process handle to inspect.</param>
        /// <param name="job">Specific job handle, or zero to check membership in any job.</param>
        /// <param name="result">Receives whether the process belongs to the requested job scope.</param>
        /// <returns>Whether the membership query succeeded.</returns>
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

        /// <summary>Duplicates the job handle into the supervisor so its lifetime is independent of the backend.</summary>
        /// <param name="sourceProcess">Process owning the source handle.</param>
        /// <param name="source">Job handle to duplicate.</param>
        /// <param name="targetProcess">Supervisor process receiving the duplicate.</param>
        /// <param name="target">Receives the handle value in the target process.</param>
        /// <param name="access">Requested access, ignored when preserving the source access rights.</param>
        /// <param name="inherit">Whether descendants may inherit the duplicate.</param>
        /// <param name="options">Native duplication options.</param>
        /// <returns>True if the handle was duplicated successfully.</returns>
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateHandle(IntPtr sourceProcess, SafeFileHandle source, SafeFileHandle targetProcess,
            out IntPtr target, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

        /// <summary>Resumes the supervisor's primary thread after job ownership has been transferred.</summary>
        /// <param name="thread">Suspended primary thread handle.</param>
        /// <returns>The previous suspend count, or uint.MaxValue on failure.</returns>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(SafeFileHandle thread);

        /// <summary>Terminates a partially initialized supervisor if ownership transfer or thread resumption fails.</summary>
        /// <param name="process">Supervisor process handle.</param>
        /// <param name="code">Exit code assigned to the terminated process.</param>
        /// <returns>Whether the termination request succeeded.</returns>
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(SafeFileHandle process, uint code);

    }

}

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DLS.Game.Updates
{
        // Starts the install script without System.Diagnostics.Process. IL2CPP builds cannot start
        // processes through Process.Start (it fails with "Native error= Success"), so the update
        // script is launched with the operating system's own API instead.
        public static class UpdateLauncher
        {
                const int CreateNoWindow = 0x08000000;

                [DllImport("libc.so.6", EntryPoint = "system", SetLastError = true)]
                static extern int LinuxSystem([MarshalAs(UnmanagedType.LPStr)] string command);

                [DllImport("libc.so.6", EntryPoint = "getpid")]
                static extern int LinuxGetPid();

                [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcessId")]
                static extern uint WindowsGetCurrentProcessId();

                [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
                static extern bool WindowsCreateProcess(
                        string applicationName,
                        StringBuilder commandLine,
                        IntPtr processAttributes,
                        IntPtr threadAttributes,
                        bool inheritHandles,
                        uint creationFlags,
                        IntPtr environment,
                        string currentDirectory,
                        ref STARTUPINFO startupInfo,
                        out PROCESS_INFORMATION processInformation);

                [DllImport("kernel32.dll", EntryPoint = "CloseHandle")]
                static extern bool WindowsCloseHandle(IntPtr handle);

                [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
                struct STARTUPINFO
                {
                        public int cb;
                        public IntPtr lpReserved;
                        public IntPtr lpDesktop;
                        public IntPtr lpTitle;
                        public int dwX;
                        public int dwY;
                        public int dwXSize;
                        public int dwYSize;
                        public int dwXCountChars;
                        public int dwYCountChars;
                        public int dwFillAttribute;
                        public uint dwFlags;
                        public short wShowWindow;
                        public short cbReserved2;
                        public IntPtr lpReserved2;
                        public IntPtr hStdInput;
                        public IntPtr hStdOutput;
                        public IntPtr hStdError;
                }

                struct PROCESS_INFORMATION
                {
                        public IntPtr hProcess;
                        public IntPtr hThread;
                        public int dwProcessId;
                        public int dwThreadId;
                }

                public static int CurrentProcessId(UpdatePlatform platform)
                {
                        if (platform == UpdatePlatform.Linux) return LinuxGetPid();
                        if (platform == UpdatePlatform.Windows) return unchecked((int)WindowsGetCurrentProcessId());
                        return Process.GetCurrentProcess().Id;
                }

                public static void LaunchScript(UpdatePlatform platform, string scriptPath)
                {
                        ValidateScriptPath(scriptPath);
                        if (!File.Exists(scriptPath)) throw new FileNotFoundException("the update script is missing", scriptPath);

                        switch (platform)
                        {
                                case UpdatePlatform.Linux:
                                        int status = LinuxSystem(BuildLinuxCommand(scriptPath));
                                        if (status != 0) throw new InvalidOperationException($"could not start the update script (status {status})");
                                        break;
                                case UpdatePlatform.Windows:
                                        LaunchWindows(scriptPath);
                                        break;
                                default:
                                        throw new ArgumentException($"No install script launcher for {platform}");
                        }
                }

                public static string BuildLinuxCommand(string scriptPath)
                {
                        ValidateScriptPath(scriptPath);
                        string quoted = "'" + scriptPath.Replace("'", "'\\''") + "'";
                        return $"nohup /bin/sh {quoted} >/dev/null 2>&1 &";
                }

                public static string BuildWindowsCommandLine(string scriptPath, string commandInterpreter = null)
                {
                        ValidateScriptPath(scriptPath);
                        if (string.IsNullOrWhiteSpace(commandInterpreter))
                        {
                                commandInterpreter = Environment.GetEnvironmentVariable("ComSpec");
                                if (string.IsNullOrWhiteSpace(commandInterpreter)) commandInterpreter = "cmd.exe";
                        }

                        if (commandInterpreter.IndexOf('"') >= 0) throw new ArgumentException("Unsupported character in command interpreter path", nameof(commandInterpreter));
                        return $"\"{commandInterpreter}\" /d /s /c \"\"{scriptPath}\"\"";
                }

                static void LaunchWindows(string scriptPath)
                {
                        STARTUPINFO startupInfo = new() { cb = Marshal.SizeOf<STARTUPINFO>() };
                        StringBuilder commandLine = new(BuildWindowsCommandLine(scriptPath));
                        if (!WindowsCreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, false, CreateNoWindow, IntPtr.Zero, null, ref startupInfo, out PROCESS_INFORMATION process))
                        {
                                throw new InvalidOperationException($"could not start the update script (Windows error {Marshal.GetLastWin32Error()})");
                        }

                        WindowsCloseHandle(process.hThread);
                        WindowsCloseHandle(process.hProcess);
                }

                static void ValidateScriptPath(string scriptPath)
                {
                        if (string.IsNullOrWhiteSpace(scriptPath)) throw new ArgumentException("The update script path is empty.", nameof(scriptPath));
                        if (scriptPath.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0) throw new ArgumentException("Unsupported character in update script path", nameof(scriptPath));
                }
        }
}

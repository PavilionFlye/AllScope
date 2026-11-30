using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AllScope
{
    /// <summary>Win32 / ETW / TDH interop. Layouts are for 64-bit Windows (the exe is built x64).</summary>
    internal static class Native
    {
        public const uint ERROR_ALREADY_EXISTS = 183;
        public const uint WNODE_FLAG_TRACED_GUID = 0x00020000;
        public const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
        public const uint EVENT_TRACE_CONTROL_STOP = 1;
        public const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
        public const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
        public const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
        public const ulong INVALID_PROCESSTRACE_HANDLE = ulong.MaxValue;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        // EVENT_TRACE_PROPERTIES (x64) field offsets
        public const int PROPS_STRUCT_SIZE = 120;
        public const int OFF_WNODE_BUFFERSIZE = 0;
        public const int OFF_WNODE_GUID = 24;
        public const int OFF_WNODE_CLIENTCONTEXT = 40;
        public const int OFF_WNODE_FLAGS = 44;
        public const int OFF_BUFFERSIZE = 48;
        public const int OFF_MINBUFFERS = 52;
        public const int OFF_MAXBUFFERS = 56;
        public const int OFF_LOGFILEMODE = 64;
        public const int OFF_FLUSHTIMER = 68;
        public const int OFF_LOGFILENAMEOFFSET = 112;
        public const int OFF_LOGGERNAMEOFFSET = 116;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void EventRecordCallback(IntPtr eventRecord);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "StartTraceW")]
        public static extern uint StartTrace(out ulong sessionHandle, string sessionName, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ControlTraceW")]
        public static extern uint ControlTrace(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll")]
        public static extern uint EnableTraceEx2(ulong traceHandle, ref Guid providerId, uint controlCode, byte level,
            ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

        [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "OpenTraceW")]
        public static extern ulong OpenTrace(ref EVENT_TRACE_LOGFILEW logfile);

        [DllImport("advapi32.dll")]
        public static extern uint ProcessTrace([In] ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll")]
        public static extern uint CloseTrace(ulong traceHandle);

        [DllImport("tdh.dll")]
        public static extern uint TdhGetPropertySize(IntPtr pEvent, uint tdhContextCount, IntPtr pTdhContext,
            uint propertyDataCount, ref PROPERTY_DATA_DESCRIPTOR pPropertyData, out uint pPropertySize);

        [DllImport("tdh.dll")]
        public static extern uint TdhGetProperty(IntPtr pEvent, uint tdhContextCount, IntPtr pTdhContext,
            uint propertyDataCount, ref PROPERTY_DATA_DESCRIPTOR pPropertyData, uint bufferSize, [Out] byte[] pBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(IntPtr hProcess, out long creation, out long exit, out long kernel, out long user);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_HEADER
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public fixed byte TimeZone[172];
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_LOGFILEW
    {
        public IntPtr LogFileName;
        public IntPtr LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EVENT_TRACE CurrentEvent;
        public TRACE_LOGFILE_HEADER LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_RECORD
    {
        // EVENT_HEADER
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
        public ulong ProcessorTime;
        public Guid ActivityId;
        // ETW_BUFFER_CONTEXT
        public byte ProcessorNumber;
        public byte Alignment;
        public ushort LoggerId;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTY_DATA_DESCRIPTOR
    {
        public ulong PropertyName;
        public uint ArrayIndex;
        public uint Reserved;
    }
}

namespace AllScope
{
    /// <summary>
    /// Sends the mouse wheel to whatever AllScope control is under the pointer, not the one that happens to have
    /// keyboard focus (Windows' "scroll inactive windows" can be off, and many of AllScope's lists never take focus).
    /// </summary>
    internal sealed class WheelRedirect : System.Windows.Forms.IMessageFilter
    {
        const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(System.Drawing.Point p);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        public bool PreFilterMessage(ref System.Windows.Forms.Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL && m.Msg != WM_MOUSEHWHEEL) return false;
            try
            {
                long lp = m.LParam.ToInt64();
                var pt = new System.Drawing.Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                IntPtr target = WindowFromPoint(pt);
                if (target == IntPtr.Zero || target == m.HWnd) return false;
                if (System.Windows.Forms.Control.FromHandle(target) == null) return false;   // not ours (or a native child): leave it
                SendMessage(target, m.Msg, m.WParam, m.LParam);
                return true;
            }
            catch { return false; }
        }
    }
}

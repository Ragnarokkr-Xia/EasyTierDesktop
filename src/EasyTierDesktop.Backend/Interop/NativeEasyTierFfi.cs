using System.Reflection;
using System.Runtime.InteropServices;

namespace EasyTierDesktop.Backend.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct KeyValuePair
{
    public IntPtr Key;
    public IntPtr Value;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void ConfigServerEventCallback(IntPtr eventJson, IntPtr userData);

internal interface INativeFfi : IDisposable
{
    bool IsAvailable { get; }

    string? UnavailableReason { get; }

    string Version { get; }

    int ParseConfig(string cfgStr);

    int RunNetworkInstance(string cfgStr);

    int DeleteNetworkInstances(IReadOnlyList<string> names);

    int ListInstances(KeyValuePair[] infos, int maxLength);

    int CollectNetworkInfos(KeyValuePair[] infos, int maxLength);

    int CallJsonRpc(
        string serviceName,
        string methodName,
        string domainName,
        string payloadJson,
        out IntPtr responseJson);

    int StartConfigServerClient(
        string url,
        string hostname,
        string machineId,
        bool secureMode,
        ConfigServerEventCallback callback,
        IntPtr userData);

    int StopConfigServerClient();

    int IsConfigServerClientConnected();

    void GetErrorMessage(out IntPtr message);

    void FreeString(IntPtr ptr);
}

internal sealed class NativeEasyTierFfi : INativeFfi
{
    private const string LibraryName = "easytier_ffi";

    // EasyTier v2.7.2 lib.rs exports no version function, so the pinned ABI
    // version is reported when the library loads and "unavailable" otherwise.
    private const string PinnedVersion = "2.7.2";
    private const string EnvPathVariable = "EASYTIER_FFI_PATH";

    private static readonly object ResolverSync = new();
    private static bool s_resolverRegistered;
    private static IntPtr s_envLibraryHandle;

    public bool IsAvailable { get; }

    public string? UnavailableReason { get; }

    public string Version { get; }

    public NativeEasyTierFfi()
    {
        try
        {
            EnsureResolverRegistered();
            // Probe the library with a harmless exported call so an unloadable
            // library or missing symbol is reported instead of crashing startup.
            Native.free_string(IntPtr.Zero);
            IsAvailable = true;
            UnavailableReason = null;
            Version = PinnedVersion;
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            UnavailableReason = BuildUnavailableReason(ex);
            Version = "unavailable";
        }
    }

    public int ParseConfig(string cfgStr) => Native.parse_config(cfgStr);

    public int RunNetworkInstance(string cfgStr) => Native.run_network_instance(cfgStr);

    public int DeleteNetworkInstances(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return Native.delete_network_instance(IntPtr.Zero, 0);
        }

        var pointers = new IntPtr[names.Count];
        var arrayPtr = IntPtr.Zero;
        try
        {
            for (var i = 0; i < names.Count; i++)
            {
                pointers[i] = Marshal.StringToCoTaskMemUTF8(names[i] ?? string.Empty);
            }

            arrayPtr = Marshal.AllocHGlobal(IntPtr.Size * pointers.Length);
            Marshal.Copy(pointers, 0, arrayPtr, pointers.Length);
            return Native.delete_network_instance(arrayPtr, (nuint)pointers.Length);
        }
        finally
        {
            if (arrayPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(arrayPtr);
            }

            foreach (var pointer in pointers)
            {
                if (pointer != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pointer);
                }
            }
        }
    }

    public int ListInstances(KeyValuePair[] infos, int maxLength) =>
        ReadNativePairs(Native.list_instance, infos, maxLength);

    public int CollectNetworkInfos(KeyValuePair[] infos, int maxLength) =>
        ReadNativePairs(Native.collect_network_infos, infos, maxLength);

    public int CallJsonRpc(
        string serviceName,
        string methodName,
        string domainName,
        string payloadJson,
        out IntPtr responseJson)
    {
        var domain = string.IsNullOrEmpty(domainName) ? null : domainName;
        return Native.call_json_rpc(serviceName, methodName, domain, payloadJson, out responseJson);
    }

    public int StartConfigServerClient(
        string url,
        string hostname,
        string machineId,
        bool secureMode,
        ConfigServerEventCallback callback,
        IntPtr userData)
    {
        return Native.start_config_server_client(
            url,
            string.IsNullOrEmpty(hostname) ? null : hostname,
            machineId,
            secureMode,
            callback,
            userData);
    }

    public int StopConfigServerClient() => Native.stop_config_server_client();

    public int IsConfigServerClientConnected() => Native.is_config_server_client_connected();

    public void GetErrorMessage(out IntPtr message) => Native.get_error_msg(out message);

    public void FreeString(IntPtr ptr) => Native.free_string(ptr);

    public void Dispose()
    {
        // The FFI context is process-global and the library is not unloaded.
    }

    private static int ReadNativePairs(
        Func<IntPtr, nuint, int> nativeCall,
        KeyValuePair[] infos,
        int maxLength)
    {
        if (maxLength <= 0)
        {
            return nativeCall(IntPtr.Zero, 0);
        }

        var size = Marshal.SizeOf<KeyValuePair>();
        var buffer = Marshal.AllocHGlobal(size * maxLength);
        try
        {
            for (var i = 0; i < maxLength; i++)
            {
                Marshal.WriteIntPtr(buffer, i * size, IntPtr.Zero);
                Marshal.WriteIntPtr(buffer, i * size + IntPtr.Size, IntPtr.Zero);
            }

            var count = nativeCall(buffer, (nuint)maxLength);

            // Copy back every slot so FfiRuntime can free partially written
            // strings even when the native call failed.
            var copyCount = count < 0 ? maxLength : Math.Min(count, maxLength);
            for (var i = 0; i < copyCount; i++)
            {
                infos[i] = Marshal.PtrToStructure<KeyValuePair>(IntPtr.Add(buffer, i * size));
            }

            return count;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void EnsureResolverRegistered()
    {
        lock (ResolverSync)
        {
            if (s_resolverRegistered)
            {
                return;
            }

            try
            {
                NativeLibrary.SetDllImportResolver(typeof(NativeEasyTierFfi).Assembly, ResolveLibrary);
            }
            catch (InvalidOperationException)
            {
                // A resolver was already registered for this assembly.
            }

            s_resolverRegistered = true;
        }
    }

    private static IntPtr ResolveLibrary(
        string libraryName,
        Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }

        var envPath = Environment.GetEnvironmentVariable(EnvPathVariable);
        if (string.IsNullOrWhiteSpace(envPath))
        {
            return IntPtr.Zero;
        }

        lock (ResolverSync)
        {
            if (s_envLibraryHandle != IntPtr.Zero)
            {
                return s_envLibraryHandle;
            }

            s_envLibraryHandle = NativeLibrary.Load(envPath);
            return s_envLibraryHandle;
        }
    }

    private static string BuildUnavailableReason(Exception exception)
    {
        var envPath = Environment.GetEnvironmentVariable(EnvPathVariable);
        var attempted = !string.IsNullOrWhiteSpace(envPath)
            ? $"EASYTIER_FFI_PATH '{envPath}'"
            : "'easytier_ffi' (libeasytier_ffi.so, libeasytier_ffi.dylib, or easytier_ffi.dll)";
        var inner = exception is TypeInitializationException { InnerException: not null } tie
            ? tie.InnerException!
            : exception;
        return $"EasyTier FFI library could not be loaded from {attempted}: {inner.Message}";
    }

    private static class Native
    {
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int parse_config([MarshalAs(UnmanagedType.LPUTF8Str)] string cfgStr);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int run_network_instance([MarshalAs(UnmanagedType.LPUTF8Str)] string cfgStr);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int delete_network_instance(IntPtr instNames, nuint length);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int list_instance(IntPtr infos, nuint maxLength);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int collect_network_infos(IntPtr infos, nuint maxLength);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int call_json_rpc(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string serviceName,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string methodName,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? domainName,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string payloadJson,
            out IntPtr responseJson);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int start_config_server_client(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string configServerUrl,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? hostname,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string machineId,
            [MarshalAs(UnmanagedType.U1)] bool secureMode,
            ConfigServerEventCallback callback,
            IntPtr userData);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int stop_config_server_client();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int is_config_server_client_connected();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void get_error_msg(out IntPtr outError);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void free_string(IntPtr s);
    }
}

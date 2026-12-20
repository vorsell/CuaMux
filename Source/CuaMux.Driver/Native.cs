namespace CuaMux.Driver;

using CuaMux.Contracts;
using System.Runtime.InteropServices;
using System.Text;

// Cua Driver C ABI v1.1. Win64. Opaque handles never leave this process.
internal static class Native
{
    const string Lib = "cua_driver_sdk";
    [StructLayout(LayoutKind.Sequential)]
    internal struct VersionInfo
    {
        public uint Size;
        public ushort Major, Minor, Patch, Reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Buffer
    {
        public nint Data;
        public nuint Length, Capacity;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Completion(nint context, int status, Buffer response, Buffer error);
    [DllImport(Lib)] internal static extern int cua_driver_abi_version_v1(out VersionInfo version);
    [DllImport(Lib)] [return:MarshalAs(UnmanagedType.I1)]
    internal static extern bool cua_driver_abi_is_compatible_v1(ushort major,ushort minor);
    [DllImport(Lib)] static extern void cua_driver_buffer_free_v1(ref Buffer buffer);
    [DllImport(Lib)] static extern int cua_driver_create_v1(nint json,nuint length,out nint handle,out Buffer error);
    [DllImport(Lib)] static extern int cua_driver_list_tools_json_v1(nint handle,out Buffer tools,out Buffer error);
    [DllImport(Lib)] static extern int cua_driver_invoke_v1(nint handle,byte[] name,nuint n,byte[] json,nuint size,Completion callback,nint ctx,out nint op,out Buffer error);
    [DllImport(Lib)] static extern int cua_driver_shutdown_v1(nint handle,Completion callback,nint ctx,out nint op,out Buffer error);
    [DllImport(Lib)] static extern void cua_driver_operation_cancel_v1(nint op);
    [DllImport(Lib)] static extern void cua_driver_operation_release_v1(ref nint op);
    [DllImport(Lib)] internal static extern void cua_driver_destroy_v1(ref nint handle);

    static string Decode(Buffer b)
    {
        if (b.Length > b.Capacity || b.Length>32*1024*1024) throw new InvalidDataException();
        return b.Length==0 ? "" : Marshal.PtrToStringUTF8(b.Data,checked((int)b.Length))!;
    }
    static void EnsureOk(int code, ref Buffer error)
    {
        try { if (code!=0) throw new ProtocolException("DRIVER_REJECTED"); }
        finally { cua_driver_buffer_free_v1(ref error); }
    }
    internal static nint Open()
    {
        int code=cua_driver_create_v1(0,0,out var handle,out var err);
        EnsureOk(code,ref err);
        return handle!=0 ? handle : throw new ProtocolException("DRIVER_CREATE_FAILED");
    }
    internal static string List(nint handle)
    {
        int code=cua_driver_list_tools_json_v1(handle,out var data,out var error);
        try { EnsureOk(code,ref error); return Decode(data); }
        finally { cua_driver_buffer_free_v1(ref data); }
    }
    internal record Reply(int Code,string Raw,string Detail);

    static readonly Completion Callback=Complete;
    static void Complete(nint ctx,int status,Buffer data,Buffer error)
    {
        var tcs=(TaskCompletionSource<Reply>)GCHandle.FromIntPtr(ctx).Target!;
        try
        {
            var reply=new Reply(status,Decode(data),Decode(error));
            tcs.TrySetResult(reply);
        }
        catch (Exception ex) { tcs.TrySetException(ex); }
        finally
        {
            cua_driver_buffer_free_v1(ref data);
            cua_driver_buffer_free_v1(ref error);
        }
    }
    // The callback may arrive before invoke returns. Only the awaiting side
    // releases the operation, after the cancel callback has stopped.
    internal static async Task<Reply> Run(nint handle,string? tool,string json,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var tcs=new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        GCHandle root=GCHandle.Alloc(tcs);
        nint ctx=GCHandle.ToIntPtr(root), op=0;
        try
        {
            int code; Buffer err;
            if (tool==null) code=cua_driver_shutdown_v1(handle,Callback,ctx,out op,out err);
            else
            {
                byte[] name=Encoding.UTF8.GetBytes(tool), bytes=Encoding.UTF8.GetBytes(json);
                code=cua_driver_invoke_v1(handle,name,(nuint)name.Length,bytes,(nuint)bytes.Length,Callback,ctx,out op,out err);
            }
            EnsureOk(code,ref err);
            await using var registration = token.UnsafeRegister(_ => cua_driver_operation_cancel_v1(op), null);
            // A timeout requests cancellation, but the native context lives until the callback.
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            if(op!=0)cua_driver_operation_release_v1(ref op);
            root.Free();
        }
    }
}

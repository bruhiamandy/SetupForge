using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Forge.Core.Msi;

internal sealed unsafe class Cabinet(string directory, CancellationToken cancellationToken)
{
    internal const string Name = "payload.cab";
    private readonly Dictionary<nint, FileStream> streams = [];
    private readonly CancellationToken token = cancellationToken;
    private nint nextHandle;
    private string? source;
    private Exception? error;

    internal void Write(IEnumerable<(string Id, string Path)> files)
    {
        var context = GCHandle.Alloc(this);
        try
        {
            Error info = default;
            var options = new Options { CabinetSize = int.MaxValue, FolderThreshold = 32 * 1024 * 1024, SetId = 1 };
            "payload.cab\0"u8.CopyTo(new Span<byte>(options.CabinetName, 256));
            nint cabinet = FCICreate(&info, &FilePlaced, &Allocate, &Free, &Open, &Read, &Write, &Close,
                &Seek, &Delete, &TemporaryName, &options, GCHandle.ToIntPtr(context));
            if (cabinet == 0)
                Fail(info, "create cabinet");
            try
            {
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    source = file.Path;
                    if (FCIAddFile(cabinet, "source", file.Id, 0, &NextCabinet, &Status, &OpenSource, 1) == 0)
                        Fail(info, $"compress '{file.Path}'");
                }
                if (FCIFlushCabinet(cabinet, 0, &NextCabinet, &Status) == 0)
                    Fail(info, "finish cabinet");
            }
            finally
            {
                FCIDestroy(cabinet);
            }
        }
        finally
        {
            context.Free();
            foreach (var stream in streams.Values)
                stream.Dispose();
        }
    }

    private void Fail(Error info, string operation)
    {
        token.ThrowIfCancellationRequested();
        throw new IOException($"Could not {operation} (FCI error {info.Operation}, detail {info.Type}).", error);
    }

    private static Cabinet From(nint context) => (Cabinet)GCHandle.FromIntPtr(context).Target!;

    private nint OpenStream(string path, FileMode mode, FileAccess access)
    {
        var stream = new FileStream(path, mode, access, FileShare.Read);
        streams.Add(++nextHandle, stream);
        return nextHandle;
    }

    private T Guard<T>(Func<T> action, T failure, int* result)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            error ??= ex;
            *result = ex is FileNotFoundException ? 2 : 5;
            return failure;
        }
    }

    private string TempPath(nint name) => Path.Combine(directory, Marshal.PtrToStringAnsi(name)!);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Allocate(uint bytes) => (nint)NativeMemory.Alloc(bytes);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Free(nint memory) => NativeMemory.Free((void*)memory);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Open(nint name, int flags, int mode, int* result, nint context)
    {
        const int Create = 0x0100, Truncate = 0x0200, Exclusive = 0x0400;
        var cab = From(context);
        var fileMode = (flags & Create) == 0 ? FileMode.Open
            : (flags & Exclusive) != 0 ? FileMode.CreateNew
            : (flags & Truncate) != 0 ? FileMode.Create : FileMode.OpenOrCreate;
        return cab.Guard(() => cab.OpenStream(cab.TempPath(name), fileMode, (FileAccess)((flags & 3) + 1)), (nint)(-1), result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint Read(nint handle, nint buffer, uint size, int* result, nint context)
    {
        var cab = From(context);
        return cab.Guard(() => (uint)cab.streams[handle].Read(new Span<byte>((void*)buffer, checked((int)size))), uint.MaxValue, result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint Write(nint handle, nint buffer, uint size, int* result, nint context)
    {
        var cab = From(context);
        return cab.Guard(() =>
        {
            cab.streams[handle].Write(new ReadOnlySpan<byte>((void*)buffer, checked((int)size)));
            return size;
        }, uint.MaxValue, result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Close(nint handle, int* result, nint context)
    {
        var cab = From(context);
        return cab.Guard(() =>
        {
            cab.streams.Remove(handle, out var stream);
            stream?.Dispose();
            return 0;
        }, -1, result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Seek(nint handle, int offset, int origin, int* result, nint context)
    {
        var cab = From(context);
        return cab.Guard(() => checked((int)cab.streams[handle].Seek(offset, (SeekOrigin)origin)), -1, result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Delete(nint name, int* result, nint context)
    {
        var cab = From(context);
        return cab.Guard(() => { File.Delete(cab.TempPath(name)); return 0; }, -1, result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int TemporaryName(byte* buffer, int capacity, nint context)
    {
        if (capacity < 33 || !Guid.NewGuid().TryFormat(new Span<byte>(buffer, capacity), out int length, "N"))
            return 0;
        buffer[length] = 0;
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint OpenSource(nint name, ushort* date, ushort* time, ushort* attributes, int* result, nint context)
    {
        var cab = From(context);
        return cab.Guard(() =>
        {
            DateTime stamp = File.GetLastWriteTime(cab.source!);
            *date = (ushort)(((Math.Clamp(stamp.Year, 1980, 2107) - 1980) << 9) | (stamp.Month << 5) | stamp.Day);
            *time = (ushort)((stamp.Hour << 11) | (stamp.Minute << 5) | (stamp.Second / 2));
            *attributes = 0x20;
            return cab.OpenStream(cab.source!, FileMode.Open, FileAccess.Read);
        }, (nint)(-1), result);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int FilePlaced(Options* options, nint name, int bytes, int continuation, nint context) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NextCabinet(Options* options, uint previousBytes, nint context) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Status(uint type, uint first, uint second, nint context) =>
        From(context).token.IsCancellationRequested ? -1 : type == 2 ? (int)second : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Error { public int Operation, Type, Failed; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Options
    {
        public uint CabinetSize, FolderThreshold, HeaderReserve, FolderReserve, DataReserve;
        public int CabinetIndex, DiskIndex, FailOnIncompressible;
        public ushort SetId;
        public fixed byte DiskName[256];
        public fixed byte CabinetName[256];
        public fixed byte CabinetPath[256];
    }

    [DllImport("cabinet.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern nint FCICreate(Error* error, delegate* unmanaged[Cdecl]<Options*, nint, int, int, nint, int> placed,
        delegate* unmanaged[Cdecl]<uint, nint> allocate, delegate* unmanaged[Cdecl]<nint, void> free,
        delegate* unmanaged[Cdecl]<nint, int, int, int*, nint, nint> open,
        delegate* unmanaged[Cdecl]<nint, nint, uint, int*, nint, uint> read,
        delegate* unmanaged[Cdecl]<nint, nint, uint, int*, nint, uint> write,
        delegate* unmanaged[Cdecl]<nint, int*, nint, int> close,
        delegate* unmanaged[Cdecl]<nint, int, int, int*, nint, int> seek,
        delegate* unmanaged[Cdecl]<nint, int*, nint, int> delete,
        delegate* unmanaged[Cdecl]<byte*, int, nint, int> temporaryName, Options* options, nint context);

    [DllImport("cabinet.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int FCIAddFile(nint cabinet, string source, string name, int execute,
        delegate* unmanaged[Cdecl]<Options*, uint, nint, int> nextCabinet,
        delegate* unmanaged[Cdecl]<uint, uint, uint, nint, int> status,
        delegate* unmanaged[Cdecl]<nint, ushort*, ushort*, ushort*, int*, nint, nint> openInfo, ushort compression);

    [DllImport("cabinet.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int FCIFlushCabinet(nint cabinet, int getNext, delegate* unmanaged[Cdecl]<Options*, uint, nint, int> nextCabinet,
        delegate* unmanaged[Cdecl]<uint, uint, uint, nint, int> status);

    [DllImport("cabinet.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int FCIDestroy(nint cabinet);
}

using System.Runtime.InteropServices;

namespace AnbernicMcp.Usb.Windows;

/// <summary>
/// Requests put to the handheld itself, past what Windows remembers of it. The library does not hand over what such a
/// request is answered with, so this speaks to Windows' own interfaces (portabledevice.h).
/// </summary>
internal sealed class MtpRequests : IDisposable
{
    public const int GetStorageInfo = 0x1005;
    public const int GetObjectInfo = 0x1008;
    public const int GetPartialObject64 = 0x95C1;
    public const int GetObjectPropValue = 0x9803;

    /// <summary>The property that is an object's size, in full.</summary>
    public const uint ObjectSize = 0xDC04;

    private const int Ok = 0x2001;
    private const int NoSuchObject = 0x2009;
    // What is taken at a time of an answer, where Windows names no size of its own.
    private const uint PieceSize = 256 * 1024;

    private static readonly Guid DeviceClass = new("F7C0039A-4762-488A-B4B3-760EF9A1BA9B");
    private static readonly Guid ValuesClass = new("0C15D503-D017-47CE-9016-7B3F978721CC");
    private static readonly Guid VariantsClass = new("08A99E2F-6D6D-4B80-AF5A-BAF2BCBE4CB9");

    // WPD_CATEGORY_COMMON and WPD_CATEGORY_MTP_EXT_VENDOR_OPERATIONS, with their commands and properties.
    private static readonly Guid Common = new("F0422A9C-5DC8-4440-B5BD-5DF28835658A");
    private static readonly Guid Mtp = new("4D545058-1A2E-4106-A357-771E0819FC56");
    private const uint CommandCategory = 1001, CommandId = 1002, CommandResult = 1003;
    private const uint Execute = 13, ReadData = 15, EndTransfer = 17;
    private const uint OperationCode = 1001, OperationParameters = 1002, ResponseCode = 1003;
    private const uint Context = 1006, TotalSize = 1007, BytesToRead = 1008, Data = 1012, OptimalSize = 1013;

    private readonly IPortableDevice _device;
    // One request is several calls, and nothing may come between them.
    private readonly Lock _gate = new();

    public MtpRequests(string deviceId)
    {
        _device = Create<IPortableDevice>(DeviceClass);
        var client = Create<IValues>(ValuesClass);
        try
        {
            Check(_device.Open(deviceId, client));
        }
        finally
        {
            Release(client);
        }
    }

    /// <summary>What the handheld answers, to a request that is answered with data.</summary>
    public byte[] Ask(int operation, params uint[] parameters)
    {
        lock (_gate)
        {
            var (context, total, piece) = Begin(operation, parameters);
            byte[] data;
            int code;
            try
            {
                data = Receive(context, total, piece);
            }
            finally
            {
                // Whatever happened, the request is closed, or no other would be answered.
                code = End(context);
            }

            return code switch
            {
                Ok => data,
                NoSuchObject => throw Failed("what was asked about is no longer there. Try again."),
                _ => throw Failed($"the handheld answered 0x{code:X4} to request 0x{operation:X4}."),
            };
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // The handheld may be gone already, and then there is nothing to close: what Close says is not looked at.
            _device.Close();
            Release(_device);
        }
    }

    private (string Context, uint Total, uint Piece) Begin(int operation, uint[] parameters)
    {
        var command = Command(Execute);
        var variants = Create<IVariants>(VariantsClass);
        try
        {
            Set(command, OperationCode, (uint)operation);
            foreach (var parameter in parameters)
            {
                var variant = new UnsignedVariant { Type = 19, Value = parameter };
                Check(variants.Add(ref variant));
            }

            var key = Key(Mtp, OperationParameters);
            Check(command.SetCollection(ref key, variants));
            var result = Send(command);
            try
            {
                var contextKey = Key(Mtp, Context);
                Check(result.GetString(ref contextKey, out var context));
                var totalKey = Key(Mtp, TotalSize);
                Check(result.GetUnsigned(ref totalKey, out var total));
                var pieceKey = Key(Mtp, OptimalSize);
                var piece = result.GetUnsigned(ref pieceKey, out var optimal) == 0 && optimal > 0 ? optimal : PieceSize;
                return (context, total, piece);
            }
            finally
            {
                Release(result);
            }
        }
        finally
        {
            Release(variants);
            Release(command);
        }
    }

    private byte[] Receive(string context, uint total, uint piece)
    {
        var data = new byte[total];
        var at = 0;
        while (at < data.Length)
        {
            var wanted = (uint)Math.Min(data.Length - at, piece);
            var command = Command(ReadData);
            try
            {
                SetContext(command, context);
                Set(command, BytesToRead, wanted);
                var key = Key(Mtp, Data);
                Check(command.SetBuffer(ref key, new byte[wanted], wanted));
                var result = Send(command);
                try
                {
                    Check(result.GetBuffer(ref key, out var buffer, out var count));
                    try
                    {
                        if (count == 0 || count > wanted) throw Failed("an answer of the handheld was cut short.");

                        Marshal.Copy(buffer, data, at, (int)count);
                        at += (int)count;
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(buffer);
                    }
                }
                finally
                {
                    Release(result);
                }
            }
            finally
            {
                Release(command);
            }
        }

        return data;
    }

    private int End(string context)
    {
        var command = Command(EndTransfer);
        try
        {
            SetContext(command, context);
            var result = Send(command);
            try
            {
                var key = Key(Mtp, ResponseCode);
                Check(result.GetUnsigned(ref key, out var code));
                return (int)code;
            }
            finally
            {
                Release(result);
            }
        }
        finally
        {
            Release(command);
        }
    }

    private static IValues Command(uint id)
    {
        var values = Create<IValues>(ValuesClass);
        var category = Key(Common, CommandCategory);
        var mtp = Mtp;
        Check(values.SetGuid(ref category, ref mtp));
        var command = Key(Common, CommandId);
        Check(values.SetUnsigned(ref command, id));
        return values;
    }

    // The caller releases what comes back.
    private IValues Send(IValues command)
    {
        Check(_device.SendCommand(0, command, out var result));
        var key = Key(Common, CommandResult);
        if (result.GetError(ref key, out var outcome) == 0 && outcome < 0)
        {
            Release(result);
            Marshal.ThrowExceptionForHR(outcome);
        }

        return result;
    }

    private static void Set(IValues values, uint property, uint value)
    {
        var key = Key(Mtp, property);
        Check(values.SetUnsigned(ref key, value));
    }

    private static void SetContext(IValues values, string context)
    {
        var key = Key(Mtp, Context);
        Check(values.SetString(ref key, context));
    }

    private static PropertyKey Key(Guid category, uint property) => new() { Category = category, Property = property };

    private static T Create<T>(Guid type) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(type, true)!)!;

    private static void Release(object item) => Marshal.ReleaseComObject(item);

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    private static AnbernicException Failed(string why) => new(ErrorKind.Unavailable, $"The USB cable: {why}");

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Category;
        public uint Property;
    }

    // A PROPVARIANT holding an unsigned number.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct UnsignedVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public uint Value;
    }

    // The methods stand in the order of the interface; those not called only hold their place.
    [ComImport, Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPortableDevice
    {
        [PreserveSig] int Open([MarshalAs(UnmanagedType.LPWStr)] string id, IValues client);
        [PreserveSig] int SendCommand(uint flags, IValues parameters, out IValues results);
        void Content();
        void Capabilities();
        void Cancel();
        [PreserveSig] int Close();
    }

    [ComImport, Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IValues
    {
        void GetCount();
        void GetAt();
        void SetValue();
        void GetValue();
        [PreserveSig] int SetString(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetString(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
        [PreserveSig] int SetUnsigned(ref PropertyKey key, uint value);
        [PreserveSig] int GetUnsigned(ref PropertyKey key, out uint value);
        void SetSigned();
        void GetSigned();
        void SetUnsignedLarge();
        void GetUnsignedLarge();
        void SetSignedLarge();
        void GetSignedLarge();
        void SetFloat();
        void GetFloat();
        void SetError();
        [PreserveSig] int GetError(ref PropertyKey key, out int value);
        void SetKey();
        void GetKey();
        void SetBool();
        void GetBool();
        void SetUnknown();
        void GetUnknown();
        [PreserveSig] int SetGuid(ref PropertyKey key, ref Guid value);
        void GetGuid();
        // An array is passed to COM as a SAFEARRAY unless it says otherwise.
        [PreserveSig] int SetBuffer(
            ref PropertyKey key, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] value, uint count);
        [PreserveSig] int GetBuffer(ref PropertyKey key, out IntPtr value, out uint count);
        void SetValues();
        void GetValues();
        [PreserveSig] int SetCollection(ref PropertyKey key, IVariants value);
    }

    [ComImport, Guid("89B2E422-4F1B-4316-BCEF-A44AFEA83EB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVariants
    {
        void GetCount();
        void GetAt();
        [PreserveSig] int Add(ref UnsignedVariant value);
    }
}

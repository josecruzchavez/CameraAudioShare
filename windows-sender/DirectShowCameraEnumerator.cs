using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ShareCameraAudioSender;

internal static class DirectShowCameraEnumerator
{
    private static readonly Guid SystemDeviceEnumeratorClass =
        new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputDeviceCategory =
        new("860BB310-5D01-11D0-BD3B-00A0C911CE86");

    public static IReadOnlyList<string> GetCameraNames()
    {
        var type = Type.GetTypeFromCLSID(SystemDeviceEnumeratorClass, throwOnError: true)
            ?? throw new COMException("No se encontró el enumerador de dispositivos DirectShow.");
        var deviceEnumerator = (ICreateDevEnum)(Activator.CreateInstance(type)
            ?? throw new COMException("No se pudo crear el enumerador DirectShow."));
        IEnumMoniker? monikers = null;
        IBindCtx? bindContext = null;

        try
        {
            var category = VideoInputDeviceCategory;
            var result = deviceEnumerator.CreateClassEnumerator(ref category, out monikers, 0);
            if (result == 1 || monikers is null)
            {
                return Array.Empty<string>();
            }

            if (result < 0)
            {
                Marshal.ThrowExceptionForHR(result);
            }

            CreateBindCtx(0, out bindContext);
            var names = new List<string>();
            var monikerBuffer = new IMoniker[1];

            while (monikers.Next(1, monikerBuffer, IntPtr.Zero) == 0)
            {
                var moniker = monikerBuffer[0];
                try
                {
                    var propertyBagId = typeof(IPropertyBag).GUID;
                    moniker.BindToStorage(bindContext!, null, ref propertyBagId, out var propertyBagObject);
                    var propertyBag = (IPropertyBag)propertyBagObject;
                    try
                    {
                        propertyBag.Read("FriendlyName", out var value, IntPtr.Zero);
                        if (value is string name && !string.IsNullOrWhiteSpace(name))
                        {
                            names.Add(name);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(propertyBag);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(moniker);
                }
            }

            return names;
        }
        finally
        {
            if (bindContext is not null)
            {
                Marshal.ReleaseComObject(bindContext);
            }

            if (monikers is not null)
            {
                Marshal.ReleaseComObject(monikers);
            }

            Marshal.ReleaseComObject(deviceEnumerator);
        }
    }

    [ComImport]
    [Guid("29840822-5B84-11D0-BD3B-00A0C911CE86")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator(
            [In] ref Guid deviceCategory,
            [Out] out IEnumMoniker? enumerator,
            int flags);
    }

    [ComImport]
    [Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        void Read(
            [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
            out object value,
            IntPtr errorLog);

        void Write(
            [MarshalAs(UnmanagedType.LPWStr)] string propertyName,
            [MarshalAs(UnmanagedType.Struct)] object value);
    }

    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CreateBindCtx(uint reserved, out IBindCtx bindContext);
}

using System;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace KINGRecorder.Capture.Interop;

/// <summary>
/// The COM interop Windows.Graphics.Capture needs beyond the WinRT projection: reaching the D3D11 texture behind
/// an <c>IDirect3DSurface</c>, and creating a capture item for a specific monitor.
/// </summary>
/// <remarks>
/// The calls go through the COM vtables with function pointers, which keeps them independent of the built-in
/// COM marshaller and of the exact Marshal.QueryInterface signature.
/// </remarks>
internal static unsafe class CaptureInterop
{
    private static readonly Guid IidDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidId3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    private const string GraphicsCaptureItemClassName = "Windows.Graphics.Capture.GraphicsCaptureItem";

    /// <summary>
    /// Returns the <c>ID3D11Texture2D*</c> behind a WinRT <c>IDirect3DSurface</c>. The caller owns one reference
    /// and must release it with <see cref="Marshal.Release"/>.
    /// </summary>
    public static IntPtr GetTexture2D(IntPtr direct3DSurface)
    {
        if (direct3DSurface == IntPtr.Zero)
        {
            throw new ArgumentNullException(nameof(direct3DSurface));
        }

        var access = QueryInterface(direct3DSurface, IidDirect3DDxgiInterfaceAccess);
        try
        {
            // IDirect3DDxgiInterfaceAccess: IUnknown (slots 0-2), GetInterface (slot 3).
            var vtable = *(IntPtr**)access;
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[3];

            var iid = IidId3D11Texture2D;
            IntPtr texture;
            Marshal.ThrowExceptionForHR(getInterface(access, &iid, &texture));
            return texture;
        }
        finally
        {
            Marshal.Release(access);
        }
    }

    /// <summary>Creates a capture item for the monitor identified by <paramref name="monitor"/> (an HMONITOR).</summary>
    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
        {
            throw new ArgumentNullException(nameof(monitor));
        }

        Marshal.ThrowExceptionForHR(WindowsCreateString(GraphicsCaptureItemClassName, GraphicsCaptureItemClassName.Length, out var className));
        try
        {
            var interopIid = IidGraphicsCaptureItemInterop;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, ref interopIid, out var factory));
            try
            {
                // IGraphicsCaptureItemInterop: IUnknown (0-2), CreateForWindow (3), CreateForMonitor (4).
                var vtable = *(IntPtr**)factory;
                var createForMonitor = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[4];

                var itemIid = IidGraphicsCaptureItem;
                IntPtr item;
                Marshal.ThrowExceptionForHR(createForMonitor(factory, monitor, &itemIid, &item));
                try
                {
                    return GraphicsCaptureItem.FromAbi(item);
                }
                finally
                {
                    Marshal.Release(item);
                }
            }
            finally
            {
                Marshal.Release(factory);
            }
        }
        finally
        {
            WindowsDeleteString(className);
        }
    }

    private static IntPtr QueryInterface(IntPtr unknown, Guid iid)
    {
        var vtable = *(IntPtr**)unknown;
        var queryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[0];

        IntPtr result;
        Marshal.ThrowExceptionForHR(queryInterface(unknown, &iid, &result));
        return result;
    }

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);
}

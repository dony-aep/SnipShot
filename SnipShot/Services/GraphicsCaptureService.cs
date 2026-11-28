using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.Graphics.Canvas;
using SnipShot.Models;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Security.Authorization.AppCapabilityAccess;
using WinRT;
using static SnipShot.Models.NativeMethods;

namespace SnipShot.Services;

internal static class GraphicsCaptureService
{
    private const string BorderlessCapability = "graphicsCaptureWithoutBorder";
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Pide el permiso de captura sin borde si Windows aún no se lo ha preguntado al usuario.
    /// Muestra un diálogo del sistema, así que se llama desde el hilo de UI con la ventana
    /// principal a la vista, nunca durante una captura: el diálogo quedaría detrás del overlay
    /// y la captura esperaría la respuesta.
    /// </summary>
    internal static async Task RequestBorderlessAccessIfNeededAsync()
    {
        try
        {
            if (!GraphicsCaptureSession.IsSupported()) return;
            if (AppCapability.Create(BorderlessCapability).CheckAccess() != AppCapabilityAccessStatus.UserPromptRequired) return;
            await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"No se pudo pedir el permiso de captura sin borde: {ex.Message}");
        }
    }

    internal static async Task<SoftwareBitmap?> TryCaptureAsync(RectInt32 region)
    {
        try
        {
            // Sin permiso concedido se usa GDI: con el borde, Windows lo dibujaría en pantalla
            // durante la captura. Se consulta cada vez porque el usuario puede revocarlo.
            if (!GraphicsCaptureSession.IsSupported() ||
                AppCapability.Create(BorderlessCapability).CheckAccess() != AppCapabilityAccessStatus.Allowed)
                return null;

            var monitors = new List<(IntPtr Handle, RECT Bounds)>();
            bool AddMonitor(IntPtr handle, IntPtr hdc, in RECT bounds, IntPtr data)
            {
                monitors.Add((handle, bounds));
                return true;
            }
            if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, AddMonitor, IntPtr.Zero) || monitors.Count == 0)
                return null;

            var device = CanvasDevice.GetSharedDevice();
            var captures = new List<Task<(RectInt32 Area, byte[] Pixels)>>();
            foreach (var monitor in monitors)
            {
                var area = Intersect(region, monitor.Bounds);
                if (area.Width > 0)
                    captures.Add(CaptureMonitorAsync(device, monitor.Handle, monitor.Bounds, area));
            }

            return Compose(region, await Task.WhenAll(captures));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Se usará GDI porque falló la captura con WGC: {ex.Message}");
            return null;
        }
    }

    private static RectInt32 Intersect(RectInt32 region, RECT monitor)
    {
        int left = Math.Max(region.X, monitor.Left);
        int top = Math.Max(region.Y, monitor.Top);
        int right = (int)Math.Min((long)region.X + region.Width, monitor.Right);
        int bottom = (int)Math.Min((long)region.Y + region.Height, monitor.Bottom);
        if (left >= right || top >= bottom) return default;
        return new RectInt32(left, top, right - left, bottom - top);
    }

    private static SoftwareBitmap Compose(RectInt32 region, (RectInt32 Area, byte[] Pixels)[] tiles)
    {
        byte[] pixels;
        if (tiles.Length == 1 && tiles[0].Area.Equals(region))
        {
            pixels = tiles[0].Pixels;
        }
        else
        {
            pixels = new byte[checked(region.Width * region.Height * 4)];
            foreach (var (area, source) in tiles)
            {
                int rowBytes = area.Width * 4;
                int offset = ((area.Y - region.Y) * region.Width + (area.X - region.X)) * 4;
                for (int row = 0; row < area.Height; row++)
                    Buffer.BlockCopy(source, row * rowBytes, pixels, offset + row * region.Width * 4, rowBytes);
            }
        }

        // El escritorio es opaco, incluidos los huecos entre monitores.
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            region.Width, region.Height, BitmapAlphaMode.Premultiplied);
    }

    private static async Task<(RectInt32 Area, byte[] Pixels)> CaptureMonitorAsync(
        CanvasDevice device, IntPtr monitor, RECT bounds, RectInt32 area)
    {
        var item = CreateItemForMonitor(monitor);
        var size = item.Size;
        if (size.Width != bounds.Right - bounds.Left || size.Height != bounds.Bottom - bounds.Top)
            throw new InvalidOperationException("Cambió la geometría del monitor durante la captura.");

        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsBorderRequired = false;
        session.IsCursorCaptureEnabled = false;
        if (session.IsBorderRequired) throw new InvalidOperationException("Windows exige el borde de captura.");

        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // El aviso puede llegar durante el cierre por tiempo de espera. Solo señala la tarea.
        void OnFrameArrived(Direct3D11CaptureFramePool sender, object args) => arrived.TrySetResult();
        pool.FrameArrived += OnFrameArrived;
        try
        {
            session.StartCapture();
            await arrived.Task.WaitAsync(FrameTimeout);
            using var frame = pool.TryGetNextFrame();
            if (frame is null || frame.ContentSize.Width != size.Width || frame.ContentSize.Height != size.Height)
                throw new InvalidOperationException("No llegó un fotograma del tamaño del monitor.");

            using var surface = frame.Surface;
            using var bitmap = CanvasBitmap.CreateFromDirect3D11Surface(device, surface);
            var pixels = GC.AllocateUninitializedArray<byte>(checked(area.Width * area.Height * 4));
            bitmap.GetPixelBytes(pixels.AsBuffer(), area.X - bounds.Left, area.Y - bounds.Top, area.Width, area.Height);
            return (area, pixels);
        }
        finally
        {
            pool.FrameArrived -= OnFrameArrived;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForMonitor(IntPtr factory, IntPtr monitor, in Guid iid, out IntPtr result);

    private static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitor)
    {
        using var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem",
            new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"));
        // En IGraphicsCaptureItemInterop, CreateForMonitor sigue a IUnknown y CreateForWindow.
        // El delegado tipado permite llamar a esa entrada sin reflexión durante el trimming.
        var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory.ThisPtr), 4 * IntPtr.Size);
        var create = Marshal.GetDelegateForFunctionPointer<CreateForMonitor>(method);
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(create(factory.ThisPtr, monitor, in iid, out var result));
        try
        {
            return GraphicsCaptureItem.FromAbi(result);
        }
        finally
        {
            Marshal.Release(result);
        }
    }
}

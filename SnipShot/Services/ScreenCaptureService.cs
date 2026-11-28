using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using SnipShot.Helpers.WindowManagement;
using SnipShot.Models;
using static SnipShot.Models.NativeMethods;

namespace SnipShot.Services
{
    /// <summary>
    /// Captura el escritorio virtual completo, una región o una ventana. La pantalla se captura
    /// con Windows.Graphics.Capture (ve los juegos y vídeos a pantalla completa) y, si no está
    /// disponible, con GDI; las ventanas, con PrintWindow.
    /// </summary>
    public class ScreenCaptureService
    {
        #region Windows API Constants

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;
        private const int SRCCOPY = 0x00CC0020;
        // Sin este flag PrintWindow deja en negro el contenido de apps con aceleración por GPU
        // (navegadores, Electron, WinUI).
        private const uint PW_RENDERFULLCONTENT = 0x00000002;

        #endregion

        #region Public Methods

        /// <summary>
        /// Captura todo el escritorio virtual (todas las pantallas conectadas).
        /// </summary>
        /// <returns>SoftwareBitmap con la captura completa, o null si falla.</returns>
        public Task<SoftwareBitmap?> CaptureFullScreenAsync()
        {
            var bounds = GetVirtualScreenBounds();
            return CaptureRegionAsync(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }

        /// <summary>
        /// Captura una región específica de la pantalla.
        /// </summary>
        /// <param name="x">Coordenada X de inicio (puede ser negativa en monitores múltiples).</param>
        /// <param name="y">Coordenada Y de inicio (puede ser negativa en monitores múltiples).</param>
        /// <param name="width">Ancho de la región a capturar.</param>
        /// <param name="height">Alto de la región a capturar.</param>
        /// <returns>SoftwareBitmap con la región capturada, o null si falla.</returns>
        public Task<SoftwareBitmap?> CaptureRegionAsync(int x, int y, int width, int height)
        {
            return Task.Run(async () =>
            {
                if (width <= 0 || height <= 0) return null;
                var bounds = new RectInt32(x, y, width, height);
                return await GraphicsCaptureService.TryCaptureAsync(bounds) ?? CaptureWithGdi(bounds);
            });
        }

        /// <summary>
        /// Captura el contenido de una ventana con PrintWindow, aunque esté tapada por otras y sin
        /// traerla al frente.
        /// </summary>
        /// <returns>SoftwareBitmap recortado al área visible de la ventana, o null si falla.</returns>
        public async Task<SoftwareBitmap?> CaptureWindowAsync(IntPtr hwnd)
        {
            return await Task.Run(() =>
            {
                if (!GetWindowRect(hwnd, out RECT windowRect) ||
                    !WindowEnumerationHelper.TryGetWindowBounds(hwnd, out var visible))
                {
                    return null;
                }

                int fullWidth = windowRect.Right - windowRect.Left;
                int fullHeight = windowRect.Bottom - windowRect.Top;

                IntPtr hdcScreen = IntPtr.Zero;
                IntPtr hdcFull = IntPtr.Zero;
                IntPtr hdcVisible = IntPtr.Zero;
                IntPtr hFull = IntPtr.Zero;
                IntPtr hVisible = IntPtr.Zero;

                try
                {
                    hdcScreen = GetDC(IntPtr.Zero);
                    hdcFull = CreateCompatibleDC(hdcScreen);
                    hFull = CreateCompatibleBitmap(hdcScreen, fullWidth, fullHeight);
                    SelectObject(hdcFull, hFull);

                    if (!PrintWindow(hwnd, hdcFull, PW_RENDERFULLCONTENT))
                    {
                        return null;
                    }

                    // GetWindowRect incluye los bordes invisibles de redimensionado; el rectángulo
                    // de DWM es lo que se ve en pantalla.
                    hdcVisible = CreateCompatibleDC(hdcScreen);
                    hVisible = CreateCompatibleBitmap(hdcScreen, visible.Width, visible.Height);
                    SelectObject(hdcVisible, hVisible);
                    BitBlt(hdcVisible, 0, 0, visible.Width, visible.Height,
                        hdcFull, visible.X - windowRect.Left, visible.Y - windowRect.Top, SRCCOPY);

                    return ConvertToBitmap(hdcScreen, hVisible, visible.Width, visible.Height);
                }
                finally
                {
                    if (hVisible != IntPtr.Zero) DeleteObject(hVisible);
                    if (hFull != IntPtr.Zero) DeleteObject(hFull);
                    if (hdcVisible != IntPtr.Zero) DeleteDC(hdcVisible);
                    if (hdcFull != IntPtr.Zero) DeleteDC(hdcFull);
                    if (hdcScreen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdcScreen);
                }
            });
        }

        /// <summary>
        /// Obtiene las dimensiones completas del escritorio virtual.
        /// </summary>
        /// <returns>RectInt32 con las coordenadas y dimensiones del escritorio virtual.</returns>
        public RectInt32 GetVirtualScreenBounds()
        {
            int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

            return new RectInt32(left, top, width, height);
        }

        #endregion

        #region Private Helper Methods

        private SoftwareBitmap? CaptureWithGdi(RectInt32 bounds)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr memory = IntPtr.Zero;
            IntPtr bitmap = IntPtr.Zero;
            try
            {
                memory = CreateCompatibleDC(screen);
                bitmap = CreateCompatibleBitmap(screen, bounds.Width, bounds.Height);
                if (screen == IntPtr.Zero || memory == IntPtr.Zero || bitmap == IntPtr.Zero) return null;

                IntPtr previous = SelectObject(memory, bitmap);
                BitBlt(memory, 0, 0, bounds.Width, bounds.Height, screen, bounds.X, bounds.Y, SRCCOPY);
                // GetDIBits exige que el bitmap ya no esté seleccionado en el DC.
                SelectObject(memory, previous);
                return ConvertToBitmap(screen, bitmap, bounds.Width, bounds.Height);
            }
            finally
            {
                if (memory != IntPtr.Zero) DeleteDC(memory);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }

        /// <summary>
        /// Convierte un bitmap de GDI a SoftwareBitmap.
        /// </summary>
        private SoftwareBitmap? ConvertToBitmap(IntPtr hdcScreen, IntPtr hBitmap, int width, int height)
        {
            try
            {
                // Configurar BITMAPINFO
                BITMAPINFO bmpInfo = new BITMAPINFO
                {
                    biSize = Marshal.SizeOf<BITMAPINFO>(),
                    biWidth = width,
                    biHeight = -height, // Top-down (negativo para invertir)
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                };

                // Obtener datos de píxeles
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                GetDIBits(hdcScreen, hBitmap, 0, (uint)height, pixels, ref bmpInfo, 0);

                // Crear SoftwareBitmap
                var softwareBitmap = new SoftwareBitmap(
                    BitmapPixelFormat.Bgra8,
                    width,
                    height,
                    BitmapAlphaMode.Premultiplied);

                softwareBitmap.CopyFromBuffer(pixels.AsBuffer());

                return softwareBitmap;
            }
            catch
            {
                return null;
            }
        }

        #endregion
    }
}

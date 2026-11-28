using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using SnipShot.Models;
using SnipShot.Services;
using static SnipShot.Models.NativeMethods;

namespace SnipShot.Helpers.WindowManagement
{
    /// <summary>
    /// Helper para configuración de ventanas
    /// </summary>
    public static class WindowHelper
    {
        #region P/Invoke Declarations




        private const int GWL_STYLE = -16;
        private const int WS_SYSMENU = 0x80000;
        private const int WS_CAPTION = 0xC00000;

        #endregion

        /// <summary>
        /// Obtiene las dimensiones del escritorio virtual (incluyendo todos los monitores)
        /// </summary>
        /// <returns>RectInt32 con las coordenadas y dimensiones del escritorio virtual</returns>
        public static RectInt32 GetVirtualScreenBounds()
        {
            int left = GetSystemMetrics(Constants.SM_XVIRTUALSCREEN);
            int top = GetSystemMetrics(Constants.SM_YVIRTUALSCREEN);
            int width = GetSystemMetrics(Constants.SM_CXVIRTUALSCREEN);
            int height = GetSystemMetrics(Constants.SM_CYVIRTUALSCREEN);

            return new RectInt32(left, top, width, height);
        }

        /// <summary>
        /// Obtiene las dimensiones de la pantalla principal
        /// </summary>
        /// <returns>RectInt32 con las coordenadas y dimensiones de la pantalla principal</returns>
        public static RectInt32 GetPrimaryMonitorBounds()
        {
            const uint MONITOR_DEFAULTTOPRIMARY = 1;
            POINT pt = new POINT { X = 0, Y = 0 };
            IntPtr hMonitor = MonitorFromPoint(pt, MONITOR_DEFAULTTOPRIMARY);

            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO));

            if (GetMonitorInfo(hMonitor, ref mi))
            {
                return new RectInt32(
                    mi.rcMonitor.Left,
                    mi.rcMonitor.Top,
                    mi.rcMonitor.Right - mi.rcMonitor.Left,
                    mi.rcMonitor.Bottom - mi.rcMonitor.Top
                );
            }

            // Fallback a la pantalla principal usando GetSystemMetrics
            int width = GetSystemMetrics(0); // SM_CXSCREEN
            int height = GetSystemMetrics(1); // SM_CYSCREEN
            return new RectInt32(0, 0, width, height);
        }

        /// <summary>
        /// Con una sola pantalla el modo Monitor no se ofrece: haría lo mismo que Pantalla Completa.
        /// </summary>
        public static Visibility MonitorModeVisibility()
        {
            const int SM_CMONITORS = 80;
            return GetSystemMetrics(SM_CMONITORS) > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Monitores conectados, en píxeles físicos y con la numeración del comando snipshot.
        /// </summary>
        internal static MonitorEntry[] GetMonitors()
        {
            const uint MONITORINFOF_PRIMARY = 1;
            var monitors = new List<(int X, int Y, int Width, int Height, bool Primary)>();
            bool AddMonitor(IntPtr handle, IntPtr hdc, in RECT bounds, IntPtr data)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                bool primary = GetMonitorInfo(handle, ref info) && (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                monitors.Add((bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, primary));
                return true;
            }

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, AddMonitor, IntPtr.Zero);
            return ControlProtocol.NumberMonitors(monitors);
        }

        /// <summary>
        /// Obtiene los límites del monitor que contiene el punto especificado.
        /// Los valores están en píxeles físicos de pantalla.
        /// </summary>
        /// <param name="x">Coordenada X del punto</param>
        /// <param name="y">Coordenada Y del punto</param>
        /// <returns>Límites del monitor en píxeles físicos</returns>
        public static RectInt32 GetMonitorBoundsAtPoint(int x, int y)
        {
            const uint MONITOR_DEFAULTTONEAREST = 2;
            POINT pt = new POINT { X = x, Y = y };
            IntPtr hMonitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);

            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO));

            if (GetMonitorInfo(hMonitor, ref mi))
            {
                return new RectInt32(
                    mi.rcMonitor.Left,
                    mi.rcMonitor.Top,
                    mi.rcMonitor.Right - mi.rcMonitor.Left,
                    mi.rcMonitor.Bottom - mi.rcMonitor.Top
                );
            }

            // Fallback a la pantalla principal
            return GetPrimaryMonitorBounds();
        }

        /// <summary>
        /// Remueve los bordes y la barra de título de una ventana
        /// </summary>
        /// <param name="window">Ventana a modificar</param>
        /// <param name="windowHandle">Handle de la ventana</param>
        public static void RemoveWindowBorders(Window window, IntPtr windowHandle)
        {
            if (windowHandle == IntPtr.Zero)
                return;

            try
            {
                int style = GetWindowLong(windowHandle, GWL_STYLE);
                style &= ~(WS_CAPTION | WS_SYSMENU);
                SetWindowLong(windowHandle, GWL_STYLE, style);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error al remover bordes de ventana: {ex.Message}");
            }
        }
    }
}

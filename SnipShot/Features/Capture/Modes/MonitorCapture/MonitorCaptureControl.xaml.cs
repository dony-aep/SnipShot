using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Linq;
using Windows.Foundation;
using Windows.Graphics;
using SnipShot.Features.Capture.Modes.Base;
using SnipShot.Helpers.UI;
using SnipShot.Helpers.Utils;
using SnipShot.Helpers.WindowManagement;
using SnipShot.Services;

namespace SnipShot.Features.Capture.Modes.MonitorCapture
{
    /// <summary>
    /// Modo que captura un solo monitor: resalta el que está bajo el cursor y lo devuelve con
    /// un clic. Se carga dentro del ShadeOverlayWindow, que recorta el monitor del fondo congelado.
    /// </summary>
    public sealed partial class MonitorCaptureControl : CaptureModeBase
    {
        private double _rasterizationScale = 1.0;
        private MonitorEntry[] _monitors = [];
        private MonitorEntry? _currentMonitor;
        private bool _selectionCompleted;

        /// <inheritdoc/>
        public override CaptureMode Mode => CaptureMode.Monitor;

        public MonitorCaptureControl()
        {
            InitializeComponent();
            Loaded += OnControlLoaded;
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            _rasterizationScale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
            RootGrid.Focus(FocusState.Programmatic);
            PositionFloatingMenu();
        }

        /// <inheritdoc/>
        protected override void OnInitialized()
        {
            base.OnInitialized();
            // Se leen al abrir el modo y no al capturar: los límites tienen que coincidir con el
            // fondo congelado, que es de este momento.
            _monitors = WindowHelper.GetMonitors();
        }

        /// <inheritdoc/>
        protected override void OnActivated()
        {
            base.OnActivated();
            ClearHighlight();
            _selectionCompleted = false;
        }

        /// <inheritdoc/>
        protected override void OnDeactivated()
        {
            base.OnDeactivated();
            ClearHighlight();
        }

        /// <inheritdoc/>
        protected override void OnCleanup()
        {
            base.OnCleanup();
            Loaded -= OnControlLoaded;
            ClearHighlight();
        }

        private void PositionFloatingMenu()
        {
            var primaryMonitor = WindowHelper.GetPrimaryMonitorBounds();

            double centerX = primaryMonitor.X - VirtualBounds.X + (primaryMonitor.Width / 2.0);
            double centerY = primaryMonitor.Y - VirtualBounds.Y + 20;

            double menuWidth = 120;

            Canvas.SetLeft(CaptureFloatingMenu, centerX - (menuWidth / 2));
            Canvas.SetTop(CaptureFloatingMenu, centerY);
        }

        private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!IsActive || _selectionCompleted) return;
            UpdateHighlight(e.GetCurrentPoint(RootGrid).Position);
        }

        private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (!IsActive || _selectionCompleted) return;

            var pointerPoint = e.GetCurrentPoint(RootGrid);
            if (pointerPoint.Properties.IsLeftButtonPressed)
            {
                // El primer clic puede llegar sin un PointerMoved previo si el cursor no se movió
                // desde que apareció el overlay.
                UpdateHighlight(pointerPoint.Position);
                if (_currentMonitor is { } monitor)
                {
                    _selectionCompleted = true;
                    RaiseCaptureCompleted(null, new RectInt32(monitor.X, monitor.Y, monitor.Width, monitor.Height));
                }
            }
            else if (pointerPoint.Properties.IsRightButtonPressed)
            {
                RaiseCaptureCancelled();
            }
        }

        private void UpdateHighlight(Point position)
        {
            var point = CoordinateConverter.ConvertToScreenPoint(position, VirtualBounds, _rasterizationScale);
            var monitor = _monitors.FirstOrDefault(m =>
                point.X >= m.X && point.X < m.X + m.Width && point.Y >= m.Y && point.Y < m.Y + m.Height);

            if (monitor is null)
            {
                ClearHighlight();
            }
            else if (monitor != _currentMonitor)
            {
                ShowHighlight(monitor);
            }
        }

        private void ShowHighlight(MonitorEntry monitor)
        {
            _currentMonitor = monitor;

            var uiRect = CoordinateConverter.ConvertToUiRect(
                new RectInt32(monitor.X, monitor.Y, monitor.Width, monitor.Height), VirtualBounds, _rasterizationScale);

            Canvas.SetLeft(HighlightBorder, uiRect.X);
            Canvas.SetTop(HighlightBorder, uiRect.Y);
            HighlightBorder.Width = uiRect.Width;
            HighlightBorder.Height = uiRect.Height;
            HighlightBorder.Visibility = Visibility.Visible;

            MonitorLabelTitle.Text = monitor.Primary ? $"Monitor {monitor.Number} (principal)" : $"Monitor {monitor.Number}";
            MonitorLabelSize.Text = $"{monitor.Width} × {monitor.Height}";
            MonitorLabel.Visibility = Visibility.Visible;
            MonitorLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(MonitorLabel, uiRect.X + (uiRect.Width - MonitorLabel.DesiredSize.Width) / 2);
            Canvas.SetTop(MonitorLabel, uiRect.Y + (uiRect.Height - MonitorLabel.DesiredSize.Height) / 2);

            SetShadeVisibility(true);
            UILayoutManager.UpdateShadeRectangles(
                TopShade,
                BottomShade,
                LeftShade,
                RightShade,
                RootGrid.ActualWidth,
                RootGrid.ActualHeight,
                uiRect.X,
                uiRect.Y,
                uiRect.Width,
                uiRect.Height);

            ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
        }

        private void ClearHighlight()
        {
            _currentMonitor = null;
            HighlightBorder.Visibility = Visibility.Collapsed;
            MonitorLabel.Visibility = Visibility.Collapsed;
            SetShadeVisibility(false);
            ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Arrow);
        }

        private void SetShadeVisibility(bool isVisible)
        {
            UILayoutManager.SetShadeVisibility(TopShade, BottomShade, LeftShade, RightShade, isVisible);
            RaiseLocalShadesVisibilityChanged(isVisible);
        }

        // El cierre va en ItemClick y no en SelectionChanged porque un ListView no dispara
        // SelectionChanged al volver a pulsar el item ya seleccionado.
        private void CaptureModeButton_Click(object sender, RoutedEventArgs e)
        {
            FlyoutHelper.ShowOverSelectedItem(CaptureModeButton, CaptureModeList);
        }

        private void CaptureModeList_ItemClick(object sender, ItemClickEventArgs e)
        {
            FlyoutHelper.HideAttached(CaptureModeButton);
        }

        private void CaptureModeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CaptureModeList.SelectedItem is not ListViewItem item || item.Tag is not string mode)
            {
                return;
            }

            switch (mode)
            {
                case "Rectangular":
                    RaiseModeChangeRequested(CaptureMode.Rectangular);
                    break;
                case "Ventana":
                    RaiseModeChangeRequested(CaptureMode.Window);
                    break;
                case "Pantalla Completa":
                    RaiseModeChangeRequested(CaptureMode.FullScreen);
                    break;
                case "Forma Libre":
                    RaiseModeChangeRequested(CaptureMode.FreeForm);
                    break;
            }
        }

        private void ColorPickerButton_Click(object sender, RoutedEventArgs e)
        {
            RaiseModeChangeRequested(CaptureMode.ColorPicker);
        }

        private void FloatingClose_Click(object sender, RoutedEventArgs e)
        {
            RaiseCaptureCancelled();
        }

        private void EscapeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            args.Handled = true;
            RaiseCaptureCancelled();
        }
    }
}

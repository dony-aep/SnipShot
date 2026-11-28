using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.Graphics.Imaging;
using Windows.Graphics;
using Windows.System;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System.Runtime.InteropServices;
using SnipShot.Helpers.Capture;
using SnipShot.Helpers.UI;
using SnipShot.Helpers.Utils;
using SnipShot.Helpers.WindowManagement;
using SnipShot.Models;
using SnipShot.Features.Capture.Modes.ColorPicker;
using SnipShot.Features.Capture.Modes.FreeForm;
using SnipShot.Features.Capture.Modes.Rectangular;
using SnipShot.Features.Capture.Modes.WindowCapture;
using SnipShot.Services;
using SnipShot.Features.Editor;
using Microsoft.UI.Xaml.Automation;
using static SnipShot.Models.NativeMethods;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace SnipShot
{
    /// <summary>
    /// Ventana principal de SnipShot - Aplicación de captura de pantalla
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private enum CaptureInvocationSource
        {
            MainButton,
            Hotkey,
            SystemTray
        }

        // Constantes para tamaño mínimo de ventana
        private const int MIN_WINDOW_WIDTH = 600;
        private const int MIN_WINDOW_HEIGHT = 300;
        private const string CaptureModeWindow = "Ventana";
        private const string CaptureModeFullScreen = "Pantalla Completa";
        private const string CaptureModeMonitor = "Monitor";

        // P/Invoke para establecer tamaño mínimo de ventana
        private const int WM_GETMINMAXINFO = 0x0024;
        private WndProcDelegate? _newWndProc;
        private IntPtr _oldWndProc = IntPtr.Zero;




        private const int GWLP_WNDPROC = -4;



        // Border settings
        private bool _borderEnabled;
        private string _borderColorHex = "#FF000000";
        private double _borderThickness = 1.0;
        private bool _confirmDeleteCapture = true;

        private DialogService? _dialogService;
        private SettingsService? _settingsService;
        private ScreenCaptureService? _screenCaptureService;
        private ZoomManager? _zoomManager;
        private ImagePreviewManager? _imagePreviewManager;
        private AutoSaveManager? _autoSaveManager;
        private CaptureOrchestratorService? _captureOrchestrator;
        private WindowVisibilityManager? _windowVisibilityManager;
        private CaptureModeManager? _captureModeManager;
        private CaptureDelayManager? _captureDelayManager;
        private UIStateManager? _uiStateManager;
        private HotkeyService? _hotkeyService;
        private NativeSystemTrayService? _systemTrayService;
        private ExternalControlService? _externalControlService;
        // Una sola captura a la vez, venga del atajo, del botón, de la bandeja o del comando
        // snipshot: un segundo overlay capturaría el primero como fondo y lo taparía.
        private readonly SemaphoreSlim _captureGate = new(1, 1);
        private bool _isReallyClosing;
        private bool _minimizeToTray = true;
        private string? _currentDisplayedFilePath;
        private readonly bool _launchHiddenOnStartup;
        private bool _startupHideApplied;
        private bool _borderlessAccessRequested;

        // Layout responsivo
        private const double COMPACT_WIDTH_THRESHOLD = 1100;
        private bool _isCompactLayout;
        private DispatcherTimer? _resizeDebounceTimer;

        // Propiedad para acceder al DialogService con inicialización lazy
        private DialogService DialogService
        {
            get
            {
                if (_dialogService == null)
                {
                    _dialogService = new DialogService(this.Content.XamlRoot);
                }
                return _dialogService;
            }
        }

        public MainWindow(bool launchHiddenOnStartup = false)
        {
            _launchHiddenOnStartup = launchHiddenOnStartup;
            InitializeComponent();

            ImageEditor.SetToolbarAnchors(EditShapesButton, null, null, EditTextButton, EditEmojiButton);
            ImageEditor.ToolbarVisibilityChanged += ImageEditor_ToolbarVisibilityChanged;
            ImageEditor.CropModeChanged += ImageEditor_CropModeChanged;
            ImageEditor.OcrResultsChanged += ImageEditor_OcrResultsChanged;
            
            // Inicializar los colores de los iconos de bolígrafo y resaltador
            InitializeEditPenAndHighlighterIcons();
            
            // Inicializar servicios
            _settingsService = new SettingsService();
            _screenCaptureService = new ScreenCaptureService();
            _zoomManager = new ZoomManager(PreviewImage, PreviewScrollViewer);
            _imagePreviewManager = new ImagePreviewManager(
                PreviewImage,
                PreviewScrollViewer,
                PlaceholderPanel,
                CopyButton,
                SaveButton,
                ClearButton,
                EditToolbar,
                ActionButtonsSeparator);
            _autoSaveManager = new AutoSaveManager();
            _captureOrchestrator = new CaptureOrchestratorService(_screenCaptureService, this);
            _windowVisibilityManager = new WindowVisibilityManager(this);
            _captureModeManager = new CaptureModeManager(CaptureOptionIcon, CaptureOptionsButton);
            _captureDelayManager = new CaptureDelayManager(DelayOptionText, DelayOptionsButton);
            _uiStateManager = new UIStateManager(
                MainPanel,
                SettingsView,
                ZoomSubmenu,
                WindowCaptureTeachingTip,
                NewCaptureButton);
            
            // Suscribirse a eventos de ImagePreviewManager
            _imagePreviewManager.CaptureDisplayed += (s, bitmap) => _zoomManager?.SetBitmap(bitmap);
            _imagePreviewManager.EditToolbarVisibilityChanged += ImagePreviewManager_EditToolbarVisibilityChanged;
            
            // Suscribirse a eventos de AutoSaveManager
            _autoSaveManager.AutoSaveFolderPathChanged += (s, path) => SettingsView.SetAutoSaveFolderPath(path);
            
            // Suscribirse a eventos de CaptureOrchestrator
            _captureOrchestrator.ApplyThemeToOverlay += (s, overlay) => ApplyThemeToOverlay(overlay);
            _captureOrchestrator.CaptureCancelled += (s, e) => 
            {
                // Mostrar la ventana solo si está configurada para ocultarse durante captura
                if (_windowVisibilityManager?.HideOnCapture == true)
                {
                    _windowVisibilityManager.ShowWindow();
                }
            };
            
            // Configurar Title Bar personalizada
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            // El icono de la ventana es independiente del logo del manifiesto y de la Title Bar
            // personalizada: esa solo pinta un Image dentro de la app. Sin esto, Alt+Tab y el
            // Administrador de tareas muestran el icono por defecto. Misma ruta que usa
            // NativeSystemTrayService, para que los dos iconos no se desincronicen.
            this.AppWindow.SetIcon(System.IO.Path.Combine(
                AppContext.BaseDirectory,
                "Assets",
                "snipshot.ico"));

            // Configurar tamaño mínimo de la ventana
            SetupMinimumWindowSize();
            
            // Configurar tamaño inicial de la ventana (compacto)
            this.AppWindow.Resize(new Windows.Graphics.SizeInt32 { Width = MIN_WINDOW_WIDTH, Height = MIN_WINDOW_HEIGHT });
            
            // Centrar la ventana (opcional)
            CenterWindow();

            // Inicializar servicio de hotkeys ANTES de cargar preferencias
            // (LoadUserPreferences necesita _hotkeyService para cargar preferencias de hotkeys)
            _hotkeyService = new HotkeyService(this);
            _hotkeyService.HotkeyPressed += HotkeyService_HotkeyPressed;
            _hotkeyService.RegistrationError += HotkeyService_RegistrationError;
            
            // Cargar preferencias guardadas
            LoadUserPreferences();
            
            // Configurar eventos del control de configuración
            SettingsView.BackRequested += SettingsView_BackRequested;
            SettingsView.ThemeChanged += SettingsView_ThemeChanged;
            SettingsView.AutoSavePreferenceChanged += SettingsView_AutoSavePreferenceChanged;
            SettingsView.AutoSaveOpenFolderRequested += SettingsView_AutoSaveOpenFolderRequested;
            SettingsView.AutoSaveChangeFolderRequested += SettingsView_AutoSaveChangeFolderRequested;
            SettingsView.BorderEnabledChanged += SettingsView_BorderEnabledChanged;
            SettingsView.BorderColorChanged += SettingsView_BorderColorChanged;
            SettingsView.BorderThicknessChanged += SettingsView_BorderThicknessChanged;
            SettingsView.HideOnCaptureChanged += SettingsView_HideOnCaptureChanged;
            SettingsView.ConfirmDeleteCaptureChanged += SettingsView_ConfirmDeleteCaptureChanged;
            SettingsView.PrintScreenHotkeyChanged += SettingsView_PrintScreenHotkeyChanged;
            SettingsView.CtrlShiftSHotkeyChanged += SettingsView_CtrlShiftSHotkeyChanged;
            SettingsView.MinimizeToTrayChanged += SettingsView_MinimizeToTrayChanged;
            SettingsView.StartWithWindowsChanged += SettingsView_StartWithWindowsChanged;
            SettingsView.ExternalControlChanged += SettingsView_ExternalControlChanged;

            // Inicializar el servicio de System Tray nativo (sin H.NotifyIcon para mejor rendimiento)
            _systemTrayService = new NativeSystemTrayService(this);
            _systemTrayService.ShowWindowRequested += SystemTrayService_ShowWindowRequested;
            _systemTrayService.CaptureRequested += SystemTrayService_CaptureRequested;
            _systemTrayService.ExitRequested += SystemTrayService_ExitRequested;
            _systemTrayService.Initialize();

            _externalControlService = new ExternalControlService(DispatcherQueue, HandleExternalControlRequestAsync);
            var externalControlEnabled = _settingsService.GetExternalControlEnabled();
            SettingsView.SetExternalControlPreference(externalControlEnabled);
            if (externalControlEnabled)
            {
                _externalControlService.Start();
            }

            // Configurar evento de cierre para minimizar al tray
            this.Closed += MainWindow_Closed;
            this.Activated += MainWindow_Activated;

            WindowCaptureTeachingTip.Target = CaptureOptionsButton;
        }

        private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            if (_launchHiddenOnStartup && !_startupHideApplied)
            {
                _startupHideApplied = true;
                HideToTray();
                return;
            }

            if (!_borderlessAccessRequested && args.WindowActivationState != WindowActivationState.Deactivated)
            {
                _borderlessAccessRequested = true;
                _ = GraphicsCaptureService.RequestBorderlessAccessIfNeededAsync();
            }
        }

        private void SetupMinimumWindowSize()
        {
            _newWndProc = new WndProcDelegate(NewWindowProc);
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _oldWndProc = SetWindowLongPtr(hWnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_newWndProc));
        }

        private IntPtr NewWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // Procesar mensajes de hotkey
            if (_hotkeyService?.ProcessHotkeyMessage(msg, wParam) == true)
            {
                return IntPtr.Zero;
            }

            if (msg == WM_GETMINMAXINFO)
            {
                var dpi = GetDpiForWindow(hWnd);
                var scalingFactor = dpi / 96.0f;

                var minMaxInfo = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                minMaxInfo.ptMinTrackSize.X = (int)(MIN_WINDOW_WIDTH * scalingFactor);
                minMaxInfo.ptMinTrackSize.Y = (int)(MIN_WINDOW_HEIGHT * scalingFactor);
                Marshal.StructureToPtr(minMaxInfo, lParam, true);
            }

            return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
        }

        private void CenterWindow()
        {
            var displayArea = Microsoft.UI.Windowing.DisplayArea.Primary;
            var width = this.AppWindow.Size.Width;
            var height = this.AppWindow.Size.Height;
            
            this.AppWindow.Move(new Windows.Graphics.PointInt32
            {
                X = (displayArea.WorkArea.Width - width) / 2,
                Y = (displayArea.WorkArea.Height - height) / 2
            });
        }

        private void ExpandWindowForImage()
        {
            // Expandir la ventana al tamaño para visualización de imágenes (1200x600)
            this.AppWindow.Resize(new Windows.Graphics.SizeInt32 { Width = 1200, Height = 600 });
            CenterWindow();
        }

        /// <summary>
        /// Maneja el cambio de tamaño del panel principal para layout responsivo.
        /// Mueve la barra de herramientas de edición a la parte inferior cuando el ancho es menor a 1100px.
        /// Usa debounce para evitar llamadas excesivas durante el redimensionamiento.
        /// </summary>
        private void MainPanel_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Debounce: esperar 100ms de "calma" antes de ejecutar el cambio de layout
            _resizeDebounceTimer?.Stop();
            _resizeDebounceTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            
            // Limpiar suscripciones anteriores para evitar múltiples handlers
            _resizeDebounceTimer.Tick -= ResizeDebounceTimer_Tick;
            _resizeDebounceTimer.Tick += ResizeDebounceTimer_Tick;
            _resizeDebounceTimer.Start();
        }

        /// <summary>
        /// Handler del timer de debounce para el resize.
        /// </summary>
        private void ResizeDebounceTimer_Tick(object? sender, object e)
        {
            _resizeDebounceTimer?.Stop();
            
            var shouldBeCompact = MainPanel.ActualWidth < COMPACT_WIDTH_THRESHOLD;
            if (shouldBeCompact == _isCompactLayout)
            {
                return; // No hay cambio de layout
            }
            
            _isCompactLayout = shouldBeCompact;
            UpdateToolbarLayout();
        }

        /// <summary>
        /// Actualiza la posición del EditToolbar según el layout actual.
        /// </summary>
        private void UpdateToolbarLayout()
        {
            if (_isCompactLayout)
            {
                // Mover EditToolbar a la barra inferior
                // Primero remover del contenedor actual (Grid.Column="1" de la barra superior)
                var parent = EditToolbar.Parent as Panel;
                if (parent != null)
                {
                    parent.Children.Remove(EditToolbar);
                }
                
                // Agregar al contenedor inferior
                BottomToolbarContainer.Child = EditToolbar;
                
                // Mostrar la barra inferior solo si hay imagen cargada
                BottomToolbarPanel.Visibility = EditToolbar.Visibility;
            }
            else
            {
                // Mover EditToolbar de vuelta a la barra superior centrada
                BottomToolbarContainer.Child = null;
                
                // Encontrar el Grid de la barra superior (primera fila)
                var topBarGrid = MainPanel.Children[0] as Grid;
                if (topBarGrid != null && !topBarGrid.Children.Contains(EditToolbar))
                {
                    // Insertar EditToolbar en la columna central
                    Grid.SetColumn(EditToolbar, 1);
                    topBarGrid.Children.Add(EditToolbar);
                }
                
                // Ocultar la barra inferior
                BottomToolbarPanel.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// Maneja el cambio de visibilidad de la barra de herramientas de edición.
        /// Actualiza la visibilidad del panel inferior en modo compacto.
        /// </summary>
        private void ImagePreviewManager_EditToolbarVisibilityChanged(object? sender, bool isVisible)
        {
            if (_isCompactLayout)
            {
                BottomToolbarPanel.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async void NewCaptureButton_Click(object sender, RoutedEventArgs e)
        {
            // Ejecuta la captura según el modo actualmente seleccionado
            await CaptureScreenAsync(_captureModeManager!.CurrentMode, CaptureInvocationSource.MainButton);
        }

        private async void OpenImageButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Crear el selector de archivos
                var openPicker = new Windows.Storage.Pickers.FileOpenPicker();
                
                // Obtener el handle de la ventana para el selector
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                WinRT.Interop.InitializeWithWindow.Initialize(openPicker, hwnd);

                // Configurar los tipos de archivo permitidos
                openPicker.ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail;
                openPicker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary;
                openPicker.FileTypeFilter.Add(".png");
                openPicker.FileTypeFilter.Add(".jpg");
                openPicker.FileTypeFilter.Add(".jpeg");
                openPicker.FileTypeFilter.Add(".bmp");
                openPicker.FileTypeFilter.Add(".gif");
                openPicker.FileTypeFilter.Add(".tiff");
                openPicker.FileTypeFilter.Add(".ico");

                // Mostrar el selector y obtener el archivo
                var file = await openPicker.PickSingleFileAsync();
                
                if (file != null)
                {
                    await LoadImageFromFileAsync(file);
                }
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo abrir la imagen:");
            }
        }

        private async Task LoadImageFromFileAsync(StorageFile file)
        {
            try
            {
                var success = await _imagePreviewManager!.LoadImageFromFileAsync(file);
                if (success)
                {
                    _currentDisplayedFilePath = file.Path;

                    // Cerrar el flyout de OCR si está abierto (nueva imagen invalida el OCR anterior)
                    CloseOcrFlyout();
                    
                    // Cargar imagen en el editor
                    if (_imagePreviewManager.CurrentCapture != null)
                    {
                        await ImageEditor.LoadImageAsync(_imagePreviewManager.CurrentCapture);
                        ImageEditor.Visibility = Visibility.Visible;
                        UpdateOcrUiState();
                        
                        // Ocultar el ScrollViewer antiguo para evitar duplicación visual
                        PreviewScrollViewer.Visibility = Visibility.Collapsed;
                        PreviewImage.Visibility = Visibility.Collapsed;
                    }
                    
                    ExpandWindowForImage();
                    ApplyDefaultZoom();
                    _uiStateManager?.ShowZoomControls();
                }
                else
                {
                    await DialogService.ShowErrorAsync("No se pudo cargar la imagen.");
                }
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error al cargar imagen", "No se pudo cargar la imagen:");
            }
        }

        private void CaptureOptionsButton_Click(object sender, RoutedEventArgs e)
        {
            // Se mira al abrir porque las pantallas pueden cambiar con la app abierta.
            MonitorModeItem.Visibility = WindowHelper.MonitorModeVisibility();
            FlyoutHelper.ShowOverSelectedItem(CaptureOptionsButton, CaptureModeList);
        }

        private void DelayOptionsButton_Click(object sender, RoutedEventArgs e)
        {
            FlyoutHelper.ShowOverSelectedItem(DelayOptionsButton, DelayList);
        }

        // A diferencia de un MenuFlyoutItem, un ListView no cierra el flyout al elegir, y
        // tampoco dispara SelectionChanged al volver a pulsar el item ya seleccionado.
        // Por eso el cierre va en ItemClick: si no, elegir la opción actual lo dejaría abierto.
        private void CaptureModeList_ItemClick(object sender, ItemClickEventArgs e)
        {
            FlyoutHelper.HideAttached(CaptureOptionsButton);
        }

        private void DelayList_ItemClick(object sender, ItemClickEventArgs e)
        {
            FlyoutHelper.HideAttached(DelayOptionsButton);
        }

        // Las dos listas disparan SelectionChanged al aplicar su SelectedIndex del XAML,
        // antes de que InitializeManagers cree los managers. El ?. cubre ese primer
        // disparo: los managers ya nacen con el valor del item 0, así que coinciden.
        private void CaptureModeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CaptureModeList.SelectedItem is ListViewItem item && item.Tag is string mode)
            {
                _captureModeManager?.SetMode(mode);
            }
        }

        private void DelayList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DelayList.SelectedItem is ListViewItem item
                && item.Tag is string tag
                && int.TryParse(tag, out int seconds))
            {
                _captureDelayManager?.SetDelay(seconds);
            }
        }

        private void ShowWindowCaptureTip(string message)
        {
            _uiStateManager?.ShowWindowCaptureTip(message);
        }

        private void HideWindowCaptureTip()
        {
            _uiStateManager?.HideWindowCaptureTip();
        }

        private async Task CaptureScreenAsync(
            string captureMode,
            CaptureInvocationSource invocationSource = CaptureInvocationSource.MainButton)
        {
            // Pulsar el atajo con un overlay abierto no abre otro encima: trae el actual al frente.
            if (!await _captureGate.WaitAsync(0))
            {
                _captureOrchestrator?.BringActiveOverlayToFront();
                return;
            }

            SoftwareBitmap? capturedBitmap = null;
            try
            {
                capturedBitmap = await CaptureWithModeAsync(captureMode);
            }
            finally
            {
                // Se libera antes de procesar el resultado: un diálogo de error al copiar no
                // debe dejar bloqueadas las capturas siguientes.
                _captureGate.Release();
            }

            await ProcessCaptureResultAsync(capturedBitmap, invocationSource);
        }

        private async Task<SoftwareBitmap?> CaptureWithModeAsync(string captureMode)
        {
            if (captureMode == CaptureModeWindow)
            {
                return await CaptureWindowAsync(WinRT.Interop.WindowNative.GetWindowHandle(this));
            }

            HideWindowCaptureTip();

            SoftwareBitmap? capturedBitmap = null;
            await _windowVisibilityManager!.ExecuteWithHiddenWindowAsync(async () =>
            {
                switch (captureMode)
                {
                    case CaptureModeFullScreen:
                        capturedBitmap = await CaptureFullScreenAsync();
                        break;
                    case "Rectangular":
                        capturedBitmap = await CaptureRectangularAsync();
                        break;
                    case "Forma Libre":
                        capturedBitmap = await CaptureFreeFormAsync();
                        break;
                    case CaptureModeMonitor:
                        capturedBitmap = await CaptureMonitorAsync();
                        break;
                    default:
                        throw new NotImplementedException($"Modo '{captureMode}' no implementado.");
                }
            }, _captureDelayManager!.DelaySeconds);

            return capturedBitmap;
        }

        private async Task<SoftwareBitmap?> CaptureFullScreenAsync()
        {
            try
            {
                return await _captureOrchestrator!.CaptureFullScreenAsync();
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo capturar la pantalla:");
                return null;
            }
        }

        private async Task<SoftwareBitmap?> CaptureRectangularAsync()
        {
            try
            {
                return await _captureOrchestrator!.CaptureRectangularAsync();
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo capturar el área rectangular:");
                return null;
            }
        }

        private async Task<SoftwareBitmap?> CaptureMonitorAsync()
        {
            try
            {
                return await _captureOrchestrator!.CaptureMonitorAsync();
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo capturar el monitor:");
                return null;
            }
        }

        private async Task<SoftwareBitmap?> CaptureWindowAsync(IntPtr appWindowHandle)
        {
            // Enumerar ventanas ANTES de ocultar la aplicación. Solo se ofrece la propia app si va a
            // seguir visible: el overlay recorta del fondo capturado, y con la app oculta el
            // recorte mostraría lo que hay detrás de ella.
            var availableWindows = WindowEnumerationHelper.GetCaptureableWindows(
                appWindowHandle, includeOwnWindow: !_windowVisibilityManager!.HideOnCapture);

            if (availableWindows.Count == 0)
            {
                ShowWindowCaptureTip("No hay ventanas disponibles para capturar.");
                return null;
            }

            HideWindowCaptureTip();

            SoftwareBitmap? resultBitmap = null;

            await _windowVisibilityManager!.ExecuteWithHiddenWindowAsync(async () =>
            {
                // Pasar las ventanas pre-enumeradas al orchestrator
                resultBitmap = await _captureOrchestrator!.CaptureWindowAsync(availableWindows);
            }, _captureDelayManager!.DelaySeconds);

            return resultBitmap;
        }

        private async Task<SoftwareBitmap?> CaptureFreeFormAsync()
        {
            try
            {
                return await _captureOrchestrator!.CaptureFreeFormAsync();
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo capturar en forma libre:");
                return null;
            }
        }

        private async Task ProcessCaptureResultAsync(SoftwareBitmap? capturedBitmap, CaptureInvocationSource invocationSource)
        {
            if (capturedBitmap == null)
            {
                return;
            }

            await HandleCaptureCompletedAsync(capturedBitmap, invocationSource);
        }



        private async Task ShowCapturePreview(SoftwareBitmap screenshot, bool autoSaveEligible = false)
        {
            var success = await _imagePreviewManager!.ShowCaptureAsync(screenshot);
            if (success)
            {
                // La captura mostrada reemplaza cualquier archivo previamente asociado.
                _currentDisplayedFilePath = null;

                // Cerrar el flyout de OCR si está abierto (nueva captura invalida el OCR anterior)
                CloseOcrFlyout();
                
                // Cargar imagen en el editor
                await ImageEditor.LoadImageAsync(screenshot);
                ImageEditor.Visibility = Visibility.Visible;
                UpdateOcrUiState();
                
                // Ocultar el ScrollViewer antiguo para evitar duplicación visual
                // (ImagePreviewManager lo hace visible por compatibilidad, pero ahora usamos ImageEditor)
                PreviewScrollViewer.Visibility = Visibility.Collapsed;
                PreviewImage.Visibility = Visibility.Collapsed;
                
                ExpandWindowForImage();
                ApplyDefaultZoom();
                _uiStateManager?.ShowZoomControls();

                (bool saved, string? filePath) autoSaveResult = (false, null);
                if (autoSaveEligible)
                {
                    autoSaveResult = await _autoSaveManager!.AutoSaveIfEnabledAsync(screenshot);
                    if (autoSaveResult.saved)
                    {
                        _currentDisplayedFilePath = autoSaveResult.filePath;
                    }
                }
            }
        }

        private async Task HandleCaptureCompletedAsync(SoftwareBitmap bitmap, CaptureInvocationSource invocationSource)
        {
            if (invocationSource == CaptureInvocationSource.Hotkey)
            {
                await HandleHotkeyCaptureAsync(bitmap);
                return;
            }

            // «Nueva captura» desde el botón o la bandeja lleva la captura al editor, así que la
            // ventana tiene que verse aunque la app estuviera en la bandeja o minimizada.
            ShowFromTray();
            await ShowCapturePreview(bitmap, true);
        }

        private async Task HandleHotkeyCaptureAsync(SoftwareBitmap bitmap)
        {
            try
            {
                await ClipboardHelper.CopyImageToClipboardAsync(bitmap);
                ShowHotkeyCaptureCopiedNotification();
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo copiar al portapapeles:");
            }
            finally
            {
                bitmap.Dispose();
            }
        }

        private void ShowHotkeyCaptureCopiedNotification()
        {
            try
            {
                var builder = new AppNotificationBuilder()
                    .AddText("Captura copiada al portapapeles")
                    .AddText("Usa Ctrl+V para pegarla");

                AppNotificationManager.Default.Show(builder.BuildNotification());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Unable to show capture notification: {ex.Message}");
            }
        }



        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            _uiStateManager?.ShowSettingsPanel();
            // Sincronizar toggles cada vez que se abre el panel de configuración
            SettingsView.SyncAllToggles();

            // El conflicto con la Herramienta de Recortes se revisa aquí y no solo al arrancar:
            // el usuario puede haber cambiado la opción en Ajustes de Windows con la app abierta,
            // y ese cambio no genera ninguna notificación que podamos escuchar.
            RefreshSnippingToolWarning();
        }

        private void SettingsView_BackRequested(object? sender, EventArgs e)
        {
            _uiStateManager?.ShowMainPanel();
        }

        private void SettingsView_ThemeChanged(object? sender, string themeTag)
        {
            ApplyTheme(themeTag);
            SaveThemePreference(themeTag);
        }

        private void SettingsView_AutoSavePreferenceChanged(object? sender, bool enabled)
        {
            _autoSaveManager!.AutoSaveEnabled = enabled;
            SaveAutoSavePreference(enabled);
        }

        private async void SettingsView_AutoSaveOpenFolderRequested(object? sender, EventArgs e)
        {
            try
            {
                var folder = await _autoSaveManager!.GetAutoSaveFolderAsync();
                if (folder != null)
                {
                    await Launcher.LaunchFolderAsync(folder);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Unable to open auto-save folder: {ex.Message}");
            }
        }

        private async void OpenCapturesFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Con una imagen abierta que exista en disco, se abre su carpeta con ella ya
                // seleccionada. Se usa la carpeta del propio archivo y no la de capturas porque
                // la imagen puede venir de otro sitio, y ItemsToSelect solo funciona si el
                // elemento está dentro de la carpeta que se lanza.
                if (!string.IsNullOrWhiteSpace(_currentDisplayedFilePath))
                {
                    var file = await GetFileIfExistsAsync(_currentDisplayedFilePath);
                    if (file != null)
                    {
                        var parent = await file.GetParentAsync();
                        if (parent != null)
                        {
                            var options = new FolderLauncherOptions();
                            options.ItemsToSelect.Add(file);
                            await Launcher.LaunchFolderAsync(parent, options);
                            return;
                        }
                    }
                }

                // Sin imagen abierta, o con una captura aún sin guardar que no tiene archivo
                // que señalar: se abre la carpeta de capturas sin seleccionar nada.
                var folder = await _autoSaveManager!.GetAutoSaveFolderAsync();
                if (folder != null)
                {
                    await Launcher.LaunchFolderAsync(folder);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Unable to open captures folder: {ex.Message}");
            }
        }

        private async void SettingsView_AutoSaveChangeFolderRequested(object? sender, EventArgs e)
        {
            try
            {
                var picker = new FolderPicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add("*");

                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

                var folder = await picker.PickSingleFolderAsync();
                if (folder != null)
                {
                    _autoSaveManager!.SetCustomAutoSaveFolder(folder);
                    SaveAutoSaveFolderPath(_autoSaveManager.AutoSaveFolderPath);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Unable to change auto-save folder: {ex.Message}");
            }
        }

        private void SettingsView_BorderEnabledChanged(object? sender, bool enabled)
        {
            _borderEnabled = enabled;
            _captureOrchestrator?.SetBorderSettings(_borderEnabled, _borderColorHex, _borderThickness);
            SaveBorderPreferences();
        }

        private void SettingsView_BorderColorChanged(object? sender, string colorHex)
        {
            _borderColorHex = colorHex;
            _captureOrchestrator?.SetBorderSettings(_borderEnabled, _borderColorHex, _borderThickness);
            SaveBorderPreferences();
        }

        private void SettingsView_BorderThicknessChanged(object? sender, double thickness)
        {
            _borderThickness = thickness;
            _captureOrchestrator?.SetBorderSettings(_borderEnabled, _borderColorHex, _borderThickness);
            SaveBorderPreferences();
        }

        private void SettingsView_HideOnCaptureChanged(object? sender, bool hideOnCapture)
        {
            _windowVisibilityManager?.SetHideOnCapture(hideOnCapture);
            _captureOrchestrator?.SetHideOnCapture(hideOnCapture);
            _settingsService?.SaveHideOnCapture(hideOnCapture);
        }

        private void SettingsView_ConfirmDeleteCaptureChanged(object? sender, bool enabled)
        {
            _confirmDeleteCapture = enabled;
            _settingsService?.SaveConfirmDeleteCapture(enabled);
        }

        private void SettingsView_PrintScreenHotkeyChanged(object? sender, bool enabled)
        {
            if (enabled)
            {
                // No se comprueba porque el registro del hotkey vaya a fallar: RegisterHotKey
                // con VK_SNAPSHOT tiene éxito aunque Windows tenga la opción activada, porque
                // la Herramienta de Recortes captura la tecla con un hook de bajo nivel, no
                // con RegisterHotKey. Se comprueba para evitar que al pulsarla se disparen las
                // dos cosas a la vez.
                if (HotkeyService.IsSnippingToolUsingPrintScreen())
                {
                    // No permitir activar si Snipping Tool está usando la tecla
                    SettingsView.SetPrintScreenHotkeyPreference(false);
                    SettingsView.SetSnippingToolWarningVisible(true);
                    return;
                }

                var success = _hotkeyService?.RegisterPrintScreen() ?? false;
                if (!success)
                {
                    // Si falló el registro, desactivar el toggle
                    SettingsView.SetPrintScreenHotkeyPreference(false);
                    return;
                }

                // Registro exitoso: ocultar advertencia si estaba visible
                SettingsView.SetSnippingToolWarningVisible(false);
            }
            else
            {
                _hotkeyService?.UnregisterPrintScreen();
                SettingsView.SetSnippingToolWarningVisible(false);
            }

            _settingsService?.SavePrintScreenHotkeyEnabled(enabled);
        }

        private void SettingsView_CtrlShiftSHotkeyChanged(object? sender, bool enabled)
        {
            if (enabled)
            {
                var success = _hotkeyService?.RegisterCtrlShiftS() ?? false;
                if (!success)
                {
                    // Si falló el registro, desactivar el toggle
                    SettingsView.SetCtrlShiftSHotkeyPreference(false);
                    return;
                }
            }
            else
            {
                _hotkeyService?.UnregisterCtrlShiftS();
            }

            _settingsService?.SaveCtrlShiftSHotkeyEnabled(enabled);
        }

        private void SettingsView_MinimizeToTrayChanged(object? sender, bool enabled)
        {
            _minimizeToTray = enabled;
            _settingsService?.SaveMinimizeToTrayEnabled(enabled);
        }

        private void SettingsView_ExternalControlChanged(object? sender, bool enabled)
        {
            // Sin pipe abierto no hay nada que pueda conectarse, así que desactivar la opción
            // basta para que el comando snipshot deje de tener efecto.
            if (enabled)
            {
                _externalControlService?.Start();
            }
            else
            {
                _externalControlService?.Stop();
            }

            _settingsService?.SaveExternalControlEnabled(enabled);
        }

        private async void SettingsView_StartWithWindowsChanged(object? sender, bool enabled)
        {
            var success = await StartupService.SetStartupEnabledAsync(enabled);
            if (!success && enabled)
            {
                // Si no se pudo habilitar, revertir el toggle
                SettingsView.SetStartWithWindowsPreference(false);
                await DialogService.ShowErrorAsync(
                    "No se pudo configurar el inicio automático. Es posible que esté deshabilitado por una política de sistema o el usuario.",
                    "Inicio con Windows");
            }
            else
            {
                _settingsService?.SaveStartWithWindowsEnabled(enabled);
            }
        }

        private async void HotkeyService_HotkeyPressed(object? sender, HotkeyType hotkeyType)
        {
            // Ejecutar la captura según el modo actual
            await CaptureScreenAsync(_captureModeManager!.CurrentMode, CaptureInvocationSource.Hotkey);
        }

        private async void HotkeyService_RegistrationError(object? sender, string errorMessage)
        {
            await DialogService.ShowErrorAsync(errorMessage, "Error de atajo de teclado");
        }

        #region System Tray Event Handlers

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            // Si no es un cierre real y la opción está habilitada, minimizar al tray
            if (!_isReallyClosing && _minimizeToTray)
            {
                args.Handled = true;
                HideToTray();
            }
            else
            {
                // Limpieza al cerrar realmente
                _systemTrayService?.Dispose();
                _hotkeyService?.Dispose();
                _externalControlService?.Dispose();
            }
        }

        /// <summary>
        /// Atiende las peticiones del comando snipshot. Se ejecuta en el hilo de UI.
        /// </summary>
        private async Task<ControlResponse> HandleExternalControlRequestAsync(ControlRequest request)
        {
            switch (request.Command)
            {
                case ControlProtocol.Commands.Status:
                    var status = new StatusInfo(
                        UpdateService.CurrentVersion.ToString(),
                        Environment.ProcessId,
                        _autoSaveManager!.AutoSaveFolderPath);
                    return new ControlResponse { Ok = true, Status = status };

                case ControlProtocol.Commands.Capture:
                    return await CaptureForExternalControlAsync(request);

                case ControlProtocol.Commands.ListWindows:
                    return new ControlResponse { Ok = true, Windows = GetCaptureableWindowsForExternalControl() };

                case ControlProtocol.Commands.ListMonitors:
                    return new ControlResponse { Ok = true, Monitors = WindowHelper.GetMonitors() };

                default:
                    return ControlResponse.Failure(
                        ControlProtocol.ErrorCodes.UnknownCommand, $"Comando desconocido: {request.Command}.");
            }
        }

        /// <summary>
        /// Captura para el comando snipshot: guarda el PNG y devuelve su ruta, sin abrir el
        /// editor ni cambiar el estado de la ventana.
        /// </summary>
        private async Task<ControlResponse> CaptureForExternalControlAsync(ControlRequest request)
        {
            if (!await _captureGate.WaitAsync(0))
            {
                return ControlResponse.Failure(ControlProtocol.ErrorCodes.Busy,
                    "Ya hay una captura en curso. Espera a que termine y vuelve a intentarlo.");
            }

            try
            {
                return await CaptureForExternalControlCoreAsync(request);
            }
            finally
            {
                _captureGate.Release();
            }
        }

        private async Task<ControlResponse> CaptureForExternalControlCoreAsync(ControlRequest request)
        {
            WindowEntry? window = null;
            if (request.Mode == ControlProtocol.CaptureModes.Window && !request.Interactive)
            {
                var matches = ControlProtocol.FindWindows(GetCaptureableWindowsForExternalControl(), request);
                if (matches.Length == 0)
                {
                    return ControlResponse.Failure(ControlProtocol.ErrorCodes.NotFound,
                        "Ninguna ventana capturable coincide. Las minimizadas no se pueden capturar. "
                        + "Usa snipshot list-windows para ver las disponibles.");
                }
                if (matches.Length > 1)
                {
                    return new ControlResponse
                    {
                        Ok = false,
                        Error = new ControlError(ControlProtocol.ErrorCodes.Ambiguous,
                            $"Coinciden {matches.Length} ventanas; repite la captura con --hwnd de la que quieras."),
                        Windows = matches,
                    };
                }
                window = matches[0];

                if (request.Rect is { } crop && ControlProtocol.ValidateWindowRect(crop, window.Width, window.Height) is { } cropError)
                {
                    return ControlResponse.Failure(cropError);
                }
            }

            MonitorEntry? monitor = null;
            if (request.Monitor is { } monitorNumber)
            {
                var monitors = WindowHelper.GetMonitors();
                monitor = monitors.FirstOrDefault(m => m.Number == monitorNumber);
                if (monitor is null)
                {
                    return ControlResponse.Failure(ControlProtocol.ErrorCodes.NotFound,
                        $"No hay monitor {monitorNumber}: hay {monitors.Length}. Usa snipshot list-monitors para ver los disponibles.");
                }
            }

            var interactive = ControlProtocol.IsInteractive(request);
            var timeoutSeconds = ControlProtocol.GetTimeoutSeconds(request);
            using var timeout = interactive
                ? new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds + request.DelaySeconds))
                : null;
            var cancellationToken = timeout?.Token ?? CancellationToken.None;
            var delay = request.DelaySeconds;

            var bitmap = request.Mode switch
            {
                ControlProtocol.CaptureModes.Window when window is not null =>
                    await CaptureWindowForExternalControlAsync(window, request.Rect, delay),
                ControlProtocol.CaptureModes.Window =>
                    await CaptureInteractiveWindowForExternalControlAsync(delay, cancellationToken),
                ControlProtocol.CaptureModes.Region when request.Rect is { } rect =>
                    await CaptureWithAppHiddenAsync(
                        () => _captureOrchestrator!.CaptureRegionDirectAsync(rect.X, rect.Y, rect.Width, rect.Height), delay),
                ControlProtocol.CaptureModes.Region =>
                    await CaptureWithAppHiddenAsync(() => _captureOrchestrator!.CaptureRectangularAsync(cancellationToken), delay),
                ControlProtocol.CaptureModes.FreeForm =>
                    await CaptureWithAppHiddenAsync(() => _captureOrchestrator!.CaptureFreeFormAsync(cancellationToken), delay),
                _ when monitor is not null =>
                    await CaptureWithAppHiddenAsync(
                        () => _captureOrchestrator!.CaptureRegionDirectAsync(monitor.X, monitor.Y, monitor.Width, monitor.Height), delay),
                _ =>
                    await CaptureWithAppHiddenAsync(() => _captureOrchestrator!.CaptureFullScreenAsync(), delay),
            };

            if (bitmap == null)
            {
                if (interactive)
                {
                    return timeout!.IsCancellationRequested
                        ? ControlResponse.Failure(ControlProtocol.ErrorCodes.Timeout,
                            $"No se completó la selección en {timeoutSeconds} segundos y se cerró el overlay.")
                        : ControlResponse.Failure(ControlProtocol.ErrorCodes.Cancelled, "El usuario canceló la captura.");
                }

                return ControlResponse.Failure(ControlProtocol.ErrorCodes.Internal,
                    window is null ? "No se pudo capturar la pantalla." : $"No se pudo capturar la ventana {window.Hwnd}.");
            }

            using (bitmap)
            {
                string path;
                try
                {
                    if (request.Out is { } outPath)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                        using var stream = new FileStream(outPath, FileMode.Create, FileAccess.ReadWrite);
                        await AutoSaveManager.EncodePngAsync(bitmap, stream.AsRandomAccessStream());
                        path = outPath;
                    }
                    else
                    {
                        var folder = await _autoSaveManager!.GetAutoSaveFolderAsync();
                        if (folder == null)
                        {
                            return ControlResponse.Failure(ControlProtocol.ErrorCodes.Internal,
                                $"No se encontró la carpeta de autoguardado: {_autoSaveManager.AutoSaveFolderPath}.");
                        }
                        path = await AutoSaveManager.SaveToFolderAsync(bitmap, folder);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return ControlResponse.Failure(ControlProtocol.ErrorCodes.Internal, $"No se pudo guardar la captura: {ex.Message}");
                }

                if (request.Clipboard)
                {
                    await ClipboardHelper.CopyImageToClipboardAsync(bitmap);
                }

                return new ControlResponse
                {
                    Ok = true,
                    Capture = new CaptureResult(path, bitmap.PixelWidth, bitmap.PixelHeight, request.Mode!) { Window = window, Monitor = monitor },
                };
            }
        }

        private async Task<SoftwareBitmap?> CaptureWithAppHiddenAsync(Func<Task<SoftwareBitmap?>> capture, int delaySeconds)
        {
            SoftwareBitmap? bitmap = null;
            await _windowVisibilityManager!.ExecuteWithHiddenWindowAsync(async () => bitmap = await capture(), delaySeconds);
            return bitmap;
        }

        /// <summary>
        /// PrintWindow solo dibuja la ventana pedida, así que no hace falta ocultar SnipShot.
        /// </summary>
        private async Task<SoftwareBitmap?> CaptureWindowForExternalControlAsync(WindowEntry window, RegionRect? crop, int delaySeconds)
        {
            if (delaySeconds > 0)
            {
                await Task.Delay(delaySeconds * 1000);
            }

            return await _captureOrchestrator!.CaptureWindowByHandleAsync(new IntPtr(window.Hwnd),
                crop is null ? null : new RectInt32(crop.X, crop.Y, crop.Width, crop.Height));
        }

        /// <summary>
        /// Overlay de selección de ventana.
        /// </summary>
        private async Task<SoftwareBitmap?> CaptureInteractiveWindowForExternalControlAsync(int delaySeconds, CancellationToken cancellationToken)
        {
            // El overlay recorta la ventana elegida del fondo capturado con SnipShot ya oculta: si
            // se ofreciera la propia app, el recorte mostraría lo que hay detrás de ella.
            var appWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var availableWindows = WindowEnumerationHelper.GetCaptureableWindows(
                appWindowHandle, includeOwnWindow: !_windowVisibilityManager!.HideOnCapture);

            return await CaptureWithAppHiddenAsync(
                () => _captureOrchestrator!.CaptureWindowAsync(availableWindows, cancellationToken), delaySeconds);
        }

        private WindowEntry[] GetCaptureableWindowsForExternalControl()
        {
            var appWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            return WindowEnumerationHelper.GetCaptureableWindows(appWindowHandle, includeOwnWindow: true)
                .Select(w => new WindowEntry(
                    w.Handle.ToInt64(), w.Title, w.ProcessName, w.ProcessId,
                    w.Bounds.X, w.Bounds.Y, w.Bounds.Width, w.Bounds.Height))
                .ToArray();
        }

        private void HideToTray()
        {
            // Ocultar la ventana
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, SW_HIDE);
        }

        private const int SW_HIDE = 0;
        private const int SW_SHOW = 5;
        private const int SW_RESTORE = 9;

        private void SystemTrayService_ShowWindowRequested(object? sender, EventArgs e)
        {
            ShowFromTray();
        }

        private void ShowFromTray()
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
            this.Activate();
        }

        private async void SystemTrayService_CaptureRequested(object? sender, EventArgs e)
        {
            // Ejecutar captura desde el tray con el modo actualmente configurado
            await CaptureScreenAsync(_captureModeManager!.CurrentMode, CaptureInvocationSource.SystemTray);
        }

        private void SystemTrayService_ExitRequested(object? sender, EventArgs e)
        {
            // Marcar que es un cierre real
            _isReallyClosing = true;
            this.Close();
        }

        #endregion


        private async void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            await CopyCurrentImageAsync();
        }

        /// <summary>
        /// Copia la imagen actual al portapapeles
        /// </summary>
        private async Task CopyCurrentImageAsync()
        {
            if (!_imagePreviewManager!.HasCapture)
            {
                await DialogService.ShowErrorAsync("No hay ninguna captura para copiar.");
                return;
            }

            try
            {
                var bitmap = await GetExportBitmapAsync();
                if (bitmap == null)
                {
                    await DialogService.ShowErrorAsync("No hay ninguna captura para copiar.");
                    return;
                }

                await ClipboardHelper.CopyImageToClipboardAsync(bitmap);
                bitmap.Dispose();

                // Animación: cambiar a CheckMark
                CopyButtonIcon.Glyph = "\uE73E"; // CheckMark
                
                // Volver al icono original después de 1.5 segundos
                await Task.Delay(1500);
                CopyButtonIcon.Glyph = "\uE8C8"; // Copy icon
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo copiar al portapapeles:");
            }
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            await SaveCurrentImageAsync();
        }

        /// <summary>
        /// Guarda la imagen actual en un archivo
        /// </summary>
        private async Task SaveCurrentImageAsync()
        {
            if (!_imagePreviewManager!.HasCapture)
            {
                await DialogService.ShowErrorAsync("No hay ninguna captura para guardar.");
                return;
            }

            try
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                var bitmap = await GetExportBitmapAsync();
                if (bitmap == null)
                {
                    await DialogService.ShowErrorAsync("No hay ninguna captura para guardar.");
                    return;
                }

                var saveResult = await FileHelper.SaveImageAsync(bitmap, hwnd);
                bitmap.Dispose();

                if (saveResult.saved)
                {
                    await DialogService.ShowSuccessAsync($"La imagen se guardó en:\n{saveResult.filePath}", "Guardado Exitoso");
                }
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo guardar la imagen:");
            }
        }

        private async Task<SoftwareBitmap?> GetExportBitmapAsync()
        {
            if (ImageEditor.Visibility == Visibility.Visible && ImageEditor.HasImage)
            {
                var rendered = await ImageEditor.RenderWithAnnotationsAsync();
                if (rendered != null)
                {
                    return rendered;
                }
            }

            return _imagePreviewManager?.CurrentCapture;
        }

        private async void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            if (_imagePreviewManager?.HasCapture != true)
            {
                return;
            }

            if (_confirmDeleteCapture)
            {
                var confirmed = await DialogService.ShowConfirmationAsync(
                    "¿Deseas eliminar la captura actual?",
                    "Eliminar captura",
                    "Eliminar",
                    "Cancelar");

                if (!confirmed)
                {
                    return;
                }
            }

            await DeleteCurrentDisplayedFileAsync();

            _imagePreviewManager?.Clear();
            _zoomManager?.Reset();
            _uiStateManager?.HideZoomControls();
            
            // Cerrar el flyout de OCR si está abierto
            CloseOcrFlyout();
            
            // Limpiar y ocultar el editor de imágenes
            ImageEditor.Clear();
            ImageEditor.Visibility = Visibility.Collapsed;
            UpdateOcrUiState();
        }

        /// <summary>
        /// Devuelve el StorageFile de una ruta, o null si ya no existe. El archivo puede
        /// haberse borrado desde el Explorador después de abrirlo en la app.
        /// </summary>
        private static async Task<StorageFile?> GetFileIfExistsAsync(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                return await StorageFile.GetFileFromPathAsync(path);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"No se pudo obtener el archivo '{path}': {ex.Message}");
                return null;
            }
        }

        private async Task DeleteCurrentDisplayedFileAsync()
        {
            if (string.IsNullOrWhiteSpace(_currentDisplayedFilePath))
            {
                return;
            }

            var filePath = _currentDisplayedFilePath;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            try
            {
                if (!File.Exists(filePath))
                {
                    _currentDisplayedFilePath = null;
                    return;
                }

                File.Delete(filePath);
                _currentDisplayedFilePath = null;
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(ex, "Error", "No se pudo eliminar el archivo en disco:");
            }
        }

        private void ApplyTheme(string theme)
        {
            if (this.Content is FrameworkElement rootElement)
            {
                ThemeHelper.ApplyTheme(rootElement, theme);
                
                // Actualizar colores de los botones de caption (minimizar, maximizar, cerrar)
                UpdateCaptionButtonColors(theme, rootElement);
            }
        }

        private void UpdateCaptionButtonColors(string theme, FrameworkElement rootElement)
        {
            var titleBar = this.AppWindow.TitleBar;
            if (titleBar == null) return;

            // Determinar si estamos en modo claro u oscuro
            bool isLightTheme = theme switch
            {
                "Light" => true,
                "Dark" => false,
                _ => rootElement.ActualTheme == ElementTheme.Light // Para "Default", usar el tema actual del sistema
            };

            if (isLightTheme)
            {
                // Tema claro - iconos oscuros
                titleBar.ButtonForegroundColor = Microsoft.UI.Colors.Black;
                titleBar.ButtonHoverForegroundColor = Microsoft.UI.Colors.Black;
                titleBar.ButtonPressedForegroundColor = Microsoft.UI.Colors.Black;
                titleBar.ButtonInactiveForegroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 128, 128, 128);
                
                // Fondos para hover/pressed en tema claro
                titleBar.ButtonHoverBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(25, 0, 0, 0);
                titleBar.ButtonPressedBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(50, 0, 0, 0);
            }
            else
            {
                // Tema oscuro - iconos claros
                titleBar.ButtonForegroundColor = Microsoft.UI.Colors.White;
                titleBar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
                titleBar.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
                titleBar.ButtonInactiveForegroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 128, 128, 128);
                
                // Fondos para hover/pressed en tema oscuro
                titleBar.ButtonHoverBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(25, 255, 255, 255);
                titleBar.ButtonPressedBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(50, 255, 255, 255);
            }

            // Fondo transparente para los botones normales
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }

        private void SaveThemePreference(string theme)
        {
            _settingsService?.SaveTheme(theme);
        }

        private void SaveAutoSavePreference(bool enabled)
        {
            _settingsService?.SaveAutoSaveEnabled(enabled);
        }

        private void SaveAutoSaveFolderPath(string path)
        {
            _settingsService?.SaveAutoSaveFolderPath(path);
        }

        private void SaveBorderPreferences()
        {
            _settingsService?.SaveBorderSettings(_borderEnabled, _borderColorHex, _borderThickness);
        }

        private void LoadUserPreferences()
        {
            if (_settingsService == null)
            {
                return;
            }

            // Cargar tema
            var savedTheme = _settingsService.GetTheme();
            ApplyTheme(savedTheme);
            SettingsView.SetCurrentTheme(savedTheme);

            // Cargar configuración de guardado automático
            _autoSaveManager!.AutoSaveEnabled = _settingsService.GetAutoSaveEnabled();

            // Cargar configuración de bordes
            var borderSettings = _settingsService.GetBorderSettings();
            _borderEnabled = borderSettings.enabled;
            _borderColorHex = borderSettings.colorHex;
            _borderThickness = borderSettings.thickness;
            _captureOrchestrator?.SetBorderSettings(_borderEnabled, _borderColorHex, _borderThickness);

            // Cargar configuración de ocultar al capturar
            var hideOnCapture = _settingsService.GetHideOnCapture();
            _windowVisibilityManager?.SetHideOnCapture(hideOnCapture);
            _captureOrchestrator?.SetHideOnCapture(hideOnCapture);

            _confirmDeleteCapture = _settingsService.GetConfirmDeleteCapture();


            // Cargar ruta de guardado automático
            var savedPath = _settingsService.GetAutoSaveFolderPath();
            if (!string.IsNullOrEmpty(savedPath))
            {
                // Si hay una ruta guardada pero no es la actual, actualizarla en el manager
                // El manager ya tiene la ruta por defecto, solo actualizamos si hay una guardada diferente
            }

            // Actualizar UI de configuración
            SettingsView.SetBorderPreference(_borderEnabled, _borderColorHex, _borderThickness);
            SettingsView.SetAutoSavePreference(_autoSaveManager.AutoSaveEnabled);
            SettingsView.SetAutoSaveFolderPath(_autoSaveManager.AutoSaveFolderPath);
            SettingsView.SetHideOnCapturePreference(hideOnCapture);
            SettingsView.SetConfirmDeleteCapturePreference(_confirmDeleteCapture);

            // Cargar preferencias de hotkeys
            LoadHotkeyPreferences();

            // Cargar preferencias de System Tray
            _ = LoadSystemTrayPreferencesAsync();

        }

        /// <summary>
        /// Aplica el tema actual a una ventana de overlay
        /// </summary>
        private void ApplyThemeToOverlay(Window overlay)
        {
            if (this.Content is FrameworkElement rootElement && overlay.Content is FrameworkElement overlayContent)
            {
                overlayContent.RequestedTheme = rootElement.RequestedTheme;
            }
        }

        /// <summary>
        /// Muestra u oculta el aviso de que la Herramienta de Recortes tiene tomada la tecla
        /// Print Screen, releyendo el estado actual de Windows.
        /// </summary>
        /// <remarks>
        /// Solo se avisa si además el usuario tiene activado el hotkey en la app: si no lo
        /// usa, el ajuste de Windows no le supone ningún conflicto.
        /// </remarks>
        private void RefreshSnippingToolWarning()
        {
            if (_settingsService == null)
            {
                return;
            }

            bool snippingToolActive = HotkeyService.IsSnippingToolUsingPrintScreen();
            SettingsView.SetSnippingToolWarningVisible(
                snippingToolActive && _settingsService.GetPrintScreenHotkeyEnabled());
        }

        /// <summary>
        /// Carga y aplica las preferencias de hotkeys guardadas.
        /// </summary>
        private void LoadHotkeyPreferences()
        {
            if (_settingsService == null || _hotkeyService == null)
            {
                return;
            }

            RefreshSnippingToolWarning();

            // Cargar preferencia de Print Screen
            var printScreenEnabled = _settingsService.GetPrintScreenHotkeyEnabled();
            SettingsView.SetPrintScreenHotkeyPreference(printScreenEnabled);
            if (printScreenEnabled)
            {
                _hotkeyService.RegisterPrintScreen();
            }

            // Cargar preferencia de Ctrl+Shift+S
            var ctrlShiftSEnabled = _settingsService.GetCtrlShiftSHotkeyEnabled();
            SettingsView.SetCtrlShiftSHotkeyPreference(ctrlShiftSEnabled);
            if (ctrlShiftSEnabled)
            {
                _hotkeyService.RegisterCtrlShiftS();
            }
        }

        /// <summary>
        /// Carga y aplica las preferencias de System Tray guardadas.
        /// </summary>
        private async Task LoadSystemTrayPreferencesAsync()
        {
            if (_settingsService == null)
            {
                return;
            }

            // Cargar preferencia de minimizar a la bandeja
            _minimizeToTray = _settingsService.GetMinimizeToTrayEnabled();
            SettingsView.SetMinimizeToTrayPreference(_minimizeToTray);

            // Cargar preferencia de iniciar con Windows
            var hasSavedStartupPreference = _settingsService.HasStartWithWindowsPreference();
            var startWithWindows = _settingsService.GetStartWithWindowsEnabled();

            if (!hasSavedStartupPreference)
            {
                // Primera ejecución: aplicar el valor por defecto en el sistema.
                var defaultApplied = await StartupService.SetStartupEnabledAsync(startWithWindows);
                if (!defaultApplied)
                {
                    // Si no se pudo aplicar (política, usuario o entorno de desarrollo),
                    // reflejar el estado real para evitar desincronización en la UI.
                    startWithWindows = await StartupService.IsStartupEnabledAsync();
                }

                _settingsService.SaveStartWithWindowsEnabled(startWithWindows);
            }
            else
            {
                // En ejecuciones posteriores, sincronizar con el estado real del sistema.
                var actualState = await StartupService.IsStartupEnabledAsync();
                if (actualState != startWithWindows)
                {
                    _settingsService.SaveStartWithWindowsEnabled(actualState);
                    startWithWindows = actualState;
                }
            }
            
            SettingsView.SetStartWithWindowsPreference(startWithWindows);
        }

        
        #region Zoom Functionality

        private bool UseEditorZoom()
        {
            return ImageEditor.Visibility == Visibility.Visible && ImageEditor.HasImage;
        }

        private void ApplyDefaultZoom()
        {
            if (UseEditorZoom())
            {
                ImageEditor.SetActualSize();
            }
            else
            {
                _zoomManager?.SetActualSize();
            }
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            if (UseEditorZoom())
            {
                ImageEditor.ZoomIn();
            }
            else
            {
                _zoomManager?.ZoomIn();
            }
        }

        private void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            if (UseEditorZoom())
            {
                ImageEditor.ZoomOut();
            }
            else
            {
                _zoomManager?.ZoomOut();
            }
        }

        private void ZoomFit_Click(object sender, RoutedEventArgs e)
        {
            if (UseEditorZoom())
            {
                ImageEditor.FitToWindow();
            }
            else
            {
                _zoomManager?.FitToWindow();
            }
        }

        private void ZoomActualSize_Click(object sender, RoutedEventArgs e)
        {
            if (UseEditorZoom())
            {
                ImageEditor.SetActualSize();
            }
            else
            {
                _zoomManager?.SetActualSize();
            }
        }

        private void MainGrid_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape && ImageEditor.ExitOcrMode())
            {
                UpdateOcrUiState();
                e.Handled = true;
                return;
            }

            if (UseEditorZoom() && ImageEditor.HandleZoomShortcut(e))
            {
                return;
            }

            _zoomManager?.HandleKeyboardShortcut(e);
        }

        private void MainGrid_EscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (ImageEditor.ExitOcrMode())
            {
                UpdateOcrUiState();
                args.Handled = true;
            }
        }



        private void PreviewScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Este evento es manejado internamente por ZoomManager
            // Solo necesitamos este método stub porque está referenciado en el XAML
        }

        #endregion

        #region Edit Toolbar Handlers

        // Brushes para selección de botones de edición
        private static readonly SolidColorBrush _editSelectedButtonBrush = new(Microsoft.UI.ColorHelper.FromArgb(40, 255, 255, 255));
        private static readonly SolidColorBrush _editTransparentBrush = new(Microsoft.UI.Colors.Transparent);

        private void EditShapesButton_Click(object sender, RoutedEventArgs e)
        {
            ImageEditor.ToggleShapesToolbar();
        }

        private void EditPenButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            ShowEditFlyout(EditPenButton);
        }

        private void EditPenButton_Click(object sender, RoutedEventArgs e)
        {
            // Si ya está activo, desactivar (toggle)
            if (ImageEditor.ActiveToolType == EditorToolType.Pen)
            {
                DeactivateEditPen();
                return;
            }
            
            // Desactivar otras herramientas
            DeactivateEditHighlighter();
            ImageEditor.DeactivateTools();
            
            // Activar modo bolígrafo
            ImageEditor.ActivatePenToolOnly();
            
            // Marcar el botón como seleccionado
            EditPenButton.Background = _editSelectedButtonBrush;
        }

        private void DeactivateEditPen()
        {
            ImageEditor.DeactivatePenTool();
            EditPenButton.Background = _editTransparentBrush;
        }

        private void EditPenToolbar_ColorChanged(object? sender, Windows.UI.Color color)
        {
            ImageEditor.SetPenColor(color);
            // Actualizar el color del icono del bolígrafo
            EditPenIcon.Foreground = BrushCache.GetBrush(color);
        }

        private void EditPenToolbar_ThicknessChanged(object? sender, double thickness)
        {
            ImageEditor.SetPenThickness(thickness);
        }

        private void EditHighlighterButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            ShowEditFlyout(EditHighlighterButton);
        }

        private void EditHighlighterButton_Click(object sender, RoutedEventArgs e)
        {
            // Si ya está activo, desactivar (toggle)
            if (ImageEditor.ActiveToolType == EditorToolType.Highlighter)
            {
                DeactivateEditHighlighter();
                return;
            }
            
            // Desactivar otras herramientas
            DeactivateEditPen();
            ImageEditor.DeactivateTools();
            
            // Activar modo resaltador
            ImageEditor.ActivateHighlighterToolOnly();
            
            // Marcar el botón como seleccionado
            EditHighlighterButton.Background = _editSelectedButtonBrush;
        }

        private void DeactivateEditHighlighter()
        {
            ImageEditor.DeactivateHighlighterTool();
            EditHighlighterButton.Background = _editTransparentBrush;
        }

        private void EditHighlighterToolbar_ColorChanged(object? sender, Windows.UI.Color color)
        {
            ImageEditor.SetHighlighterColor(color);
            // Actualizar el color del icono del resaltador
            EditHighlighterIcon.Foreground = BrushCache.GetBrush(color);
        }

        private void EditHighlighterToolbar_ThicknessChanged(object? sender, double thickness)
        {
            ImageEditor.SetHighlighterThickness(thickness);
        }

        private void EditEraserButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            ShowEditFlyout(EditEraserButton);
        }

        private void EditEraserButton_Click(object sender, RoutedEventArgs e)
        {
            // Desactivar herramientas de dibujo
            DeactivateEditPen();
            DeactivateEditHighlighter();
            ImageEditor.ToggleEraserTool();
        }

        private void EditClearAnnotations_Click(object sender, RoutedEventArgs e)
        {
            ImageEditor.ClearAllAnnotations();
        }

        /// <summary>
        /// Muestra el flyout asociado al botón anclado debajo de él.
        /// Usa Button.Flyout en lugar de ContextFlyout para garantizar posicionamiento fijo.
        /// </summary>
        private static void ShowEditFlyout(Button? button)
        {
            if (button?.Flyout == null)
            {
                return;
            }

            // Button.Flyout se abre automáticamente anclado al botón con el Placement configurado.
            // Solo necesitamos llamar ShowAt para mostrarlo explícitamente.
            button.Flyout.ShowAt(button, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.Bottom
            });
        }

        private void EditEmojiButton_Click(object sender, RoutedEventArgs e)
        {
            DeactivateEditPen();
            DeactivateEditHighlighter();
            ImageEditor.ToggleEmojiToolbar();
        }

        private void EditTextButton_Click(object sender, RoutedEventArgs e)
        {
            DeactivateEditPen();
            DeactivateEditHighlighter();
            ImageEditor.ToggleTextToolbar();
        }

        private void EditCropButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ImageEditor.HasImage)
            {
                return;
            }

            if (ImageEditor.IsCropping)
            {
                ImageEditor.CancelCrop();
            }
            else
            {
                ImageEditor.BeginCrop();
            }
        }

        private async void EditOcrButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ImageEditor.HasImage || ImageEditor.IsOcrRunning)
            {
                return;
            }

            // Si ya tiene resultados OCR, desactivar OCR completamente
            if (ImageEditor.HasOcrResult)
            {
                // Desactivar el modo OCR (ocultar overlay con texto detectado)
                ImageEditor.ExitOcrMode();
                UpdateOcrUiState();
                // El flyout se cierra automáticamente porque el botón lo maneja
                return;
            }

            // Cerrar el flyout antes de iniciar el análisis (por si estaba abierto de un intento anterior)
            EditOcrFlyout.Hide();

            // Mostrar animación de progreso
            EditOcrIcon.Visibility = Visibility.Collapsed;
            EditOcrProgressRing.IsActive = true;
            EditOcrProgressRing.Visibility = Visibility.Visible;
            EditOcrButton.IsEnabled = false;
            EditOcrCopyAllButton.IsEnabled = false;
            ToolTipService.SetToolTip(EditOcrButton, "Analizando texto...");
            AutomationProperties.SetName(EditOcrButton, "Analizando texto...");
            
            var success = await ImageEditor.AnalyzeTextAsync();
            
            // Ocultar animación de progreso
            EditOcrProgressRing.IsActive = false;
            EditOcrProgressRing.Visibility = Visibility.Collapsed;
            EditOcrIcon.Visibility = Visibility.Visible;
            
            UpdateOcrUiState();

            if (success)
            {
                // Mostrar el flyout después de detectar texto exitosamente
                EditOcrFlyout.ShowAt(EditOcrButton);
            }
            else
            {
                await DialogService.ShowInfoAsync("No se detectó texto en la imagen.", "Extraer texto");
            }
        }

        private async void EditOcrCopyAll_Click(object sender, RoutedEventArgs e)
        {
            var text = ImageEditor.GetAllOcrText();
            if (string.IsNullOrWhiteSpace(text))
            {
                await DialogService.ShowInfoAsync("No hay texto para copiar.", "Extraer texto");
                return;
            }

            var dataPackage = new DataPackage();
            dataPackage.SetText(text);
            Clipboard.SetContent(dataPackage);

            // Mostrar feedback visual de copia exitosa
            EditOcrCopyAllIcon.Glyph = "\uE73E"; // Check icon
            
            // Restaurar el icono original después de un breve delay
            await Task.Delay(1500);
            EditOcrCopyAllIcon.Glyph = "\uE8C8"; // Copy icon
        }

        /// <summary>
        /// Cierra el flyout de OCR de manera programática (para limpieza de imagen o nuevas capturas).
        /// </summary>
        private void CloseOcrFlyout()
        {
            EditOcrFlyout.Hide();
        }

        /// <summary>
        /// Aplica focus y fondo al botón de OCR cuando se abre el flyout.
        /// </summary>
        private void EditOcrFlyout_Opened(object sender, object e)
        {
            EditOcrButton.Focus(FocusState.Programmatic);
            
            // Aplicar fondo de selección al botón OCR
            var selectedBrush = Application.Current.Resources["ControlFillColorSecondaryBrush"] as SolidColorBrush 
                ?? BrushCache.GetBrush(Microsoft.UI.ColorHelper.FromArgb(40, 255, 255, 255));
            EditOcrButton.Background = selectedBrush;
        }

        /// <summary>
        /// Actualiza el fondo del botón OCR cuando el flyout se cierra.
        /// Si el OCR sigue activo, mantiene el fondo de selección.
        /// </summary>
        private void EditOcrFlyout_Closed(object sender, object e)
        {
            // Si el OCR sigue activo, mantener el fondo de selección
            if (ImageEditor.HasOcrResult)
            {
                var selectedBrush = Application.Current.Resources["ControlFillColorSecondaryBrush"] as SolidColorBrush 
                    ?? BrushCache.GetBrush(Microsoft.UI.ColorHelper.FromArgb(40, 255, 255, 255));
                EditOcrButton.Background = selectedBrush;
            }
            else
            {
                EditOcrButton.Background = BrushCache.Transparent;
            }
        }

        private async void CropApplyButton_Click(object sender, RoutedEventArgs e)
        {
            await ImageEditor.ApplyCropAsync();
        }

        private void CropCancelButton_Click(object sender, RoutedEventArgs e)
        {
            ImageEditor.CancelCrop();
        }

        private void EditUndoButton_Click(object sender, RoutedEventArgs e)
        {
            ImageEditor.Undo();
        }

        private void EditRedoButton_Click(object sender, RoutedEventArgs e)
        {
            ImageEditor.Redo();
        }

        private void ImageEditor_UndoRedoStateChanged(object? sender, EventArgs e)
        {
            EditUndoButton.IsEnabled = ImageEditor.CanUndo;
            EditRedoButton.IsEnabled = ImageEditor.CanRedo;
        }

        private void ImageEditor_ImageModified(object? sender, EventArgs e)
        {
            // La imagen fue modificada, podemos habilitar el guardado si es necesario
        }

        private async void ImageEditor_SaveImageRequested(object? sender, EventArgs e)
        {
            // Reutilizar la lógica existente de guardado
            await SaveCurrentImageAsync();
        }

        private async void ImageEditor_CopyImageRequested(object? sender, EventArgs e)
        {
            // Reutilizar la lógica existente de copiado
            await CopyCurrentImageAsync();
        }

        /// <summary>
        /// Manejador para búsqueda de imagen en navegador.
        /// Copia la imagen al portapapeles y abre el motor de búsqueda seleccionado.
        /// </summary>
        private async void ImageEditor_SearchImageRequested(object? sender, string searchEngine)
        {
            // 1. Copiar imagen al portapapeles
            await CopyCurrentImageAsync();

            // 2. Determinar URL según motor de búsqueda
            // Nota: No es posible abrir directamente el diálogo de subida por seguridad del navegador
            string url = searchEngine switch
            {
                "google" => "https://www.google.com/imghp?hl=es",
                "bing" => "https://www.bing.com/images?FORM=HDRSC3",
                _ => "https://www.google.com/imghp?hl=es"
            };

            // 3. Abrir navegador
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));

            // 4. Mostrar InfoBar con instrucciones
            ShowSearchImageInfoBar(searchEngine);
        }

        /// <summary>
        /// Muestra el InfoBar con instrucciones para pegar la imagen en el buscador
        /// </summary>
        private void ShowSearchImageInfoBar(string searchEngine)
        {
            string engineName = searchEngine == "google" ? "Google Imágenes" : "Búsqueda Visual de Bing";
            string iconDescription = searchEngine == "google" ? "el icono de cámara 📷" : "el icono de búsqueda visual";
            SearchImageInfoBar.Title = "Imagen copiada al portapapeles";
            SearchImageInfoBar.Message = $"Haz clic en {iconDescription} en {engineName} y pega la imagen con Ctrl+V";
            SearchImageInfoBar.IsOpen = true;
        }

        private void ImageEditor_OcrResultsChanged(object? sender, EventArgs e)
        {
            UpdateOcrUiState();
        }

        private void ImageEditor_CropModeChanged(object? sender, bool isCropping)
        {
            SetCropUiState(isCropping);
            UpdateEditToolbarSelection(isCropping ? EditCropButton : null);
        }

        private void ImageEditor_ToolbarVisibilityChanged(object? sender, EditorToolType toolType)
        {
            UpdateEditToolbarSelection(GetToolbarButtonForTool(toolType));
        }

        private Control? GetToolbarButtonForTool(EditorToolType toolType)
        {
            return toolType switch
            {
                EditorToolType.Shapes => EditShapesButton,
                EditorToolType.Pen => EditPenButton,
                EditorToolType.Highlighter => EditHighlighterButton,
                EditorToolType.Text => EditTextButton,
                EditorToolType.Eraser => EditEraserButton,
                EditorToolType.Emoji => EditEmojiButton,
                _ => null
            };
        }

        private void UpdateEditToolbarSelection(Control? selectedButton)
        {
            // Brush para botón seleccionado (usando recursos de tema nativos)
            var selectedBrush = Application.Current.Resources["ControlFillColorSecondaryBrush"] as SolidColorBrush 
                ?? BrushCache.GetBrush(Microsoft.UI.ColorHelper.FromArgb(40, 255, 255, 255));
            var transparentBrush = BrushCache.Transparent;

            // Reset all edit buttons
            EditShapesButton.Background = transparentBrush;
            EditPenButton.Background = transparentBrush;
            EditHighlighterButton.Background = transparentBrush;
            EditEraserButton.Background = transparentBrush;
            EditEmojiButton.Background = transparentBrush;
            EditTextButton.Background = transparentBrush;
            EditCropButton.Background = transparentBrush;
            EditOcrButton.Background = transparentBrush;

            // Highlight selected
            if (ImageEditor.IsCropping)
            {
                EditCropButton.Background = selectedBrush;
                return;
            }

            if (selectedButton != null)
            {
                selectedButton.Background = selectedBrush;
            }
        }

        private void SetCropUiState(bool isCropping)
        {
            CaptureButtonsPanel.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            ActionButtonsPanel.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;

            EditShapesButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditPenButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditHighlighterButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditEraserButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditEmojiButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditTextButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditCropButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditOcrButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditToolbarSeparator.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditUndoButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;
            EditRedoButton.Visibility = isCropping ? Visibility.Collapsed : Visibility.Visible;

            CropApplyButton.Visibility = isCropping ? Visibility.Visible : Visibility.Collapsed;
            CropCancelButton.Visibility = isCropping ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateOcrUiState()
        {
            if (EditOcrButton == null)
            {
                return;
            }

            var hasImage = ImageEditor.Visibility == Visibility.Visible && ImageEditor.HasImage;
            var isRunning = ImageEditor.IsOcrRunning;
            EditOcrButton.IsEnabled = hasImage && !isRunning;
            EditOcrCopyAllButton.IsEnabled = hasImage && !isRunning && ImageEditor.HasOcrResult;
            var tooltip = isRunning
                ? "Analizando texto..."
                : ImageEditor.HasOcrResult
                    ? "Ocultar texto"
                    : "Extraer texto";
            ToolTipService.SetToolTip(EditOcrButton, tooltip);
            AutomationProperties.SetName(EditOcrButton, tooltip);
        }

        /// <summary>
        /// Inicializa los colores de los iconos de bolígrafo y resaltador según los colores por defecto
        /// </summary>
        private void InitializeEditPenAndHighlighterIcons()
        {
            // Obtener los colores actuales de las herramientas del ImageEditor
            var penColor = ImageEditor.GetPenColor();
            var highlighterColor = ImageEditor.GetHighlighterColor();
            
            EditPenIcon.Foreground = BrushCache.GetBrush(penColor);
            EditHighlighterIcon.Foreground = BrushCache.GetBrush(highlighterColor);
        }

        #endregion
    }
}

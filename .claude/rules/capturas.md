---
paths:
  - "SnipShot/Features/Capture/**"
  - "SnipShot/Services/CaptureOrchestratorService.cs"
  - "SnipShot/Services/ScreenCaptureService.cs"
  - "SnipShot/Services/GraphicsCaptureService.cs"
  - "SnipShot/Helpers/Capture/**"
  - "SnipShot/Helpers/UI/WindowVisibilityManager.cs"
  - "SnipShot/Helpers/WindowManagement/**"
---

# Capturas y overlays

## Cómo se obtiene la imagen

- La pantalla se captura con Windows.Graphics.Capture (`GraphicsCaptureService`) solo si el usuario concedió la captura sin borde (`graphicsCaptureWithoutBorder`). Si no, con GDI (`BitBlt`), que no ve los juegos ni el vídeo a pantalla completa y devuelve un color sólido. Un borde amarillo en pantalla durante la captura no es aceptable: sin permiso, GDI.
- El permiso se pide en `MainWindow_Activated`, nunca durante una captura: el diálogo del sistema quedaría detrás del overlay y la captura se colgaría esperándolo. Cada captura solo consulta `CheckAccess()`.
- Las ventanas se capturan con `PrintWindow` y `PW_RENDERFULLCONTENT`, que funciona aunque estén tapadas.

## Overlays

- Un overlay recibe una captura congelada de todo el escritorio virtual y el resultado se recorta de esa imagen (`CropFromBackground`, `PixelCompositor`). Nunca se cambia el árbol visible para renderizarlo ni se vuelve a capturar la pantalla tras cerrar el overlay: las dos cosas producían el parpadeo de la 1.2.
- Los métodos privados `Open*Overlay` de `CaptureOrchestratorService` no se usan y vuelven a capturar la pantalla tras cerrar el overlay. No los tomes como modelo.
- Al abrirse, `ShadeOverlayWindow` carga el modo, espera tres fotogramas renderizados (`WaitForRenderedFramesAsync`) y solo entonces quita el cloak. Si se ve antes de tener el modo, el primer arrastre se pierde; si se ve antes de presentar fotogramas, el monitor secundario muestra un fotograma negro.
- `ShadeOverlayWindow.CloseOverlay` oculta la ventana antes de desmontarla; si no, se ve un fotograma negro.
- El overlay se trae al frente con `WindowConfigurationHelper.ForceForeground`. `Activate()` no basta: tras una segunda pulsación del atajo Windows lo dejaba detrás de la ventana activa y sin teclado.
- Al completar una captura desde un overlay, entrega una copia del bitmap (`SoftwareBitmap.Copy`): el fondo original se libera al cerrarse el overlay.

## Ventana principal

- `WindowVisibilityManager.ExecuteWithHiddenWindowAsync` solo oculta y restaura la ventana si estaba en pantalla. La visibilidad se pregunta a Win32 (`IsWindowVisible`, `IsIconic`), no a `AppWindow`, porque la bandeja oculta la ventana con `ShowWindow`.
- Una captura con atajo va al portapapeles con notificación y no muestra la ventana. «Nueva captura», desde el botón o la bandeja, sí la muestra con la captura en el editor.
- El overlay de ventana no ofrece la propia app cuando se va a ocultar: el recorte mostraría lo que hay detrás.

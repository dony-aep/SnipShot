# SnipShot

App de captura de pantalla para Windows 11, hecha con WinUI 3 y el Windows App SDK. Captura, anota y copia o guarda la imagen; también se maneja desde la terminal con el comando `snipshot`.

## Qué hace

### Modos de captura

- Pantalla completa: todos los monitores.
- Monitor: con dos o más, el monitor en el que haces clic.
- Región rectangular: el área que arrastras.
- Forma libre: el contorno que trazas.
- Ventana: la ventana en la que haces clic.
- Selector de color: copia el color del punto que eliges.

La pantalla se captura con Windows.Graphics.Capture, que ve los juegos y los vídeos a pantalla completa. Con el método clásico (GDI) esas capturas a veces salían de un color sólido.

### Anotaciones

Rectángulos, círculos, líneas, flechas y estrellas, con relleno opcional; bolígrafo y resaltador; texto con estilo, color y resaltado; emojis; recorte. Las formas se pueden rotar, y deshacer y rehacer cubren todos los cambios.

### Más funciones

- Extrae el texto de una captura (OCR).
- Busca imágenes parecidas en Google o Bing.
- Guarda cada captura en la carpeta que elijas (activado por defecto).
- Retrasa la captura 3, 5 o 10 segundos.
- Atajos Impr Pant y Ctrl+Shift+S: copian la captura al portapapeles con una notificación, sin abrir la ventana si la app está en la bandeja.
- Se minimiza a la bandeja y arranca con Windows en segundo plano (activado por defecto).
- Borde de color y grosor configurables.
- Tema claro, oscuro o el del sistema.
- Zoom sobre la captura.
- Busca actualizaciones desde Configuración y abre la descarga en GitHub Releases.

### Control desde la terminal

El comando `snipshot` pide capturas desde la terminal, un script o un agente de IA y devuelve la ruta del PNG en JSON. Captura la pantalla completa o un solo monitor, una ventana concreta aunque esté tapada, una región por coordenadas, o el área, la forma libre o la ventana que elijas en el overlay. `snipshot list-windows` y `snipshot list-monitors` listan las ventanas y los monitores. Está desactivado por defecto: hay que activar «Permitir control externo» en Configuración.

## Tecnologías

| Tecnología | Versión |
|------------|---------|
| .NET | 10.0 |
| Windows App SDK | 1.8 |
| WinUI 3 | incluido en el Windows App SDK |
| Win2D | 1.3.2 |
| C# | 14 |

## Requisitos

- Windows 11 versión 22H2 (build 22621) o posterior. No funciona en Windows 10.
- x64 o ARM64.
- Para compilar: el SDK de .NET 10 y Visual Studio 2026, que hace falta para generar el paquete MSIX.

## Instalación

Descarga el `.msixbundle` y el `.cer` de la [última release](https://github.com/dony-aep/SnipShot/releases/latest).

El paquete está firmado con un certificado autofirmado, así que la primera vez hay que confiar en él. En PowerShell como administrador:

```powershell
Import-Certificate -FilePath .\SnipShot_1.4.0.0_x64_arm64.cer `
    -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

Después se instala con doble clic en el paquete, o desde PowerShell:

```powershell
Add-AppxPackage .\SnipShot_1.4.0.0_x64_arm64.msixbundle
```

Si vienes de la 1.2.0 o de una anterior, importa también el `.cer` de la 1.3.0, porque el certificado cambió. La app se actualiza encima de la instalada y conserva su configuración.

La primera vez que abras la ventana, Windows pregunta si SnipShot puede quitar el borde de captura. Con «Sí», SnipShot captura los juegos y los vídeos a pantalla completa. Con «No» sigue funcionando, pero con el método anterior. La respuesta se puede cambiar después en Configuración de Windows.

## Uso desde la terminal

Activa «Permitir control externo» en Configuración > General y abre una terminal nueva:

```powershell
snipshot list-windows
snipshot capture window --process notepad
snipshot capture region --rect 0,0,800,600 --out captura.png
```

Cada comando responde con una línea JSON con la ruta del PNG y sale con un código que resume el resultado. Los comandos, las opciones, los códigos de salida y el uso desde agentes de IA están en [docs/cli.md](docs/cli.md).

### Con Claude Code

La skill [`capturing-screenshots-with-snipshot`](skills/capturing-screenshots-with-snipshot/SKILL.md) enseña a Claude Code a usar el comando: elegir la ventana, capturar una parte de ella sin traerla al frente y actuar según el código de salida. Cada release la adjunta como `.zip`. Descomprímelo en `%USERPROFILE%\.claude\skills\`:

```powershell
Expand-Archive .\capturing-screenshots-with-snipshot.zip "$env:USERPROFILE\.claude\skills\"
```

Claude Code la carga en las sesiones que abras después. Más detalles en [docs/cli.md](docs/cli.md#skill-para-claude-code).

## Compilación

```powershell
git clone https://github.com/dony-aep/SnipShot.git
cd SnipShot

# -p:Platform=x64 es obligatorio: sin él, MSBuild resuelve AnyCPU y el empaquetado MSIX
# falla. En equipos ARM64, arm64.
dotnet build SnipShot/SnipShot.csproj -p:Platform=x64
dotnet run --project SnipShot/SnipShot.csproj -p:Platform=x64

dotnet test SnipShot.Tests/SnipShot.Tests.csproj -p:Platform=x64
```

## Publicación

La CLI de dotnet no genera el paquete MSIX: hace falta el MSBuild de Visual Studio.

```powershell
$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" `
    -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe"

& $msbuild SnipShot.sln /restore /p:Configuration=Release /p:Platform=x64 `
    '/p:AppxBundlePlatforms=x64|arm64' /p:AppxBundle=Always `
    /p:UapAppxPackageBuildMode=SideloadOnly /p:GenerateAppxPackageOnBuild=true
```

El bundle firmado y su certificado quedan en `SnipShot/AppPackages/SnipShot_<versión>_Test/`.

## Licencia

MIT. Consulta el archivo [LICENSE](LICENSE).

## Autor

dony-aep

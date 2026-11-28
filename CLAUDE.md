# CLAUDE.md

SnipShot es una app de captura de pantalla para Windows 11 22H2 (build 22621) o posterior, en x64 y ARM64: WinUI 3, Windows App SDK 1.8, .NET 10, C# y Win2D. Se empaqueta como MSIX de proyecto único, sin `.wapproj`, y se distribuye por sideload, no en la Microsoft Store.

Lo que solo importa en una parte del código está en `.claude/rules/` y se carga al tocar sus archivos: capturas y overlays (`capturas.md`), empaquetado, firma y versión (`empaquetado.md`), comando `snipshot` (`control-externo.md`) e iconos (`iconos.md`).

## Proyectos

- `SnipShot/`: la app.
- `SnipShot.Cli/`: el comando `snipshot`, que viaja dentro del mismo MSIX. Su uso está en `docs/cli.md`.
- `SnipShot.Tests/`: pruebas MSTest.
- `skills/capturing-screenshots-with-snipshot/`: la skill de Claude Code para el CLI. Cada release la adjunta como `.zip`.

## Comandos

```powershell
# Compilar y ejecutar. -p:Platform es obligatorio: sin él MSBuild resuelve AnyCPU y el
# empaquetado falla ("cannot be ProcessorArchitecture neutral"). En ARM64, arm64.
dotnet build SnipShot/SnipShot.csproj -p:Platform=x64
dotnet run --project SnipShot/SnipShot.csproj -p:Platform=x64

# Pruebas: todas, o una clase
dotnet test SnipShot.Tests/SnipShot.Tests.csproj -p:Platform=x64
dotnet test SnipShot.Tests/SnipShot.Tests.csproj -p:Platform=x64 --filter "FullyQualifiedName~ControlProtocolTests"

# Comprobar que el trimming de Release no rompe nada (análisis IL incluido)
dotnet publish SnipShot/SnipShot.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true

# Bundle Release firmado. dotnet CLI no genera el MSIX: hace falta el MSBuild de Visual Studio.
$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" `
    -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe"
& $msbuild SnipShot.sln /restore /p:Configuration=Release /p:Platform=x64 `
    '/p:AppxBundlePlatforms=x64|arm64' /p:AppxBundle=Always `
    /p:UapAppxPackageBuildMode=SideloadOnly /p:GenerateAppxPackageOnBuild=true
```

El bundle y su `.cer` quedan en `SnipShot/AppPackages/SnipShot_<versión>_Test/`. Para probar basta `'/p:AppxBundlePlatforms=x64'` sobre `SnipShot\SnipShot.csproj`, que genera solo la variante x64.

## Probar sobre la app instalada

El CLI, el pipe, la bandeja, el inicio con Windows y la captura con Windows.Graphics.Capture necesitan la identidad del paquete: se prueban con la app instalada.

- Para actualizar la instalación sin perder los ajustes, genera el bundle con una revisión mayor en `Identity/Version` (por ejemplo `1.4.0.1`) e instálalo con `Add-AppxPackage -ForceApplicationShutdown`. Después devuelve el manifiesto a su versión.
- Una instalación hecha desde `.msixbundle` no se actualiza con un `.msix` suelto (error 0x80073CF3). Instalar la misma versión con otro contenido obliga a desinstalar, y eso borra los ajustes del usuario.
- Para manejar la interfaz y los overlays sin ratón, usa `winapp ui` (WinApp CLI 0.7+, skill `winui-ui-testing`). Los controles se localizan por su `AutomationId`.

## Pruebas

- `SnipShot.Tests` cubre la lógica sin UI ni red y no referencia `SnipShot.csproj`: el Windows App SDK inyecta en `SnipShot.dll` un module initializer que, fuera del paquete, falla con `REGDB_E_CLASSNOTREG` antes de ejecutar ninguna prueba.
- Las fuentes se enlazan con `<Compile Include>`, como `UpdateService.cs`, `ControlProtocol.cs`, `CliArguments.cs` y `PixelCompositor.cs`. Solo sirve para clases sin dependencia de WinUI ni del Windows App SDK. Si la lista crece mucho, extráelas a una librería `SnipShot.Core`.
- Cada prueba nueva tiene que tener dientes: rompe a propósito la lógica que cubre y comprueba que falla.

## Código

- `App.xaml.cs` impide una segunda instancia con un mutex. Con la StartupTask o con `--background` la app arranca oculta en la bandeja.
- `MainWindow.xaml.cs` recibe los atajos, la bandeja y las peticiones del CLI. `_captureGate` admite una sola captura a la vez para los cuatro orígenes.
- Todas las firmas P/Invoke viven en `Models/NativeMethods.cs`, una por función, y los consumidores hacen `using static SnipShot.Models.NativeMethods;`. Los structs compartidos están en `Models/NativeStructures.cs` y los de la bandeja en `Models/NativeSystemTrayStructures.cs`: dos definiciones del mismo struct es como se cuelan los fallos de alineación.
- Las funciones con variante ANSI/Unicode llevan `EntryPoint` terminado en `W`; con el `CharSet` por defecto se enlazaría la variante `A` contra ventanas Unicode.
- Se usa `DllImport` y no `LibraryImport` a propósito: migrar obligaría a decidir a mano la variante A/W de cada función sin poder verificarlo. Reconsidéralo solo si se adopta Native AOT.
- La bandeja usa `Shell_NotifyIcon` directamente. No reintroduzcas H.NotifyIcon.WinUI, que se quitó por su consumo de CPU.

## Convenciones

- Comentarios, documentación, CHANGELOG y commits van en español, con tildes.
- Release compila con `PublishTrimmed` y `PublishReadyToRun`, con el análisis IL activo y limpio; solo se silencia `IL2104` (de `WinRT.Runtime` y `Microsoft.Windows.SDK.NET`). Si añades reflexión o una librería, ejecuta el `dotnet publish` de arriba. No reintroduzcas `SuppressTrimAnalysisWarnings`.
- Cada control interactivo lleva `AutomationProperties.AutomationId` igual a su `x:Name`, y `AutomationProperties.Name` si solo tiene icono. Si un tooltip cambia en ejecución, actualiza el `AutomationProperties.Name` en el mismo sitio.
- Para fijar el valor de un control desde código (por ejemplo en los `Set*Preference` de `SettingsView`), usa `ControlStateManager.SetToggleSilently` o `SetSliderValueSilently`; si no, se dispara su manejador y se crea un bucle de eventos.
- Para colores usa `SnipShot.Helpers.Utils.ColorConverter`, no `System.Drawing.Color`, que choca con los tipos de WinUI.
- `DialogService` necesita el `XamlRoot` de un control ya cargado: créalo de forma diferida, como la propiedad `DialogService` de `MainWindow`.
- Si cambias un comando, una opción o un código de salida del CLI, actualiza `docs/cli.md` en el mismo commit.

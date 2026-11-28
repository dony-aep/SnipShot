using SnipShot.Services;

namespace SnipShot.Tests.Services;

/// <summary>
/// Pruebas de <see cref="ControlProtocol"/>, el formato de los mensajes entre el comando
/// snipshot y la app. La app responde a lo que no entiende en vez de cerrar la conexión, así
/// que cada entrada inválida tiene que producir un código de error concreto.
/// </summary>
[TestClass]
public class ControlProtocolTests
{
    private static void AssertRechazada(string? linea, string codigoEsperado, string motivo)
    {
        Assert.IsFalse(ControlProtocol.TryParseRequest(linea, out var peticion, out var error), motivo);
        Assert.IsNull(peticion, motivo);
        Assert.AreEqual(codigoEsperado, error.Code, motivo);
    }

    #region Peticiones válidas

    [TestMethod]
    public void PeticionStatus_SeAcepta()
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest("{\"version\":1,\"command\":\"status\"}", out var peticion, out _));
        Assert.AreEqual(ControlProtocol.Commands.Status, peticion.Command);
    }

    [TestMethod]
    public void PeticionSerializadaPorElCli_LaEntiendeLaApp()
    {
        var linea = ControlProtocol.SerializeRequest(new ControlRequest { Command = ControlProtocol.Commands.Status });

        Assert.IsTrue(ControlProtocol.TryParseRequest(linea, out var peticion, out _), linea);
        Assert.AreEqual(ControlProtocol.Version, peticion.Version);
    }

    [TestMethod]
    public void CamposDesconocidos_SeIgnoran()
    {
        // Un CLI más nuevo puede mandar opciones que esta app aún no conoce.
        var aceptada = ControlProtocol.TryParseRequest("{\"version\":1,\"command\":\"status\",\"extra\":true}", out _, out _);

        Assert.IsTrue(aceptada);
    }

    #endregion

    #region Peticiones inválidas

    [TestMethod]
    [DataRow(null, "nada")]
    [DataRow("", "línea vacía")]
    [DataRow("   ", "solo espacios")]
    [DataRow("{", "JSON cortado")]
    [DataRow("status", "texto plano")]
    [DataRow("[]", "array en vez de objeto")]
    [DataRow("null", "literal null")]
    [DataRow("42", "número suelto")]
    public void EntradaQueNoEsUnObjetoJson_EsPeticionInvalida(string? linea, string motivo)
    {
        AssertRechazada(linea, ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    [DataRow("{\"command\":\"status\"}", "falta la versión")]
    [DataRow("{\"version\":1}", "falta el comando")]
    [DataRow("{\"version\":1,\"command\":\"\"}", "comando vacío")]
    [DataRow("{\"version\":\"1\",\"command\":\"status\"}", "versión como texto")]
    [DataRow("{\"version\":1,\"command\":5}", "comando como número")]
    public void CamposObligatoriosAusentesOMalTipados_EsPeticionInvalida(string linea, string motivo)
    {
        AssertRechazada(linea, ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    public void OtraVersionDelProtocolo_SeRechazaConSuPropioCodigo(int version)
    {
        AssertRechazada($"{{\"version\":{version},\"command\":\"status\"}}",
            ControlProtocol.ErrorCodes.UnsupportedVersion, $"versión {version}");
    }

    [TestMethod]
    [DataRow("borrar-todo", "comando que no existe")]
    [DataRow("STATUS", "los comandos distinguen mayúsculas")]
    public void ComandoDesconocido_SeRechazaConSuPropioCodigo(string comando, string motivo)
    {
        AssertRechazada($"{{\"version\":1,\"command\":\"{comando}\"}}", ControlProtocol.ErrorCodes.UnknownCommand, motivo);
    }

    #endregion

    #region Capturas

    private static string Captura(string campos) => $"{{\"version\":1,\"command\":\"capture\",{campos}}}";

    [TestMethod]
    [DataRow("\"mode\":\"fullscreen\"", "solo el modo")]
    [DataRow("\"mode\":\"fullscreen\",\"out\":\"C:\\\\Capturas\\\\a.png\"", "con ruta absoluta")]
    [DataRow("\"mode\":\"fullscreen\",\"out\":\"C:\\\\Capturas\\\\a.PNG\"", "la extensión no distingue mayúsculas")]
    [DataRow("\"mode\":\"fullscreen\",\"delaySeconds\":30,\"clipboard\":true", "retardo máximo y portapapeles")]
    public void CapturaValida_SeAcepta(string campos, string caso)
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest(Captura(campos), out var peticion, out var error), $"{caso}: {error?.Message}");
        Assert.AreEqual(ControlProtocol.CaptureModes.FullScreen, peticion.Mode);
    }

    [TestMethod]
    [DataRow("\"clipboard\":true", "sin modo")]
    [DataRow("\"mode\":\"pantalla\"", "modo inexistente")]
    [DataRow("\"mode\":\"FullScreen\"", "los modos distinguen mayúsculas")]
    [DataRow("\"mode\":\"fullscreen\",\"delaySeconds\":-1", "retardo negativo")]
    [DataRow("\"mode\":\"fullscreen\",\"delaySeconds\":31", "retardo por encima del máximo")]
    [DataRow("\"mode\":\"fullscreen\",\"out\":\"capturas\\\\a.png\"", "ruta relativa: la app tiene otro directorio de trabajo")]
    [DataRow("\"mode\":\"fullscreen\",\"out\":\"\\\\capturas\\\\a.png\"", "ruta relativa a la unidad actual")]
    [DataRow("\"mode\":\"fullscreen\",\"out\":\"C:\\\\Capturas\\\\a.jpg\"", "extensión que no es png")]
    public void CapturaConOpcionesInvalidas_EsPeticionInvalida(string campos, string motivo)
    {
        AssertRechazada(Captura(campos), ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    [DataRow("\"mode\":\"window\",\"hwnd\":12345", "por handle")]
    [DataRow("\"mode\":\"window\",\"title\":\"Bloc\"", "por título")]
    [DataRow("\"mode\":\"window\",\"process\":\"notepad\"", "por proceso")]
    public void CapturaDeVentanaConUnSelector_SeAcepta(string campos, string caso)
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest(Captura(campos), out _, out var error), $"{caso}: {error?.Message}");
    }

    [TestMethod]
    [DataRow("\"mode\":\"window\"", "ventana sin selector")]
    [DataRow("\"mode\":\"window\",\"title\":\"   \"", "título en blanco no cuenta como selector")]
    [DataRow("\"mode\":\"window\",\"hwnd\":1,\"process\":\"notepad\"", "dos selectores")]
    [DataRow("\"mode\":\"fullscreen\",\"title\":\"Bloc\"", "selector con pantalla completa")]
    public void CapturaConSelectoresIncorrectos_EsPeticionInvalida(string campos, string motivo)
    {
        AssertRechazada(Captura(campos), ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    [DataRow("\"mode\":\"region\"", "región que dibuja el usuario")]
    [DataRow("\"mode\":\"region\",\"rect\":{\"x\":-1920,\"y\":0,\"width\":800,\"height\":600}", "región fija en un monitor a la izquierda")]
    [DataRow("\"mode\":\"freeform\"", "forma libre")]
    [DataRow("\"mode\":\"window\",\"interactive\":true", "ventana que elige el usuario")]
    [DataRow("\"mode\":\"region\",\"timeoutSeconds\":5", "tiempo de espera mínimo")]
    [DataRow("\"mode\":\"freeform\",\"timeoutSeconds\":600", "tiempo de espera máximo")]
    public void CapturaInteractivaORegionFija_SeAcepta(string campos, string caso)
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest(Captura(campos), out _, out var error), $"{caso}: {error?.Message}");
    }

    [TestMethod]
    [DataRow("\"mode\":\"region\",\"rect\":{\"x\":0,\"y\":0,\"width\":-10,\"height\":100}", "ancho negativo")]
    [DataRow("\"mode\":\"region\",\"rect\":{\"x\":0,\"y\":0,\"width\":100,\"height\":0}", "alto cero")]
    [DataRow("\"mode\":\"fullscreen\",\"rect\":{\"x\":0,\"y\":0,\"width\":10,\"height\":10}", "rect fuera del modo region")]
    [DataRow("\"mode\":\"freeform\",\"interactive\":true", "interactive fuera del modo window")]
    [DataRow("\"mode\":\"window\",\"interactive\":true,\"process\":\"notepad\"", "interactive junto a un selector")]
    [DataRow("\"mode\":\"region\",\"timeoutSeconds\":4", "tiempo de espera por debajo del mínimo")]
    [DataRow("\"mode\":\"region\",\"timeoutSeconds\":601", "tiempo de espera por encima del máximo")]
    public void OpcionesInteractivasIncorrectas_SonPeticionInvalida(string campos, string motivo)
    {
        AssertRechazada(Captura(campos), ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    [DataRow("\"mode\":\"window\",\"hwnd\":198220,\"rect\":{\"x\":0,\"y\":48,\"width\":74,\"height\":984}", "parte de una ventana por handle")]
    [DataRow("\"mode\":\"window\",\"title\":\"Microsoft Store\",\"rect\":{\"x\":10,\"y\":10,\"width\":5,\"height\":5}", "parte de una ventana por título")]
    public void RectConVentanaElegidaPorSelector_SeAcepta(string campos, string caso)
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest(Captura(campos), out var peticion, out var error), $"{caso}: {error?.Message}");
        Assert.IsNotNull(peticion.Rect, caso);
    }

    [TestMethod]
    [DataRow("\"mode\":\"window\",\"interactive\":true,\"rect\":{\"x\":0,\"y\":0,\"width\":10,\"height\":10}", "la ventana interactiva se recorta del fondo congelado")]
    [DataRow("\"mode\":\"window\",\"hwnd\":1,\"rect\":{\"x\":0,\"y\":0,\"width\":0,\"height\":10}", "ancho cero en una ventana")]
    public void RectConVentanaIncorrecto_EsPeticionInvalida(string campos, string motivo)
    {
        AssertRechazada(Captura(campos), ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    [DataRow(0, 0, 1920, 1032, "la ventana entera")]
    [DataRow(0, 48, 74, 984, "llega justo al borde inferior")]
    [DataRow(1919, 1031, 1, 1, "el último píxel")]
    public void RectDentroDeLaVentana_SeAcepta(int x, int y, int ancho, int alto, string caso)
    {
        Assert.IsNull(ControlProtocol.ValidateWindowRect(new RegionRect(x, y, ancho, alto), 1920, 1032), caso);
    }

    [TestMethod]
    [DataRow(-1, 0, 10, 10, "X negativa: las coordenadas son relativas a la ventana")]
    [DataRow(0, -1, 10, 10, "Y negativa")]
    [DataRow(1911, 0, 10, 10, "se sale por la derecha")]
    [DataRow(0, 48, 74, 985, "se sale por abajo por un píxel")]
    [DataRow(1920, 0, 1, 1, "empieza fuera de la ventana")]
    public void RectFueraDeLaVentana_EsPeticionInvalida(int x, int y, int ancho, int alto, string motivo)
    {
        var error = ControlProtocol.ValidateWindowRect(new RegionRect(x, y, ancho, alto), 1920, 1032);

        Assert.AreEqual(ControlProtocol.ErrorCodes.InvalidRequest, error?.Code, motivo);
    }

    [TestMethod]
    [DataRow("region", false, false, true, "región sin rect la dibuja el usuario")]
    [DataRow("region", true, false, false, "región con rect se captura directamente")]
    [DataRow("freeform", false, false, true, "la forma libre siempre es interactiva")]
    [DataRow("window", false, true, true, "ventana con interactive")]
    [DataRow("window", false, false, false, "ventana por selector")]
    [DataRow("fullscreen", false, false, false, "pantalla completa")]
    public void EsInteractiva_SoloCuandoEsperaAlUsuario(string modo, bool conRect, bool interactiva, bool esperado, string caso)
    {
        var peticion = new ControlRequest
        {
            Command = ControlProtocol.Commands.Capture,
            Mode = modo,
            Rect = conRect ? new RegionRect(0, 0, 10, 10) : null,
            Interactive = interactiva,
        };

        Assert.AreEqual(esperado, ControlProtocol.IsInteractive(peticion), caso);
    }

    [TestMethod]
    public void TiempoDeEsperaSinIndicar_UsaElValorPorDefecto()
    {
        Assert.AreEqual(ControlProtocol.DefaultTimeoutSeconds, ControlProtocol.GetTimeoutSeconds(new ControlRequest()));
        Assert.AreEqual(45, ControlProtocol.GetTimeoutSeconds(new ControlRequest { TimeoutSeconds = 45 }));
    }

    [TestMethod]
    public void ListWindows_SeAcepta()
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest("{\"version\":1,\"command\":\"list-windows\"}", out var peticion, out _));
        Assert.AreEqual(ControlProtocol.Commands.ListWindows, peticion.Command);
    }

    [TestMethod]
    public void ListMonitors_SeAcepta()
    {
        Assert.IsTrue(ControlProtocol.TryParseRequest("{\"version\":1,\"command\":\"list-monitors\"}", out var peticion, out _));
        Assert.AreEqual(ControlProtocol.Commands.ListMonitors, peticion.Command);
    }

    [TestMethod]
    [DataRow(1, "el primero")]
    [DataRow(2, "otro monitor; que exista lo comprueba la app al capturar")]
    public void PantallaCompletaDeUnMonitor_SeAcepta(int monitor, string caso)
    {
        var linea = Captura($"\"mode\":\"fullscreen\",\"monitor\":{monitor}");

        Assert.IsTrue(ControlProtocol.TryParseRequest(linea, out var peticion, out var error), $"{caso}: {error?.Message}");
        Assert.AreEqual(monitor, peticion.Monitor, caso);
        Assert.IsFalse(ControlProtocol.IsInteractive(peticion), "un monitor por número se captura sin overlay");
    }

    [TestMethod]
    [DataRow("\"mode\":\"fullscreen\",\"monitor\":0", "los monitores se numeran desde 1")]
    [DataRow("\"mode\":\"fullscreen\",\"monitor\":-1", "monitor negativo")]
    [DataRow("\"mode\":\"region\",\"monitor\":1", "monitor con el modo region")]
    [DataRow("\"mode\":\"window\",\"hwnd\":1,\"monitor\":1", "monitor con el modo window")]
    public void MonitorIncorrecto_EsPeticionInvalida(string campos, string motivo)
    {
        AssertRechazada(Captura(campos), ControlProtocol.ErrorCodes.InvalidRequest, motivo);
    }

    [TestMethod]
    public void PeticionDeCapturaDelCli_ConservaSusOpciones()
    {
        var enviada = new ControlRequest
        {
            Command = ControlProtocol.Commands.Capture,
            Mode = ControlProtocol.CaptureModes.FullScreen,
            Out = @"D:\salida\captura.png",
            Clipboard = true,
            DelaySeconds = 3,
        };

        Assert.IsTrue(ControlProtocol.TryParseRequest(ControlProtocol.SerializeRequest(enviada), out var recibida, out _));
        Assert.AreEqual(enviada.Out, recibida.Out);
        Assert.IsTrue(recibida.Clipboard);
        Assert.AreEqual(3, recibida.DelaySeconds);
    }

    #endregion

    #region Selección de ventanas

    private static readonly WindowEntry[] Ventanas =
    [
        new(100, "Sin título - Bloc de notas", "Notepad", 1, 0, 0, 800, 600),
        new(200, "notas.txt - Bloc de notas", "Notepad", 2, 0, 0, 800, 600),
        new(300, "SnipShot - YouTube - Google Chrome", "chrome", 3, 0, 0, 1280, 720),
        new(400, "SnipShot", "SnipShot", 4, 0, 0, 600, 300),
    ];

    private static long[] Elegir(ControlRequest peticion) =>
        ControlProtocol.FindWindows(Ventanas, peticion).Select(v => v.Hwnd).ToArray();

    [TestMethod]
    public void PorHandle_EligeSoloEsaVentana()
    {
        CollectionAssert.AreEqual(new long[] { 300 }, Elegir(new ControlRequest { Hwnd = 300 }));
    }

    [TestMethod]
    public void HandleInexistente_NoEligeNada()
    {
        Assert.IsEmpty(Elegir(new ControlRequest { Hwnd = 999 }));
    }

    [TestMethod]
    [DataRow("bloc de NOTAS", new long[] { 100, 200 }, "subcadena sin distinguir mayúsculas")]
    [DataRow("notas.txt", new long[] { 200 }, "subcadena única")]
    [DataRow("SnipShot", new long[] { 300, 400 }, "el título de otra app puede contener el nombre buscado")]
    [DataRow("Visual Studio", new long[0], "ninguna coincidencia")]
    public void PorTitulo_BuscaSubcadena(string titulo, long[] esperadas, string caso)
    {
        CollectionAssert.AreEqual(esperadas, Elegir(new ControlRequest { Title = titulo }), caso);
    }

    [TestMethod]
    [DataRow("notepad", new long[] { 100, 200 }, "sin distinguir mayúsculas")]
    [DataRow("Notepad.exe", new long[] { 100, 200 }, "con extensión")]
    [DataRow("chrome.EXE", new long[] { 300 }, "extensión en mayúsculas")]
    [DataRow("snip", new long[0], "el proceso se compara entero, no por subcadena")]
    public void PorProceso_ComparaElNombreCompleto(string proceso, long[] esperadas, string caso)
    {
        CollectionAssert.AreEqual(esperadas, Elegir(new ControlRequest { Process = proceso }), caso);
    }

    #endregion

    #region Numeración de monitores

    [TestMethod]
    public void Monitores_SeNumeranDeIzquierdaADerecha()
    {
        // El principal está a la derecha: el número no depende de cuál es el principal ni del
        // orden en que los enumera Windows.
        var monitores = ControlProtocol.NumberMonitors(
        [
            (0, 0, 1920, 1080, true),
            (-1920, 0, 1920, 1080, false),
        ]);

        CollectionAssert.AreEqual(
            new MonitorEntry[]
            {
                new(1, false, -1920, 0, 1920, 1080),
                new(2, true, 0, 0, 1920, 1080),
            },
            monitores);
    }

    [TestMethod]
    public void MonitoresEnLaMismaColumna_SeNumeranDeArribaAbajo()
    {
        var monitores = ControlProtocol.NumberMonitors(
        [
            (1920, 0, 1920, 1080, false),
            (0, 1080, 1920, 1080, false),
            (0, 0, 1920, 1080, true),
        ]);

        CollectionAssert.AreEqual(
            new[] { (0, 0), (0, 1080), (1920, 0) },
            monitores.Select(m => (m.X, m.Y)).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, monitores.Select(m => m.Number).ToArray());
    }

    #endregion

    #region Respuestas

    [TestMethod]
    public void ListaDeMonitoresYMonitorCapturado_SobrevivenAlViajeDeIdaYVuelta()
    {
        var monitor = new MonitorEntry(2, true, 1920, 0, 1920, 1080);
        var enviada = new ControlResponse
        {
            Ok = true,
            Monitors = [new MonitorEntry(1, false, 0, 0, 1920, 1080), monitor],
            Capture = new CaptureResult(@"C:\a.png", 1920, 1080, "fullscreen") { Monitor = monitor },
        };

        var recibida = ControlProtocol.ParseResponse(ControlProtocol.SerializeResponse(enviada));

        Assert.IsNotNull(recibida?.Monitors);
        CollectionAssert.AreEqual(enviada.Monitors, recibida.Monitors);
        Assert.AreEqual(monitor, recibida.Capture?.Monitor);
    }

    [TestMethod]
    public void RespuestaAmbigua_LlevaLasVentanasCandidatas()
    {
        var enviada = new ControlResponse
        {
            Ok = false,
            Error = new ControlError(ControlProtocol.ErrorCodes.Ambiguous, "Coinciden 2 ventanas"),
            Windows = Ventanas[..2],
        };

        var recibida = ControlProtocol.ParseResponse(ControlProtocol.SerializeResponse(enviada));

        Assert.IsNotNull(recibida?.Windows);
        CollectionAssert.AreEqual(Ventanas[..2], recibida.Windows);
        Assert.AreEqual(2, ControlProtocol.GetExitCode(recibida));
    }

    [TestMethod]
    public void CapturaDeVentana_IncluyeLaVentanaCapturada()
    {
        var enviada = new ControlResponse { Ok = true, Capture = new CaptureResult(@"C:\a.png", 800, 600, "window") { Window = Ventanas[0] } };

        var recibida = ControlProtocol.ParseResponse(ControlProtocol.SerializeResponse(enviada));

        Assert.AreEqual(Ventanas[0], recibida?.Capture?.Window);
    }

    [TestMethod]
    public void RespuestaDeCaptura_SobreviveAlViajeDeIdaYVuelta()
    {
        var enviada = new ControlResponse { Ok = true, Capture = new CaptureResult(@"C:\Users\x\Pictures\SnipShot\a.png", 3840, 1080, "fullscreen") };

        var recibida = ControlProtocol.ParseResponse(ControlProtocol.SerializeResponse(enviada));

        Assert.IsNotNull(recibida);
        Assert.AreEqual(enviada.Capture, recibida.Capture);
    }

    [TestMethod]
    public void RespuestaDeStatus_SobreviveAlViajeDeIdaYVuelta()
    {
        var enviada = new ControlResponse { Ok = true, Status = new StatusInfo("1.2.0.1", 4284, @"C:\Users\x\Pictures\SnipShot") };

        var recibida = ControlProtocol.ParseResponse(ControlProtocol.SerializeResponse(enviada));

        Assert.IsNotNull(recibida);
        Assert.IsTrue(recibida.Ok);
        Assert.IsNull(recibida.Error);
        Assert.AreEqual(enviada.Status, recibida.Status);
    }

    [TestMethod]
    public void RespuestaDeError_ConservaCodigoYMensaje_YOmiteLosDatos()
    {
        var linea = ControlProtocol.SerializeResponse(ControlResponse.Failure(ControlProtocol.ErrorCodes.NotRunning, "SnipShot no está abierto"));

        var recibida = ControlProtocol.ParseResponse(linea);

        Assert.IsNotNull(recibida);
        Assert.IsFalse(recibida.Ok);
        Assert.AreEqual(new ControlError(ControlProtocol.ErrorCodes.NotRunning, "SnipShot no está abierto"), recibida.Error);
        Assert.DoesNotContain("\"status\"", linea, "un campo nulo no debería escribirse");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("{\"ok\":true}")]
    [DataRow("<html>")]
    public void RespuestaIlegible_DevuelveNull(string? linea)
    {
        Assert.IsNull(ControlProtocol.ParseResponse(linea));
    }

    #endregion

    #region Códigos de salida y nombre del pipe

    [TestMethod]
    [DataRow(ControlProtocol.ErrorCodes.InvalidRequest, 2)]
    [DataRow(ControlProtocol.ErrorCodes.UnsupportedVersion, 2)]
    [DataRow(ControlProtocol.ErrorCodes.UnknownCommand, 2)]
    [DataRow(ControlProtocol.ErrorCodes.NotFound, 2)]
    [DataRow(ControlProtocol.ErrorCodes.Ambiguous, 2)]
    [DataRow(ControlProtocol.ErrorCodes.Cancelled, 3)]
    [DataRow(ControlProtocol.ErrorCodes.Timeout, 3)]
    [DataRow(ControlProtocol.ErrorCodes.Busy, 5)]
    [DataRow(ControlProtocol.ErrorCodes.NotRunning, 4)]
    [DataRow(ControlProtocol.ErrorCodes.AccessDenied, 4)]
    [DataRow(ControlProtocol.ErrorCodes.Disabled, 4)]
    [DataRow(ControlProtocol.ErrorCodes.Internal, 1)]
    [DataRow("codigo_que_no_existe", 1)]
    public void CodigoDeError_SeTraduceAlCodigoDeSalidaDocumentado(string codigo, int salida)
    {
        Assert.AreEqual(salida, ControlProtocol.GetExitCode(ControlResponse.Failure(codigo, "x")));
    }

    [TestMethod]
    public void RespuestaCorrecta_SaleConCero()
    {
        Assert.AreEqual(0, ControlProtocol.GetExitCode(new ControlResponse { Ok = true }));
    }

    [TestMethod]
    public void NombreDelPipe_DependeDeLaSesion()
    {
        Assert.AreNotEqual(ControlProtocol.GetPipeName(1), ControlProtocol.GetPipeName(2));
        StringAssert.Contains(ControlProtocol.GetPipeName(7), "7");
    }

    #endregion
}

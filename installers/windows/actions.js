// Custom actions of the MSI. They run as the user, call devicecloud-agent itself and need no custom action DLL.
// The link code goes from the hidden property to the standard input of "devicecloud-agent link": never to a command line,
// the environment, a file or the installer log.
// ASCII only: the script engine of Windows Installer does not read UTF-8, so accents are written as escapes.
var success = 1;
var failure = 3;

function dcExecutable() {
    return Session.Property("INSTALLFOLDER") + "devicecloud-agent.exe";
}

function dcMessage(type, text) {
    var record = Session.Installer.CreateRecord(1);
    record.StringData(0) = "[1]";
    record.StringData(1) = text;
    return Session.Message(type, record);
}

function dcLog(text) {
    dcMessage(0x04000000, "DeviceCloud: " + text);
}

// A warning on screen when there is a screen; always in the log.
function dcTell(text) {
    dcLog(text);
    if (Number(Session.Property("UILevel")) > 3)
        dcMessage(0x02000000, text);
}

function dcShell() {
    return new ActiveXObject("WScript.Shell");
}

// Without a window. Returns the exit code.
function dcRun(args) {
    return dcShell().Run('"' + dcExecutable() + '" ' + args, 0, true);
}

// The processes of this installation that this user can see: another user's have no readable path.
function dcProcesses() {
    var executable = dcExecutable().toLowerCase();
    var found = new Enumerator(GetObject("winmgmts:\\\\.\\root\\cimv2").ExecQuery(
        "SELECT ProcessId, CommandLine, ExecutablePath FROM Win32_Process WHERE Name='devicecloud-agent.exe'"));
    var mine = [];
    for (; !found.atEnd(); found.moveNext()) {
        var process = found.item();
        if (process.ExecutablePath != null && String(process.ExecutablePath).toLowerCase() == executable)
            mine.push(String(process.CommandLine));
    }
    return mine;
}

// Before the files are replaced or removed. An agent that does not stop cancels the whole operation with nothing changed:
// going on would leave files in use and a pending restart.
function dcStop() {
    var processes = dcProcesses();
    for (var i = 0; i < processes.length; i++)
        if (/run\s+--background/.test(processes[i]))
            Session.Property("DC_WASRUNNING") = "1";
    // A rollback action cannot read properties: what it needs is handed to it now.
    if (Session.Property("DC_WASRUNNING") == "1")
        Session.Property("DcRestart") = Session.Property("System64Folder") + "|" + Session.Property("INSTALLFOLDER");
    if (processes.length == 0)
        return success;

    var exit = dcRun("stop");
    for (var waited = 0; exit == 0 && waited < 10 && dcProcesses().length > 0; waited++)
        dcShell().Run("ping.exe -n 2 127.0.0.1", 0, true);
    if (exit == 0 && dcProcesses().length == 0)
        return success;

    var text = "DeviceCloud Agent no se ha detenido (c\u00f3digo " + exit + "). Cierra las ordenes devicecloud-agent abiertas y vuelve a intentarlo.";
    dcLog(text);
    if (Number(Session.Property("UILevel")) > 2)
        dcMessage(0x01000000, text);
    return failure;
}

// Uninstalling: "unlink" runs while the program is still there. Without PURGEDATA=1, or a "yes" on screen, data is kept.
// A question and not a checkbox: uninstalling from the Windows settings shows no custom dialog.
function dcPurge() {
    var wanted = String(Session.Property("PURGEDATA"));
    if (wanted == "" && Number(Session.Property("UILevel")) > 2) {
        // User message, yes/no, question icon, "no" by default; 6 is "yes".
        var question = "\u00bfBorrar tambi\u00e9n los datos del agente? El equipo se desvincula; tus ficheros no se tocan.";
        if (dcMessage(0x03000000 | 0x04 | 0x20 | 0x100, question) == 6)
            wanted = "1";
    }
    if (wanted != "1") {
        dcLog("Los datos del agente se conservan.");
        return success;
    }

    var exit = dcRun("unlink");
    dcLog("unlink ha terminado con el c\u00f3digo " + exit);
    if (exit == 0)
        return success;

    var text = "No se ha podido desvincular (c\u00f3digo " + exit + ") y no se ha desinstalado nada. Sin conexi\u00f3n con el servidor, ejecuta devicecloud-agent unlink --local-only y repite, o desinstala sin borrar los datos (PURGEDATA=0).";
    dcLog(text);
    if (Number(Session.Property("UILevel")) > 2)
        dcMessage(0x01000000, text);
    if (Session.Property("DC_WASRUNNING") == "1")
        dcStart();
    return failure;
}

function dcLink() {
    var server = String(Session.Property("SERVERURL"));
    var code = String(Session.Property("LINKCODE"));
    if (server == "" && code == "")
        return success;

    var later = " La instalaci\u00f3n ha terminado. Para vincular este equipo, abre una terminal nueva y ejecuta: devicecloud-agent link <url>";
    if (server == "" || code == "") {
        dcTell("Falta la direcci\u00f3n del servidor o el c\u00f3digo: no se ha vinculado." + later);
        return success;
    }
    // The address is part of a command line: nothing that could end the quotes.
    if (!/^https?:\/\/[^\s"]+$/i.test(server)) {
        dcTell("La direcci\u00f3n del servidor no es v\u00e1lida: no se ha vinculado." + later);
        return success;
    }

    try {
        var process = dcShell().Exec('"' + dcExecutable() + '" link "' + server + '"');
        process.StdIn.WriteLine(code);
        process.StdIn.Close();
        process.StdOut.ReadAll();
        var errors = process.StdErr.ReadAll();
        while (process.Status == 0)
            dcShell().Run("ping.exe -n 2 127.0.0.1", 0, true);
        if (process.ExitCode != 0)
            dcTell("No se ha podido vincular (c\u00f3digo " + process.ExitCode + "): " + errors.split(code).join("****") + later);
    } catch (e) {
        dcTell("No se ha podido ejecutar la vinculaci\u00f3n: " + e.message + "." + later);
    }
    return success;
}

// After InstallFinalize everything is installed: from here on nothing may turn the installation into a failed one.
function dcEnableStartup() {
    var text = "No se ha podido activar el arranque al iniciar sesi\u00f3n. Act\u00edvalo despu\u00e9s con: devicecloud-agent startup enable";
    try {
        if (dcRun("startup enable") != 0)
            dcTell(text);
    } catch (e) {
        dcTell(text + " (" + e.message + ")");
    }
    return success;
}

function dcStart() {
    try {
        // SystemFolder is the 32-bit one, which has no conhost.exe.
        dcShell().Run('"' + Session.Property("System64Folder") + 'conhost.exe" --headless "' + dcExecutable() + '" run --background', 0, false);
    } catch (e) {
        dcTell("La instalaci\u00f3n ha terminado, pero el agente no ha arrancado (" + e.message + "). Lo har\u00e1 al iniciar sesi\u00f3n.");
    }
    return success;
}

// Rollback: the files of before are back, and the agent that DcStop stopped is started again.
function dcRestart() {
    try {
        var data = String(Session.Property("CustomActionData")).split("|");
        dcShell().Run('"' + data[0] + 'conhost.exe" --headless "' + data[1] + 'devicecloud-agent.exe" run --background', 0, false);
    } catch (e) {
        dcLog("No se ha podido volver a arrancar el agente: " + e.message);
    }
    return success;
}

// In test builds only.
function dcTestFail() {
    dcLog("fallo provocado (DC_TESTFAIL).");
    return failure;
}

// The agent is being removed: a start that stays registered must not stop that.
function dcDisableStartup() {
    try {
        if (dcRun("startup disable") != 0)
            dcLog("No se ha podido quitar el arranque al iniciar sesi\u00f3n.");
    } catch (e) {
        dcLog("No se ha podido quitar el arranque al iniciar sesi\u00f3n: " + e.message);
    }
    return success;
}

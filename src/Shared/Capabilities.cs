namespace AlongDesk;

internal static class Capabilities
{
    public static readonly string[] CliMethods = ["audioPlugin.status", "audioPlugin.reset", "audioPlugin.uninstall", "system.inspect", "diagnostic.export", "diagnostic.check",
        "diagnostic.repair", "diagnostic.restore", "session.wait", "computer.describe"];
    public static readonly string[] HostMethods = ["host.capabilities", "session.status", "session.connect",
        "session.disconnect", "session.logoff", "inputMethod.list", "inputMethod.set", "settings.get", "settings.set", "process.launch",
        "profile.list", "profile.delete", "viewer.get", "viewer.set", "viewer.show", "viewer.hide", "viewer.benchmark", "display.set",
        "recording.sources", "recording.start", "recording.status", "recording.stop",
        "event.read", "message.send", "message.receive", "message.ack",
        "startup.restore", "host.quit", "application.list", "application.terminate", "process.get", "process.wait",
        "computer.open", "computer.status", "computer.observe", "computer.act", "computer.control", "computer.close",
        "worker.status", "worker.pause", "worker.resume", "worker.cancel", "worker.stop", "worker.register", "worker.unregister", "input.forward"];
    public static readonly string[] WorkerMethods = ["worker.status", "worker.pause", "worker.resume", "worker.cancel", "worker.stop",
        "window.list", "window.wait", "window.select", "window.get", "window.set", "window.capture",
        "frame.start", "frame.status", "frame.stop",
        "recorder.status", "recorder.set", "recorder.clear", "recorder.export",
        "audio.status", "audio.sample",
        "input.click", "input.hover", "input.type", "input.press", "input.scroll", "input.drag",
        "input.keyDown", "input.keyUp", "input.mouseDown", "input.mouseUp", "input.move",
        "process.launch", "process.get", "process.wait", "element.list", "element.get",
        "element.find", "element.check", "element.wait", "element.invoke", "element.setValue", "element.toggle", "element.select", "element.expand", "element.collapse",
        "clipboard.get", "clipboard.set"];
    public static readonly string[] ComputerWorkerFeatures =
        ["managedWorker", "holdMs", "desktopScope", "actionSteps", "processOutput",
         "interactiveUia", "desktopReceiver", "stepExpect", "stepWait", "outputStreamStatus", "workerImageResize", "focusSpecGuard", "treeFocusDigest"];
    public static string AssemblyVersion => typeof(Capabilities).Assembly.GetName().Version?.ToString(3) ?? "unknown";
}

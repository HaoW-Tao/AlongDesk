namespace AlongDesk.Examples;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(args is [("--launcher" or "--target"), var runId]
            ? new VisualDemoForm(args[0] == "--launcher", runId)
            : new DemoForm());
    }
}


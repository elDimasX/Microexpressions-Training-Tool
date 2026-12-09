using System.Windows;

namespace Microexpressions;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var verifyIndex = Array.IndexOf(e.Args, "--verify");
        var window = new MainWindow(verifyIndex >= 0);
        MainWindow = window;
        window.Show();
        if (verifyIndex >= 0)
        {
            var output = verifyIndex + 1 < e.Args.Length ? e.Args[verifyIndex + 1] : "verification";
            var toolsIndex = Array.IndexOf(e.Args, "--tools");
            var tools = toolsIndex >= 0 && toolsIndex + 2 < e.Args.Length
                ? (e.Args[toolsIndex + 1], e.Args[toolsIndex + 2])
                : ((string, string)?)null;
            var result = await Verification.Run(window, output, tools);
            Shutdown(result);
        }
    }
}

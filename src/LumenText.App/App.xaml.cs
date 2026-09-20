using System.Windows;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Text.Json;

namespace LumenText.App;
public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        if (e.Args.Length == 2 && e.Args[0] == "--build-info")
        {
            var appAssembly = typeof(App).Assembly;
            var coreAssembly = typeof(LumenText.Core.DiskTextBuffer).Assembly;
            var info = new
            {
                Version = appAssembly.GetName().Version?.ToString(),
                Configuration = appAssembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
                CoreConfiguration = coreAssembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
                Optimized = !(appAssembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled ?? false),
                Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()
            };
            File.WriteAllText(e.Args[1], JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
            Shutdown(); return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            try { Directory.CreateDirectory(UserSettings.Folder); File.AppendAllText(Path.Combine(UserSettings.Folder, "errors.log"), DateTime.Now + "\n" + args.Exception + "\n"); } catch { }
            MessageBox.Show(args.Exception.Message + "\n\nThe operation could not be completed. Review your document before continuing.", "Lumen Text", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        bool smoke = e.Args.Length >= 2 && e.Args[0] == "--smoke-test";
        var window = new MainWindow(smoke ? [] : e.Args); MainWindow = window;
        if (smoke)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.IsDiagnostic = true;
            window.ShowInTaskbar = false; window.Left = -16000; window.Top = 0;
            window.Closed += (_, _) => Shutdown(Environment.ExitCode);
            window.Loaded += async (_, _) => await window.RunSmokeTests(e.Args[1]);
        }
        window.Show();
    }
}

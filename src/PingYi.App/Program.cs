using Avalonia;
using PingYi.Infrastructure;
using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace PingYi.App;

class Program
{
    internal static string? PreparedUpdate { get; set; }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [SpeechDeviceProbe.Switch, var backend])
        {
            Environment.ExitCode = SpeechDeviceProbe.WriteInventory(backend);
            return;
        }
        if (args is [SpeechWorker.Switch])
        {
            Environment.ExitCode = SpeechWorker.MainLoop();
            return;
        }
        var updates = DesktopUpdates.ForPublishedApp();
        if (updates is not null && !args.Contains("--update-failed") &&
            !args.Any(a => a.StartsWith(DesktopUpdates.ActivationPrefix, StringComparison.Ordinal)) &&
            updates.TryForward(args)) return;
        // The isolated CI desktop has no user input. Emit method names only, never
        // exception messages, paths, screenshots, credentials or request bodies.
        EventHandler<FirstChanceExceptionEventArgs>? diagnostic = null;
        if (Environment.GetEnvironmentVariable("PINGYI_LINUX_NATIVE_TESTS") == "1")
        {
            var remaining = 3;
            diagnostic = (_, e) =>
            {
                if (e.Exception is not NullReferenceException || Interlocked.Decrement(ref remaining) < 0) return;
                Console.Error.WriteLine("Initialization diagnostic: NullReferenceException");
                foreach (var frame in new StackTrace(e.Exception, false).GetFrames().Take(12))
                {
                    var method = DiagnosticMethodInfo.Create(frame);
                    Console.Error.WriteLine($"  {method?.DeclaringTypeName}.{method?.Name}");
                }
            };
            AppDomain.CurrentDomain.FirstChanceException += diagnostic;
        }
        try
        {
            using var singleInstance = SingleInstanceCoordinator.Create(PingYi.Infrastructure.AppEdition.IsComplete);
            if (!singleInstance.IsPrimary)
            {
                var delivered = singleInstance.SendToPrimaryAsync(SingleInstanceCoordinator.CommandFromArguments(args))
                    .GetAwaiter().GetResult();
                if (!delivered) Environment.ExitCode = 2;
                return;
            }
            singleInstance.StartListening();
            App.SingleInstance = singleInstance;
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            // The dispatcher may already have stopped; this path never needs UI continuations.
            PingYi.Infrastructure.OwnedProcessScope.TerminateAllAtExit(TimeSpan.FromSeconds(4));
            App.SingleInstance = null;
            if (diagnostic is not null) AppDomain.CurrentDomain.FirstChanceException -= diagnostic;
        }
        if (PreparedUpdate is { } id) updates?.Restart(id);
    }

    // Avalonia configuration, also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}

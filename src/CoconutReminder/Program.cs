using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using CoconutReminder.Services;

namespace CoconutReminder;

internal static class Program
{
    // Keep command invocations out of the WPF, tray, and Orca startup paths.
    [STAThread]
    public static int Main(string[] args)
    {
        LaunchOptions options;
        try { options = LaunchOptions.Parse(args); }
        catch (ArgumentException ex) { return Print(new(2, ex.Message)); }

        if (options.Command.Length != 0)
            return Print(RunCommand(options));

        var paths = new DataPaths(options.DataDirectory);
        using var diagnostics = new AppDiagnostics(paths);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error) diagnostics.Crash("app_domain", error);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => diagnostics.ProcessExit(Environment.ExitCode);
        TaskScheduler.UnobservedTaskException += (_, e) => diagnostics.BackgroundError("unobserved_task", e.Exception);

        try
        {
            // Retain exclusive ownership through the last log entry and marker cleanup.
            using var instance = new SingleInstanceManager(paths.DataDirectory);
            if (!instance.IsPrimaryInstance)
            {
                diagnostics.Secondary(options.StartInTray);
                if (!options.StartInTray) instance.SignalPrimaryInstance();
                return 0;
            }

            diagnostics.Start(options.StartInTray);
            var app = new App { Paths = paths, Instance = instance, Diagnostics = diagnostics, StartInTray = options.StartInTray };
            app.DispatcherUnhandledException += (_, e) => diagnostics.Crash("dispatcher", e.Exception);
            app.InitializeComponent();
            int exitCode = app.Run();
            diagnostics.Stop(exitCode);
            return exitCode;
        }
        catch (Exception error)
        {
            diagnostics.Crash("main", error);
            throw;
        }
    }

    private static CommandResult RunCommand(LaunchOptions options)
    {
        if (options.Command is ["help" or "--help" or "-h"])
            return new(0, TaskCommand.Help);

        try
        {
            var command = TaskCommand.Parse(options.Command);
            var paths = new DataPaths(options.DataDirectory);
            using var instance = new SingleInstanceManager(paths.DataDirectory, forCommand: true);
            if (!instance.IsPrimaryInstance)
                return TaskCommandPipe.SendAsync(instance.CommandPipeName, options.Command).GetAwaiter().GetResult();

            // A standalone command uses the same exclusive ownership as the board.
            // Do not run startup recovery or change unrelated tasks on a CLI read.
            paths.MigrateFromLegacyIfNeeded();
            var persistence = new PersistenceService(paths, strictReads: true);
            var repos = new RepoStore(persistence);
            if (File.Exists(paths.ReposFilePath)) repos.LoadFromDisk();
            var store = new TaskStore(persistence, repoStore: repos);
            store.LoadFromDisk(validatePids: false);
            return command.Execute(store);
        }
        catch (ArgumentException ex) { return new(2, ex.Message); }
        catch (Exception ex) { return new(1, ex.Message); }
    }

    private static int Print(CommandResult result)
    {
        // WinExe has no console when launched from Explorer. Preserve redirected
        // handles for scripts and only attach to the parent for interactive output.
        bool error = result.ExitCode != 0;
        int stream = error ? -12 : -11;
        var handle = GetStdHandle(stream);
        if (GetFileType(handle) is 1 or 3) // disk or pipe
        {
            using var output = error ? Console.OpenStandardError() : Console.OpenStandardOutput();
            output.Write(Encoding.UTF8.GetBytes(result.Output + Environment.NewLine));
        }
        else
        {
            AttachConsole(-1);
            var message = result.Output + Environment.NewLine;
            WriteConsoleW(GetStdHandle(stream), message, message.Length, out _, IntPtr.Zero);
        }
        return result.ExitCode;
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int stream);
    [DllImport("kernel32.dll")] private static extern int GetFileType(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool WriteConsoleW(IntPtr handle, string text, int length, out int written, IntPtr reserved);
}

internal sealed record LaunchOptions(string? DataDirectory, bool StartInTray, string[] Command)
{
    internal static LaunchOptions Parse(string[] args)
    {
        string? directory = null;
        bool tray = false;
        var command = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals(AutoStartManager.AutoStartArg, StringComparison.OrdinalIgnoreCase))
                tray = true;
            else if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase)
                     || arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                if (directory is not null) throw new ArgumentException("Repeated --data-dir.");
                if (arg.Contains('=')) directory = arg["--data-dir=".Length..];
                else if (++i < args.Length) directory = args[i];
                if (string.IsNullOrWhiteSpace(directory) || directory.StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("--data-dir requires a path.");
            }
            // Old Run entries will be rewritten without the obsolete port at first launch.
            else if (tray && arg.Equals("--port", StringComparison.OrdinalIgnoreCase) &&
                     i + 1 < args.Length && ushort.TryParse(args[i + 1], out _))
                i++;
            else if (tray && arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase)
                     && ushort.TryParse(arg["--port=".Length..], out _))
                continue;
            else command.Add(arg);
        }
        if (tray && command.Count > 0)
            throw new ArgumentException("--autostart cannot be combined with a task command.");
        return new(directory, tray, command.ToArray());
    }
}

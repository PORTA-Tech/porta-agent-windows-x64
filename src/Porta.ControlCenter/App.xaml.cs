using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Porta.Agent.Common.Runtime;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Porta.ControlCenter;

public partial class App : Application
{
    // The MSI build keeps its historical machine-wide names. An MSIX installation
    // is scoped to the current user/session and must not contend with another Windows
    // session for the same global mutex or activation event.
    private static string AppMutexName => AgentDataPaths.IsStoreRuntime
        ? @"Local\Reporta.ControlCenter_SingleInstance"
        : @"Global\PORTA_ControlCenter_SingleInstance";
    private static string FocusEventName => AgentDataPaths.IsStoreRuntime
        ? @"Local\Reporta.ControlCenter_FocusEvent"
        : @"Global\PORTA_ControlCenter_FocusEvent";

    private Mutex? _mutex;
    private EventWaitHandle? _focusEvent;
    private Thread? _focusThread;
    private volatile bool _focusLoopStopping;
    private bool _systemEventsSubscribed;

    protected override void OnStartup(StartupEventArgs e)
    {
        // The design preview harness. Handled before the single-instance mutex on purpose: it
        // renders and exits, and it must not be blocked by, or steal the mutex from, a Control
        // Center the user already has open.
        if (ReportsPagePreview.ShouldRun(e.Args))
        {
            ReportsPagePreview.Run(e.Args);
            Shutdown();
            return;
        }

        // Same placement, same reason: it opens each page the way the widget does and exits.
        if (ActivationRoutePreview.ShouldRun(e.Args))
        {
            ActivationRoutePreview.Run(e.Args);
            Shutdown();
            return;
        }

        if (!StartPackagedAgentRuntime())
        {
            Shutdown();
            return;
        }

        ControlCenterActivationTarget startupTarget = ControlCenterActivationRequestStore.ParseArgs(e.Args);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Exception? ex = args.ExceptionObject as Exception;
            ControlCenterFileLog.Error("unhandled_exception", ex);
        };
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _mutex = new Mutex(initiallyOwned: true, name: AppMutexName, createdNew: out bool createdNew);
        if (!createdNew)
        {
            ControlCenterActivationRequestStore.Save(startupTarget);
            if (TrySignalExistingWindow())
            {
                // A live instance received the signal and will foreground itself.
                ControlCenterFileLog.Info("second_instance_signal_existing");
                Shutdown();
                return;
            }

            // Signal failed — the mutex owner is a dead (orphaned) process.
            // This happens when the process was force-killed (e.g. during MSI upgrade).
            // Dispose the stale mutex and take ownership so we can start fresh.
            ControlCenterFileLog.Info("second_instance_orphaned_mutex_restarting");
            _mutex.Dispose();
            _mutex = new Mutex(initiallyOwned: true, name: AppMutexName, createdNew: out _);
        }

        ControlCenterActivationRequestStore.Clear();
        _focusEvent = new EventWaitHandle(false, EventResetMode.AutoReset, FocusEventName);
        _focusThread = new Thread(FocusLoop)
        {
            Name = "PortaControlCenterFocusThread",
            IsBackground = true
        };
        _focusThread.Start();

        DesktopWidgetVisibilitySignal.ClearHidden();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _systemEventsSubscribed = true;

        MainWindow window = new();
        MainWindow = window;
        window.Show();
        window.HandleExternalActivation(startupTarget);
        ControlCenterFileLog.Info("startup");
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ControlCenterFileLog.Info("shutdown");
        _focusLoopStopping = true;

        try
        {
            _focusEvent?.Set();
        }
        catch
        {
        }

        if (_focusThread is { IsAlive: true })
        {
            try
            {
                _focusThread.Join(TimeSpan.FromSeconds(1));
            }
            catch
            {
            }
        }

        _focusEvent?.Dispose();
        if (_systemEventsSubscribed)
        {
            try
            {
                SystemEvents.SessionSwitch -= OnSessionSwitch;
            }
            catch
            {
            }
        }

        if (_mutex != null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
            }

            _mutex.Dispose();
        }

        base.OnExit(e);
    }

    private static bool StartPackagedAgentRuntime()
    {
        if (!IsPackagedProcess())
        {
            return true;
        }

        string msiAgentPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Ari",
            "ari.exe");
        if (File.Exists(msiAgentPath))
        {
            MessageBox.Show(
                "An older MSI-installed Ari Agent is still installed. Uninstall it from Windows Settings > Apps before opening the Store version. This prevents two background agents from tracking activity or sending duplicate reports. Your existing local data is left in place and the Store version will migrate it on first launch.",
                "Reporta setup",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return false;
        }

        Environment.SetEnvironmentVariable(
            AgentDataPaths.RuntimeModeEnvironmentVariable,
            AgentDataPaths.StoreRuntimeMode);

        // The MSI installer previously supplied this machine-level default. The Store
        // package must provide the same default itself after the MSI is uninstalled.
        string? configuredBackendUrl = Environment.GetEnvironmentVariable("PORTA_BACKEND_URL");
        if (string.IsNullOrWhiteSpace(configuredBackendUrl))
        {
            configuredBackendUrl = Environment.GetEnvironmentVariable(
                "PORTA_BACKEND_URL",
                EnvironmentVariableTarget.User);
        }

        if (string.IsNullOrWhiteSpace(configuredBackendUrl))
        {
            configuredBackendUrl = Environment.GetEnvironmentVariable(
                "PORTA_BACKEND_URL",
                EnvironmentVariableTarget.Machine);
        }

        if (string.IsNullOrWhiteSpace(configuredBackendUrl))
        {
            configuredBackendUrl = "https://porta-control-plane.onrender.com";
        }

        // Copy the resolved value into this process so the child agent inherits it,
        // including when the value came from a user/machine setting added after logon.
        Environment.SetEnvironmentVariable(
            "PORTA_BACKEND_URL",
            configuredBackendUrl,
            EnvironmentVariableTarget.Process);

        string agentPath = Path.Combine(AppContext.BaseDirectory, "ari.exe");
        if (!File.Exists(agentPath))
        {
            ControlCenterFileLog.Error("packaged_agent_runtime_missing", null);
            MessageBox.Show(
                "Reporta could not start its background engine because a required app file is missing. Repair or reinstall Reporta, then try again.",
                "Reporta could not start",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = agentPath,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.Environment["PORTA_RUNTIME_MODE"] = "store";
            Process? agentProcess = Process.Start(startInfo);
            if (agentProcess == null)
            {
                throw new InvalidOperationException("Windows did not create the packaged agent process.");
            }

            agentProcess.Dispose();
            ControlCenterFileLog.Info("packaged_agent_runtime_start_requested");
            return true;
        }
        catch (Exception ex)
        {
            ControlCenterFileLog.Error("packaged_agent_runtime_start_failed", ex);
            MessageBox.Show(
                "Reporta could not start its background engine. Restart Windows and try again. If the problem continues, reinstall Reporta.",
                "Reporta could not start",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    private static bool IsPackagedProcess()
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(ref length, null);
        return result == 0 || result == 122; // ERROR_SUCCESS or ERROR_INSUFFICIENT_BUFFER
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, StringBuilder? packageFullName);

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ControlCenterFileLog.Error("dispatcher_unhandled_exception", e.Exception);
    }

    private static bool TrySignalExistingWindow()
    {
        try
        {
            using EventWaitHandle signal = EventWaitHandle.OpenExisting(FocusEventName);
            signal.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void FocusLoop()
    {
        if (_focusEvent == null)
        {
            return;
        }

        while (!_focusLoopStopping)
        {
            try
            {
                _focusEvent.WaitOne();
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (_focusLoopStopping)
            {
                break;
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (_focusLoopStopping || MainWindow is not MainWindow window || !window.IsLoaded)
                {
                    return;
                }

                DesktopWidgetVisibilitySignal.ClearHidden();
                ControlCenterActivationTarget target = ControlCenterActivationRequestStore.Consume();
                window.HandleExternalActivation(target);
            });
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not SessionSwitchReason.SessionLogon
            and not SessionSwitchReason.SessionUnlock
            and not SessionSwitchReason.ConsoleConnect
            and not SessionSwitchReason.RemoteConnect)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_focusLoopStopping)
            {
                return;
            }

            DesktopWidgetVisibilitySignal.ClearHidden();
        });
    }
}

internal static class ControlCenterFileLog
{
    private static readonly object Gate = new();
    private static readonly string PrimaryLogPath = BuildCommonLogPath();
    private static readonly string FallbackLogPath = BuildUserLogPath();

    public static void Info(string message)
    {
        Write("INFO", message, null);
    }

    public static void Error(string message, Exception? ex)
    {
        Write("ERROR", message, ex);
    }

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                string line = $"[{DateTimeOffset.UtcNow:O}] [{level}] {message}";
                if (ex != null)
                {
                    line += $" :: {ex.GetType().Name}: {ex.Message}";
                }

                string payload = line + Environment.NewLine;
                if (!TryAppend(PrimaryLogPath, payload))
                {
                    _ = TryAppend(FallbackLogPath, payload);
                }
            }
        }
        catch
        {
        }
    }

    private static bool TryAppend(string path, string payload)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.AppendAllText(path, payload);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildCommonLogPath()
    {
        if (AgentDataPaths.IsStoreRuntime)
        {
            return AgentDataPaths.GetPath("control-center.log");
        }

        string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return Path.Combine(root, "PortaAgent", "control-center.log");
    }

    private static string BuildUserLogPath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "PortaAgent", "control-center.log");
    }
}

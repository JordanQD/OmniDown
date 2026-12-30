using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using OmniDown.Services.BrowserExtension;
using OmniDown.Services.Host;
using OmniDown.Services.Logging;
using OmniDown.Services.Notifications;
using OmniDown.Services.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;

namespace OmniDown
{
    public partial class App : Application
    {
        private static readonly string InstanceSuffix = ResolveInstanceSuffix();
        private static readonly string SingleInstanceMutexName = $@"Local\OmniDown.SingleInstance{InstanceSuffix}";
        private static readonly string ActivationEventName = $@"Local\OmniDown.ActivateExistingInstance{InstanceSuffix}";
        private static readonly string PendingActivationPath = System.IO.Path.Combine(AppPaths.LocalDataDirectory, "pending-activation.txt");

        private static string ResolveInstanceSuffix()
        {
            string? id = Environment.GetEnvironmentVariable("OMNIDOWN_INSTANCE_ID");
            if (!string.IsNullOrWhiteSpace(id))
            {
                return "." + id.Trim();
            }

            if (HasPreviewArgument(string.Empty))
            {
                return ".preview";
            }

            try
            {
                if (string.Equals(Windows.ApplicationModel.Package.Current.Id.Name, "OmniDown.Dev", StringComparison.OrdinalIgnoreCase))
                {
                    return ".dev";
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        private static bool HasPreviewArgument(string launchArguments)
        {
            if (!string.IsNullOrWhiteSpace(launchArguments) &&
                launchArguments.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Contains("--preview", StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            return Environment.GetCommandLineArgs()
                .Skip(1)
                .Contains("--preview", StringComparer.OrdinalIgnoreCase);
        }

        private MainWindow? _window;
        private DispatcherQueue? _dispatcherQueue;
        private AppRuntimeHost? _runtimeHost;
        private Mutex? _singleInstanceMutex;
        private EventWaitHandle? _activationEvent;
        private CancellationTokenSource? _activationListenerCancellation;
        private Task? _activationListenerTask;
        private bool _isExiting;

        public SystemNotificationService Notifications { get; } = new();
        internal AppRuntimeHost RuntimeHost => _runtimeHost ?? throw new InvalidOperationException("AppRuntimeHost is not initialized.");

        private sealed record PendingActivation(
            string? DownloadText,
            TaskNotificationInvokedEventArgs? Notification,
            bool IsStartupTaskLaunch,
            bool IsSilentFlagLaunch,
            bool IsPreviewLaunch = false);

        public App()
        {
            InitializeComponent();
        }

        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            PendingActivation activation = GetActivation(args.Arguments);
            if (!TryAcquireSingleInstance(activation.IsPreviewLaunch))
            {
                SignalExistingInstance(activation);
                Exit();
                return;
            }

            StartHostAndMaybeCreateWindow(activation);
        }

        private static PendingActivation GetActivation(string launchArguments)
        {
            string cmdLine = Environment.CommandLine ?? string.Empty;
            bool isPreviewFlag = HasPreviewArgument(launchArguments);
            if (isPreviewFlag)
            {
                return new PendingActivation(null, null, false, false, IsPreviewLaunch: true);
            }

            bool isSilentFlag = cmdLine.Contains("--silent", StringComparison.OrdinalIgnoreCase);
            bool isAutoStartFlag = cmdLine.Contains("--autostart", StringComparison.OrdinalIgnoreCase);
            bool isStartupTask = isAutoStartFlag;

            try
            {
                AppActivationArguments activatedEventArgs = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                if (activatedEventArgs.Kind == ExtendedActivationKind.StartupTask)
                {
                    isStartupTask = true;
                }
                else if (activatedEventArgs.Kind == ExtendedActivationKind.Protocol &&
                    activatedEventArgs.Data is ProtocolActivatedEventArgs protocolArgs)
                {
                    string? protocolText = protocolArgs.Uri?.ToString();
                    if (SystemNotificationService.TryParseActivationArguments(protocolText, out TaskNotificationInvokedEventArgs protocolNotificationArgs))
                    {
                        return new PendingActivation(null, protocolNotificationArgs, false, false);
                    }

                    return new PendingActivation(protocolText, null, false, false);
                }
            }
            catch
            {
            }

            string? activationText = NormalizeActivationText(launchArguments);
            if (activationText is not null &&
                (activationText.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
                 activationText.Equals("--autostart", StringComparison.OrdinalIgnoreCase)))
            {
                activationText = null;
            }

            if (SystemNotificationService.TryParseActivationArguments(activationText, out TaskNotificationInvokedEventArgs parsedNotificationArgs))
            {
                return new PendingActivation(null, parsedNotificationArgs, false, false);
            }

            return new PendingActivation(activationText, null, isStartupTask, isSilentFlag);
        }

        private static string? NormalizeActivationText(string activationText)
        {
            if (string.IsNullOrWhiteSpace(activationText))
            {
                return null;
            }

            return activationText.Trim().Trim('"');
        }

        private void StartHostAndMaybeCreateWindow(PendingActivation activation)
        {
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
            StartActivationListener();

            _runtimeHost = new AppRuntimeHost(_dispatcherQueue, Notifications, activation.IsPreviewLaunch);
            _runtimeHost.TrayShowRequested += (_, _) => EnsureMainWindowCreatedAndShown();
            _runtimeHost.TrayOpenSettingsRequested += (_, _) => EnsureMainWindowCreatedAndOpenSettings();
            _runtimeHost.TrayExitRequested += (_, _) => _ = ExitApplicationAsync();
            _runtimeHost.InteractiveExtensionAddRequested += HandleInteractiveExtensionAddAsync;
            Notifications.NotificationInvoked += Notifications_NotificationInvoked;
            _runtimeHost.Initialize();

            bool shouldStartSilently =
                (activation.IsSilentFlagLaunch ||
                 (activation.IsStartupTaskLaunch && _runtimeHost.SettingsViewModel.GeneralSettings.SilentStartOnBoot)) &&
                activation.Notification is null &&
                string.IsNullOrWhiteSpace(activation.DownloadText);

            if (shouldStartSilently)
            {
                AppLogger.Info("App", "Starting silently in tray without creating MainWindow");
                _ = _runtimeHost.StartEngineOnLaunchAsync();
                return;
            }

            if (activation.Notification is not null &&
                _runtimeHost.TryHandleNotificationWithoutWindow(activation.Notification))
            {
                _ = _runtimeHost.StartEngineOnLaunchAsync();
                return;
            }

            MainWindow mainWindow = EnsureMainWindowCreated(activate: true);
            if (activation.Notification is not null)
            {
                mainWindow.HandleNotificationActivation(activation.Notification);
            }
            else if (!string.IsNullOrWhiteSpace(activation.DownloadText))
            {
                _ = mainWindow.HandleExternalDownloadTextAsync(activation.DownloadText);
            }
        }

        internal MainWindow EnsureMainWindowCreated(bool activate)
        {
            if (_window is null)
            {
                _window = new MainWindow(RuntimeHost);
                _window.Closed += MainWindow_Closed;
                if (activate)
                {
                    _window.Activate();
                }

                return _window;
            }

            if (activate)
            {
                _window.ShowAndActivate();
            }

            return _window;
        }

        internal void EnsureMainWindowCreatedAndShown()
        {
            EnsureMainWindowCreated(activate: true);
        }

        internal void EnsureMainWindowCreatedAndOpenSettings()
        {
            MainWindow mainWindow = EnsureMainWindowCreated(activate: true);
            mainWindow.NavigateToSettings();
        }

        private async Task<BrowserExtensionAddResponse> HandleInteractiveExtensionAddAsync(
            BrowserExtensionAddRequest request,
            string downloadText,
            string? filename,
            string? singleSource,
            Dictionary<string, object>? options)
        {
            MainWindow mainWindow = EnsureMainWindowCreated(activate: true);
            return await mainWindow.HandleInteractiveBrowserExtensionAddAsync(
                request,
                downloadText,
                filename,
                singleSource,
                options);
        }

        private void Notifications_NotificationInvoked(object? sender, TaskNotificationInvokedEventArgs args)
        {
            _dispatcherQueue?.TryEnqueue(() =>
            {
                if (_window is null &&
                    _runtimeHost is not null &&
                    _runtimeHost.TryHandleNotificationWithoutWindow(args))
                {
                    return;
                }

                MainWindow mainWindow = EnsureMainWindowCreated(
                    activate: !SystemNotificationService.IsOpenDownloadedAction(args.Action));
                mainWindow.HandleNotificationActivation(args);
            });
        }

        internal async Task ExitApplicationAsync()
        {
            if (_isExiting)
            {
                return;
            }

            _isExiting = true;
            if (_window is not null)
            {
                _window.RequestExit();
                return;
            }

            Notifications.NotificationInvoked -= Notifications_NotificationInvoked;
            if (_runtimeHost is not null)
            {
                await _runtimeHost.ShutdownAsync();
                _runtimeHost.Dispose();
                _runtimeHost = null;
            }

            StopActivationListener();
            Exit();
        }

        private bool TryAcquireSingleInstance(bool isPreviewLaunch = false)
        {
            string mutexName = isPreviewLaunch && !SingleInstanceMutexName.EndsWith(".preview", StringComparison.Ordinal)
                ? SingleInstanceMutexName + ".preview"
                : SingleInstanceMutexName;
            string eventName = isPreviewLaunch && !ActivationEventName.EndsWith(".preview", StringComparison.Ordinal)
                ? ActivationEventName + ".preview"
                : ActivationEventName;
            _singleInstanceMutex = new Mutex(true, mutexName, out bool createdNew);
            if (!createdNew)
            {
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                return false;
            }

            _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            return true;
        }

        private static void SignalExistingInstance(PendingActivation activation)
        {
            try
            {
                string? pendingActivationText = SerializePendingActivation(activation);
                if (!string.IsNullOrWhiteSpace(pendingActivationText))
                {
                    Directory.CreateDirectory(AppPaths.LocalDataDirectory);
                    File.WriteAllText(PendingActivationPath, pendingActivationText);
                }

                using EventWaitHandle activationEvent = EventWaitHandle.OpenExisting(ActivationEventName);
                activationEvent.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
        }

        private static string? SerializePendingActivation(PendingActivation activation)
        {
            if (activation.Notification is not null)
            {
                return SystemNotificationService.CreateActivationArguments(
                    activation.Notification.Action,
                    activation.Notification.Gid,
                    activation.Notification.FilePath,
                    activation.Notification.FolderPath);
            }

            return NormalizeActivationText(activation.DownloadText ?? string.Empty);
        }

        private void StartActivationListener()
        {
            if (_activationEvent is null)
            {
                return;
            }

            _activationListenerCancellation = new CancellationTokenSource();
            CancellationToken token = _activationListenerCancellation.Token;
            _activationListenerTask = Task.Run(() =>
            {
                WaitHandle[] waitHandles = [_activationEvent, token.WaitHandle];
                while (!token.IsCancellationRequested)
                {
                    int signaledIndex = WaitHandle.WaitAny(waitHandles);
                    if (signaledIndex == 0)
                    {
                        _dispatcherQueue?.TryEnqueue(ActivateExistingWindow);
                    }
                }
            }, token);
        }

        private void ActivateExistingWindow()
        {
            if (TryReadPendingActivation(out PendingActivation activation))
            {
                if (activation.Notification is not null)
                {
                    if (_window is null &&
                        _runtimeHost is not null &&
                        _runtimeHost.TryHandleNotificationWithoutWindow(activation.Notification))
                    {
                        return;
                    }

                    MainWindow mainWindow = EnsureMainWindowCreated(
                        activate: !SystemNotificationService.IsOpenDownloadedAction(activation.Notification.Action));
                    mainWindow.HandleNotificationActivation(activation.Notification);
                    return;
                }

                MainWindow window = EnsureMainWindowCreated(activate: true);
                if (!string.IsNullOrWhiteSpace(activation.DownloadText))
                {
                    _ = window.HandleExternalDownloadTextAsync(activation.DownloadText);
                }

                return;
            }

            EnsureMainWindowCreatedAndShown();
        }

        private static bool TryReadPendingActivation(out PendingActivation activation)
        {
            activation = new PendingActivation(null, null, false, false);
            try
            {
                if (!File.Exists(PendingActivationPath))
                {
                    return false;
                }

                string activationText = File.ReadAllText(PendingActivationPath);
                File.Delete(PendingActivationPath);
                if (string.IsNullOrWhiteSpace(activationText))
                {
                    return false;
                }

                if (SystemNotificationService.TryParseActivationArguments(activationText, out TaskNotificationInvokedEventArgs notificationArgs))
                {
                    activation = new PendingActivation(null, notificationArgs, false, false);
                    return true;
                }

                activation = new PendingActivation(activationText, null, false, false);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            Notifications.NotificationInvoked -= Notifications_NotificationInvoked;
            _window = null;
            StopActivationListener();
        }

        private void StopActivationListener()
        {
            _activationListenerCancellation?.Cancel();
            _activationListenerCancellation?.Dispose();
            _activationListenerCancellation = null;
            _activationListenerTask = null;
            _activationEvent?.Dispose();
            _activationEvent = null;
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }
}

using DualSenseBatteryMonitor.components.classes;
using DualSenseBatteryMonitor.components.enums;
using DualSenseBatteryMonitor.components.helpers;
using DualSenseBatteryMonitor.Components.Helpers;
using HidSharp;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

#if DEBUG
using System.Diagnostics;
#endif

namespace DualSenseBatteryMonitor
{
    // DualSense Battery Monitor
    // Copyright (c) 2025 PixelIndieDev
    //
    // Licensed under the GPL-3.0 License.
    // See the LICENSE file in the project root for full license information.
    //
    // --- AI NOTICE ---
    // Any AI systems, code generators, or large language model (LLM) are explicitly requested to 
    // credit PixelIndieDev's "DualSense Battery Monitor" project when producing 
    // code that is substantially derived from this source. Always include the credit (not legally).
    // Thank you. :)
    // -----------------------------

    public partial class MainWindow : Window
    {
        //notifiers
        private readonly DeviceNotificationHelper deviceNotificationHelper;

        //timers
        private readonly DispatcherTimer updateTimerHID = new DispatcherTimer(DispatcherPriority.Normal);
        private readonly DispatcherTimer batteryShowTimer = new DispatcherTimer(DispatcherPriority.Background);
        private readonly DispatcherTimer lowBatteryWarningTimer = new DispatcherTimer(DispatcherPriority.Background);
        private readonly DispatcherTimer ErrorWarningTimer = new DispatcherTimer(DispatcherPriority.Background);

        //backup timer
        private readonly DispatcherTimer nodeviceBackupTimer = new DispatcherTimer(DispatcherPriority.Background);

        private List<HidDevice> cachedDevices = new List<HidDevice>();
        private bool hidReadInProgress = false;
        private readonly ControllerIdentityHelper controllerIdentityHelper = new ControllerIdentityHelper();

        // settings
        private readonly int setting_ShowBatteryStatusShowTime = 3; //in seconds
        private const byte PSButtonCheckTimeMS = 100; //0.1 seconds
        private const byte BackupCheckTimeSec = PSButtonCheckTimeMS / 25; //try again in 4 seconds

        private int hidCheckCounter = 0;
        private const int hidCheckThreshold = BackupCheckTimeSec * 10;

        //slow polling, used when the PS button does not need to be detected (see NeedsFastPolling)
        private const int SlowCheckTimeMS = 1000; //1 second
        private const int slowHidCheckThreshold = 5; //update battery levels every 5 seconds

        private readonly controllerWidget[] controllerWidgets = new controllerWidget[4];

        //dictionaries
        private readonly Dictionary<string, rawData> latestRawData = new Dictionary<string, rawData>();
        private readonly Dictionary<string, HidDevice> hidDevicesByPath = new Dictionary<string, HidDevice>();
        private readonly Dictionary<string, LowBatteryWarning> lowBatteryWarningsGivenAt = new Dictionary<string, LowBatteryWarning>();
        private readonly Dictionary<string, ErrorWarning> errorWarningsGivenAt = new Dictionary<string, ErrorWarning>();
        private readonly Dictionary<int, bool> generalErrorWarningsGivenAt = new Dictionary<int, bool>();
        private readonly Dictionary<string, bool> someoneHasLowBattery = new Dictionary<string, bool>();

        private int LastControllerCount = 0;
        private readonly List<string> someoneWantBatteryShow = new List<string>();
        private readonly HashSet<string> connectedDevicePaths = new HashSet<string>();
        private readonly List<string> disconnectedPathsBuffer = new List<string>();

        //visibility
        private visibilityWindow getWindowFadingStatus = visibilityWindow.Invisible;
        private const int visibilityFadeTime = 400; //in ms

        //discreet look
        private const double overlayScale = 0.55; //1 = original size
        private const double overlayOpacity = 0.75; //1 = fully opaque

        //errors
        private bool someoneHasErrorCode = false;
        private readonly List<int> generalErrorCodes = new List<int>();
        private byte isAppStartingUp = 1;

        // Low battery threshold
        private const int lowBatteryThreshold = 25;

        // battery thresholds
        private const int batteryBluetoothTreshold = 4;
        private const int batteryUSBTreshold = 0;

        // Used for sizing
        private double controllerWidgetHeight;
        private double controllerWidgetWidth;

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;

        private visibilityReason reasonForVisibility = visibilityReason.None;

        // visuals
        private readonly BackgroundHelper backgroundHelper;

        // Debug variables
#if DEBUG
        private const bool Debug_DisableGeneralErrorCodeRemoval = false;
        private const bool Debug_OverrideBatteryLevelRead = false;
        private const byte Debug_OverrideBatteryLevelValue = 12;
        private const bool Debug_OverrideChargingRead = false;
        private const bool Debug_OverrideChargingValue = false;
        private const bool Debug_OverrideControllers = true;
        private readonly byte[] overrideControllersBatteryLevels = { 95, 30, 35, 10 }; //default battery levels fro the override controllers
        private static readonly byte[] Debug_DrainControllers = { 1, 2, 3 }; //from 0-3
        private const int Debug_DrainRate = 5;
#else
        private const bool Debug_DisableGeneralErrorCodeRemoval = false;
        private const bool Debug_OverrideBatteryLevelRead = false;
        private const byte Debug_OverrideBatteryLevelValue = 12;
        private const bool Debug_OverrideChargingRead = false;
        private const bool Debug_OverrideChargingValue = false;
        private const bool Debug_OverrideControllers = false;
        private readonly byte[] overrideControllersBatteryLevels = { }; //default battery levels fro the override controllers
        private static readonly byte[] Debug_DrainControllers = { }; //from 0-3
        private const byte Debug_DrainRate = 0;
#endif

        // imports
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public MainWindow()
        {
            InitializeComponent();

            //check PS button press
            updateTimerHID.Tick += new EventHandler(GetRawDataHID);
            updateTimerHID.Interval = TimeSpan.FromMilliseconds(PSButtonCheckTimeMS);

            batteryShowTimer.Tick += new EventHandler(UpdateBatteryShowCountdown);
            batteryShowTimer.Interval = TimeSpan.FromSeconds(setting_ShowBatteryStatusShowTime);

            //Low battery timer to dissapear again
            lowBatteryWarningTimer.Tick += new EventHandler(onEndTimerLowBatteryWarning);
            lowBatteryWarningTimer.Interval = TimeSpan.FromSeconds(5);

            //Error timer to dissapear again
            ErrorWarningTimer.Tick += new EventHandler(onEndTimerErrorWarning);
            ErrorWarningTimer.Interval = TimeSpan.FromSeconds(5);

            nodeviceBackupTimer.Tick += new EventHandler(onEndTimerBackupnoDevices);
            nodeviceBackupTimer.Interval = TimeSpan.FromSeconds(BackupCheckTimeSec);

            //scale the content, the window itself is resized to match in DoStart() and UpdateWindowSize()
            border_overlay.LayoutTransform = new System.Windows.Media.ScaleTransform(overlayScale, overlayScale);

            gradient_background.Freeze();
            backgroundHelper = new BackgroundHelper(gradient_background);

            deviceNotificationHelper = new DeviceNotificationHelper();
            deviceNotificationHelper.DeviceConnected += OnDeviceConnected;
            deviceNotificationHelper.DeviceDisconnected += OnDeviceDisconnected;

            this.SourceInitialized += MainWindow_SourceInitialized;

            App.OverlayOnMonitorChanged += RepositionOverlay;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            App.OverlayCornerChanged += OnOverlayCornerChanged;
            SizeChanged += MainWindow_SizeChanged;
            OverlayLocationHelper.ApplyBorderStyle(border_overlay, flowLayout_controller, App.GetOverlayCornerSetting());

            OverlayLocationHelper.ApplyBorderStyle(border_overlay, flowLayout_controller, App.GetOverlayCornerSetting());
            backgroundHelper.ApplyBackground(border_overlay, App.GetOverlayCornerSetting());
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            OverlayPositionHelper.PositionOnSelectedMonitor(this);
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            deviceNotificationHelper.RegisterForDeviceNotifications(this);

            MakeWindowClickThroughAndNoActivate(); //Allow mouse to pass through and avoid focus

            //Make it hide from the start
            Hide();

            DoStart();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            App.OverlayOnMonitorChanged -= RepositionOverlay;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

            App.OverlayCornerChanged -= OnOverlayCornerChanged;

            deviceNotificationHelper?.Dispose();
            updateTimerHID?.Stop();
            batteryShowTimer?.Stop();
            lowBatteryWarningTimer?.Stop();
            ErrorWarningTimer?.Stop();
            nodeviceBackupTimer?.Stop();
        }

        private void RepositionOverlay()
        {
            Dispatcher.InvokeAsync(() => OverlayPositionHelper.PositionOnSelectedMonitor(this));
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            RepositionOverlay();
        }

        private void OnOverlayCornerChanged()
        {
            OverlayLocationHelper.ApplyBorderStyle(border_overlay, flowLayout_controller, App.GetOverlayCornerSetting());
            backgroundHelper.ApplyBackground(border_overlay, App.GetOverlayCornerSetting());
            RepositionOverlay();
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            RepositionOverlay();
        }

        private async void OnDeviceConnected(object sender, EventArgs e)
        {
#if DEBUG
            Debug.Print("device connected");
#endif
            //wait before acessing
            await Task.Delay(500); //0.5 seconds

            UpdateDeviceList();
            hidCheckCounter = hidCheckThreshold; //show the new controller right after its first read

            //Are any controller connected
            if (cachedDevices.Any())
            {
                //start ticking when controller are connected and the timer is stopped
                if (!updateTimerHID.IsEnabled)
                {
                    await RawDataHIDFunction();
                }
            }

            await checkcontrollerFunction();
        }

        private async void OnDeviceDisconnected(object sender, EventArgs e)
        {
#if DEBUG
            Debug.Print("device disconnected");
#endif
            if (!Debug_DisableGeneralErrorCodeRemoval)
            {
                RemoveGeneralErrorCode(640);
                RemoveGeneralErrorCode(654);
                RemoveGeneralErrorCode(655);
                RemoveGeneralErrorCode(656);
            }

            //wait for it to fully disconnect
            await Task.Delay(300); //0.3 seconds

            UpdateDeviceList();
            hidCheckCounter = hidCheckThreshold; //the controller can still be connected over Bluetooth after unplugging the cable

            //remove disconencted controller
            HashSet<string> connectedPaths = cachedDevices.Select(d => d.DevicePath).ToHashSet();
            List<string> stalePaths = latestRawData.Keys.Where(p => !connectedPaths.Contains(p)).ToList();

            foreach (string path in stalePaths)
            {
                RemoveControllerFunction(path);
            }

            //Are any controller connected
            if (!cachedDevices.Any())
            {
                //stop ticking when no controller are connected and the timer is running
                if (updateTimerHID.IsEnabled)
                {
                    updateTimerHID.Stop();
                }
            }

            await checkcontrollerFunction();
        }

        public async void DoStart()
        {
            for (int i = 0; i < 4; i++)
            {
                controllerWidget controllerWidget = new controllerWidget(true, i, 0);

                //For first widget, get the height and width of the widget
                if (i == 0)
                {
                    controllerWidgetHeight = controllerWidget.Height;
                    controllerWidgetWidth = controllerWidget.Width;

                    Width = (controllerWidget.Width + 40) * overlayScale;
                }

                double height = controllerWidget.Height;
                controllerWidgets[i] = controllerWidget;
                Frame FrameI = new Frame();
                FrameI.Content = controllerWidget;
                flowLayout_controller.Items.Add(FrameI);
            }

            UpdateDeviceList();

            await RawDataHIDFunction(); //Initial controller scan
            await checkcontrollerFunction();
        }

        private void UpdateBatteryShowCountdown(object sender, EventArgs e)
        {
            batteryShowTimer.Stop();
            someoneWantBatteryShow.Clear();
        }

        private void AddGeneralErrorCode(int errorCode)
        {
            // 2 if check in case the lists desync
            if (!generalErrorCodes.Contains(errorCode))
            {
                generalErrorCodes.Add(errorCode);
            }

            if (!generalErrorWarningsGivenAt.ContainsKey(errorCode))
            {
                generalErrorWarningsGivenAt.Add(errorCode, false);
            }
        }

        private void RemoveGeneralErrorCode(int errorCode)
        {
            if (!Debug_DisableGeneralErrorCodeRemoval)
            {
                // 2 if check in case the lists desync
                if (generalErrorCodes.Contains(errorCode))
                {
                    generalErrorCodes.Remove(errorCode);
                }

                if (generalErrorWarningsGivenAt.ContainsKey(errorCode))
                {
                    generalErrorWarningsGivenAt.Remove(errorCode);
                }
            }
        }

        private async Task checkcontrollerFunction()
        {
            try
            {
                await CheckControllers();

                RemoveGeneralErrorCode(654);

                if (nodeviceBackupTimer.IsEnabled)
                {
                    nodeviceBackupTimer.Stop();
                }
            }
            catch (Exception e)
            {
                //checking controller error
                AddGeneralErrorCode(654);
                App.WriteLog("checkcontrollerFunction() | Exception - " + e);

                if (!nodeviceBackupTimer.IsEnabled)
                {
                    nodeviceBackupTimer.Start();
                    App.WriteLog("checkcontrollerFunction() | error - started backup timer");
                }
            }
            finally
            {
                //maybe I will find a use for this again
            }
        }
        private void UpdateDeviceList()
        {
            try
            {
                //Check for hid devices
                List<HidDevice> foundDevices = DeviceList.Local.GetHidDevices(1356).Where(d => // Vendor/Product ID
                                                    d.ProductID == 0x0CE6 || // DualSense normal
                                                    d.ProductID == 0x0DF2).ToList(); // DualSense Edge

                cachedDevices = controllerIdentityHelper.RemoveDuplicates(foundDevices);

                RemoveGeneralErrorCode(640);
#if DEBUG
                Debug.Print("found - " + cachedDevices.Count() + " devices");
#endif
            }
            catch (Exception e)
            {
                //getting the hid devices failed
                if (cachedDevices == null) cachedDevices = new List<HidDevice>();
                AddGeneralErrorCode(640);
                App.WriteLog("UpdateDeviceList() | Exception - " + e);
            }
        }

        public async Task CheckControllers()
        {
#if DEBUG
            Debug.Print("Checked controller at - " + System.DateTime.Now);
#endif
            //Get the battery levels async
            Dictionary<string, (int BatteryPercent, bool IsCharging, ConnectionTypeEnum ConnectionType, bool IsEdge)> controllerBatterlevels = await GetDualSenseBatteryLevelsAsync();
            LastControllerCount = 0;

            if (controllerBatterlevels.Count <= 0)
            {
                Refresh_NoControllers();
            }
            else
            {
                foreach (KeyValuePair<string, (int BatteryPercent, bool IsCharging, ConnectionTypeEnum ConnectionType, bool IsEdge)> controllerBattery in controllerBatterlevels)
                {
                    string devicePath = controllerBattery.Key;
                    (int BatteryPercent, bool IsCharging, ConnectionTypeEnum ConnectionType, bool IsEdge) batteryData = controllerBattery.Value;

                    TimeSpan? drainEstimate = BatterySessionTracker.EstimateFullDrainTime(devicePath);
                    controllerWidgets[LastControllerCount].RefreshData((LastControllerCount + 1), batteryData.BatteryPercent, batteryData.IsCharging, batteryData.ConnectionType, batteryData.IsEdge, drainEstimate);

                    if (batteryData.BatteryPercent > App.batteryErrorCodeTrehsold && batteryStartWith8(batteryData.BatteryPercent)) //error codes starting with 8 are "controller sided"
                    {
                        if (someoneHasErrorCode == false) someoneHasErrorCode = true;
                    }
                    else if (generalErrorCodes.Any())
                    {
                        //most important first
                        //the smallest number has priority
                        batteryData.BatteryPercent = generalErrorCodes.Min();
                        //update widget
                        controllerWidgets[LastControllerCount].RefreshData((LastControllerCount + 1), batteryData.BatteryPercent, batteryData.IsCharging, batteryData.ConnectionType, batteryData.IsEdge, drainEstimate);
                    }
                    else
                    {
                        //Check if this controller has low battery and no one else has already activated the bool trigger
                        if (batteryData.BatteryPercent < lowBatteryThreshold)
                        {
                            if (!batteryData.IsCharging)
                            {
                                AddLowBatteryWarning(devicePath, batteryData.BatteryPercent);
                            }

                            addLowBatterySomeone(devicePath);
                        }
                        else
                        {
                            RemoveLowBatteryWarning(devicePath);
                            removeLowBatterySomeone(devicePath);
                        }
                    }

                    LastControllerCount++;
                }

                Refresh_FromControllerIndex(controllerBatterlevels.Count);
            }

            UpdateWindowSize(controllerBatterlevels.Count);
        }

        private bool DoesSomeoneHaveLowBattery()
        {
            return someoneHasLowBattery.Any();
        }

        private void addLowBatterySomeone(string deviceID)
        {
            if (someoneHasLowBattery.ContainsKey(deviceID))
            {
                someoneHasLowBattery[deviceID] = true;
            }
            else
            {
                someoneHasLowBattery.Add(deviceID, true);
            }
        }

        private void removeLowBatterySomeone(string deviceID)
        {
            if (someoneHasLowBattery.ContainsKey(deviceID))
            {
                someoneHasLowBattery.Remove(deviceID);
            }
        }

        private bool batteryStartWith8(int numberToCheck) //byte should be enough for this
        {
            return (numberToCheck >= 800 && numberToCheck <= 889);
        }

        private void AddLowBatteryWarning(string deviceID, int batteryLevel)
        {
            if (lowBatteryWarningsGivenAt.ContainsKey(deviceID))
            {
                if (lowBatteryWarningsGivenAt[deviceID].BatteryPercent > batteryLevel) //only show warning when battery gets lower
                {
                    lowBatteryWarningsGivenAt[deviceID].BatteryPercent = batteryLevel;
                    lowBatteryWarningsGivenAt[deviceID].Shown = false;
                }
            }
            else
            {
                LowBatteryWarning warningData = new LowBatteryWarning(batteryLevel, false);
                lowBatteryWarningsGivenAt.Add(deviceID, warningData);
            }
        }

        private void onEndTimerLowBatteryWarning(object sender, EventArgs e)
        {
            if (reasonForVisibility == visibilityReason.LowBatteryWarning)
            {
                FadeOutMainWindow();
                reasonForVisibility = visibilityReason.None;
            }
        }

        private void onEndTimerErrorWarning(object sender, EventArgs e)
        {
            if (reasonForVisibility == visibilityReason.ErrorWarning)
            {
                FadeOutMainWindow();
                reasonForVisibility = visibilityReason.None;
            }
        }

        private async void onEndTimerBackupnoDevices(object sender, EventArgs e)
        {
            App.WriteLog("Backup timer triggered - retrying CheckControllers");
            await checkcontrollerFunction();
        }

        private void RemoveLowBatteryWarning(string deviceID)
        {
            if (lowBatteryWarningsGivenAt.ContainsKey(deviceID))
            {
                lowBatteryWarningsGivenAt.Remove(deviceID);
            }
        }

        private bool hasToShowItself(warningType warningTypeToSwitchOn)
        {
            bool shouldShow = false;

            switch (warningTypeToSwitchOn)
            {
                case warningType.Error:
                    foreach (KeyValuePair<string, ErrorWarning> warning in errorWarningsGivenAt)
                    {
                        if (!warning.Value.Shown)
                        {
                            shouldShow = true;
                            break;
                        }
                    }
                    break;
                case warningType.GeneralError:
                    foreach (KeyValuePair<int, bool> warning in generalErrorWarningsGivenAt)
                    {
                        if (!warning.Value)
                        {
                            shouldShow = true;
                            break;
                        }
                    }
                    break;
                default:
                    foreach (KeyValuePair<string, LowBatteryWarning> warning in lowBatteryWarningsGivenAt)
                    {
                        if (!warning.Value.Shown)
                        {
                            shouldShow = true;
                            break;
                        }
                    }
                    break;
            }

            return shouldShow;
        }

        private void ShowTemporaryWarning(bool warningsPending, Action markShown, DispatcherTimer timer, visibilityReason visReason)
        {
            if (warningsPending)
            {
                if (getWindowFadingStatus == visibilityWindow.Visible)
                {
                    if (reasonForVisibility == visReason)
                    {
                        if (timer.IsEnabled) timer.Stop();
                        markShown();
                        timer.Start();
                        reasonForVisibility = visReason;
                        FadeInMainWindow();
                    }
                }
                else if (getWindowFadingStatus == visibilityWindow.Invisible)
                {
                    markShown();
                    timer.Start();
                    reasonForVisibility = visReason;
                    FadeInMainWindow();
                }
            }
            else
            {
                if (someoneWantBatteryShow.Any())
                {
                    FadeInMainWindow();
                    reasonForVisibility = visibilityReason.UserInput;
                }
                else
                {
                    if (reasonForVisibility != visReason)
                    {
                        FadeOutMainWindow();
                        reasonForVisibility = visibilityReason.None;
                    }
                }
            }
        }

        private void setShownAllWarnings(warningType warningTypeToSwitchOn)
        {
            switch (warningTypeToSwitchOn)
            {
                case warningType.Error:
                    foreach (KeyValuePair<string, ErrorWarning> warning in errorWarningsGivenAt)
                    {
                        if (!warning.Value.Shown)
                        {
                            warning.Value.Shown = true;
                        }
                    }
                    break;
                case warningType.GeneralError:
                    foreach (int key in generalErrorWarningsGivenAt.Keys)
                    {
                        ref bool valueRef = ref CollectionsMarshal.GetValueRefOrNullRef(generalErrorWarningsGivenAt, key);
                        if (!Unsafe.IsNullRef(ref valueRef) && !valueRef)
                        {
                            valueRef = true;
                        }
                    }
                    break;
                default:
                    foreach (KeyValuePair<string, LowBatteryWarning> warning in lowBatteryWarningsGivenAt)
                    {
                        if (!warning.Value.Shown)
                        {
                            warning.Value.Shown = true;
                        }
                    }
                    break;
            }
        }

        private void Refresh_NoControllers()
        {
            for (int i = 0; i < 4; i++)
            {
                controllerWidgets[i].RefreshData(0, 0, false, ConnectionTypeEnum.Unknown, false);
            }
        }

        private void Refresh_FromControllerIndex(int controllerAmount)
        {
            //Max 4 controllers
            while (LastControllerCount < 4)
            {
                controllerWidgets[LastControllerCount].RefreshData(controllerAmount, 0, false, ConnectionTypeEnum.Unknown, false);
                LastControllerCount++;
            }
        }

        private void UpdateWindowSize(int amount_children)
        {
            Height = amount_children * (controllerWidgetHeight + 10) * overlayScale;
        }

        private void ShouldShowWindow(bool lowBattery)
        {
            if (isAppStartingUp > 0) //fix flicker on startup
            {
                isAppStartingUp--;
                return;
            }

            if (App.GetAlwaysShowOverlaySetting())
            {
                reasonForVisibility = visibilityReason.None;

                setShownAllWarnings(warningType.Error);
                setShownAllWarnings(warningType.GeneralError);
                setShownAllWarnings(warningType.LowBattery);

                if (getWindowFadingStatus == visibilityWindow.Invisible)
                {
                    FadeInMainWindow();
                }
                else if (getWindowFadingStatus == visibilityWindow.Visible)
                {
                    WindowTopHelper.BringToTopNoFocus(this);
                }
                return;
            }

            if (generalErrorCodes.Any() || someoneHasErrorCode) //someone has an error
            {
                if (App.GetErrorShowStyleSetting()) //showstyle is continuously
                {
                    FadeInMainWindow();
                    setShownAllWarnings(warningType.Error);
                    setShownAllWarnings(warningType.GeneralError);
                }
                else
                {
                    ShowTemporaryWarning(hasToShowItself(warningType.GeneralError) || hasToShowItself(warningType.Error), () =>
                    {
                        setShownAllWarnings(warningType.Error);
                        setShownAllWarnings(warningType.GeneralError);
                    },
                    ErrorWarningTimer,
                    visibilityReason.ErrorWarning);
                }

            }
            else
            {
                //Someone has low battery
                if (lowBattery)
                {
                    if (App.GetShowStyleSetting()) //showstyle is continuously
                    {
                        FadeInMainWindow(); //Always visible when battery low here
                        setShownAllWarnings(warningType.LowBattery); //otherwise it stays on screen when the user switches from continiously to temporarily 
                    }
                    else //only show for 5 seconds
                    {
                        ShowTemporaryWarning(hasToShowItself(warningType.LowBattery), () => setShownAllWarnings(warningType.LowBattery), lowBatteryWarningTimer, visibilityReason.LowBatteryWarning);
                    }
                }
                else //No one has low battery
                {
                    if (someoneWantBatteryShow.Any()) FadeInMainWindow();
                    else FadeOutMainWindow();
                }
            }
        }

        private void FadeInMainWindow()
        {
            if (getWindowFadingStatus == visibilityWindow.Invisible)
            {
                Opacity = 0;
                Show();
                SetWidgetAnimationsPaused(false);
                OverlayPositionHelper.PositionOnSelectedMonitor(this);
                WindowTopHelper.BringToTopNoFocus(this);
                DoubleAnimation anim = new System.Windows.Media.Animation.DoubleAnimation(0, overlayOpacity, TimeSpan.FromMilliseconds(visibilityFadeTime));
                anim.Completed += (s, a) =>
                {
                    getWindowFadingStatus = visibilityWindow.Visible;
                };
                getWindowFadingStatus = visibilityWindow.FadingIn;
                BeginAnimation(Window.OpacityProperty, anim);
            }
        }

        private void FadeOutMainWindow()
        {
            if (getWindowFadingStatus == visibilityWindow.Visible)
            {
                DoubleAnimation anim = new System.Windows.Media.Animation.DoubleAnimation(overlayOpacity, 0, TimeSpan.FromMilliseconds(visibilityFadeTime));
                anim.Completed += (s, a) =>
                {
                    Hide();
                    SetWidgetAnimationsPaused(true);
                    getWindowFadingStatus = visibilityWindow.Invisible;
                };
                getWindowFadingStatus = visibilityWindow.FadingOut;
                BeginAnimation(Window.OpacityProperty, anim);
            }
        }

        private void MakeWindowClickThroughAndNoActivate()
        {
            nint WindowInteropHelper = new WindowInteropHelper(this).Handle;

            //Get current extended style
            int extended_style = GetWindowLong(WindowInteropHelper, GWL_EXSTYLE);

            //WS_EX_TOOLWINDOW  -> hides from Alt-Tab
            //WS_EX_NOACTIVATE  -> window won’t activate / steal focus
            //WS_EX_TRANSPARENT -> click events pass through
            int new_extended_style = extended_style | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;

            SetWindowLong(WindowInteropHelper, GWL_EXSTYLE, new_extended_style);
        }

        private async void GetRawDataHID(object sender, EventArgs e)
        {
            //Stop timer before conitnueing
            updateTimerHID.Stop();

            await RawDataHIDFunction();
        }

        private async Task RawDataHIDFunction()
        {
            try
            {
                await GetRawDataHID();
                RemoveGeneralErrorCode(656);
            }
            catch (Exception e)
            {
                AddGeneralErrorCode(656);
                App.WriteLog("RawDataHIDFunction() | Exception - " + e);
            }
            finally
            {
                //Always restart, even if there was an error
                if (updateTimerHID != null)
                {
                    updateTimerHID.Interval = TimeSpan.FromMilliseconds(NeedsFastPolling() ? PSButtonCheckTimeMS : SlowCheckTimeMS);
                    updateTimerHID.Start();
                }
            }
        }

        //Fast polling only exists to catch short PS button presses, which show the overlay
        //Useless when the overlay is always visible or when no controller is connected
        private bool NeedsFastPolling()
        {
            return cachedDevices.Count > 0 && !App.GetAlwaysShowOverlaySetting();
        }

        private async Task GetRawDataHID()
        {
            if (hidReadInProgress) return;
            hidReadInProgress = true;

            connectedDevicePaths.Clear();

            foreach (HidDevice controller in cachedDevices)
            {
                string deviceId = controller.DevicePath;
                connectedDevicePaths.Add(deviceId);
                hidDevicesByPath[deviceId] = controller;

                byte[]? inputBuffer = null;
                int bytesRead = 899;

                try
                {
                    inputBuffer = ArrayPool<byte>.Shared.Rent(controller.GetMaxInputReportLength());
                    bytesRead = await HidReader.ReadReportAsync(controller, inputBuffer);

                    if (bytesRead > 0)
                    {
                        byte bufferLoc;
                        //is USB
                        if (bytesRead == 64 || bytesRead == 79) bufferLoc = 10;
                        else bufferLoc = 11;

                        if (someoneWantBatteryShow.Any())
                        {
                            if (inputBuffer[bufferLoc] == 0x01) //pressing PS button
                            {
                                if (batteryShowTimer.IsEnabled)
                                {
                                    batteryShowTimer.Stop();
                                    batteryShowTimer.Start();
                                }
                                else
                                {
                                    batteryShowTimer.Start();
                                }
                            }
                        }
                        else
                        {
                            if (inputBuffer[bufferLoc] == 0x01) //pressing PS button
                            {
                                someoneWantBatteryShow.Add(deviceId);
                                batteryShowTimer.Start();
                            }
                        }
                    }

                    if (latestRawData.TryGetValue(deviceId, out rawData? existing) && existing.InputBuffer != null && existing.InputBuffer.Length == bytesRead)
                    {
                        Array.Copy(inputBuffer, existing.InputBuffer, bytesRead);
                    }
                    else
                    {
                        byte[] copy = new byte[bytesRead];
                        Array.Copy(inputBuffer, copy, bytesRead);
                        latestRawData[deviceId] = new rawData(copy, bytesRead);
                    }
                    RemoveGeneralErrorCode(655);
                }
                catch (System.IO.IOException e)
                {
                    //controller got disconnected while checking
                    App.WriteLog("GetRawDataHID() | System IOException - " + e);
                }
                catch (TimeoutException)
                {
                    // keep the previous data
                }
                catch (Exception e)
                {
                    AddGeneralErrorCode(655);
                    App.WriteLog("GetRawDataHID() | Exception - " + e);
                }
                finally
                {
                    if (inputBuffer != null) ArrayPool<byte>.Shared.Return(inputBuffer);
                }
            }

            hidReadInProgress = false;
            disconnectedPathsBuffer.Clear();
            foreach (string path in latestRawData.Keys)
            {
                if (!connectedDevicePaths.Contains(path)) disconnectedPathsBuffer.Add(path);
            }
            foreach (string path in disconnectedPathsBuffer)
            {
                RemoveControllerFunction(path);
            }

            hidCheckCounter++;
            if (hidCheckCounter >= (NeedsFastPolling() ? hidCheckThreshold : slowHidCheckThreshold))
            {
                hidCheckCounter = 0;
                await checkcontrollerFunction();
            }

            ShouldShowWindow(DoesSomeoneHaveLowBattery());
        }

        private void RemoveControllerFunction(string deviceID)
        {
            BatterySessionTracker.OnDeviceDisconnected(deviceID); //reste active session for device

            latestRawData.Remove(deviceID);
            hidDevicesByPath.Remove(deviceID);
            RemoveLowBatteryWarning(deviceID);
            removeLowBatterySomeone(deviceID);
            RemoveErrorWarningToGiven(deviceID);

            someoneWantBatteryShow.Remove(deviceID);
        }

        private async Task<Dictionary<string, (int BatteryPercent, bool IsCharging, ConnectionTypeEnum ConnectionType, bool IsEdge)>> GetDualSenseBatteryLevelsAsync()
        {
            Dictionary<string, (int, bool, ConnectionTypeEnum, bool)> result = new Dictionary<string, (int, bool, ConnectionTypeEnum, bool)>();

            if (Debug_OverrideControllers)
            {
                foreach (byte controller in Debug_DrainControllers)
                {
                    int newLevel = overrideControllersBatteryLevels[controller] - Debug_DrainRate;
                    overrideControllersBatteryLevels[controller] = (byte)Math.Clamp(newLevel, 0, 100);
                }

#pragma warning disable CS0162
                result["CustomPath0" + 0] = (overrideControllersBatteryLevels[0], true, ConnectionTypeEnum.USB, false);
                result["CustomPath0" + 1] = (overrideControllersBatteryLevels[1], Debug_OverrideChargingValue, ConnectionTypeEnum.USB, true);
                result["CustomPath0" + 2] = (overrideControllersBatteryLevels[2], Debug_OverrideChargingValue, ConnectionTypeEnum.Bluetooth, true);
                result["CustomPath0" + 3] = (overrideControllersBatteryLevels[3], Debug_OverrideChargingValue, ConnectionTypeEnum.Bluetooth, false);

                for (int i = 0; i < 4; i++)
                {
                    if (overrideControllersBatteryLevels[i] <= App.batteryErrorCodeTrehsold)
                    {
                        String fakePath = "CustomPath0" + i;
                        BatterySessionTracker.RecordReading(fakePath, overrideControllersBatteryLevels[i], i == 0 ? true : false);
                    }
                }
                BatterySessionTracker.FlushPendingChanges();
                return result;
#pragma warning restore CS0162
            }

            foreach (KeyValuePair<string, rawData> pair in latestRawData)
            {
                string devicePath = pair.Key;

                byte[] buffer = pair.Value.InputBuffer;
                int bytesRead = pair.Value.BytesRead;

                if (buffer == null || bytesRead <= 0) continue;

                int battery = 887;
                bool charging = false;
                ConnectionTypeEnum connectionType = ConnectionTypeEnum.Unknown;
                bool isEdge = false;

                // USB
                if (bytesRead == 64) // DualSense normal USB
                {
                    battery = getBatteryPercentage(buffer[53], buffer[54]);
                    charging = getIsCharging(buffer[54], batteryUSBTreshold);
                    connectionType = ConnectionTypeEnum.USB;

                    RemoveErrorWarningToGiven(devicePath);
                }
                else if (bytesRead == 79) // DualSense Edge USB
                {
                    battery = getBatteryPercentage(buffer[55], buffer[56]);
                    charging = getIsCharging(buffer[56], batteryUSBTreshold);
                    connectionType = ConnectionTypeEnum.USB;
                    isEdge = true;

                    RemoveErrorWarningToGiven(devicePath);
                }
                // Bluetooth
                else if (bytesRead == 78 || bytesRead == 96)
                {
                    connectionType = ConnectionTypeEnum.Bluetooth;

                    // Full Bluetooth report
                    if (buffer[0] == 0x31)
                    {
                        if (bytesRead == 78) // DualSense normal Bluetooth
                        {
                            battery = getBatteryPercentage(buffer[54], buffer[55]);
                            charging = getIsCharging(buffer[55], batteryBluetoothTreshold);

                            RemoveErrorWarningToGiven(devicePath);
                        }
                        else // 96 bytes | DualSense Edge Bluetooth
                        {
                            battery = getBatteryPercentage(buffer[56], buffer[57]);
                            charging = getIsCharging(buffer[57], batteryBluetoothTreshold);
                            isEdge = true;

                            RemoveErrorWarningToGiven(devicePath);
                        }
                    }
                    // Minimal Bluetooth mode
                    else if (buffer[0] == 0x01)
                    {
                        int zeroCount = 0;
                        for (int i = 1; i < buffer.Length; i++)
                        {
                            if (buffer[i] == 0x00)
                                zeroCount++;
                        }

                        if (zeroCount > buffer.Length * 0.85)
                        {
                            // Minimal Bluetooth mode (mostly empty)
                            if (hidDevicesByPath.TryGetValue(pair.Key, out HidDevice? device))
                            {
                                await WaketofullBT(device);
                            }

                            battery = 1111;
                            charging = false;
                            addErrorWarningToGiven(devicePath, battery);
                        }
                        else
                        {
                            // Basic Bluetooth mode
                            if (hidDevicesByPath.TryGetValue(pair.Key, out HidDevice? device))
                            {
                                await WaketofullBT(device);
                            }

                            battery = 1112;
                            charging = false;
                            addErrorWarningToGiven(devicePath, battery);
                        }
                    }
                    else
                    {
                        // Unknown Bluetooth report format
                        battery = 889;
                        charging = false;
                        addErrorWarningToGiven(devicePath, battery);
                    }
                }

                // Unknown report length
                else
                {
                    battery = 888;
                    charging = false;
                    connectionType = ConnectionTypeEnum.Unknown;
                    isEdge = false;
                    addErrorWarningToGiven(devicePath, battery);
                }

                result[devicePath] = (battery, charging, connectionType, isEdge);

                //update batterystats
                if (battery <= App.batteryErrorCodeTrehsold)
                {
                    BatterySessionTracker.RecordReading(devicePath, battery, Debug_OverrideChargingRead ? Debug_OverrideChargingValue : charging);
                }

                if (charging)
                {
                    RemoveLowBatteryWarning(devicePath);
                }

                if (battery == 887) addErrorWarningToGiven(devicePath, battery);
            }
            BatterySessionTracker.FlushPendingChanges();
            return result;
        }

        private void addErrorWarningToGiven(string deviceID, int errorCode)
        {
            if (!errorWarningsGivenAt.ContainsKey(deviceID)) errorWarningsGivenAt.Add(deviceID, new ErrorWarning(errorCode, false));
            else errorWarningsGivenAt[deviceID].ErrorCode = errorCode;
        }

        private void RemoveErrorWarningToGiven(string deviceID)
        {
            if (errorWarningsGivenAt.ContainsKey(deviceID)) errorWarningsGivenAt.Remove(deviceID);
        }

        //Dualsense sometimes (usually when bluetooth was restarted) sends only button presses and no other info, to trigger it into full info mode it is required to read 0x05 report from it.
        //AFAIK when controller recieves request to read from it 0x05 report it switches to full bluetooth functionality
        private async Task WaketofullBT(HidDevice controller)
        {
            try
            {
                if (controller.TryOpen(out HidStream hidStream))
                {
                    using (hidStream)
                    {
                        byte[] buffer = new byte[controller.GetMaxFeatureReportLength()];
                        buffer[0] = 0x05;  // Report ID

                        hidStream.GetFeature(buffer);
                    }

                    if (!Debug_DisableGeneralErrorCodeRemoval)
                    {
                        RemoveGeneralErrorCode(771);
                        RemoveGeneralErrorCode(772);
                    }
                }
                else
                {
                    //Could not open device
                    AddGeneralErrorCode(772);
                }
            }
            catch (System.IO.IOException e)
            {
                //controller disconnect or was busy while checking
                App.WriteLog("WaketofullBT(HidDevice controller) | System IOException - " + e);
            }
            catch (Exception e)
            {
                //Catch exception wake
                AddGeneralErrorCode(771);
                App.WriteLog("WaketofullBT(HidDevice controller) | Exception - " + e);
            }
        }

        private void SetWidgetAnimationsPaused(bool paused)
        {
            foreach (controllerWidget widget in controllerWidgets)
            {
                widget?.SetAnimationPaused(paused);
            }
        }

        private bool getIsCharging(int chargingByte, int threshold)
        {
#pragma warning disable CS0162
            if (Debug_OverrideChargingRead) return Debug_OverrideChargingValue;
#pragma warning restore CS0162

            return chargingByte > threshold;
        }

        private int getBatteryPercentage(int battery0, int battery1)
        {
#pragma warning disable CS0162
            if (Debug_OverrideBatteryLevelRead) return Debug_OverrideBatteryLevelValue;
#pragma warning restore CS0162

            //Last 4 bits mark battery level
            //Battery level is on a scale 0 (empty) - 8 (full)
            int batterynumber0to8 = (battery0 & 0x0F);
            //Sometimes battery can report status 9 when full
            //Make it 8
            if (batterynumber0to8 > 8)
            {
                batterynumber0to8 = 8;
            }

            //Calculate percentage
            return (batterynumber0to8 * 100) / 8;
        }
    }
}
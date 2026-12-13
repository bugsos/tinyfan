using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TinyFan
{
    public enum ServiceInstallState
    {
        NotInstalled,
        Stopped,
        Running,
        Pending
    }

    /// <summary>
    /// Fast, zero-subprocess Win32 Service Control Manager wrapper for TinyFanService.
    /// QueryState() takes &lt;0.5ms and requires no elevation.
    /// </summary>
    public static class ServiceManager
    {
        public const string ServiceName = "TinyFanService";
        public const string DisplayName = "TinyFan 风扇与灯效控制服务";
        public const string Description = "开机自动应用并持续维护 TinyFan 主板风扇曲线与全机 RGB 灯效，提供极速后台硬件连接。";
        public const string DefaultPipeName = "TinyFanService_v1";

        const uint SC_MANAGER_CONNECT = 0x0001;
        const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
        const uint SERVICE_QUERY_CONFIG = 0x0001;
        const uint SERVICE_CHANGE_CONFIG = 0x0002;
        const uint SERVICE_QUERY_STATUS = 0x0004;
        const uint SERVICE_START = 0x0010;
        const uint SERVICE_STOP = 0x0020;
        const uint SERVICE_ALL_ACCESS = 0xF01FF;
        const uint DELETE = 0x00010000;

        const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        const uint SERVICE_AUTO_START = 0x00000002;
        const uint SERVICE_ERROR_NORMAL = 0x00000001;
        const uint SERVICE_NO_CHANGE = 0xFFFFFFFF;
        const uint SERVICE_CONTROL_STOP = 0x00000001;
        const uint SERVICE_CONFIG_DESCRIPTION = 1;
        const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;

        const uint SERVICE_STOPPED = 1;
        const uint SERVICE_START_PENDING = 2;
        const uint SERVICE_STOP_PENDING = 3;
        const uint SERVICE_RUNNING = 4;

        const uint SC_ACTION_RESTART = 1;

        [StructLayout(LayoutKind.Sequential)]
        struct SERVICE_STATUS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SERVICE_DESCRIPTION
        {
            public string lpDescription;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SC_ACTION
        {
            public uint Type;
            public uint Delay;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SERVICE_FAILURE_ACTIONS
        {
            public uint dwResetPeriod;
            public string lpRebootMsg;
            public string lpCommand;
            public uint cActions;
            public IntPtr lpsaActions;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct QUERY_SERVICE_CONFIG
        {
            public uint dwServiceType;
            public uint dwStartType;
            public uint dwErrorControl;
            public string lpBinaryPathName;
            public string lpLoadOrderGroup;
            public uint dwTagId;
            public string lpDependencies;
            public string lpServiceStartName;
            public string lpDisplayName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenSCManager(string machine, string db, uint access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenService(IntPtr scm, string name, uint access);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateService(
            IntPtr scm, string name, string displayName, uint access,
            uint serviceType, uint startType, uint errorControl,
            string binaryPath, string loadOrderGroup, IntPtr tagId,
            string dependencies, string startName, string password);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ChangeServiceConfig(
            IntPtr svc, uint serviceType, uint startType, uint errorControl,
            string binaryPath, string loadOrderGroup, IntPtr tagId,
            string dependencies, string startName, string password, string displayName);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ChangeServiceConfig2(IntPtr svc, uint infoLevel, IntPtr info);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryServiceConfig(IntPtr svc, IntPtr buf, uint bufSize, out uint bytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool QueryServiceStatus(IntPtr svc, out SERVICE_STATUS status);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool StartService(IntPtr svc, uint numArgs, IntPtr args);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool ControlService(IntPtr svc, uint control, out SERVICE_STATUS status);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DeleteService(IntPtr svc);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CloseServiceHandle(IntPtr handle);

        public static ServiceInstallState QueryState()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return ServiceInstallState.NotInstalled;
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero) return ServiceInstallState.NotInstalled;
                try
                {
                    SERVICE_STATUS st;
                    if (!QueryServiceStatus(svc, out st)) return ServiceInstallState.Stopped;
                    if (st.dwCurrentState == SERVICE_RUNNING) return ServiceInstallState.Running;
                    if (st.dwCurrentState == SERVICE_STOPPED) return ServiceInstallState.Stopped;
                    return ServiceInstallState.Pending;
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static string GetInstalledBinaryPath()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return null;
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_QUERY_CONFIG);
                if (svc == IntPtr.Zero) return null;
                try
                {
                    uint needed;
                    QueryServiceConfig(svc, IntPtr.Zero, 0, out needed);
                    if (needed == 0) return null;
                    IntPtr buf = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        if (!QueryServiceConfig(svc, buf, needed, out needed)) return null;
                        var cfg = (QUERY_SERVICE_CONFIG)Marshal.PtrToStructure(buf, typeof(QUERY_SERVICE_CONFIG));
                        return cfg.lpBinaryPathName;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        static void ConfigureMetadata(IntPtr svc)
        {
            try
            {
                var desc = new SERVICE_DESCRIPTION { lpDescription = Description };
                IntPtr pDesc = Marshal.AllocHGlobal(Marshal.SizeOf(desc));
                try
                {
                    Marshal.StructureToPtr(desc, pDesc, false);
                    ChangeServiceConfig2(svc, SERVICE_CONFIG_DESCRIPTION, pDesc);
                }
                finally { Marshal.FreeHGlobal(pDesc); }
            }
            catch { }

            try
            {
                var actions = new[]
                {
                    new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 5000 },
                    new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 15000 },
                    new SC_ACTION { Type = SC_ACTION_RESTART, Delay = 30000 }
                };
                int actSz = Marshal.SizeOf(typeof(SC_ACTION));
                IntPtr pAct = Marshal.AllocHGlobal(actSz * actions.Length);
                IntPtr pFa = IntPtr.Zero;
                try
                {
                    for (int i = 0; i < actions.Length; i++)
                        Marshal.StructureToPtr(actions[i], new IntPtr(pAct.ToInt64() + i * actSz), false);
                    var fa = new SERVICE_FAILURE_ACTIONS
                    {
                        dwResetPeriod = 86400,
                        cActions = (uint)actions.Length,
                        lpsaActions = pAct
                    };
                    pFa = Marshal.AllocHGlobal(Marshal.SizeOf(fa));
                    Marshal.StructureToPtr(fa, pFa, false);
                    ChangeServiceConfig2(svc, SERVICE_CONFIG_FAILURE_ACTIONS, pFa);
                }
                finally
                {
                    if (pFa != IntPtr.Zero) Marshal.FreeHGlobal(pFa);
                    Marshal.FreeHGlobal(pAct);
                }
            }
            catch { }
        }

        static bool WaitForState(IntPtr svc, uint targetState, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                SERVICE_STATUS st;
                if (QueryServiceStatus(svc, out st) && st.dwCurrentState == targetState)
                    return true;
                Thread.Sleep(80);
            }
            SERVICE_STATUS finalSt;
            return QueryServiceStatus(svc, out finalSt) && finalSt.dwCurrentState == targetState;
        }

        static void StopHandle(IntPtr svc, int timeoutMs)
        {
            SERVICE_STATUS st;
            if (!QueryServiceStatus(svc, out st) || st.dwCurrentState == SERVICE_STOPPED) return;
            if (st.dwCurrentState != SERVICE_STOP_PENDING)
                ControlService(svc, SERVICE_CONTROL_STOP, out st);
            WaitForState(svc, SERVICE_STOPPED, timeoutMs);
        }

        public static void InstallAndStart(string exePath)
        {
            PlatformHelper.RemoveLegacyScheduledTasks();
            string binPath = string.Format("\"{0}\" --service", exePath);

            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
            if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 Windows 服务管理器（需管理员权限）");
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_ALL_ACCESS);
                if (svc == IntPtr.Zero)
                {
                    svc = CreateService(scm, ServiceName, DisplayName, SERVICE_ALL_ACCESS,
                        SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                        binPath, null, IntPtr.Zero, null, null, null);
                    if (svc == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "创建 Windows 服务失败");
                }
                else
                {
                    string existing = GetInstalledBinaryPath();
                    if (!string.Equals(existing, binPath, StringComparison.OrdinalIgnoreCase))
                    {
                        StopHandle(svc, 8000);
                        if (!ChangeServiceConfig(svc, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL,
                            binPath, null, IntPtr.Zero, null, null, null, DisplayName))
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "更新服务路径失败");
                    }
                    else
                    {
                        ChangeServiceConfig(svc, SERVICE_NO_CHANGE, SERVICE_AUTO_START, SERVICE_NO_CHANGE,
                            null, null, IntPtr.Zero, null, null, null, null);
                    }
                }

                try
                {
                    ConfigureMetadata(svc);
                    SERVICE_STATUS st;
                    if (QueryServiceStatus(svc, out st) && st.dwCurrentState != SERVICE_RUNNING)
                    {
                        if (st.dwCurrentState != SERVICE_START_PENDING && !StartService(svc, 0, IntPtr.Zero))
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "启动后台服务失败");
                        if (!WaitForState(svc, SERVICE_RUNNING, 15000))
                            throw new System.TimeoutException("等待后台服务启动超时");
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static void StartExisting()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 Windows 服务管理器");
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_START | SERVICE_QUERY_STATUS | SERVICE_CHANGE_CONFIG);
                if (svc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "服务未安装");
                try
                {
                    ChangeServiceConfig(svc, SERVICE_NO_CHANGE, SERVICE_AUTO_START, SERVICE_NO_CHANGE,
                        null, null, IntPtr.Zero, null, null, null, null);
                    SERVICE_STATUS st;
                    if (QueryServiceStatus(svc, out st) && st.dwCurrentState != SERVICE_RUNNING)
                    {
                        if (st.dwCurrentState != SERVICE_START_PENDING && !StartService(svc, 0, IntPtr.Zero))
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "启动后台服务失败");
                        if (!WaitForState(svc, SERVICE_RUNNING, 15000))
                            throw new System.TimeoutException("等待后台服务启动超时");
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static void StopAndUninstall()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
            if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开 Windows 服务管理器（需管理员权限）");
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS | DELETE);
                if (svc == IntPtr.Zero) return;
                try
                {
                    StopHandle(svc, 10000);
                    if (!DeleteService(svc))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != 1072) // ERROR_SERVICE_MARKED_FOR_DELETE
                            throw new Win32Exception(err, "卸载 Windows 服务失败");
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }
    }

    // =========================================================================
    // IPC DTOs
    // =========================================================================

    public sealed class ServiceHelloReply
    {
        public ushort ChipId;
        public string BackendName = "风扇离线";
        public string FanError;
        public bool HasFan;
        public RgbHardwareInventory Inventory = new RgbHardwareInventory();
        public LiveTelemetry Telemetry = new LiveTelemetry();
        public string AuraError;
    }

    public sealed class ServiceRgbApplyReply
    {
        public string Summary = "无";
        public string AuraError;
        public bool Direct;
        public bool Animate;
    }

    // =========================================================================
    // Shared Hardware Backend Host (used by Windows Service & unit tests)
    // =========================================================================

    public sealed class HardwareBackendHost : IDisposable
    {
        readonly bool _applyOnStart;
        readonly bool _injected;
        readonly object _stateLock = new object();
        readonly ConcurrentQueue<Action> _jobs = new ConcurrentQueue<Action>();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly ManualResetEventSlim _initialDone = new ManualResetEventSlim(false);

        AppConfig _config;
        NuvotonDriver _fanDrv;
        RgbHardwareCoordinator _rgbCoord;
        string _fanErr;
        LiveTelemetry _latestTelemetry = new LiveTelemetry();
        DateTime _telemetryStampUtc = DateTime.MinValue;
        RgbConfig _appliedRgb;
        int _lastCpuTempPushed = -999;
        int _guiClients;
        Thread _worker;
        volatile bool _stopping;

        public HardwareBackendHost(AppConfig config, bool applyOnStart)
        {
            _config = config ?? AppConfig.CreateDefault();
            _applyOnStart = applyOnStart;
        }

        internal HardwareBackendHost(NuvotonDriver fanDrv, RgbHardwareCoordinator rgbCoord, AppConfig config)
        {
            _fanDrv = fanDrv;
            _rgbCoord = rgbCoord;
            _config = config ?? AppConfig.CreateDefault();
            _injected = true;
            _applyOnStart = false;
        }

        public void Start()
        {
            if (_worker != null) return;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "TinyFan-SvcHW" };
            _worker.Start();
        }

        public void WaitReady(int timeoutMs = 8000)
        {
            _initialDone.Wait(timeoutMs);
        }

        public void OnGuiClientConnected()
        {
            Interlocked.Increment(ref _guiClients);
            _wake.Set();
        }

        public void OnGuiClientDisconnected()
        {
            int n = Interlocked.Decrement(ref _guiClients);
            if (n < 0) Interlocked.Exchange(ref _guiClients, 0);
            _wake.Set();
        }

        public void OnPowerResume()
        {
            if (_stopping) return;
            Enqueue(() =>
            {
                Thread.Sleep(500);
                ApplySavedAll(false);
            });
        }

        void Enqueue(Action job)
        {
            if (_stopping) return;
            _jobs.Enqueue(job);
            _wake.Set();
        }

        T RunSync<T>(Func<T> fn, int timeoutMs = 12000)
        {
            if (_stopping) throw new ObjectDisposedException("HardwareBackendHost");
            T result = default(T);
            Exception error = null;
            using (var done = new ManualResetEventSlim(false))
            {
                Enqueue(() =>
                {
                    try { result = fn(); }
                    catch (Exception ex) { error = ex; }
                    finally { done.Set(); }
                });
                if (!done.Wait(timeoutMs))
                    throw new System.TimeoutException("后台硬件操作超时");
            }
            if (error != null) throw error;
            return result;
        }

        void ConnectAllParallel()
        {
            if (_injected) return;

            NuvotonDriver fan = null;
            string fanErr = null;
            var rgb = new RgbHardwareCoordinator();

            Parallel.Invoke(
                () =>
                {
                    try
                    {
                        var hw = PawnIoHardware.Connect();
                        fan = new NuvotonDriver(hw);
                    }
                    catch (Exception ex) { fanErr = ex.Message; }
                },
                () =>
                {
                    try { rgb.ConnectAll(); }
                    catch { }
                }
            );

            lock (_stateLock)
            {
                _fanDrv = fan;
                _fanErr = fanErr;
                _rgbCoord = rgb;
            }
        }

        bool TryReconnectMissingCore()
        {
            if (_injected) return false;
            bool added = false;
            NuvotonDriver newFan = null;
            string newFanErr = _fanErr;
            bool wantFan = _fanDrv == null;
            bool rgbAdded = false;

            Parallel.Invoke(
                () =>
                {
                    if (!wantFan) return;
                    try
                    {
                        var hw = PawnIoHardware.Connect();
                        newFan = new NuvotonDriver(hw);
                        newFanErr = null;
                    }
                    catch (Exception ex) { newFanErr = ex.Message; }
                },
                () =>
                {
                    if (_rgbCoord != null) rgbAdded = _rgbCoord.TryReconnectMissing();
                }
            );

            lock (_stateLock)
            {
                if (newFan != null) { _fanDrv = newFan; _fanErr = null; added = true; }
                else if (wantFan) { _fanErr = newFanErr; }
            }
            return added || rgbAdded;
        }

        void RefreshTelemetryCore()
        {
            if (_fanDrv == null) return;
            try
            {
                var tel = _fanDrv.ReadLiveTelemetry();
                lock (_stateLock)
                {
                    _latestTelemetry = tel;
                    _telemetryStampUtc = DateTime.UtcNow;
                }
            }
            catch { }
        }

        void ApplySavedAll(bool commitFlash)
        {
            AppConfig cfgCopy;
            lock (_stateLock) cfgCopy = _config;

            int cpuTemp = 42;
            if (_fanDrv != null)
            {
                RefreshTelemetryCore();
                lock (_stateLock)
                {
                    if (_latestTelemetry.TempsC[0].HasValue)
                        cpuTemp = _latestTelemetry.TempsC[0].Value;
                }
                foreach (var prof in cfgCopy.Fans)
                {
                    try
                    {
                        var fan = BoardZ690A.Fans[prof.FanId];
                        if (prof.Managed || prof.Calibration.Calibrated || prof.FanId == 0)
                            _fanDrv.ApplyFanPlan(fan, DualModeMath.BuildHardwarePlan(fan, prof));
                    }
                    catch { }
                }
            }

            if (_rgbCoord != null && _rgbCoord.Inventory.ConnectedDeviceCount > 0)
            {
                try
                {
                    var rgbCopy = cfgCopy.Rgb.Clone();
                    _rgbCoord.ApplyConfig(rgbCopy, cpuTemp, commitFlash);
                    _appliedRgb = rgbCopy;
                    _lastCpuTempPushed = cpuTemp;
                }
                catch { }
            }
        }

        void WorkerLoop()
        {
            try
            {
                ConnectAllParallel();
                RefreshTelemetryCore();
                if (_applyOnStart) ApplySavedAll(false);
            }
            finally
            {
                _initialDone.Set();
            }

            try
            {
                var pollSw = Stopwatch.StartNew();
                var animSw = Stopwatch.StartNew();
                var bootSw = Stopwatch.StartNew();
                long nextFrame = 0;
                long nextBootRetry = 2500;

                while (!_stopping)
                {
                    Action job;
                    while (_jobs.TryDequeue(out job))
                    {
                        if (_stopping) return;
                        job();
                    }

                    // Early-boot grace period: retry any device whose driver was still loading at boot.
                    if (_applyOnStart && bootSw.ElapsedMilliseconds < 30000 && bootSw.ElapsedMilliseconds >= nextBootRetry)
                    {
                        nextBootRetry = bootSw.ElapsedMilliseconds + 3000;
                        bool missingAny = _fanDrv == null || _rgbCoord == null ||
                            !_rgbCoord.Inventory.HasAura || !_rgbCoord.Inventory.HasDram || !_rgbCoord.Inventory.HasGpu;
                        if (missingAny && TryReconnectMissingCore())
                            ApplySavedAll(false);
                    }

                    bool hasGui = Volatile.Read(ref _guiClients) > 0;
                    bool needCpuTempRgb = _rgbCoord != null &&
                        (_rgbCoord.HasTemperatureAura || (_appliedRgb != null && _appliedRgb.NeedsLiveSoftwareTick()));
                    int pollIntervalMs = hasGui ? 500 : (needCpuTempRgb ? 1000 : -1);

                    if (pollIntervalMs > 0 && pollSw.ElapsedMilliseconds >= pollIntervalMs)
                    {
                        RefreshTelemetryCore();
                        int? cpuT;
                        lock (_stateLock) cpuT = _latestTelemetry.TempsC[0];

                        if (needCpuTempRgb && cpuT.HasValue && cpuT.Value != _lastCpuTempPushed)
                        {
                            try
                            {
                                _rgbCoord.TickCpuTempLive(_appliedRgb, cpuT.Value);
                                _lastCpuTempPushed = cpuT.Value;
                            }
                            catch { }
                        }
                        pollSw.Restart();
                    }

                    int waitMs = pollIntervalMs > 0
                        ? Math.Max(20, pollIntervalMs - (int)pollSw.ElapsedMilliseconds)
                        : (_applyOnStart && bootSw.ElapsedMilliseconds < 30000 ? 1000 : Timeout.Infinite);

                    if (_rgbCoord != null && _rgbCoord.AnimateAura)
                    {
                        if (animSw.ElapsedMilliseconds >= nextFrame)
                        {
                            nextFrame = animSw.ElapsedMilliseconds + 40;
                            try { _rgbCoord.TickAuraAnimation(animSw.Elapsed.TotalSeconds); }
                            catch { }
                        }
                        int animWait = Math.Max(1, (int)(nextFrame - animSw.ElapsedMilliseconds));
                        waitMs = waitMs == Timeout.Infinite ? animWait : Math.Min(waitMs, animWait);
                    }

                    _wake.WaitOne(waitMs);
                }
            }
            finally
            {
                if (_fanDrv != null) { try { _fanDrv.Dispose(); } catch { } _fanDrv = null; }
                if (_rgbCoord != null) { try { _rgbCoord.Dispose(); } catch { } _rgbCoord = null; }
            }
        }

        // --- Synchronous RPC implementations ---

        public ServiceHelloReply HandleHello()
        {
            WaitReady(10000);
            return RunSync(() =>
            {
                if (_fanDrv != null && (DateTime.UtcNow - _telemetryStampUtc).TotalMilliseconds > 1200)
                    RefreshTelemetryCore();
                return SnapshotHello();
            });
        }

        public ServiceHelloReply HandleReconnect()
        {
            WaitReady(10000);
            return RunSync(() =>
            {
                TryReconnectMissingCore();
                RefreshTelemetryCore();
                return SnapshotHello();
            });
        }

        ServiceHelloReply SnapshotHello()
        {
            lock (_stateLock)
            {
                return new ServiceHelloReply
                {
                    HasFan = _fanDrv != null,
                    ChipId = _fanDrv != null ? _fanDrv.ChipId : (ushort)0,
                    BackendName = _fanDrv != null ? _fanDrv.BackendName : "风扇离线",
                    FanError = _fanErr,
                    Inventory = _rgbCoord != null ? _rgbCoord.Inventory : new RgbHardwareInventory(),
                    Telemetry = _latestTelemetry,
                    AuraError = _rgbCoord != null ? _rgbCoord.AuraError : null
                };
            }
        }

        public void HandleTelemetry(out LiveTelemetry telemetry, out string auraError)
        {
            WaitReady(10000);
            bool stale;
            lock (_stateLock)
                stale = _fanDrv != null && (DateTime.UtcNow - _telemetryStampUtc).TotalMilliseconds > 900;
            if (stale)
                RunSync(() => { RefreshTelemetryCore(); return 0; });

            lock (_stateLock)
            {
                telemetry = _latestTelemetry;
                auraError = _rgbCoord != null ? _rgbCoord.AuraError : null;
            }
        }

        public string HandleApplyFan(int fanId, FanProfile profile, out LiveTelemetry telemetry)
        {
            WaitReady(10000);
            LiveTelemetry telOut = null;
            string desc = RunSync(() =>
            {
                if (_fanDrv == null) throw new InvalidOperationException("风扇硬件未连接（需安装 PawnIO）");
                if (fanId < 0 || fanId >= BoardZ690A.Fans.Length) throw new ArgumentOutOfRangeException("fanId");

                var fan = BoardZ690A.Fans[fanId];
                var plan = DualModeMath.BuildHardwarePlan(fan, profile);
                _fanDrv.ApplyFanPlan(fan, plan);

                lock (_stateLock)
                {
                    _config.Fans[fanId] = profile.Clone();
                    try { _config.Save(); } catch { }
                }

                RefreshTelemetryCore();
                lock (_stateLock) telOut = _latestTelemetry;

                if (profile.Mode == FanControlMode.Fixed)
                    return plan.EqEnabled ? "EQ 固定模式 · 立即响应" : "固定模式 · 立即响应";
                var upP = DualModeMath.SmoothPresets[DualModeMath.SmoothToSliderIdx(plan.StepUpTime, plan.StepUpUnit)];
                var dnP = DualModeMath.SmoothPresets[DualModeMath.SmoothToSliderIdx(plan.StepDownTime, plan.StepDownUnit)];
                return string.Format("{0} · 加速 {1} / 减速 {2}",
                    plan.EqEnabled ? "EQ 双模" : "标准模式", upP.ShortDur, dnP.ShortDur);
            });
            telemetry = telOut;
            return desc;
        }

        public List<FanHardwareSnapshot> HandleReadAllFans()
        {
            WaitReady(10000);
            return RunSync(() =>
            {
                if (_fanDrv == null) throw new InvalidOperationException("风扇硬件未连接");
                return _fanDrv.ReadAllFanSnapshots();
            });
        }

        public ServiceRgbApplyReply HandleApplyRgb(RgbConfig rgbCfg, bool commitFlash, bool auraOnly)
        {
            WaitReady(10000);
            return RunSync(() =>
            {
                if (_rgbCoord == null || _rgbCoord.Inventory.ConnectedDeviceCount == 0)
                    throw new InvalidOperationException("未检测到在线灯效设备");

                int curTemp = 42;
                lock (_stateLock)
                {
                    if (_latestTelemetry.TempsC[0].HasValue) curTemp = _latestTelemetry.TempsC[0].Value;
                    _config.Rgb = rgbCfg.Clone();
                    try { _config.Save(); } catch { }
                }

                string summary = _rgbCoord.ApplyConfig(rgbCfg, curTemp, commitFlash, auraOnly);
                _lastCpuTempPushed = curTemp;
                if (!auraOnly) _appliedRgb = rgbCfg.Clone();

                return new ServiceRgbApplyReply
                {
                    Summary = summary,
                    AuraError = _rgbCoord.AuraError,
                    Direct = _rgbCoord.HasDirectAura,
                    Animate = _rgbCoord.AnimateAura
                };
            });
        }

        public int HandleEnableBiosLed()
        {
            WaitReady(10000);
            return RunSync(() =>
            {
                int target = AsusBiosLed.EnableRgb();
                if (_rgbCoord != null) _rgbCoord.RefreshBiosLedState();
                return target;
            });
        }

        public void Dispose()
        {
            _stopping = true;
            _wake.Set();
            if (_worker != null && _worker.IsAlive)
            {
                try { _worker.Join(3000); } catch { }
            }
            _initialDone.Dispose();
            _wake.Dispose();
        }
    }

    // =========================================================================
    // JSON Codec for Named Pipe IPC
    // =========================================================================

    static class IpcCodec
    {
        static JavaScriptSerializer NewJs() { return new JavaScriptSerializer { MaxJsonLength = 524288 }; }

        public static string Encode(Dictionary<string, object> map) { return NewJs().Serialize(map); }
        public static Dictionary<string, object> Decode(string line) { return NewJs().DeserializeObject(line) as Dictionary<string, object>; }

        static int IntVal(Dictionary<string, object> m, string k, int def = 0)
        {
            object v;
            return (m != null && m.TryGetValue(k, out v) && v != null) ? Convert.ToInt32(v) : def;
        }
        static bool BoolVal(Dictionary<string, object> m, string k, bool def = false)
        {
            object v;
            return (m != null && m.TryGetValue(k, out v) && v != null) ? Convert.ToBoolean(v) : def;
        }
        static string StrVal(Dictionary<string, object> m, string k, string def = null)
        {
            object v;
            return (m != null && m.TryGetValue(k, out v) && v is string) ? (string)v : def;
        }

        public static Dictionary<string, object> ToMap(RgbHardwareInventory inv)
        {
            return new Dictionary<string, object>
            {
                { "ha", inv.HasAura }, { "an", inv.AuraName }, { "af", inv.AuraFirmware },
                { "ac", inv.AuraArgbCount }, { "ab", inv.AuraBiosLed },
                { "hd", inv.HasDram }, { "dn", inv.DramName }, { "ds", inv.DramStickCount }, { "dl", inv.DramTotalLeds },
                { "hg", inv.HasGpu }, { "gn", inv.GpuName }, { "ga", (int)inv.GpuAddr }, { "ge", inv.GpuExternalSync }
            };
        }

        public static RgbHardwareInventory ParseInventory(Dictionary<string, object> m)
        {
            var inv = new RgbHardwareInventory();
            if (m == null) return inv;
            inv.HasAura = BoolVal(m, "ha");
            inv.AuraName = StrVal(m, "an", "未检测到");
            inv.AuraFirmware = StrVal(m, "af", "");
            inv.AuraArgbCount = IntVal(m, "ac");
            inv.AuraBiosLed = IntVal(m, "ab", -1);
            inv.HasDram = BoolVal(m, "hd");
            inv.DramName = StrVal(m, "dn", "未检测到");
            inv.DramStickCount = IntVal(m, "ds");
            inv.DramTotalLeds = IntVal(m, "dl");
            inv.HasGpu = BoolVal(m, "hg");
            inv.GpuName = StrVal(m, "gn", "未检测到");
            inv.GpuAddr = (byte)IntVal(m, "ga");
            inv.GpuExternalSync = BoolVal(m, "ge");
            return inv;
        }

        public static Dictionary<string, object> ToMap(LiveTelemetry t)
        {
            var rpms = new int[7];
            var duties = new int[7];
            var temps = new object[6];
            for (int i = 0; i < 7; i++) { rpms[i] = t.FanRpms[i]; duties[i] = t.FanDuties[i]; }
            for (int i = 0; i < 6; i++) temps[i] = t.TempsC[i].HasValue ? (object)t.TempsC[i].Value : null;
            return new Dictionary<string, object>
            {
                { "cid", (int)t.ChipId }, { "r", rpms }, { "d", duties }, { "t", temps }
            };
        }

        public static LiveTelemetry ParseTelemetry(Dictionary<string, object> m)
        {
            var t = new LiveTelemetry();
            if (m == null) return t;
            t.ChipId = (ushort)IntVal(m, "cid");
            object o;
            if (m.TryGetValue("r", out o) && o is object[])
            {
                var a = (object[])o;
                for (int i = 0; i < 7 && i < a.Length; i++) t.FanRpms[i] = (ushort)Convert.ToInt32(a[i]);
            }
            if (m.TryGetValue("d", out o) && o is object[])
            {
                var a = (object[])o;
                for (int i = 0; i < 7 && i < a.Length; i++) t.FanDuties[i] = (byte)Convert.ToInt32(a[i]);
            }
            if (m.TryGetValue("t", out o) && o is object[])
            {
                var a = (object[])o;
                for (int i = 0; i < 6 && i < a.Length; i++) t.TempsC[i] = a[i] == null ? (int?)null : Convert.ToInt32(a[i]);
            }
            return t;
        }

        public static Dictionary<string, object> ToMap(FanHardwareSnapshot s)
        {
            var pt = new int[4]; var pd = new int[4];
            var dt = new int[4]; var dd = new int[4];
            for (int i = 0; i < 4; i++)
            {
                pt[i] = s.PwmCurve[i].Temp; pd[i] = s.PwmCurve[i].Duty;
                dt[i] = s.DcCurve[i].Temp; dd[i] = s.DcCurve[i].Duty;
            }
            return new Dictionary<string, object>
            {
                { "id", s.FanId }, { "pt", pt }, { "pd", pd }, { "dt", dt }, { "dd", dd },
                { "eq", s.EqEnabled }, { "pwm", s.IsPwmMode },
                { "sut", (int)s.StepUpTime }, { "sdt", (int)s.StepDownTime },
                { "suu", (int)s.StepUpUnit }, { "sdu", (int)s.StepDownUnit },
                { "t1", (int)s.T1DelayTime }, { "src", s.TempSources ?? new[] { 0 } }, { "cd", (int)s.CurrentDuty }
            };
        }

        public static FanHardwareSnapshot ParseSnapshot(Dictionary<string, object> m)
        {
            var s = new FanHardwareSnapshot
            {
                FanId = IntVal(m, "id"),
                EqEnabled = BoolVal(m, "eq"),
                IsPwmMode = BoolVal(m, "pwm", true),
                StepUpTime = (byte)IntVal(m, "sut"),
                StepDownTime = (byte)IntVal(m, "sdt"),
                StepUpUnit = (byte)IntVal(m, "suu"),
                StepDownUnit = (byte)IntVal(m, "sdu"),
                T1DelayTime = (byte)IntVal(m, "t1"),
                CurrentDuty = (byte)IntVal(m, "cd")
            };
            object o1, o2;
            if (m.TryGetValue("pt", out o1) && m.TryGetValue("pd", out o2) && o1 is object[] && o2 is object[])
            {
                var a1 = (object[])o1; var a2 = (object[])o2;
                for (int i = 0; i < 4 && i < a1.Length && i < a2.Length; i++)
                    s.PwmCurve[i] = new HwCurvePoint((byte)Convert.ToInt32(a1[i]), (byte)Convert.ToInt32(a2[i]));
            }
            if (m.TryGetValue("dt", out o1) && m.TryGetValue("dd", out o2) && o1 is object[] && o2 is object[])
            {
                var a1 = (object[])o1; var a2 = (object[])o2;
                for (int i = 0; i < 4 && i < a1.Length && i < a2.Length; i++)
                    s.DcCurve[i] = new HwCurvePoint((byte)Convert.ToInt32(a1[i]), (byte)Convert.ToInt32(a2[i]));
            }
            if (m.TryGetValue("src", out o1) && o1 is object[])
                s.TempSources = ((object[])o1).Select(x => Convert.ToInt32(x)).ToArray();
            return s;
        }

        public static string PackAppConfig(AppConfig cfg) { return cfg.Serialize(); }
        public static AppConfig UnpackAppConfig(string json)
        {
            bool mig;
            var cfg = AppConfig.Deserialize(json, out mig);
            cfg.EnsureValid();
            return cfg;
        }
    }

    // =========================================================================
    // Named Pipe IPC Server & Client (LocalSystem <-> Admin GUI, <1ms latency)
    // =========================================================================

    public sealed class TinyFanPipeServer : IDisposable
    {
        readonly HardwareBackendHost _host;
        readonly string _pipeName;
        readonly CancellationTokenSource _cts = new CancellationTokenSource();
        Thread _acceptThread;

        public TinyFanPipeServer(HardwareBackendHost host, string pipeName = ServiceManager.DefaultPipeName)
        {
            _host = host;
            _pipeName = pipeName;
        }

        public void Start()
        {
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "TinyFan-PipeAccept" };
            _acceptThread.Start();
        }

        static PipeSecurity BuildSecurity()
        {
            var ps = new PipeSecurity();
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            try
            {
                using (var cur = WindowsIdentity.GetCurrent())
                    if (cur != null && cur.User != null)
                        ps.AddAccessRule(new PipeAccessRule(cur.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
            catch { }
            return ps;
        }

        void AcceptLoop()
        {
            var sec = BuildSecurity();
            while (!_cts.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(
                        _pipeName, PipeDirection.InOut, 4,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, sec);

                    var ar = pipe.BeginWaitForConnection(null, null);
                    int idx = WaitHandle.WaitAny(new[] { ar.AsyncWaitHandle, _cts.Token.WaitHandle });
                    if (idx != 0)
                    {
                        pipe.Dispose();
                        return;
                    }
                    pipe.EndWaitForConnection(ar);

                    var clientPipe = pipe;
                    pipe = null;
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(clientPipe));
                }
                catch
                {
                    if (pipe != null) { try { pipe.Dispose(); } catch { } }
                    if (!_cts.IsCancellationRequested) Thread.Sleep(150);
                }
            }
        }

        void HandleClient(NamedPipeServerStream pipe)
        {
            _host.OnGuiClientConnected();
            try
            {
                using (pipe)
                using (var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 8192, true))
                using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), 8192, true) { AutoFlush = true })
                {
                    string line;
                    while (!_cts.IsCancellationRequested && (line = reader.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var reply = Dispatch(line);
                        writer.WriteLine(IpcCodec.Encode(reply));
                    }
                }
            }
            catch { }
            finally
            {
                _host.OnGuiClientDisconnected();
            }
        }

        Dictionary<string, object> Dispatch(string raw)
        {
            try
            {
                var req = IpcCodec.Decode(raw);
                object cmdObj;
                if (req == null || !req.TryGetValue("cmd", out cmdObj))
                    return Err("无效请求");
                string cmd = Convert.ToString(cmdObj);

                if (cmd == "hello" || cmd == "reconnect")
                {
                    var h = cmd == "reconnect" ? _host.HandleReconnect() : _host.HandleHello();
                    return new Dictionary<string, object>
                    {
                        { "ok", true }, { "hf", h.HasFan }, { "cid", (int)h.ChipId },
                        { "bn", h.BackendName }, { "fe", h.FanError }, { "ae", h.AuraError },
                        { "inv", IpcCodec.ToMap(h.Inventory) }, { "tel", IpcCodec.ToMap(h.Telemetry) }
                    };
                }
                if (cmd == "telemetry")
                {
                    LiveTelemetry tel; string ae;
                    _host.HandleTelemetry(out tel, out ae);
                    return new Dictionary<string, object>
                    {
                        { "ok", true }, { "tel", IpcCodec.ToMap(tel) }, { "ae", ae }
                    };
                }
                if (cmd == "apply_fan")
                {
                    int fanId = Convert.ToInt32(req["fan_id"]);
                    var cfg = IpcCodec.UnpackAppConfig(Convert.ToString(req["cfg"]));
                    LiveTelemetry tel;
                    string modeDesc = _host.HandleApplyFan(fanId, cfg.Fans[fanId], out tel);
                    return new Dictionary<string, object>
                    {
                        { "ok", true }, { "desc", modeDesc }, { "tel", IpcCodec.ToMap(tel) }
                    };
                }
                if (cmd == "read_all_fans")
                {
                    var snaps = _host.HandleReadAllFans();
                    return new Dictionary<string, object>
                    {
                        { "ok", true }, { "snaps", snaps.Select(IpcCodec.ToMap).ToArray() }
                    };
                }
                if (cmd == "apply_rgb")
                {
                    var cfg = IpcCodec.UnpackAppConfig(Convert.ToString(req["cfg"]));
                    bool flash = Convert.ToBoolean(req["flash"]);
                    bool auraOnly = Convert.ToBoolean(req["aura_only"]);
                    var r = _host.HandleApplyRgb(cfg.Rgb, flash, auraOnly);
                    return new Dictionary<string, object>
                    {
                        { "ok", true }, { "sum", r.Summary }, { "ae", r.AuraError },
                        { "dir", r.Direct }, { "anim", r.Animate }
                    };
                }
                if (cmd == "enable_bios_led")
                {
                    int target = _host.HandleEnableBiosLed();
                    return new Dictionary<string, object> { { "ok", true }, { "target", target } };
                }
                return Err("未知命令: " + cmd);
            }
            catch (Exception ex)
            {
                return Err(ex.Message);
            }
        }

        static Dictionary<string, object> Err(string msg)
        {
            return new Dictionary<string, object> { { "ok", false }, { "err", msg } };
        }

        public void Dispose()
        {
            _cts.Cancel();
            if (_acceptThread != null && _acceptThread.IsAlive)
            {
                try { _acceptThread.Join(1500); } catch { }
            }
            _cts.Dispose();
        }
    }

    public sealed class TinyFanPipeClient : IDisposable
    {
        readonly string _pipeName;
        readonly object _sync = new object();
        NamedPipeClientStream _pipe;
        StreamReader _reader;
        StreamWriter _writer;
        bool _disposed;

        TinyFanPipeClient(string pipeName, NamedPipeClientStream pipe)
        {
            _pipeName = pipeName;
            Attach(pipe);
        }

        void Attach(NamedPipeClientStream pipe)
        {
            _pipe = pipe;
            _reader = new StreamReader(pipe, new UTF8Encoding(false), false, 8192, true);
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), 8192, true) { AutoFlush = true };
        }

        void CloseCurrent()
        {
            if (_writer != null) { try { _writer.Dispose(); } catch { } _writer = null; }
            if (_reader != null) { try { _reader.Dispose(); } catch { } _reader = null; }
            if (_pipe != null) { try { _pipe.Dispose(); } catch { } _pipe = null; }
        }

        public static TinyFanPipeClient TryConnect(int timeoutMs = 400, string pipeName = ServiceManager.DefaultPipeName)
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
            try
            {
                pipe.Connect(timeoutMs);
                return new TinyFanPipeClient(pipeName, pipe);
            }
            catch
            {
                pipe.Dispose();
                return null;
            }
        }

        Dictionary<string, object> Call(Dictionary<string, object> req)
        {
            string line = IpcCodec.Encode(req);
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("TinyFanPipeClient");
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (_pipe == null || !_pipe.IsConnected)
                        {
                            CloseCurrent();
                            var p = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.None);
                            p.Connect(600);
                            Attach(p);
                        }
                        _writer.WriteLine(line);
                        string resp = _reader.ReadLine();
                        if (resp == null) throw new IOException("与后台服务连接已断开");
                        var m = IpcCodec.Decode(resp);
                        if (m == null) throw new IOException("后台服务返回格式异常");
                        if (!Convert.ToBoolean(m["ok"]))
                            throw new InvalidOperationException(m.ContainsKey("err") ? Convert.ToString(m["err"]) : "后台服务执行失败");
                        return m;
                    }
                    catch (IOException)
                    {
                        CloseCurrent();
                        if (attempt == 1) throw;
                    }
                }
                throw new IOException("无法与 TinyFan 后台服务通信");
            }
        }

        static ServiceHelloReply ParseHello(Dictionary<string, object> m)
        {
            return new ServiceHelloReply
            {
                HasFan = Convert.ToBoolean(m["hf"]),
                ChipId = (ushort)Convert.ToInt32(m["cid"]),
                BackendName = Convert.ToString(m["bn"]),
                FanError = m["fe"] as string,
                AuraError = m["ae"] as string,
                Inventory = IpcCodec.ParseInventory(m["inv"] as Dictionary<string, object>),
                Telemetry = IpcCodec.ParseTelemetry(m["tel"] as Dictionary<string, object>)
            };
        }

        public ServiceHelloReply Hello() { return ParseHello(Call(new Dictionary<string, object> { { "cmd", "hello" } })); }
        public ServiceHelloReply Reconnect() { return ParseHello(Call(new Dictionary<string, object> { { "cmd", "reconnect" } })); }

        public LiveTelemetry GetTelemetry(out string auraError)
        {
            var m = Call(new Dictionary<string, object> { { "cmd", "telemetry" } });
            auraError = m["ae"] as string;
            return IpcCodec.ParseTelemetry(m["tel"] as Dictionary<string, object>);
        }

        public string ApplyFan(int fanId, AppConfig cfg, out LiveTelemetry telemetry)
        {
            var m = Call(new Dictionary<string, object>
            {
                { "cmd", "apply_fan" }, { "fan_id", fanId }, { "cfg", IpcCodec.PackAppConfig(cfg) }
            });
            telemetry = IpcCodec.ParseTelemetry(m["tel"] as Dictionary<string, object>);
            return Convert.ToString(m["desc"]);
        }

        public List<FanHardwareSnapshot> ReadAllFans()
        {
            var m = Call(new Dictionary<string, object> { { "cmd", "read_all_fans" } });
            var arr = m["snaps"] as object[];
            var list = new List<FanHardwareSnapshot>();
            if (arr != null)
                foreach (var item in arr)
                    list.Add(IpcCodec.ParseSnapshot(item as Dictionary<string, object>));
            return list;
        }

        public ServiceRgbApplyReply ApplyRgb(AppConfig cfg, bool commitFlash, bool auraOnly)
        {
            var m = Call(new Dictionary<string, object>
            {
                { "cmd", "apply_rgb" }, { "cfg", IpcCodec.PackAppConfig(cfg) },
                { "flash", commitFlash }, { "aura_only", auraOnly }
            });
            return new ServiceRgbApplyReply
            {
                Summary = Convert.ToString(m["sum"]),
                AuraError = m["ae"] as string,
                Direct = Convert.ToBoolean(m["dir"]),
                Animate = Convert.ToBoolean(m["anim"])
            };
        }

        public int EnableBiosLed()
        {
            var m = Call(new Dictionary<string, object> { { "cmd", "enable_bios_led" } });
            return Convert.ToInt32(m["target"]);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                CloseCurrent();
            }
        }
    }

    // =========================================================================
    // Native Windows Service Entry Point (`TinyFan.exe --service`)
    // =========================================================================

    public sealed class TinyFanWindowsService : ServiceBase
    {
        HardwareBackendHost _host;
        TinyFanPipeServer _pipe;

        public TinyFanWindowsService()
        {
            ServiceName = ServiceManager.ServiceName;
            CanHandlePowerEvent = true;
            CanShutdown = true;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            string notice;
            var cfg = AppConfig.LoadOrInit(out notice);
            _host = new HardwareBackendHost(cfg, applyOnStart: true);
            _host.Start();
            _pipe = new TinyFanPipeServer(_host);
            _pipe.Start();
        }

        protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
        {
            if ((powerStatus == PowerBroadcastStatus.ResumeSuspend ||
                 powerStatus == PowerBroadcastStatus.ResumeAutomatic) && _host != null)
            {
                _host.OnPowerResume();
            }
            return base.OnPowerEvent(powerStatus);
        }

        protected override void OnStop()
        {
            StopAll();
        }

        protected override void OnShutdown()
        {
            StopAll();
        }

        void StopAll()
        {
            if (_pipe != null) { try { _pipe.Dispose(); } catch { } _pipe = null; }
            if (_host != null) { try { _host.Dispose(); } catch { } _host = null; }
        }

        public static int RunAsService()
        {
            ServiceBase.Run(new TinyFanWindowsService());
            return 0;
        }
    }
}

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DecompObserver.Views;

namespace Golem.Play.Services;

public enum GamepadNavAction
{
    Up,
    Down,
    Left,
    Right,
    Confirm,
    Back,
    SyncAction,
    SecondaryAction,
    PrevTab,
    NextTab
}

public sealed class GamepadInputService : IDisposable
{
    private sealed record LinuxJsDevice(string Path, string Name, bool IsPlayStation);

    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pollTask;
    private readonly ConcurrentDictionary<string, bool> _linuxActiveDevices = new(StringComparer.Ordinal);
    private volatile bool _paused;
    private volatile bool _resyncBaseline;
    private volatile int _glyphStyleInt = (int)ControllerGlyphStyle.Xbox;
    private bool _disposed;

    public event Action<GamepadNavAction>? ActionTriggered;
    public event Action<double>? RightStickScroll;
    public event Action<ControllerGlyphStyle>? GlyphStyleChanged;

    public bool IsPaused => _paused;
    public bool IsConnected { get; private set; }
    public ControllerGlyphStyle ActiveGlyphStyle => (ControllerGlyphStyle)_glyphStyleInt;

    public GamepadInputService()
    {
        _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public void Pause() => _paused = true;
    public void Resume()
    {
        _resyncBaseline = true;
        _paused = false;
    }

    public static bool IsIgnoredLinuxGamepadName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("Motion Sensors", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Touchpad", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Accelerometer", StringComparison.OrdinalIgnoreCase)
            || name.Contains("IMU", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsPlayStationDevice(string? name, string? vendorHex)
    {
        if (!string.IsNullOrWhiteSpace(vendorHex))
        {
            string normVendor = vendorHex.Trim().TrimStart('0', 'x', 'X');
            if (string.Equals(normVendor, "54c", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("DualSense", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DualShock", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PlayStation", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PS5", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PS4", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PS3", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Sony", StringComparison.OrdinalIgnoreCase);
    }

    private void SetActiveGlyphStyle(ControllerGlyphStyle style)
    {
        int next = (int)style;
        int prev = Interlocked.Exchange(ref _glyphStyleInt, next);
        if (prev != next)
        {
            GlyphStyleChanged?.Invoke(style);
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsLinux())
        {
            await PollLinuxJsAsync(ct).ConfigureAwait(false);
        }
        else if (OperatingSystem.IsWindows())
        {
            await PollWindowsXInputAsync(ct).ConfigureAwait(false);
        }
    }

    private static List<LinuxJsDevice> EnumerateLinuxGamepads()
    {
        var list = new List<LinuxJsDevice>();
        for (int i = 0; i < 16; i++)
        {
            string devPath = $"/dev/input/js{i}";
            if (!File.Exists(devPath)) continue;

            string sysBase = $"/sys/class/input/js{i}/device";
            string name = TryReadSysAttr(Path.Combine(sysBase, "name")) ?? "";
            if (IsIgnoredLinuxGamepadName(name)) continue;

            string vendorHex = TryReadSysAttr(Path.Combine(sysBase, "id", "vendor")) ?? "";
            bool isPs = IsPlayStationDevice(name, vendorHex);
            list.Add(new LinuxJsDevice(devPath, name, isPs));
        }
        return list;
    }

    private static string? TryReadSysAttr(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return File.ReadAllText(path).Trim();
            }
        }
        catch
        {
        }
        return null;
    }

    private async Task PollLinuxJsAsync(CancellationToken ct)
    {
        var runningReaders = new Dictionary<string, Task>(StringComparer.Ordinal);

        while (!ct.IsCancellationRequested)
        {
            if (_paused)
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
                continue;
            }

            List<LinuxJsDevice> devices = EnumerateLinuxGamepads();
            foreach (string finishedKey in runningReaders.Where(kv => kv.Value.IsCompleted).Select(kv => kv.Key).ToList())
            {
                runningReaders.Remove(finishedKey);
                _linuxActiveDevices.TryRemove(finishedKey, out _);
            }

            foreach (LinuxJsDevice dev in devices)
            {
                if (!runningReaders.ContainsKey(dev.Path))
                {
                    _linuxActiveDevices[dev.Path] = dev.IsPlayStation;
                    runningReaders[dev.Path] = Task.Run(() => RunLinuxDeviceReaderAsync(dev, ct), ct);
                }
            }

            IsConnected = !_linuxActiveDevices.IsEmpty || devices.Count > 0;
            if (_linuxActiveDevices.IsEmpty)
            {
                SetActiveGlyphStyle(ControllerGlyphStyle.Xbox);
            }
            else if (_linuxActiveDevices.Values.Any(v => v))
            {
                // Prefer PlayStation if a DualSense/DualShock is present until another pad sends input
                if (devices.Any(d => d.IsPlayStation) && _linuxActiveDevices.Count == 1)
                {
                    SetActiveGlyphStyle(ControllerGlyphStyle.PlayStation);
                }
                else if (devices.Any(d => d.IsPlayStation) && ActiveGlyphStyle == ControllerGlyphStyle.Xbox)
                {
                    SetActiveGlyphStyle(ControllerGlyphStyle.PlayStation);
                }
            }

            try
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunLinuxDeviceReaderAsync(LinuxJsDevice dev, CancellationToken ct)
    {
        var buttons = new bool[24];
        var axes = new short[16];
        int stickDirX = 0;
        int stickDirY = 0;
        int dpadDirX = 0;
        int dpadDirY = 0;
        int lastDirX = 0;
        int lastDirY = 0;
        double rightStickY = 0.0;
        DateTime nextRepeatX = DateTime.MinValue;
        DateTime nextRepeatY = DateTime.MinValue;
        byte[] packet = new byte[8];

        try
        {
            using var fs = new FileStream(dev.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            while (!ct.IsCancellationRequested)
            {
                if (_paused)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                    stickDirX = 0;
                    stickDirY = 0;
                    dpadDirX = 0;
                    dpadDirY = 0;
                    lastDirX = 0;
                    lastDirY = 0;
                    rightStickY = 0.0;
                    continue;
                }

                Task<int> readTask = fs.ReadAsync(packet, 0, 8, ct);
                while (!readTask.IsCompleted)
                {
                    if (_paused) break;
                    CheckRepeatAxis(lastDirX, ref nextRepeatX, -1, GamepadNavAction.Left, GamepadNavAction.Right);
                    CheckRepeatAxis(lastDirY, ref nextRepeatY, -1, GamepadNavAction.Up, GamepadNavAction.Down);
                    if (Math.Abs(rightStickY) > 0.01)
                    {
                        RightStickScroll?.Invoke(rightStickY * 22.0);
                    }
                    await Task.Delay(16, ct).ConfigureAwait(false);
                }

                if (_paused) continue;
                int read = await readTask.ConfigureAwait(false);
                if (read < 8) break;

                short value = BitConverter.ToInt16(packet, 4);
                byte type = (byte)(packet[6] & ~0x80);
                byte number = packet[7];
                bool isInit = (packet[6] & 0x80) != 0;

                if (type == 1 && number < buttons.Length)
                {
                    bool pressed = value != 0;
                    bool wasPressed = buttons[number];
                    buttons[number] = pressed;
                    if (!isInit && pressed && !wasPressed)
                    {
                        SetActiveGlyphStyle(dev.IsPlayStation ? ControllerGlyphStyle.PlayStation : ControllerGlyphStyle.Xbox);
                        HandleLinuxButton(number, dev.IsPlayStation);
                    }
                }
                else if (type == 2 && number < axes.Length)
                {
                    axes[number] = value;
                    // Axis 0/1 = Left Stick X/Y, Axis 6/7 = D-Pad HAT X/Y
                    if (number == 0 || number == 6)
                    {
                        int d = value < -16000 ? -1 : value > 16000 ? 1 : 0;
                        if (number == 0) stickDirX = d;
                        else dpadDirX = d;
                        int dirX = dpadDirX != 0 ? dpadDirX : stickDirX;
                        if (dirX != lastDirX)
                        {
                            lastDirX = dirX;
                            if (!isInit)
                            {
                                SetActiveGlyphStyle(dev.IsPlayStation ? ControllerGlyphStyle.PlayStation : ControllerGlyphStyle.Xbox);
                                if (dirX < 0) Emit(GamepadNavAction.Left);
                                else if (dirX > 0) Emit(GamepadNavAction.Right);
                            }
                            nextRepeatX = DateTime.UtcNow.AddMilliseconds(350);
                        }
                    }
                    else if (number == 1 || number == 7)
                    {
                        int d = value < -16000 ? -1 : value > 16000 ? 1 : 0;
                        if (number == 1) stickDirY = d;
                        else dpadDirY = d;
                        int dirY = dpadDirY != 0 ? dpadDirY : stickDirY;
                        if (dirY != lastDirY)
                        {
                            lastDirY = dirY;
                            if (!isInit)
                            {
                                SetActiveGlyphStyle(dev.IsPlayStation ? ControllerGlyphStyle.PlayStation : ControllerGlyphStyle.Xbox);
                                if (dirY < 0) Emit(GamepadNavAction.Up);
                                else if (dirY > 0) Emit(GamepadNavAction.Down);
                            }
                            nextRepeatY = DateTime.UtcNow.AddMilliseconds(350);
                        }
                    }
                    else if (number == 4)
                    {
                        // Axis 4 = Right Stick Y (scroll)
                        rightStickY = !isInit && Math.Abs((int)value) >= 6500
                            ? Math.Clamp(value / 32767.0, -1.0, 1.0)
                            : 0.0;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            _linuxActiveDevices.TryRemove(dev.Path, out _);
            if (_linuxActiveDevices.IsEmpty)
            {
                IsConnected = false;
                SetActiveGlyphStyle(ControllerGlyphStyle.Xbox);
            }
            else if (!_linuxActiveDevices.Values.Any(v => v))
            {
                SetActiveGlyphStyle(ControllerGlyphStyle.Xbox);
            }
        }
    }

    private void HandleLinuxButton(byte number, bool isPlayStation)
    {
        if (isPlayStation)
        {
            // Linux hid-playstation: 0=Cross, 1=Circle, 2=Triangle, 3=Square, 4=L1, 5=R1
            switch (number)
            {
                case 0: Emit(GamepadNavAction.Confirm); break;         // Cross
                case 1: Emit(GamepadNavAction.Back); break;            // Circle
                case 2: Emit(GamepadNavAction.SecondaryAction); break; // Triangle
                case 3: Emit(GamepadNavAction.SyncAction); break;      // Square
                case 4: Emit(GamepadNavAction.PrevTab); break;         // L1
                case 5: Emit(GamepadNavAction.NextTab); break;         // R1
            }
            return;
        }

        switch (number)
        {
            case 0: Emit(GamepadNavAction.Confirm); break;         // A
            case 1: Emit(GamepadNavAction.Back); break;            // B
            case 2: Emit(GamepadNavAction.SyncAction); break;      // X
            case 3: Emit(GamepadNavAction.SecondaryAction); break; // Y
            case 4: Emit(GamepadNavAction.PrevTab); break;         // LB
            case 5: Emit(GamepadNavAction.NextTab); break;         // RB
        }
    }

    private async Task PollWindowsXInputAsync(CancellationToken ct)
    {
        ushort prevButtons = 0;
        int lastDirX = 0;
        int lastDirY = 0;
        DateTime nextRepeatX = DateTime.MinValue;
        DateTime nextRepeatY = DateTime.MinValue;
        DateTime nextHidScan = DateTime.MinValue;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                if (now >= nextHidScan)
                {
                    nextHidScan = now.AddSeconds(1);
                    bool hasSonyHid = DetectWindowsPlayStationController();
                    SetActiveGlyphStyle(hasSonyHid ? ControllerGlyphStyle.PlayStation : ControllerGlyphStyle.Xbox);
                }

                if (_paused)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                    continue;
                }

                if (TryGetXInputState(0, out XInputState state))
                {
                    IsConnected = true;
                    if (_resyncBaseline)
                    {
                        prevButtons = state.Gamepad.Buttons;
                        int baseDpadX = ((prevButtons & 0x0008) != 0 ? 1 : 0) - ((prevButtons & 0x0004) != 0 ? 1 : 0);
                        int baseDpadY = ((prevButtons & 0x0002) != 0 ? 1 : 0) - ((prevButtons & 0x0001) != 0 ? 1 : 0);
                        int baseStickX = state.Gamepad.ThumbLX < -16000 ? -1 : state.Gamepad.ThumbLX > 16000 ? 1 : 0;
                        int baseStickY = state.Gamepad.ThumbLY > 16000 ? -1 : state.Gamepad.ThumbLY < -16000 ? 1 : 0;
                        lastDirX = baseDpadX != 0 ? baseDpadX : baseStickX;
                        lastDirY = baseDpadY != 0 ? baseDpadY : baseStickY;
                        _resyncBaseline = false;
                        await Task.Delay(16, ct).ConfigureAwait(false);
                        continue;
                    }
                    ushort btns = state.Gamepad.Buttons;
                    ushort newlyPressed = (ushort)(btns & ~prevButtons);
                    prevButtons = btns;

                    if ((newlyPressed & 0x1000) != 0) Emit(GamepadNavAction.Confirm);         // A / Cross
                    if ((newlyPressed & 0x2000) != 0) Emit(GamepadNavAction.Back);            // B / Circle
                    if ((newlyPressed & 0x4000) != 0) Emit(GamepadNavAction.SyncAction);      // X / Square
                    if ((newlyPressed & 0x8000) != 0) Emit(GamepadNavAction.SecondaryAction); // Y / Triangle
                    if ((newlyPressed & 0x0100) != 0) Emit(GamepadNavAction.PrevTab);         // LB / L1
                    if ((newlyPressed & 0x0200) != 0) Emit(GamepadNavAction.NextTab);         // RB / R1

                    int dpadX = ((btns & 0x0008) != 0 ? 1 : 0) - ((btns & 0x0004) != 0 ? 1 : 0);
                    int dpadY = ((btns & 0x0002) != 0 ? 1 : 0) - ((btns & 0x0001) != 0 ? 1 : 0);
                    int stickX = state.Gamepad.ThumbLX < -16000 ? -1 : state.Gamepad.ThumbLX > 16000 ? 1 : 0;
                    int stickY = state.Gamepad.ThumbLY > 16000 ? -1 : state.Gamepad.ThumbLY < -16000 ? 1 : 0;
                    int dirX = dpadX != 0 ? dpadX : stickX;
                    int dirY = dpadY != 0 ? dpadY : stickY;

                    if (dirX != lastDirX)
                    {
                        lastDirX = dirX;
                        if (dirX < 0) Emit(GamepadNavAction.Left);
                        else if (dirX > 0) Emit(GamepadNavAction.Right);
                        nextRepeatX = DateTime.UtcNow.AddMilliseconds(350);
                    }
                    else
                    {
                        CheckRepeatAxis(lastDirX, ref nextRepeatX, -1, GamepadNavAction.Left, GamepadNavAction.Right);
                    }

                    if (dirY != lastDirY)
                    {
                        lastDirY = dirY;
                        if (dirY < 0) Emit(GamepadNavAction.Up);
                        else if (dirY > 0) Emit(GamepadNavAction.Down);
                        nextRepeatY = DateTime.UtcNow.AddMilliseconds(350);
                    }
                    else
                    {
                        CheckRepeatAxis(lastDirY, ref nextRepeatY, -1, GamepadNavAction.Up, GamepadNavAction.Down);
                    }

                    double ry = Math.Abs((int)state.Gamepad.ThumbRY) < 6500
                        ? 0.0
                        : -Math.Clamp(state.Gamepad.ThumbRY / 32767.0, -1.0, 1.0);
                    if (Math.Abs(ry) > 0.01)
                    {
                        RightStickScroll?.Invoke(ry * 22.0);
                    }
                }
                else
                {
                    IsConnected = ActiveGlyphStyle == ControllerGlyphStyle.PlayStation;
                }

                await Task.Delay(16, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    private static bool DetectWindowsPlayStationController()
    {
        try
        {
            uint count = 0;
            uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (GetRawInputDeviceList(null, ref count, structSize) != 0 || count == 0)
            {
                return false;
            }

            var list = new RAWINPUTDEVICELIST[count];
            uint fetched = GetRawInputDeviceList(list, ref count, structSize);
            if (fetched == uint.MaxValue) return false;

            const uint rimTypeHid = 2;
            const uint ridiDeviceInfo = 0x2000000b;
            const uint sonyVendorId = 0x054C;

            for (int i = 0; i < fetched; i++)
            {
                if (list[i].dwType != rimTypeHid || list[i].hDevice == IntPtr.Zero) continue;

                uint infoSize = 0;
                _ = GetRawInputDeviceInfoW(list[i].hDevice, ridiDeviceInfo, null, ref infoSize);
                if (infoSize < 24 || infoSize > 256) continue;

                byte[] buf = new byte[infoSize];
                BitConverter.TryWriteBytes(buf, infoSize);
                uint res = GetRawInputDeviceInfoW(list[i].hDevice, ridiDeviceInfo, buf, ref infoSize);
                if (res == uint.MaxValue || res < 24) continue;

                uint dwType = BitConverter.ToUInt32(buf, 4);
                uint vendorId = BitConverter.ToUInt32(buf, 8);
                ushort usagePage = BitConverter.ToUInt16(buf, 20);
                ushort usage = BitConverter.ToUInt16(buf, 22);

                if (dwType == rimTypeHid
                    && vendorId == sonyVendorId
                    && usagePage == 0x0001
                    && (usage == 0x0004 || usage == 0x0005))
                {
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private void CheckRepeatAxis(int dir, ref DateTime nextRepeat, int negVal, GamepadNavAction negAction, GamepadNavAction posAction)
    {
        if (dir == 0) return;
        DateTime now = DateTime.UtcNow;
        if (now >= nextRepeat)
        {
            Emit(dir == negVal ? negAction : posAction);
            nextRepeat = now.AddMilliseconds(130);
        }
    }

    private void Emit(GamepadNavAction action) => ActionTriggered?.Invoke(action);

    public static async Task<string?> CaptureNextBindingAsync(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return await CaptureWindowsXInputAsync(ct).ConfigureAwait(false);
            }
            if (OperatingSystem.IsLinux())
            {
                return await CaptureLinuxJsAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        return null;
    }

    private static async Task<string?> CaptureWindowsXInputAsync(CancellationToken ct)
    {
        ushort prevButtons = 0;
        bool prevLt = false;
        bool prevRt = false;
        int prevLxDir = 0;
        int prevLyDir = 0;
        int prevRxDir = 0;
        int prevRyDir = 0;

        if (TryGetMergedXInput(out ushort initBtns, out byte initLt, out byte initRt, out short initLx, out short initLy, out short initRx, out short initRy))
        {
            prevButtons = initBtns;
            prevLt = initLt >= 100;
            prevRt = initRt >= 100;
            prevLxDir = Math.Abs((int)initLx) >= 20000 ? Math.Sign(initLx) : 0;
            prevLyDir = Math.Abs((int)initLy) >= 20000 ? Math.Sign(initLy) : 0;
            prevRxDir = Math.Abs((int)initRx) >= 20000 ? Math.Sign(initRx) : 0;
            prevRyDir = Math.Abs((int)initRy) >= 20000 ? Math.Sign(initRy) : 0;
        }

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(16, ct).ConfigureAwait(false);
            if (!TryGetMergedXInput(out ushort btns, out byte lt, out byte rt, out short lx, out short ly, out short rx, out short ry))
            {
                continue;
            }

            ushort newlyPressed = (ushort)(btns & ~prevButtons);
            prevButtons = btns;

            string? matched = null;
            if ((newlyPressed & 0x1000) != 0) matched = "A";
            else if ((newlyPressed & 0x2000) != 0) matched = "B";
            else if ((newlyPressed & 0x4000) != 0) matched = "X";
            else if ((newlyPressed & 0x8000) != 0) matched = "Y";
            else if ((newlyPressed & 0x0100) != 0) matched = "LB";
            else if ((newlyPressed & 0x0200) != 0) matched = "RB";
            else if ((newlyPressed & 0x0040) != 0) matched = "LS Click";
            else if ((newlyPressed & 0x0080) != 0) matched = "RS Click";
            else if ((newlyPressed & 0x0010) != 0) matched = "Start";
            else if ((newlyPressed & 0x0020) != 0) matched = "Back / View";
            else if ((newlyPressed & 0x0001) != 0) matched = "D-Pad Up";
            else if ((newlyPressed & 0x0002) != 0) matched = "D-Pad Down";
            else if ((newlyPressed & 0x0004) != 0) matched = "D-Pad Left";
            else if ((newlyPressed & 0x0008) != 0) matched = "D-Pad Right";

            bool ltNow = lt >= 100;
            bool rtNow = rt >= 100;
            if (matched is null && ltNow && !prevLt) matched = "LT";
            if (matched is null && rtNow && !prevRt) matched = "RT";
            prevLt = ltNow;
            prevRt = rtNow;

            int lxDir = Math.Abs((int)lx) >= 20000 ? Math.Sign(lx) : 0;
            int lyDir = Math.Abs((int)ly) >= 20000 ? Math.Sign(ly) : 0;
            int rxDir = Math.Abs((int)rx) >= 20000 ? Math.Sign(rx) : 0;
            int ryDir = Math.Abs((int)ry) >= 20000 ? Math.Sign(ry) : 0;

            if (matched is null && lyDir != 0 && lyDir != prevLyDir)
                matched = lyDir > 0 ? "Left Stick Up" : "Left Stick Down";
            if (matched is null && lxDir != 0 && lxDir != prevLxDir)
                matched = lxDir > 0 ? "Left Stick Right" : "Left Stick Left";
            if (matched is null && ryDir != 0 && ryDir != prevRyDir)
                matched = ryDir > 0 ? "Right Stick Up" : "Right Stick Down";
            if (matched is null && rxDir != 0 && rxDir != prevRxDir)
                matched = rxDir > 0 ? "Right Stick Right" : "Right Stick Left";

            prevLxDir = lxDir;
            prevLyDir = lyDir;
            prevRxDir = rxDir;
            prevRyDir = ryDir;

            if (matched is not null)
            {
                return matched;
            }
        }

        return null;
    }

    private static async Task<string?> CaptureLinuxJsAsync(CancellationToken ct)
    {
        List<LinuxJsDevice> devices = EnumerateLinuxGamepads();
        while (devices.Count == 0 && !ct.IsCancellationRequested)
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            devices = EnumerateLinuxGamepads();
        }
        if (devices.Count == 0 || ct.IsCancellationRequested)
        {
            return null;
        }

        using var localCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = devices.Select(dev => CaptureSingleLinuxJsAsync(dev, localCts.Token)).ToList();

        while (tasks.Count > 0)
        {
            Task<string?> finished = await Task.WhenAny(tasks).ConfigureAwait(false);
            tasks.Remove(finished);
            string? result = null;
            try
            {
                result = await finished.ConfigureAwait(false);
            }
            catch
            {
            }

            if (!string.IsNullOrWhiteSpace(result))
            {
                localCts.Cancel();
                return result;
            }
        }

        return null;
    }

    private static async Task<string?> CaptureSingleLinuxJsAsync(LinuxJsDevice dev, CancellationToken ct)
    {
        var buttons = new bool[24];
        var axes = new short[16];
        var packet = new byte[8];

        using var fs = new FileStream(dev.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        while (!ct.IsCancellationRequested)
        {
            int offset = 0;
            while (offset < 8)
            {
                int n = await fs.ReadAsync(packet, offset, 8 - offset, ct).ConfigureAwait(false);
                if (n <= 0) return null;
                offset += n;
            }

            short value = BitConverter.ToInt16(packet, 4);
            byte type = (byte)(packet[6] & ~0x80);
            byte number = packet[7];
            bool isInit = (packet[6] & 0x80) != 0;

            if (type == 1 && number < buttons.Length)
            {
                bool pressed = value != 0;
                bool wasPressed = buttons[number];
                buttons[number] = pressed;
                if (!isInit && pressed && !wasPressed)
                {
                    string? btnName = dev.IsPlayStation
                        ? number switch
                        {
                            0 => "A",           // Cross
                            1 => "B",           // Circle
                            2 => "Y",           // Triangle
                            3 => "X",           // Square
                            4 => "LB",          // L1
                            5 => "RB",          // R1
                            6 => "LT",          // L2 digital
                            7 => "RT",          // R2 digital
                            8 => "Back / View", // Create / Share
                            9 => "Start",       // Options
                            11 => "LS Click",   // L3
                            12 => "RS Click",   // R3
                            _ => null
                        }
                        : number switch
                        {
                            0 => "A",
                            1 => "B",
                            2 => "X",
                            3 => "Y",
                            4 => "LB",
                            5 => "RB",
                            6 => "Back / View",
                            7 => "Start",
                            9 => "LS Click",
                            10 => "RS Click",
                            _ => null
                        };
                    if (btnName is not null) return btnName;
                }
            }
            else if (type == 2 && number < axes.Length)
            {
                short prev = axes[number];
                axes[number] = value;
                if (isInit) continue;

                string? axisName = number switch
                {
                    0 => MapStickAxis(prev, value, 20000, "Left Stick Left", "Left Stick Right"),
                    1 => MapStickAxis(prev, value, 20000, "Left Stick Up", "Left Stick Down"),
                    2 => prev <= 0 && value > 0 ? "LT" : null,
                    3 => MapStickAxis(prev, value, 20000, "Right Stick Left", "Right Stick Right"),
                    4 => MapStickAxis(prev, value, 20000, "Right Stick Up", "Right Stick Down"),
                    5 => prev <= 0 && value > 0 ? "RT" : null,
                    6 => MapStickAxis(prev, value, 16000, "D-Pad Left", "D-Pad Right"),
                    7 => MapStickAxis(prev, value, 16000, "D-Pad Up", "D-Pad Down"),
                    _ => null
                };
                if (axisName is not null) return axisName;
            }
        }

        return null;
    }

    private static string? MapStickAxis(short prev, short value, int threshold, string negName, string posName)
    {
        int prevDir = prev < -threshold ? -1 : prev > threshold ? 1 : 0;
        int newDir = value < -threshold ? -1 : value > threshold ? 1 : 0;
        if (newDir == 0 || newDir == prevDir) return null;
        return newDir < 0 ? negName : posName;
    }

    private static bool TryGetMergedXInput(
        out ushort buttons,
        out byte lt,
        out byte rt,
        out short lx,
        out short ly,
        out short rx,
        out short ry)
    {
        buttons = 0;
        lt = 0;
        rt = 0;
        lx = 0;
        ly = 0;
        rx = 0;
        ry = 0;
        bool any = false;

        for (uint slot = 0; slot < 4; slot++)
        {
            if (!TryGetXInputState(slot, out XInputState st)) continue;
            any = true;
            buttons |= st.Gamepad.Buttons;
            if (st.Gamepad.LeftTrigger > lt) lt = st.Gamepad.LeftTrigger;
            if (st.Gamepad.RightTrigger > rt) rt = st.Gamepad.RightTrigger;
            if (Math.Abs((int)st.Gamepad.ThumbLX) > Math.Abs((int)lx)) lx = st.Gamepad.ThumbLX;
            if (Math.Abs((int)st.Gamepad.ThumbLY) > Math.Abs((int)ly)) ly = st.Gamepad.ThumbLY;
            if (Math.Abs((int)st.Gamepad.ThumbRX) > Math.Abs((int)rx)) rx = st.Gamepad.ThumbRX;
            if (Math.Abs((int)st.Gamepad.ThumbRY) > Math.Abs((int)ry)) ry = st.Gamepad.ThumbRY;
        }
        return any;
    }

    private static bool TryGetXInputState(uint userIndex, out XInputState state)
    {
        try
        {
            return XInputGetState14(userIndex, out state) == 0;
        }
        catch
        {
            try
            {
                return XInputGetState910(userIndex, out state) == 0;
            }
            catch
            {
                state = default;
                return false;
            }
        }
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState14(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState910(uint dwUserIndex, out XInputState pState);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RAWINPUTDEVICELIST[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        [In, Out] byte[]? pData,
        ref uint pcbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}

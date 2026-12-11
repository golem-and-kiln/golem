using System.Runtime.InteropServices;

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
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pollTask;
    private volatile bool _paused;
    private volatile bool _resyncBaseline;
    private bool _disposed;

    public event Action<GamepadNavAction>? ActionTriggered;
    public bool IsPaused => _paused;
    public bool IsConnected { get; private set; }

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

    private async Task PollLinuxJsAsync(CancellationToken ct)
    {
        var buttons = new bool[16];
        var axes = new short[8];
        int lastDirX = 0;
        int lastDirY = 0;
        DateTime nextRepeatX = DateTime.MinValue;
        DateTime nextRepeatY = DateTime.MinValue;
        byte[] packet = new byte[8];

        while (!ct.IsCancellationRequested)
        {
            if (_paused || !File.Exists("/dev/input/js0"))
            {
                IsConnected = File.Exists("/dev/input/js0");
                await Task.Delay(250, ct).ConfigureAwait(false);
                continue;
            }

            try
            {
                using var fs = new FileStream("/dev/input/js0", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                IsConnected = true;
                lastDirX = 0;
                lastDirY = 0;

                while (!ct.IsCancellationRequested)
                {
                    if (_paused)
                    {
                        break;
                    }

                    // Poll non-blockingly using short read chunks with cancellation
                    Task<int> readTask = fs.ReadAsync(packet, 0, 8, ct);
                    while (!readTask.IsCompleted)
                    {
                        if (_paused) break;
                        CheckRepeatAxis(lastDirX, ref nextRepeatX, -1, GamepadNavAction.Left, GamepadNavAction.Right);
                        CheckRepeatAxis(lastDirY, ref nextRepeatY, -1, GamepadNavAction.Up, GamepadNavAction.Down);
                        await Task.Delay(16, ct).ConfigureAwait(false);
                    }

                    if (_paused) break;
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
                            HandleLinuxButton(number);
                        }
                    }
                    else if (type == 2 && number < axes.Length)
                    {
                        axes[number] = value;
                        // Axis 0/6 = Left Stick X / D-Pad X, Axis 1/7 = Left Stick Y / D-Pad Y
                        if (number == 0 || number == 6)
                        {
                            int dir = value < -16000 ? -1 : value > 16000 ? 1 : 0;
                            if (dir != lastDirX)
                            {
                                lastDirX = dir;
                                if (!isInit)
                                {
                                    if (dir < 0) Emit(GamepadNavAction.Left);
                                    else if (dir > 0) Emit(GamepadNavAction.Right);
                                }
                                nextRepeatX = DateTime.UtcNow.AddMilliseconds(350);
                            }
                        }
                        else if (number == 1 || number == 7)
                        {
                            int dir = value < -16000 ? -1 : value > 16000 ? 1 : 0;
                            if (dir != lastDirY)
                            {
                                lastDirY = dir;
                                if (!isInit)
                                {
                                    if (dir < 0) Emit(GamepadNavAction.Up);
                                    else if (dir > 0) Emit(GamepadNavAction.Down);
                                }
                                nextRepeatY = DateTime.UtcNow.AddMilliseconds(350);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                IsConnected = false;
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private void HandleLinuxButton(byte number)
    {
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

        while (!ct.IsCancellationRequested)
        {
            try
            {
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
                        lastDirX = state.Gamepad.ThumbLX < -16000 ? -1 : state.Gamepad.ThumbLX > 16000 ? 1 : 0;
                        lastDirY = state.Gamepad.ThumbLY > 16000 ? -1 : state.Gamepad.ThumbLY < -16000 ? 1 : 0;
                        _resyncBaseline = false;
                        await Task.Delay(16, ct).ConfigureAwait(false);
                        continue;
                    }
                    ushort btns = state.Gamepad.Buttons;
                    ushort newlyPressed = (ushort)(btns & ~prevButtons);
                    prevButtons = btns;

                    if ((newlyPressed & 0x0001) != 0) Emit(GamepadNavAction.Up);
                    if ((newlyPressed & 0x0002) != 0) Emit(GamepadNavAction.Down);
                    if ((newlyPressed & 0x0004) != 0) Emit(GamepadNavAction.Left);
                    if ((newlyPressed & 0x0008) != 0) Emit(GamepadNavAction.Right);
                    if ((newlyPressed & 0x1000) != 0) Emit(GamepadNavAction.Confirm);         // A
                    if ((newlyPressed & 0x2000) != 0) Emit(GamepadNavAction.Back);            // B
                    if ((newlyPressed & 0x4000) != 0) Emit(GamepadNavAction.SyncAction);      // X
                    if ((newlyPressed & 0x8000) != 0) Emit(GamepadNavAction.SecondaryAction); // Y
                    if ((newlyPressed & 0x0100) != 0) Emit(GamepadNavAction.PrevTab);         // LB
                    if ((newlyPressed & 0x0200) != 0) Emit(GamepadNavAction.NextTab);         // RB

                    int dirX = state.Gamepad.ThumbLX < -16000 ? -1 : state.Gamepad.ThumbLX > 16000 ? 1 : 0;
                    int dirY = state.Gamepad.ThumbLY > 16000 ? -1 : state.Gamepad.ThumbLY < -16000 ? 1 : 0;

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
                }
                else
                {
                    IsConnected = false;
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
        if (!File.Exists("/dev/input/js0"))
        {
            return null;
        }

        var buttons = new bool[16];
        var axes = new short[8];
        var packet = new byte[8];

        using var fs = new FileStream("/dev/input/js0", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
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
                    string? btnName = number switch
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

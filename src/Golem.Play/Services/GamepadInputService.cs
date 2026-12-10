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
    private bool _disposed;

    public event Action<GamepadNavAction>? ActionTriggered;
    public bool IsPaused => _paused;
    public bool IsConnected { get; private set; }

    public GamepadInputService()
    {
        _pollTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public void Pause() => _paused = true;
    public void Resume() => _paused = false;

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
                                if (dir < 0) Emit(GamepadNavAction.Left);
                                else if (dir > 0) Emit(GamepadNavAction.Right);
                                nextRepeatX = DateTime.UtcNow.AddMilliseconds(350);
                            }
                        }
                        else if (number == 1 || number == 7)
                        {
                            int dir = value < -16000 ? -1 : value > 16000 ? 1 : 0;
                            if (dir != lastDirY)
                            {
                                lastDirY = dir;
                                if (dir < 0) Emit(GamepadNavAction.Up);
                                else if (dir > 0) Emit(GamepadNavAction.Down);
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

using System.Runtime.InteropServices;

namespace EzgmHub.Native;

public static class XInputInterop
{
    [Flags]
    public enum GamepadButtons : ushort
    {
        DPadUp = 0x0001,
        DPadDown = 0x0002,
        DPadLeft = 0x0004,
        DPadRight = 0x0008,
        Start = 0x0010,
        Back = 0x0020,
        LeftThumb = 0x0040,
        RightThumb = 0x0080,
        LeftShoulder = 0x0100,
        RightShoulder = 0x0200,
        A = 0x1000,
        B = 0x2000,
        X = 0x4000,
        Y = 0x8000
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState14(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static extern uint XInputSetState14(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);

    public static bool TryGetState(uint userIndex, out XINPUT_STATE state)
    {
        try
        {
            return XInputGetState14(userIndex, out state) == 0;
        }
        catch
        {
            state = default;
            return false;
        }
    }

    public static bool TryGetAnyState(out uint slot, out XINPUT_STATE state)
    {
        for (uint i = 0; i < 4; i++)
        {
            if (TryGetState(i, out state))
            {
                slot = i;
                return true;
            }
        }
        slot = 0;
        state = default;
        return false;
    }

    public static void SetVibration(uint userIndex, ushort leftMotor, ushort rightMotor)
    {
        try
        {
            var vib = new XINPUT_VIBRATION { wLeftMotorSpeed = leftMotor, wRightMotorSpeed = rightMotor };
            XInputSetState14(userIndex, ref vib);
        }
        catch { }
    }
}

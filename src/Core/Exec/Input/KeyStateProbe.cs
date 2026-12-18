using System.Runtime.InteropServices;

namespace AutoGameAssistant.Core.Exec.Input;

// 只读按键状态，不注入；供 observe-only 录制把操作与画面帧对齐
public static class KeyStateProbe
{
    private const int VkLButton = 0x01, VkRButton = 0x02, VkMButton = 0x04;
    private const int VkShift = 0x10, VkEsc = 0x1B, VkSpace = 0x20;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static readonly (int Vk, string Name)[] Watched =
    [
        ('W', "W"), ('A', "A"), ('S', "S"), ('D', "D"),
        (VkShift, "Shift"), (VkSpace, "Space"), (VkEsc, "Esc"),
        ('Q', "Q"), ('E', "E"), ('J', "J"), ('M', "M"),
        (VkLButton, "LButton"), (VkRButton, "RButton"), (VkMButton, "MButton")
    ];

    // 返回当前按住的键名；只查询固定白名单，不读整张键盘表
    public static IReadOnlyList<string> ReadPressed()
    {
        var pressed = new List<string>();
        foreach ((int vk, string name) in Watched)
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) { pressed.Add(name); }
        }
        return pressed;
    }
}

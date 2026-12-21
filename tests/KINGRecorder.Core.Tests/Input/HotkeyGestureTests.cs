using KINGRecorder.Core.Input;
using Xunit;

namespace KINGRecorder.Core.Tests.Input;

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Shift+R", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x52u, "Ctrl+Shift+R")]
    [InlineData("shift + ctrl + r", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x52u, "Ctrl+Shift+R")]
    [InlineData("Alt+F9", HotkeyModifiers.Alt, 0x78u, "Alt+F9")]
    [InlineData("Win+Alt+5", HotkeyModifiers.Windows | HotkeyModifiers.Alt, 0x35u, "Alt+Win+5")]
    [InlineData("Ctrl+PrintScreen", HotkeyModifiers.Control, 0x2Cu, "Ctrl+PrintScreen")]
    [InlineData("PrtSc", HotkeyModifiers.None, 0x2Cu, "PrtSc")]
    [InlineData("F13", HotkeyModifiers.None, 0x7Cu, "F13")]
    public void TryParse_AcceptsAndNormalizes(string text, HotkeyModifiers modifiers, uint key, string normalized)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture, out var error), error);
        Assert.Equal(modifiers, gesture.Modifiers);
        Assert.Equal(key, gesture.VirtualKey);
        Assert.Equal(normalized, gesture.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("+++")]
    [InlineData("R")]
    [InlineData("Ctrl+Ctrl+R")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Hyper+R")]
    [InlineData("Ctrl+F25")]
    public void TryParse_RejectsInvalidText(string text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _, out var error));
        Assert.NotEmpty(error);
    }
}
